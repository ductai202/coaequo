
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Coaequo.IntegrationTests.Sources;

public sealed class SourceApiTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Multipart_entrypoint_validates_filename_and_scope_then_returns_real_sealed_profile()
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
        using var response = await client.PostAsJsonAsync("/api/v1/connections",new CreateConnection("API source fixture","CsvSource"),ct);
        Assert.Equal(HttpStatusCode.Created,response.StatusCode);
        var connection = await response.Content.ReadFromJsonAsync<ConnectionView>(ct);
        Assert.NotNull(connection);

        using var invalid = Form("../bad.csv",connection.Id);
        using var refusal = await client.PostAsync("/api/v1/datasets/imports",invalid,ct);
        Assert.Equal(HttpStatusCode.BadRequest,refusal.StatusCode);
        Assert.Contains("upload_filename_invalid",await refusal.Content.ReadAsStringAsync(ct),StringComparison.Ordinal);
        Assert.Empty(await fixture.Service.ListDatasetsAsync(fixture.TenantA,null,20,true,ct));

        using var valid = Form("synthetic-learners.csv",connection.Id);
        using var admitted = await client.PostAsync("/api/v1/datasets/imports",valid,ct);
        Assert.Equal(HttpStatusCode.Accepted,admitted.StatusCode);
        var snapshot = await admitted.Content.ReadFromJsonAsync<SnapshotView>(ct);
        Assert.NotNull(snapshot);
        Assert.Equal("Importing",snapshot.Status);
        Assert.True(await new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits).ProcessOneAsync(fixture.TenantA,ct));
        var profile = await client.GetFromJsonAsync<ProfileView>($"/api/v1/snapshots/{snapshot.Id}/profile",ct);
        Assert.NotNull(profile);
        Assert.True(profile.Complete);
        Assert.Equal((1L,1L,0L),(profile.Snapshot.Read,profile.Snapshot.Accepted,profile.Snapshot.Rejected));
        var marker = await client.GetStringAsync($"/api/v1/snapshots/{snapshot.Id}/profile",ct);
        Assert.DoesNotContain("SensitiveMarkerSyntheticOnly",marker,StringComparison.Ordinal);
        await app.StopAsync(ct);
    }

    private static MultipartFormDataContent Form(string filename, Guid connection)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent("API synthetic dataset"),"datasetName");
        form.Add(new StringContent(connection.ToString()),"sourceConnectionId");
        form.Add(new StringContent("utf-8"),"encoding");
        form.Add(new StringContent(","),"delimiter");
        form.Add(new StringContent("true"),"hasHeader");
        form.Add(new StringContent("tms_id,emp_no,legal_name\nrow-a,001,SensitiveMarkerSyntheticOnly",Encoding.UTF8,"text/csv"),"file",filename);
        return form;
    }
}
