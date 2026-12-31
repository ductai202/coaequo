using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Coaequo.IntegrationTests.Sources;

public sealed class TypedSourceImportTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Typed_CSV_preserves_connection_provenance_and_invalid_natural_key_without_reinterpreting_V1()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(fixture.Store);
        builder.Services.AddSourcesMapping(fixture.Config);
        await using var app = builder.Build();
        app.Use((http, next) =>
        {
            http.Items[typeof(CurrentScope)] = fixture.EngineerA;
            return next(http);
        });
        app.MapGroup("/api/v1").MapSourcesMapping();
        await app.StartAsync(ct);
        using var client = app.GetTestClient();

        using var partial = await client.PostAsJsonAsync("/api/v1/connections",
            new { name = "Invalid declaration", kind = "CsvSource", entityKind = "course" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);

        var course = await ConnectAsync("TMS courses", "LegacyTms", "course");
        var duplicateSource = await ConnectAsync("Independent TMS connection", "LegacyTms", "course");
        var enrollment = await ConnectAsync("LMS enrollments", "LegacyLms", "enrollment");
        var evidence = await ConnectAsync("Target evidence", "TargetExport", "course");

        const string courseCsv = """
            tms_id,course_code,course_revision,title,source_version
            SHARED-001,0007,02,Synthetic Course,3
            SHARED-002,0007,03,Synthetic Course,4
            """;
        var first = await UploadAsync(course, "Courses A", courseCsv);
        var second = await UploadAsync(duplicateSource, "Courses B", courseCsv);
        Assert.NotEqual(first.Id, second.Id);
        var enroll = await UploadAsync(enrollment, "Enrollments", """
            lms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version
            SHARED-001,0001,0007,02,2026-12-30,active,2
            SHARED-002,0001,0007,02,03/04/2026,active,2
            """);
        var exported = await UploadAsync(evidence, "Read-only evidence", """
            target_id,course_code,course_revision,title,source_version
            SHARED-001,0007,02,Synthetic Target Course,3
            """);

        var worker = new ImportJobHandler(fixture.Store, fixture.Objects, fixture.Limits);
        for (var i = 0; i < 4; i++)
            Assert.True(await worker.ProcessOneAsync(fixture.TenantA, ct));
        Assert.False(await worker.ProcessOneAsync(fixture.TenantA, ct));

        using var profile = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/snapshots/{first.Id}/profile", ct));
        var snapshot = profile.RootElement.GetProperty("snapshot");
        Assert.Equal("LegacyTms", snapshot.GetProperty("sourceSystem").GetString());
        Assert.Equal("course", snapshot.GetProperty("entityKind").GetString());
        Assert.Equal(course, snapshot.GetProperty("sourceConnectionId").GetGuid());
        Assert.Equal(2, snapshot.GetProperty("accepted").GetInt64());

        var courses = await fixture.Reader.ReadPageAsync(new(fixture.TenantA, first.Id), 10, ct);
        var enrollments = await fixture.Reader.ReadPageAsync(new(fixture.TenantA, enroll.Id), 10, ct);
        var reads = await fixture.Reader.ReadPageAsync(new(fixture.TenantA, exported.Id), 10, ct);
        Assert.Equal(new[] { "SHARED-001", "SHARED-002" }, courses.Select(row => row.ExternalId));
        Assert.Equal(new[] { "SHARED-001", "SHARED-002" }, enrollments.Select(row => row.ExternalId));
        Assert.Equal("SHARED-001", Assert.Single(reads).ExternalId);
        Assert.Equal("0001", enrollments[0].Field("emp_no").Text);
        Assert.Equal("02", courses[0].Field("course_revision").Text);
        Assert.Equal("03/04/2026", enrollments[1].Field("session_start_date").Text);
        Assert.Equal("A346B6EB7DA579174042B676AB1E795EF05085F674AD0D085CCCC5A92CAA17FB", courses[0].NaturalIdentity);
        Assert.NotEqual(courses[0].NaturalIdentity, courses[1].NaturalIdentity);
        Assert.Equal("8C9382D5AB3FA3B92AE2C5B14B6ED922A55E54764EA04D17F8C8014FD6FCC3D2", enrollments[0].NaturalIdentity);
        Assert.Null(enrollments[1].NaturalIdentity);
        Assert.Equal("session_date_ambiguous", enrollments[1].IdentityProblem);
        Assert.Empty(await fixture.Reader.ReadPageAsync(new(fixture.TenantB, first.Id), 10, ct));

        using var mapping = await client.PostAsJsonAsync("/api/v1/mappings", new { name = "Legacy shape", snapshotId = exported.Id }, ct);
        Assert.Equal(HttpStatusCode.Conflict, mapping.StatusCode);
        Assert.Contains("typed_snapshot_requires_v2", await mapping.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);

        async Task<Guid> ConnectAsync(string name, string sourceSystem, string entityKind)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/connections",
                new { name, kind = "CsvSource", sourceSystem, entityKind }, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var actual = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            Assert.Equal(sourceSystem, actual.RootElement.GetProperty("sourceSystem").GetString());
            Assert.Equal(entityKind, actual.RootElement.GetProperty("entityKind").GetString());
            return actual.RootElement.GetProperty("id").GetGuid();
        }

        async Task<SnapshotView> UploadAsync(Guid sourceConnectionId, string name, string csv)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(name), "datasetName");
            form.Add(new StringContent(sourceConnectionId.ToString()), "sourceConnectionId");
            form.Add(new StringContent("utf-8"), "encoding");
            form.Add(new StringContent(","), "delimiter");
            form.Add(new StringContent("true"), "hasHeader");
            form.Add(new StringContent(csv, Encoding.UTF8, "text/csv"), "file", "fixture.csv");
            using var response = await client.PostAsync("/api/v1/datasets/imports", form, ct);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
        }
    }
}
