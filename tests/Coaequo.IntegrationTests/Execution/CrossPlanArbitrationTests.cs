using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.TargetSimulator;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Execution;

// Each test has its own PostgreSQL container, with separate synthetic target DB.
// Fixture SQL provisions validated plans and current, independent approvers;
// the real dispatcher uses the scoped non-owner app role and actual HTTP target.
public sealed class CrossPlanArbitrationTests(ExecutionArbitrationFixture fixture)
    : IClassFixture<ExecutionArbitrationFixture>
{
    [Fact]
    public async Task Two_independent_plans_and_a_late_weak_dispatch_preserve_one_owner_and_one_effect()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "WEAK-RACE-01";
        var a = await fixture.SeedPlanAsync("nonidempotent", identity, "first", ct);
        var b = await fixture.SeedPlanAsync("nonidempotent", identity, "different approved payload", ct);
        var barrier = new FinalGateBarrier(a.Item);
        var oldDispatch = fixture.Dispatcher(barrier).ProcessOneAsync(fixture.Tenant, ct);
        try
        {
            await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            var original = await fixture.LoadAsync(a, ct);
            Assert.Equal("Sending", original.State);
            Assert.NotNull(original.Owner);
            await fixture.ExpireAsync(a, ct);
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant, ct); // expire A, observe inconclusive
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant, ct); // B tries different intent
            var held = await fixture.LoadAsync(b, ct);
            Assert.Equal("Held", held.State);
            Assert.Equal(original.Owner, held.Owner);
            Assert.Null(held.Effect);
            Assert.Equal((0L,0L,0L), await fixture.StatsAsync("nonidempotent", identity, ct));
        }
        finally
        {
            barrier.Release.TrySetResult();
            await oldDispatch.WaitAsync(TimeSpan.FromSeconds(20), ct);
        }

        // Old sender may commit a real effect after its local epoch was fenced.
        Assert.Equal((1L,1L,1L), await fixture.StatsAsync("nonidempotent", identity, ct));
        var unresolved = await fixture.LoadAsync(a, ct);
        Assert.Equal("Unknown", unresolved.State);
        Assert.Equal(unresolved.Effect, unresolved.Owner);
        await fixture.Dispatcher().ProbeUncertainAsync(fixture.Tenant, a.Plan, ct);
        Assert.Equal("Unknown", (await fixture.LoadAsync(a, ct)).State);
        var c = await fixture.SeedPlanAsync("nonidempotent", identity, "first", ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant, ct);
        Assert.Equal("Held", (await fixture.LoadAsync(c, ct)).State);
        Assert.Equal((1L,1L,1L), await fixture.StatsAsync("nonidempotent", identity, ct));
        Assert.Equal(unresolved.Owner, (await fixture.LoadAsync(c, ct)).Owner);
        // Same stable source identity mapped to a different destination is not a new operation.
        // A still owns a potentially-effective historical send; no established link yet.
        const string remapped="WEAK-RACE-REMAPPED-01";
        var d=await fixture.SeedPlanAsync("nonidempotent",remapped,"alternate destination",ct,sourceExternalId:identity);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal("Held",(await fixture.LoadAsync(d,ct)).State);
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("nonidempotent",remapped,ct));

    }

    [Fact]
    public async Task Validated_payload_and_digest_cannot_be_changed_by_runtime_role()
    {
        var ct=TestContext.Current.CancellationToken;
        var plan=await fixture.SeedPlanAsync("secondary","IMMUTABLE-APPROVAL-01","approved",ct);
        var error=await Assert.ThrowsAsync<PostgresException>(()=>fixture.TryTamperAsync(plan,ct));
        Assert.Equal("55000",error.SqlState);
        Assert.Equal("approved_item_wire_contract_immutable",error.MessageText);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal("Applied",(await fixture.LoadAsync(plan,ct)).State);
    }


    [Fact]
    public async Task Two_verified_target_namespaces_do_not_arbitrate_each_others_identity()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "BOTH-DESTINATIONS-01";
        var a = await fixture.SeedPlanAsync("primary", identity, "one", ct);
        var b = await fixture.SeedPlanAsync("secondary", identity, "two", ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        var first = await fixture.LoadAsync(a,ct);
        var second = await fixture.LoadAsync(b,ct);
        Assert.Equal("Applied",first.State);
        Assert.Equal("Applied",second.State);
        Assert.NotNull(first.TargetId);
        Assert.NotNull(second.TargetId);
        Assert.Null(first.Owner);
        Assert.Null(second.Owner);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",identity,ct));
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary",identity,ct));
    }
}

