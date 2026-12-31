using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.TargetSimulator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Coaequo.IntegrationTests.Simulator;

public sealed class TypedTargetContractTests : IAsyncLifetime
{
    private const string Strict = "strict-a";
    private const string Other = "strict-b";
    private const string Alias = "strict-alias";
    private const string Weak = "weak-a";
    private const string FaultToken = "synthetic-typed-fault-fixture-token";
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public async ValueTask InitializeAsync() => await _database.StartAsync(TestContext.Current.CancellationToken);
    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Typed_route_keeps_legacy_and_other_namespace_records_independent_and_replays_exactly_once()
    {
        var ct = TestContext.Current.CancellationToken;
        const string code = "C-001";
        const string revision = "02";
        var id = CourseId(code, revision);
        var body = Course(code, revision, "Original title", 1);
        var legacyBody = JsonSerializer.Serialize(new { employeeNumber = id, status = "Active" });
        JsonElement learner;
        // A deployment exposing only the V1 schema writes first; the V2 startup must be additive.
        await using (var legacyFactory = Factory(typed: false))
        using (var legacy = legacyFactory.CreateClient())
        {
            using var disabled = await Request(legacy, HttpMethod.Get, "/sim/v2/strict-a/capabilities", Token(Strict), ct);
            Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
            learner = await Write(legacy, LearnerPath(Strict, id), Strict, "legacy-key", legacyBody, null, ct);
        }

        JsonElement first;
        await using (var factory = Factory())
        using (var client = factory.CreateClient())
        {
            var capability = await Send(client, HttpMethod.Get, "/sim/v2/strict-a/capabilities", Token(Strict), ct);
            Assert.True(capability.GetProperty("atomicParentPreconditions").GetBoolean());
            Assert.Equal("sim-typed-v2", capability.GetProperty("identityContractRevision").GetString());
            // The old learner's immutable replay and its numeric allocation survive typed schema initialization.
            using var oldReplay = await Put(client, LearnerPath(Strict, id), Strict, "legacy-key", legacyBody, null, ct);
            Assert.Equal(HttpStatusCode.OK, oldReplay.StatusCode);
            Assert.Equal("true", Assert.Single(oldReplay.Headers.GetValues("X-Effect-Replayed")));
            Assert.Equal(learner.GetProperty("payloadDigest").GetString(), (await Json(oldReplay, ct)).GetProperty("payloadDigest").GetString());
            // The same canonical string as a learner is not the course's target identity.
            first = await Write(client, Entity(Strict, "course", id), Strict, "new-course", body, null, ct);
            Assert.Equal("course", first.GetProperty("entityKind").GetString());
            Assert.Equal(id, first.GetProperty("identity").GetString());
            Assert.NotEqual(learner.GetProperty("targetId").GetString(), first.GetProperty("targetId").GetString());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))),
                first.GetProperty("payloadDigest").GetString());
            var other = await Write(client, Entity(Other, "course", id), Other, "new-course", body, null, ct);
            Assert.NotEqual(first.GetProperty("canonicalNamespaceId").GetGuid(), other.GetProperty("canonicalNamespaceId").GetGuid());

            using var denied = await Request(client, HttpMethod.Get, Entity(Other, "course", id), Token(Strict), ct);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            var absent = await Send(client, HttpMethod.Get, Entity(Strict, "enrollment", id), Token(Strict), ct);
            Assert.Empty(absent.GetProperty("records").EnumerateArray());
        }

        await using var restarted = Factory();
        using var newClient = restarted.CreateClient();
        await Error(newClient, Alias, "course", id, "new-course", Course(code, revision, "Changed title", 1), null,
            HttpStatusCode.Conflict, "key_payload_mismatch", ct);
        using var replay = await Put(newClient, Entity(Alias, "course", id), Alias, "new-course", body, null, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("X-Effect-Replayed")));
        var same = await Json(replay, ct);
        Assert.Equal(first.GetProperty("targetId").GetString(), same.GetProperty("targetId").GetString());
        Assert.Equal(1, same.GetProperty("targetVersion").GetInt64());
        await Error(newClient, Strict, "course", id, "stale-update", body, 2, HttpStatusCode.PreconditionFailed,
            "precondition_failed", ct);
        var readback = await Send(newClient, HttpMethod.Get, Entity(Strict, "course", id), Token(Strict), ct);
        var record = Assert.Single(readback.GetProperty("records").EnumerateArray());
        Assert.Equal(1, record.GetProperty("targetVersion").GetInt64());
        Assert.Equal("Original title", record.GetProperty("fields").GetProperty("title").GetString());
        Assert.False(readback.GetProperty("provesNoPendingCommit").GetBoolean());
        var updated = await Write(newClient, Entity(Strict, "course", id), Strict, "fresh-update",
            Course(code, revision, "Revised title", 2), 1, ct);
        Assert.Equal(2, updated.GetProperty("targetVersion").GetInt64());
        using var historic = await Put(newClient, Entity(Strict, "course", id), Strict, "new-course", body, null, ct);
        Assert.Equal(HttpStatusCode.OK, historic.StatusCode);
        Assert.Equal("true", Assert.Single(historic.Headers.GetValues("X-Effect-Replayed")));
        Assert.Equal(1, (await Json(historic, ct)).GetProperty("targetVersion").GetInt64());
        // Check the append-only target ledger independently of reported HTTP statuses.
        Assert.Equal(2, await CountEffects(first.GetProperty("canonicalNamespaceId").GetGuid(), "course", id, ct));
    }

    [Fact]
    public async Task Enrollment_requires_exact_current_parent_refs_and_refuses_weak_or_foreign_scope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var parents = await Seed(client, Strict, ct);
        var other = await Seed(client, Other, ct);
        const string date = "2026-12-20";
        var id = EnrollmentId(parents.Learner.Identity, parents.Course.Identity, date);
        var good = Enrollment(parents, date);
        var wrong = Enrollment((parents.Learner with { TargetId = "9999" }, parents.Course), date);
        await Error(client, Strict, "enrollment", id, "wrong-parent", wrong, null,
            HttpStatusCode.PreconditionFailed, "parent_precondition_failed", ct);
        // Both namespaces independently assigned the same natural identities, versions and numeric IDs.
        // Foreign proofs must still fail; the path namespace cannot silently adopt them.
        Assert.Equal(parents.Learner.TargetId, other.Learner.TargetId);
        Assert.Equal(parents.Course.TargetId, other.Course.TargetId);
        await Error(client, Strict, "enrollment", id, "foreign-parent", Enrollment(other, date), null,
            HttpStatusCode.PreconditionFailed, "parent_precondition_failed", ct);

        var weak = await Send(client, HttpMethod.Get, "/sim/v2/weak-a/capabilities", Token(Weak), ct);
        Assert.False(weak.GetProperty("atomicParentPreconditions").GetBoolean());
        Assert.Empty(weak.GetProperty("writableEntityKinds").EnumerateArray());
        await Error(client, Weak, "enrollment", id, "weak-write", good, null,
            HttpStatusCode.Conflict, "atomic_parent_preconditions_unsupported", ct);
        await Error(client, Strict, "enrollment", id, "seed-course", good, null,
            HttpStatusCode.Conflict, "key_payload_mismatch", ct); // Same key cannot change typed entity.
        var receipt = await Write(client, Entity(Strict, "enrollment", id), Strict, "good-enrollment", good, null, ct);
        Assert.Equal(1, receipt.GetProperty("targetVersion").GetInt64());
        var readback = await Send(client, HttpMethod.Get, Entity(Strict, "enrollment", id), Token(Strict), ct);
        var fields = Assert.Single(readback.GetProperty("records").EnumerateArray()).GetProperty("fields");
        Assert.Equal(parents.Learner.TargetId, fields.GetProperty("learner").GetProperty("targetId").GetString());
        Assert.Equal(parents.Course.TargetId, fields.GetProperty("course").GetProperty("targetId").GetString());
        Assert.Equal(1, await CountEffects(parents.Learner.CanonicalNamespaceId, "enrollment", id, ct));
        var wrongDateBody = Enrollment(parents, "04/05/2026");
        await Error(client, Strict, "enrollment", id, "ambiguous", wrongDateBody, 1,
            HttpStatusCode.BadRequest, "invalid_session_date", ct);
    }

    [Fact]
    public async Task Parent_revision_changed_after_enrollment_intake_fails_at_actual_commit_boundary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var parents = await Seed(client, Strict, ct);
        const string date = "2026-12-21";
        var id = EnrollmentId(parents.Learner.Identity, parents.Course.Identity, date);
        var faultRoute = $"/_faults/v2/{Strict}/scenarios/enrollment/{id}";
        var armed = await Send(client, HttpMethod.Post, faultRoute, FaultToken, ct);
        var scenario = armed.GetProperty("scenarioId").GetGuid();
        var waiting = Put(client, Entity(Strict, "enrollment", id), Strict, "stale-enrollment", Enrollment(parents, date), null, ct);
        try
        {
            _ = await Send(client, HttpMethod.Get, $"{faultRoute}/{scenario:D}/wait", FaultToken, ct);
            var updated = await Write(client, LearnerPath(Strict, parents.Learner.Identity), Strict, "parent-update",
                """{"legalName":"Synthetic revised parent"}""", parents.Learner.TargetVersion, ct);
            Assert.Equal(2, updated.GetProperty("targetVersion").GetInt64());
        }
        finally
        {
            using var released = await Request(client, HttpMethod.Post, $"{faultRoute}/{scenario:D}/release", FaultToken, ct);
            Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        }
        using var rejected = await waiting;
        Assert.Equal(HttpStatusCode.PreconditionFailed, rejected.StatusCode);
        Assert.Equal("parent_precondition_failed", (await Json(rejected, ct)).GetProperty("code").GetString());
        var absent = await Send(client, HttpMethod.Get, Entity(Strict, "enrollment", id), Token(Strict), ct);
        Assert.Empty(absent.GetProperty("records").EnumerateArray());
        var fresh = (parents.Learner with { TargetVersion = 2 }, parents.Course);
        var receipt = await Write(client, Entity(Strict, "enrollment", id), Strict, "fresh-enrollment", Enrollment(fresh, date), null, ct);
        Assert.Equal(1, receipt.GetProperty("targetVersion").GetInt64());
        Assert.Equal(1, await CountEffects(parents.Learner.CanonicalNamespaceId, "enrollment", id, ct));
    }

    private async Task<long> CountEffects(Guid ns, string kind, string identity, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_database.GetConnectionString());
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM simulator.typed_effect_receipt
            WHERE namespace_id=@ns AND entity_kind=@kind AND identity=@identity
            """, connection);
        command.Parameters.AddWithValue("ns", ns);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("identity", identity);
        return (long)(await command.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("No effect count."));
    }

    private static async Task<(Parent Learner, Parent Course)> Seed(HttpClient client, string ns, CancellationToken ct)
    {
        const string learner = "00123";
        const string code = "C-001";
        const string revision = "02";
        var course = CourseId(code, revision);
        var left = await Write(client, LearnerPath(ns, learner), ns, "seed-learner",
            """{"employeeNumber":"00123","status":"Active"}""", null, ct);
        var right = await Write(client, Entity(ns, "course", course), ns, "seed-course", Course(code, revision, "Synthetic course", 1), null, ct);
        return (new(left.GetProperty("canonicalNamespaceId").GetGuid(), learner, left.GetProperty("targetId").GetString()!,
                left.GetProperty("targetVersion").GetInt64()),
            new(right.GetProperty("canonicalNamespaceId").GetGuid(), course, right.GetProperty("targetId").GetString()!,
                right.GetProperty("targetVersion").GetInt64()));
    }

    private static string Course(string code, string revision, string title, long sourceVersion) =>
        JsonSerializer.Serialize(new { courseCode = code, courseRevision = revision, title, sourceVersion });

    private static string Enrollment((Parent Learner, Parent Course) refs, string date) =>
        JsonSerializer.Serialize(new { learner = refs.Learner, course = refs.Course, sessionStartDate = date,
            enrollmentStatus = "Enrolled", sourceVersion = 1 }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static string CourseId(string code, string revision) => Identity("coaequo-course-v1", code, revision);
    private static string EnrollmentId(string learner, string course, string date) =>
        Identity("coaequo-enrollment-v1", learner, course, date);
    private static string Identity(string prefix, params string[] values) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(prefix + "\n" + string.Concat(values.Select(value =>
            value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value)))));

    private static string Token(string ns) => "synthetic-v2-fixture-token-" + ns;
    private static string LearnerPath(string ns, string id) => $"/sim/v1/{ns}/learners/{id}";
    private static string Entity(string ns, string kind, string id) => $"/sim/v2/{ns}/entities/{kind}/{id}";

    private WebApplicationFactory<SimulatorMarker> Factory(bool typed = true)
    {
        var settings = new Dictionary<string, string?>
        {
            ["TargetSimulator:ConnectionString"] = _database.GetConnectionString(),
            ["TargetSimulator:EnableFaultControls"] = typed ? "true" : "false",
            ["TargetSimulator:FaultControlToken"] = FaultToken
        };
        foreach (var route in new[] { (Strict, 1), (Alias, 1), (Other, 2), (Weak, 3) })
        {
            settings[$"TargetSimulator:Namespaces:{route.Item1}:AccessToken"] = Token(route.Item1);
            settings[$"TargetSimulator:Namespaces:{route.Item1}:PhysicalNamespaceId"] = $"91000000-0000-0000-0000-00000000000{route.Item2}";
        }
        settings[$"TargetSimulator:Namespaces:{Weak}:Mode"] = "NonIdempotent";
        return new WebApplicationFactory<SimulatorMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(typed ? "Testing" : "Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        });
    }

    private static async Task Error(HttpClient client, string ns, string kind, string id, string key,
        string body, long? expected, HttpStatusCode status, string code, CancellationToken ct)
    {
        using var response = await Put(client, Entity(ns, kind, id), ns, key, body, expected, ct);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await Json(response, ct)).GetProperty("code").GetString());
    }

    private static async Task<JsonElement> Write(HttpClient client, string path, string ns, string key,
        string body, long? expected, CancellationToken ct)
    {
        using var response = await Put(client, path, ns, key, body, expected, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Json(response, ct);
    }

    private static async Task<HttpResponseMessage> Put(HttpClient client, string path, string ns, string key,
        string body, long? expected, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(ns));
        request.Headers.Add("X-Effect-Key", key);
        if (expected is { } version)
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version.ToString(CultureInfo.InvariantCulture)}\""));
        else
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> Request(HttpClient client, HttpMethod method, string path,
        string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    private static async Task<JsonElement> Send(HttpClient client, HttpMethod method, string path, string token, CancellationToken ct)
    {
        using var response = await Request(client, method, path, token, ct);
        response.EnsureSuccessStatusCode();
        return await Json(response, ct);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return document.RootElement.Clone();
    }

    private sealed record Parent(Guid CanonicalNamespaceId, string Identity, string TargetId, long TargetVersion);
}
