using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.TargetSimulator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;
using Xunit;

namespace Coaequo.IntegrationTests.Simulator;

public sealed class TargetContractTests : IAsyncLifetime
{
    private const string Strict = "strict-a";
    private const string StrictOther = "strict-b";
    private const string Weak = "weak-a";
    private const string StrictToken = "synthetic-strict-a-fixture-token";
    private const string StrictOtherToken = "synthetic-strict-b-fixture-token";
    private const string WeakToken = "synthetic-weak-a-fixture-token";
    private const string FaultToken = "synthetic-fault-control-fixture-token";
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public async ValueTask InitializeAsync() => await _database.StartAsync(TestContext.Current.CancellationToken);
    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task Real_target_persists_key_and_effect_across_restarts_and_rejects_changed_payload()
    {
        var ct = TestContext.Current.CancellationToken;
        const string body = """{"employeeNumber":"0000123","legalName":"Synthetic learner","status":"active"}""";
        string originalDigest;
        await using (var first = Factory())
        using (var client = first.CreateClient())
        using (var put = await Put(client, Strict, StrictToken, "0000123", "key-1", body, null, ct))
        {
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            using var receipt = await Json(put, ct);
            Assert.Equal("123", receipt.RootElement.GetProperty("targetId").GetString());
            Assert.Equal(1, receipt.RootElement.GetProperty("targetVersion").GetInt64());
            originalDigest = receipt.RootElement.GetProperty("payloadDigest").GetString()!;
        }

        await using var second = Factory();
        using var restartedClient = second.CreateClient();
        using var replay = await Put(restartedClient, Strict, StrictToken, "0000123", "key-1", body, null, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("X-Effect-Replayed")));
        using var replayReceipt = await Json(replay, ct);
        Assert.Equal(originalDigest, replayReceipt.RootElement.GetProperty("payloadDigest").GetString());

        using var changed = await Put(restartedClient, Strict, StrictToken, "0000123", "key-1", body.Replace("active", "inactive", StringComparison.Ordinal), null, ct);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var changedProblem = await Json(changed, ct);
        Assert.Equal("key_payload_mismatch", changedProblem.RootElement.GetProperty("code").GetString());

        using var stale = await Put(restartedClient, Strict, StrictToken, "0000123", "key-2", body, 99, ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var read = await Read(restartedClient, Strict, StrictToken, "0000123", ct);
        using var observed = await Json(read, ct);
        Assert.Equal("found", observed.RootElement.GetProperty("proof").GetString());
        Assert.Equal(1, observed.RootElement.GetProperty("records").GetArrayLength());
        var stats = await Stats(restartedClient, Strict, "0000123", ct);
        Assert.Equal((4, 1, 1), stats);
    }

    [Fact]
    public async Task Namespace_ids_are_authorized_and_same_numeric_target_id_is_independent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = Factory();
        using var client = factory.CreateClient();
        const string body = """{"employeeNumber":"0123","status":"active"}""";
        using var one = await Put(client, Strict, StrictToken, "0123", "same-key", body, null, ct);
        using var two = await Put(client, StrictOther, StrictOtherToken, "0123", "same-key", body, null, ct);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(HttpStatusCode.OK, two.StatusCode);
        using var a = await Json(one, ct);
        using var b = await Json(two, ct);
        Assert.Equal("123", a.RootElement.GetProperty("targetId").GetString());
        Assert.Equal("123", b.RootElement.GetProperty("targetId").GetString());
        Assert.NotEqual(a.RootElement.GetProperty("canonicalNamespaceId").GetString(), b.RootElement.GetProperty("canonicalNamespaceId").GetString());

        using var denied = await Read(client, StrictOther, StrictToken, "0123", ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var statsA = await Stats(client, Strict, "0123", ct);
        var statsB = await Stats(client, StrictOther, "0123", ct);
        Assert.Equal((1, 1, 1), statsA);
        Assert.Equal((1, 1, 1), statsB);
    }