public sealed class UnknownWriteRecoveryTests(ExecutionArbitrationFixture fixture)
    : IClassFixture<ExecutionArbitrationFixture>
{
    [Fact]
    public async Task Strict_commit_then_disconnect_releases_only_on_exact_readback_then_fresh_update_can_run()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "STRICT-ACK-LOSS-01";
        var a = await fixture.SeedPlanAsync("primary",identity,"first",ct);
        await fixture.ArmAsync("primary",identity,"CommitThenDisconnect",ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        // Ack is lost but trusted strict target lookup observes same key/digest and consumed CAS precondition.
        var recovered=await fixture.LoadAsync(a,ct);
        Assert.Equal("Applied",recovered.State);
        Assert.Null(recovered.Owner);
        Assert.NotNull(recovered.Effect);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",identity,ct));
        var b=await fixture.SeedPlanAsync("primary",identity,"fresh approved update",ct,expectedVersion:1);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        var updated=await fixture.LoadAsync(b,ct);
        Assert.Equal("Applied",updated.State);
        Assert.Null(updated.Owner);
        Assert.NotEqual(recovered.Effect,updated.Effect);
        Assert.Equal((2L,2L,1L),await fixture.StatsAsync("primary",identity,ct));
    }

    [Fact]
    public async Task Strict_lease_expiry_before_send_replays_exact_key_and_late_sender_does_not_duplicate()
    {
        var ct=TestContext.Current.CancellationToken;
        const string identity="STRICT-ZOMBIE-01";
        var a=await fixture.SeedPlanAsync("primary",identity,"initial",ct);
        var gate=new FinalGateBarrier(a.Item);
        var old=fixture.Dispatcher(gate).ProcessOneAsync(fixture.Tenant,ct);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
            var first=await fixture.LoadAsync(a,ct);
            Assert.Equal("Sending",first.State);
            Assert.NotNull(first.Effect);
            await fixture.ExpireAsync(a,ct);
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct); // mark previous attempt uncertain
            await fixture.MakeReplayDueAsync(a,ct);
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct); // exact same effect/key/payload
            var recovered=await fixture.LoadAsync(a,ct);
            Assert.Equal("Applied",recovered.State);
            Assert.Equal(first.Effect,recovered.Effect);
            Assert.Null(recovered.Owner);
            Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",identity,ct));
        }
        finally
        {
            gate.Release.TrySetResult();
            await old.WaitAsync(TimeSpan.FromSeconds(20),ct);
        }
        // Old dispatcher passed final gate before expiry and physically sent after newer replay.
        // Same-key target idempotency prevents a second committed business effect.
        Assert.Equal((2L,1L,1L),await fixture.StatsAsync("primary",identity,ct));
        var result=await fixture.LoadAsync(a,ct);
        Assert.Equal("Applied",result.State);
        Assert.Null(result.Owner);
    }


    [Fact]
    public async Task Terminal_reconciliation_records_late_strict_effect_without_new_send()
    {
        var ct=TestContext.Current.CancellationToken;
        const string identity="TERMINAL-LATE-01";
        var a=await fixture.SeedPlanAsync("primary",identity,"late",ct);
        var gate=new FinalGateBarrier(a.Item);
        var old=fixture.Dispatcher(gate).ProcessOneAsync(fixture.Tenant,ct);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
            await fixture.ExpireAsync(a,ct);
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
            await fixture.CancelFixturePlanAsync(a,ct);
            var uncertain=await fixture.ReconcileAsync(a,ct);
            Assert.Equal(1L,uncertain.Unknown);
            Assert.NotNull((await fixture.LoadAsync(a,ct)).Owner);
            Assert.Equal((0L,0L,0L),await fixture.StatsAsync("primary",identity,ct));
        }
        finally
        {
            gate.Release.TrySetResult();
            await old.WaitAsync(TimeSpan.FromSeconds(20),ct);
        }
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",identity,ct));
        Assert.Equal("Unknown",(await fixture.LoadAsync(a,ct)).State);
        var resolved=await fixture.ReconcileAsync(a,ct);
        Assert.Equal(1L,resolved.Matched);
        Assert.Equal(0L,resolved.Unknown);
        Assert.Equal("Applied",(await fixture.LoadAsync(a,ct)).State);
        Assert.Null((await fixture.LoadAsync(a,ct)).Owner);
        Assert.Equal("Cancelled",await fixture.PlanStateAsync(a,ct));
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",identity,ct)); // read-only repair
    }


    [Fact]
    public async Task Weak_commit_disconnected_does_not_release_on_matching_readback()
    {
        var ct = TestContext.Current.CancellationToken;
        const string identity = "WEAK-ACK-LOSS-01";
        var a=await fixture.SeedPlanAsync("nonidempotent",identity,"first",ct);
        await fixture.ArmAsync("nonidempotent",identity,"CommitThenDisconnect",ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        var unknown=await fixture.LoadAsync(a,ct);
        Assert.Equal("Unknown",unknown.State);
        Assert.NotNull(unknown.Owner);
        Assert.Equal(unknown.Effect,unknown.Owner);
        var observed=await fixture.ReconcileAsync(a,ct);
        Assert.Equal(1L,observed.Unknown);
        Assert.Equal(unknown.Owner,(await fixture.LoadAsync(a,ct)).Owner);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("nonidempotent",identity,ct));
        var b=await fixture.SeedPlanAsync("nonidempotent",identity,"first",ct);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal("Held",(await fixture.LoadAsync(b,ct)).State);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("nonidempotent",identity,ct));
    }
}