    [Fact]
    public async Task Committed_response_loss_replays_same_effect_after_service_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "LOSS-1";
        const string body = """{"employeeNumber":"LOSS-1","legalName":"Synthetic \"quoted\" learner","status":"Active","sourceVersion":3}""";
        await using (var factory = Factory())
        using (var client = factory.CreateClient())
        {
            var scenario = await Arm(client, Strict, identity, "CommitThenDisconnect", ct);
            var write = Put(client, Strict, StrictToken, identity, "lost-response", body, null, ct);
            await WaitFor(client, Strict, identity, scenario, "afterCommit", ct);
            await AssertTransportLost(write);
            Assert.Equal((1, 1, 1), await Stats(client, Strict, identity, ct));
        }

        await using var restarted = Factory();
        using var restartedClient = restarted.CreateClient();
        using var replay = await Put(restartedClient, Strict, StrictToken, identity, "lost-response", body, null, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("X-Effect-Replayed")));
        using var receipt = await Json(replay, ct);
        Assert.Equal("lost-response", receipt.RootElement.GetProperty("effectKey").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))),
            receipt.RootElement.GetProperty("payloadDigest").GetString());
        Assert.Equal((2, 1, 1), await Stats(restartedClient, Strict, identity, ct));
    }

    [Fact]
    public async Task Delayed_weak_commit_demonstrates_why_an_inconclusive_lookup_must_not_authorize_another_send()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "LATE-1";
        const string first = """{"employeeNumber":"LATE-1","legalName":"First synthetic payload"}""";
        const string second = """{"employeeNumber":"LATE-1","legalName":"Blind second synthetic payload"}""";
        await using var factory = Factory();
        using var client = factory.CreateClient();

        using var clean = await Read(client, Weak, WeakToken, identity, ct);
        using var cleanProof = await Json(clean, ct);
        Assert.Equal("absentAtRead", cleanProof.RootElement.GetProperty("proof").GetString());
        Assert.False(cleanProof.RootElement.GetProperty("provesNoPendingCommit").GetBoolean());

        var scenario = await Arm(client, Weak, identity, "HoldBeforeCommitThenDisconnect", ct);
        var original = Put(client, Weak, WeakToken, identity, "weak-key", first, null, ct);
        try
        {
            await WaitFor(client, Weak, identity, scenario, "beforeCommit", ct);
            using var read = await Read(client, Weak, WeakToken, identity, ct);
            using var proof = await Json(read, ct);
            Assert.Equal("inconclusive", proof.RootElement.GetProperty("proof").GetString());
            Assert.False(proof.RootElement.GetProperty("provesNoPendingCommit").GetBoolean());
            Assert.False(proof.RootElement.GetProperty("fencesOldDispatchers").GetBoolean());
            Assert.Equal(0, proof.RootElement.GetProperty("records").GetArrayLength());
            Assert.Equal((1, 0, 0), await Stats(client, Weak, identity, ct));

            // Intentionally issue the known-unsafe request against the isolated synthetic target only.
            // Application acceptance requires its worker to issue zero second sends in the same scenario.
            using var duplicate = await Put(client, Weak, WeakToken, identity, "weak-key", second, null, ct);
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
            Assert.Equal((2, 1, 1), await Stats(client, Weak, identity, ct));
        }
        finally
        {
            await Release(client, Weak, identity, scenario, ct);
        }

        await WaitFor(client, Weak, identity, scenario, "afterCommit", ct);
        await AssertTransportLost(original);
        using var readAgain = await Read(client, Weak, WeakToken, identity, ct);
        using var duplicateProof = await Json(readAgain, ct);
        Assert.Equal("duplicate", duplicateProof.RootElement.GetProperty("proof").GetString());
        Assert.Equal(2, duplicateProof.RootElement.GetProperty("records").GetArrayLength());
        Assert.Equal((2, 2, 2), await Stats(client, Weak, identity, ct));
    }

    [Fact]
    public async Task Delayed_visibility_keeps_readback_inconclusive_even_after_a_durable_effect()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "HIDDEN-1";
        const string body = """{"employeeNumber":"HIDDEN-1","status":"Active"}""";
        await using (var factory = Factory())
        using (var client = factory.CreateClient())
        {
            _ = await Arm(client, Strict, identity, "CommitHiddenThenDisconnect", ct);
            await AssertTransportLost(Put(client, Strict, StrictToken, identity, "hidden-effect", body, null, ct));
            Assert.Equal((1, 1, 1), await Stats(client, Strict, identity, ct));
        }

        await using var restartedFactory = Factory();
        using var restarted = restartedFactory.CreateClient();
        using var hidden = await Read(restarted, Strict, StrictToken, identity, ct);
        using var hiddenProof = await Json(hidden, ct);
        Assert.Equal("inconclusive", hiddenProof.RootElement.GetProperty("proof").GetString());
        Assert.Equal(0, hiddenProof.RootElement.GetProperty("records").GetArrayLength());

        using var revealRequest = Request(HttpMethod.Post, $"/_faults/v1/{Strict}/visibility/{identity}/reveal", FaultToken);
        using var reveal = await restarted.SendAsync(revealRequest, ct);
        reveal.EnsureSuccessStatusCode();
        using var observed = await Read(restarted, Strict, StrictToken, identity, ct);
        using var proof = await Json(observed, ct);
        Assert.Equal("found", proof.RootElement.GetProperty("proof").GetString());
        Assert.False(proof.RootElement.GetProperty("provesNoPendingCommit").GetBoolean());
        Assert.Single(proof.RootElement.GetProperty("records").EnumerateArray());
        Assert.Equal((1, 1, 1), await Stats(restarted, Strict, identity, ct));
    }

    [Fact]
    public async Task Atomic_strict_precondition_rejects_a_different_late_effect_and_preserves_unmentioned_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "CAS-1";
        const string earlier = """{"employeeNumber":"CAS-1","legalName":"Late learner","status":"Inactive"}""";
        const string winner = """{"employeeNumber":"CAS-1","legalName":"Fresh learner","status":"Active"}""";
        const string update = """{"status":"Suspended"}""";
        const string unsafeFields = """{"language":"ru"}""";
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var scenario = await Arm(client, Strict, identity, "HoldBeforeCommit", ct);
        var late = Put(client, Strict, StrictToken, identity, "late-effect", earlier, null, ct);
        try
        {
            await WaitFor(client, Strict, identity, scenario, "beforeCommit", ct);
            using var response = await Put(client, Strict, StrictToken, identity, "fresh-effect", winner, null, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            await Release(client, Strict, identity, scenario, ct);
        }
        using var rejectedStale = await late;
        Assert.Equal(HttpStatusCode.PreconditionFailed, rejectedStale.StatusCode);
        using var applied = await Put(client, Strict, StrictToken, identity, "update-effect", update, 1, ct);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        using var disallowed = await Put(client, Strict, StrictToken, identity, "protected-field", unsafeFields, 2, ct);
        Assert.Equal(HttpStatusCode.BadRequest, disallowed.StatusCode);

        using var lookup = await Read(client, Strict, StrictToken, identity, ct);
        using var observed = await Json(lookup, ct);
        var state = Assert.Single(observed.RootElement.GetProperty("records").EnumerateArray());
        Assert.Equal(2, state.GetProperty("targetVersion").GetInt64());
        Assert.Equal("Fresh learner", state.GetProperty("fields").GetProperty("legalName").GetString());
        Assert.Equal("Suspended", state.GetProperty("fields").GetProperty("status").GetString());
        Assert.Equal((3, 2, 1), await Stats(client, Strict, identity, ct));
    }

    [Fact]
    public async Task Explicit_aliases_share_physical_state_but_fault_routes_need_a_separate_token()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "ALIAS-1";
        const string alias = "strict-alias";
        const string token = "synthetic-strict-alias-fixture-token";
        const string body = """{"employeeNumber":"ALIAS-1","status":"Active"}""";
        await using var factory = Factory();
        using var client = factory.CreateClient();
        using var put = await Put(client, Strict, StrictToken, identity, "alias-key", body, null, ct);
        put.EnsureSuccessStatusCode();
        using var replay = await Put(client, alias, token, identity, "alias-key", body, null, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("X-Effect-Replayed")));
        Assert.Equal((2, 1, 1), await Stats(client, alias, identity, ct));

        using var deniedRequest = Request(HttpMethod.Get, $"/_faults/v1/{alias}/stats/{identity}", token);
        using var denied = await client.SendAsync(deniedRequest, ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    private static async Task AssertTransportLost(Task<HttpResponseMessage> write)
    {
        var error = await Record.ExceptionAsync(async () => { using var response = await write; });
        Assert.True(error is IOException or HttpRequestException or OperationCanceledException,
            $"Expected the client to lose the response; actual: {error?.GetType().Name ?? "successful request"}.");
    }

    private static async Task<Guid> Arm(HttpClient client, string ns, string identity, string mode, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, $"/_faults/v1/{ns}/scenarios/{identity}", FaultToken);
        request.Content = new StringContent(JsonSerializer.Serialize(new { mode }), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await Json(response, ct);
        return json.RootElement.GetProperty("scenarioId").GetGuid();
    }

    private static async Task WaitFor(HttpClient client, string ns, string identity, Guid scenarioId, string phase, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/_faults/v1/{ns}/scenarios/{identity}/{scenarioId}/wait?phase={phase}", FaultToken);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task Release(HttpClient client, string ns, string identity, Guid scenarioId, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, $"/_faults/v1/{ns}/scenarios/{identity}/{scenarioId}/release", FaultToken);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private WebApplicationFactory<SimulatorMarker> Factory() =>
        new WebApplicationFactory<SimulatorMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TargetSimulator:ConnectionString"] = _database.GetConnectionString(),
                ["TargetSimulator:EnableFaultControls"] = "true",
                ["TargetSimulator:FaultControlToken"] = FaultToken,
                [$"TargetSimulator:Namespaces:{Strict}:AccessToken"] = StrictToken,
                [$"TargetSimulator:Namespaces:{Strict}:PhysicalNamespaceId"] = "90000000-0000-0000-0000-000000000001",
                ["TargetSimulator:Namespaces:strict-alias:AccessToken"] = "synthetic-strict-alias-fixture-token",
                ["TargetSimulator:Namespaces:strict-alias:PhysicalNamespaceId"] = "90000000-0000-0000-0000-000000000001",
                [$"TargetSimulator:Namespaces:{StrictOther}:AccessToken"] = StrictOtherToken,
                [$"TargetSimulator:Namespaces:{StrictOther}:PhysicalNamespaceId"] = "90000000-0000-0000-0000-000000000002",
                [$"TargetSimulator:Namespaces:{Weak}:AccessToken"] = WeakToken,
                [$"TargetSimulator:Namespaces:{Weak}:PhysicalNamespaceId"] = "90000000-0000-0000-0000-000000000003",
                [$"TargetSimulator:Namespaces:{Weak}:Mode"] = "NonIdempotent"
            }));
        });

    private static async Task<HttpResponseMessage> Put(HttpClient client, string ns, string token, string identity,
        string key, string body, long? expectedVersion, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Put, $"/sim/v1/{ns}/learners/{identity}", token);
        request.Headers.Add("X-Effect-Key", key);
        if (expectedVersion is { } version)
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{version}\""));
        else
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> Read(HttpClient client, string ns, string token, string identity, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/sim/v1/{ns}/learners/{identity}", token);
        return await client.SendAsync(request, ct);
    }

    private static async Task<(long Dispatches, long Effects, long Records)> Stats(HttpClient client, string ns, string identity, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/_faults/v1/{ns}/stats/{identity}", FaultToken);
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var json = await Json(response, ct);
        return (json.RootElement.GetProperty("dispatches").GetInt64(),
            json.RootElement.GetProperty("effects").GetInt64(), json.RootElement.GetProperty("records").GetInt64());
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token)
    {
        var message = new HttpRequestMessage(method, path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
}