internal sealed class FinalGateBarrier(Guid item) : IDispatchCheckpoint
{
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task AfterIntentAsync(Guid itemId,CancellationToken ct) => Task.CompletedTask;
    public async Task AfterFinalGateAsync(Guid itemId,CancellationToken ct)
    {
        if (itemId!=item) return;
        Entered.TrySetResult();
        await Release.Task.WaitAsync(ct);
    }
}

public sealed partial class ExecutionArbitrationFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres=new PostgreSqlBuilder("postgres:18-alpine").Build();
    private readonly Guid requester=Guid.NewGuid(), reviewer=Guid.NewGuid(), operatorId=Guid.NewGuid();
    private readonly Dictionary<string,Guid> namespaces=new()
    {
        ["primary"]=Guid.NewGuid(),["secondary"]=Guid.NewGuid(),["nonidempotent"]=Guid.NewGuid()
    };
    private readonly Dictionary<string,string> tokens=new()
    {
        ["primary"]="synthetic-arbitration-primary-token",["secondary"]="synthetic-arbitration-secondary-token",
        ["nonidempotent"]="synthetic-arbitration-weak-token"
    };
    private const string FaultToken="synthetic-arbitration-fault-token";
    private static readonly string SnapshotHash=new('a',64),MappingHash=new('b',64);
    public Guid Tenant { get; }=Guid.NewGuid();
    private IConfiguration config=null!;
    private Store store=null!;
    private WebApplicationFactory<SimulatorMarker> target=null!;
    private SimulatorTransport transport=null!;
    private Guid sourceId=Guid.NewGuid(),datasetId=Guid.NewGuid(),snapshotId=Guid.NewGuid(),mappingId=Guid.NewGuid();
    private readonly Dictionary<string,Guid> targetConnections=new();
    private string Owner=>postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        var ct=TestContext.Current.CancellationToken;
        await postgres.StartAsync(ct);
        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var appCs=new NpgsqlConnectionStringBuilder(Owner){Username="coaequo_app",Password=password}.ConnectionString;
        var values=new Dictionary<string,string?>
        {
            ["ConnectionStrings:Migrator"]=Owner,["ConnectionStrings:App"]=appCs,
            ["Coaequo:Execution:DispatchEnabled"]="true",["Coaequo:Execution:LeaseSeconds"]="30",
            ["Coaequo:Targets:BaseAddress"]="http://localhost/"
        };
        foreach(var (alias,id) in namespaces)
        {
            var prefix=$"Coaequo:Targets:Tenants:{Tenant:D}:{alias}:";
            values[prefix+"Route"]=alias;
            values[prefix+"AccessToken"]=tokens[alias];
            values[prefix+"CanonicalNamespaceId"]=id.ToString("D");
        }
        config=new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        await DatabaseMigrator.RunAsync(config,ct);
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}';");
        await admin.ExecuteAsync("CREATE DATABASE simulator_arbitration;");
        await admin.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@Tenant,'Arbitration fixture');
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@requester,'https://example.invalid','requester','Requester'),
                  (@reviewer,'https://example.invalid','reviewer','Reviewer'),
                  (@operatorId,'https://example.invalid','operator','Operator');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@Tenant,@requester,'Requester',ARRAY['Engineer']),
                  (@Tenant,@reviewer,'Reviewer',ARRAY['Approver']),
                  (@Tenant,@operatorId,'Operator',ARRAY['Operator']);
            INSERT INTO sources.system_connection(tenant_id,id,name,kind) VALUES(@Tenant,@sourceId,'Synthetic CSV','CsvSource');
            INSERT INTO sources.dataset(tenant_id,id,connection_id,name) VALUES(@Tenant,@datasetId,@sourceId,'Synthetic data');
            INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,content_length,encoding,delimiter,
                parser_version,schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,requested_by,sealed_at)
            VALUES(@Tenant,@snapshotId,@datasetId,1,'Sealed',@objectKey,@SnapshotHash,10,'utf-8',',',1,@SnapshotHash,1,1,0,2,@requester,clock_timestamp());
            INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,revision,policy_version,created_by)
            VALUES(@Tenant,@mappingId,'Synthetic mapping',@snapshotId,'Published',2,3,@requester);
            INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,schema_version,policy_version,fields,actor_id,reason)
            VALUES(@Tenant,@mappingId,2,@MappingHash,@snapshotId,@SnapshotHash,1,3,'[]'::jsonb,@requester,'fixture');
            """,new {Tenant,requester,reviewer,operatorId,sourceId,datasetId,snapshotId,mappingId,SnapshotHash,MappingHash,
                objectKey=$"{Tenant:N}/snapshots/fixture"});
        foreach(var (alias,id) in namespaces)
        {
            var connection=Guid.NewGuid();
            targetConnections[alias]=connection;
            await admin.ExecuteAsync("""
                INSERT INTO sources.system_connection(tenant_id,id,name,kind,target_namespace)
                VALUES(@Tenant,@connection,@alias,'LearnerSimulator',@alias)
                """,new {Tenant,connection,alias});
        }
        var targetCs=new NpgsqlConnectionStringBuilder(Owner){Database="simulator_arbitration"}.ConnectionString;
        var simulatorValues=new Dictionary<string,string?>
        {
            ["TargetSimulator:ConnectionString"]=targetCs,
            ["TargetSimulator:EnableFaultControls"]="true",["TargetSimulator:FaultControlToken"]=FaultToken
        };
        foreach(var (alias,id) in namespaces)
        {
            simulatorValues[$"TargetSimulator:Namespaces:{alias}:AccessToken"]=tokens[alias];
            simulatorValues[$"TargetSimulator:Namespaces:{alias}:PhysicalNamespaceId"]=id.ToString("D");
            simulatorValues[$"TargetSimulator:Namespaces:{alias}:Mode"]=alias=="nonidempotent"?"NonIdempotent":"Idempotent";
        }
        target=new WebApplicationFactory<SimulatorMarker>().WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,settings)=>settings.AddInMemoryCollection(simulatorValues));
        });
        // Warm the actual host before worker barriers and use its TestServer HTTP transport.
        using (var client=target.CreateClient())
        using (var health=await client.GetAsync("/health/ready",ct))
            health.EnsureSuccessStatusCode();
        store=new Store(config);
        transport=new SimulatorTransport(new TestClientFactory(target),config);
    }

    internal IReadOnlyDictionary<string,string?> AppSettings() => config.AsEnumerable()
        .ToDictionary(pair => pair.Key,pair => pair.Value,StringComparer.OrdinalIgnoreCase);

    internal Guid Requester => requester;
    internal Guid Reviewer => reviewer;

    internal async Task<FixturePlan> CreateValidatedApiFixtureAsync(string identity,CancellationToken ct)
    {
        var plan=await SeedPlanAsync("secondary",identity,"Approval API fixture",ct);
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync(new CommandDefinition("""
            UPDATE execution.migration_plan SET state='Validated',approval_id=NULL,started_by=NULL,version=1
             WHERE tenant_id=@Tenant AND id=@Plan;
            DELETE FROM review.approval WHERE tenant_id=@Tenant AND plan_id=@Plan;
            """,new {Tenant,plan.Plan},cancellationToken:ct));
        return plan;
    }

    internal void DisableTargetBinding(string alias) => config[$"Coaequo:Targets:Tenants:{Tenant:D}:{alias}:Route"]=null;

    internal ExecutionDispatcher Dispatcher(IDispatchCheckpoint? barrier=null)=>
        new(store,new SimulatorOutcomeReader(transport),new SimulatorTargetAdapter(transport),config,barrier??new NoDispatchCheckpoint());

    internal async Task<FixturePlan> SeedPlanAsync(string alias,string identity,string name,CancellationToken ct,long? expectedVersion=null,string? sourceExternalId=null)
    {
        var plan=Guid.CreateVersion7();
        var item=Guid.CreateVersion7();
        var approval=Guid.CreateVersion7();
        var payload=JsonSerializer.SerializeToUtf8Bytes(new{employeeNumber=identity,legalName=name,status="active"});
        var digest=ExecutionSafety.Digest(payload);
        var hash=ExecutionSafety.Digest(plan.ToString("D")+digest);
        var ns=namespaces[alias];
        var cap=await new SimulatorOutcomeReader(transport).GetCapabilityAsync(Tenant,alias,ct);
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,snapshot_id,mapping_id,mapping_version,
               target_connection_id,target_namespace,namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,
               snapshot_hash,mapping_hash,policy_version,state,content_hash,started_by,total,eligible)
            VALUES(@Tenant,@plan,@requester,@snapshotId,@mappingId,2,@targetConnection,@alias,@ns,@revision,
                   @atomic,@keyed,@retention,@SnapshotHash,@MappingHash,3,'Validated',@hash,@operatorId,1,1);
            INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,payload,payload_digest,operation,expected_version,state)
            VALUES(@Tenant,@item,@plan,2,@SnapshotHash,@identity,@sourceExternalId,@payload,@digest,@operation,@expectedVersion,'Pending');
            INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,reviewer_id,decision_reason,state,expires_at,decided_at)
            VALUES(@Tenant,@approval,@plan,@requester,'synthetic approved scope',@hash,@reviewer,'fixture independent approval','Approved',
                   clock_timestamp()+interval '1 hour',clock_timestamp());
            UPDATE execution.migration_plan SET approval_id=@approval,state='AwaitingApproval' WHERE tenant_id=@Tenant AND id=@plan;
            UPDATE execution.migration_plan SET state='Approved' WHERE tenant_id=@Tenant AND id=@plan;
            UPDATE execution.migration_plan SET state='Scheduled' WHERE tenant_id=@Tenant AND id=@plan;
            """,new {Tenant,plan,item,requester,reviewer,operatorId,snapshotId,mappingId,targetConnection=targetConnections[alias],
                alias,ns,revision=cap.IdentityContractRevision,atomic=cap.AtomicPreconditions,keyed=cap.SupportsIdempotency,
                retention=cap.IdempotencyRetentionSeconds,SnapshotHash,MappingHash,hash,identity,sourceExternalId=sourceExternalId??identity,payload,digest,expectedVersion,
                operation=expectedVersion is null?"create":"update",approval});
        return new(plan,item,ns,identity);
    }
    internal async Task<EffectState> LoadAsync(FixturePlan plan,CancellationToken ct)
    {
        await using var scoped=await store.OpenAsync(Tenant,ct);
        return await scoped.Connection.QuerySingleAsync<EffectState>("""
            SELECT i.state,i.effect_id AS Effect,o.active_effect_id AS Owner,i.target_id AS TargetId FROM execution.migration_item i
              LEFT JOIN execution.target_identity_owner o ON o.tenant_id=i.tenant_id AND o.namespace_id=@Namespace AND o.identity=@Identity
            WHERE i.tenant_id=@Tenant AND i.id=@Item
            """,new { Tenant,plan.Namespace,plan.Identity,plan.Item },scoped.Transaction);
    }

    internal async Task CancelFixturePlanAsync(FixturePlan plan,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("""
            UPDATE execution.migration_plan SET state='Cancelled',version=version+1
             WHERE tenant_id=@Tenant AND id=@Plan;
            """,new {Tenant,plan.Plan});
    }

    internal async Task<string> PlanStateAsync(FixturePlan plan,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(Tenant,ct);
        return await tx.Connection.QuerySingleAsync<string>("SELECT state FROM execution.migration_plan WHERE tenant_id=@Tenant AND id=@Plan",
            new {Tenant,plan.Plan},tx.Transaction);
    }

    internal async Task<Coaequo.Modules.Reconciliation.Application.ReconciliationView> ReconcileAsync(FixturePlan plan,CancellationToken ct)
    {
        long version;
        await using(var tx=await store.OpenAsync(Tenant,ct))
            version=await tx.Connection.QuerySingleAsync<long>("SELECT version FROM execution.migration_plan WHERE tenant_id=@Tenant AND id=@Plan",
                new {Tenant,plan.Plan},tx.Transaction);
        var scope=new Coaequo.Modules.Access.Contracts.CurrentScope(operatorId,Tenant,"Operator","Synthetic",["Operator"],false,"synthetic");
        var reconciler=new Coaequo.Modules.Reconciliation.Application.ReconciliationService(store,new SimulatorOutcomeReader(transport));
        return await reconciler.ReconcileAsync(scope,plan.Plan,version,"synthetic proof fixture",ct);
    }


    internal async Task TryTamperAsync(FixturePlan plan,CancellationToken ct)
    {
        var payload=Encoding.UTF8.GetBytes("""{"employeeNumber":"IMMUTABLE-APPROVAL-01","legalName":"tampered"}""");
        await using var scoped=await store.OpenAsync(Tenant,ct);
        await scoped.Connection.ExecuteAsync("""
            UPDATE execution.migration_item SET payload=@payload,payload_digest=@digest WHERE tenant_id=@Tenant AND id=@Item;
            """,new { Tenant,plan.Item,payload,digest=ExecutionSafety.Digest(payload) },scoped.Transaction);
        await scoped.CommitAsync(ct);
    }


    internal async Task ExpireAsync(FixturePlan plan,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("""
            UPDATE execution.migration_item SET lease_until=clock_timestamp()-interval '1 second' WHERE tenant_id=@Tenant AND id=@Item;
            UPDATE execution.admission_slot SET lease_until=clock_timestamp()-interval '1 second'
            WHERE claim_id=(SELECT effect_id FROM execution.migration_item WHERE tenant_id=@Tenant AND id=@Item);
            """,new {Tenant,plan.Item});
    }

    internal async Task MakeReplayDueAsync(FixturePlan plan,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("""
            UPDATE execution.migration_item SET retry_not_before=clock_timestamp()-interval '1 second'
            WHERE tenant_id=@Tenant AND id=@Item AND state='Unknown';
            """,new {Tenant,plan.Item});
    }


    internal async Task<(long,long,long)> StatsAsync(string alias,string identity,CancellationToken ct)
    {
        using var client=target.CreateClient();
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",FaultToken);
        using var response=await client.GetAsync($"/_faults/v1/{alias}/stats/{identity}",ct);
        response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return(doc.RootElement.GetProperty("dispatches").GetInt64(),doc.RootElement.GetProperty("effects").GetInt64(),
            doc.RootElement.GetProperty("records").GetInt64());
    }
    internal async Task ArmAsync(string alias,string identity,string mode,CancellationToken ct)
    {
        using var client=target.CreateClient();
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",FaultToken);
        using var response=await client.PostAsJsonAsync($"/_faults/v1/{alias}/scenarios/{identity}",new{mode},ct);
        response.EnsureSuccessStatusCode();
    }
    public async ValueTask DisposeAsync()
    {
        if(store is not null) await store.DisposeAsync();
        if(target is not null) await target.DisposeAsync();
        await postgres.DisposeAsync();
    }
    private sealed class TestClientFactory(WebApplicationFactory<SimulatorMarker> host):IHttpClientFactory
    {
        public HttpClient CreateClient(string name)=>host.CreateClient();
    }
    internal sealed record FixturePlan(Guid Plan,Guid Item,Guid Namespace,string Identity);
    internal sealed record EffectState(string State,Guid? Effect,Guid? Owner,string? TargetId);
}
