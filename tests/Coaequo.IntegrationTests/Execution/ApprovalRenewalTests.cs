using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Coaequo.Api;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Coaequo.IntegrationTests.Execution;

public sealed class ApprovalRenewalTests(ExecutionArbitrationFixture fixture) : IClassFixture<ExecutionArbitrationFixture>
{
    [Fact]
    public async Task Expired_partial_plan_renews_independently_stays_paused_preserves_original_effect_and_resumes_explicitly()
    {
        var ct=TestContext.Current.CancellationToken;
        var first=await fixture.SeedPlanAsync("secondary","RENEW-FIRST","First",ct);
        const string second="RENEW-SECOND";
        var old=await fixture.AddSecondAndExpirePartialAsync(first,second,ct,addThird:true);

        using var root=new WebApplicationFactory<ApiMarker>();
        using var factory=root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_,config)=>config.AddInMemoryCollection(fixture.AppSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new ApprovalEndpointTests.Actors(fixture.Tenant,fixture.Requester,fixture.Reviewer,fixture.Operator));
                services.AddSingleton<ITargetOutcomeReader>(fixture.Reader);
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=ApprovalEndpointTests.FixtureAuthentication.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,ApprovalEndpointTests.FixtureAuthentication>(ApprovalEndpointTests.FixtureAuthentication.Scheme,_=>{});
            });
        });
        HttpClient Client(string actor)
        {
            var client=factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Approval-Fixture-Actor",actor);
            client.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalEndpointTests.FixtureAuthentication.Token);
            return client;
        }
        using var engineer=Client("requester");
        using var reviewer=Client("reviewer");
        using var oper=Client("operator");
        var planRoute=$"/api/v1/plans/{first.Plan}";
        async Task<JsonElement> Plan()=>await engineer.GetFromJsonAsync<JsonElement>(planRoute,ct);
        long Version(JsonElement item)=>item.GetProperty("version").GetInt64();
        async Task<HttpResponseMessage> Request(long version)=>await engineer.PostAsJsonAsync(planRoute+"/approval-requests",new{expectedVersion=version,reason="Renew remaining untouched work"},ct);
        async Task<HttpResponseMessage> Resume(long version)=>await oper.PostAsJsonAsync(planRoute+"/resume",new{expectedVersion=version,reason="Explicit operator resume"},ct);
        async Task<HttpResponseMessage> Decide(HttpClient client,Guid id,string decision)=>await client.PostAsJsonAsync($"/api/v1/approvals/{id}/decision",new{expectedVersion=1,decision,reason="Reviewed pinned scope"},ct);
        async Task<JsonElement> ReadOk(HttpResponseMessage response) {
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        var paused=await Plan();
        Assert.Equal("Paused",paused.GetProperty("state").GetString());
        using(var blocked=await Resume(Version(paused))) Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
        // Unsettled outcomes cannot be included in a renewal.
        await fixture.SetSecondStateAsync(first,"Unknown",ct);
        using(var held=await Request(Version(paused))) Assert.Equal(HttpStatusCode.Conflict,held.StatusCode);
        await fixture.SetSecondStateAsync(first,"Pending",ct);

        // Concurrent requests on the same version admit exactly one immutable successor.
        var race=await Task.WhenAll(Request(Version(paused)),Request(Version(paused)));
        using var winner=Assert.Single(race,x=>x.StatusCode==HttpStatusCode.OK);
        using var loser=Assert.Single(race,x=>x.StatusCode==HttpStatusCode.Conflict);
        var renewal=await ReadOk(winner);
        var renewalId=renewal.GetProperty("id").GetGuid();
        Assert.Equal(old,renewal.GetProperty("supersedesApprovalId").GetGuid());
        Assert.Equal(paused.GetProperty("contentHash").GetString(),renewal.GetProperty("contentHash").GetString());
        Assert.Equal(2L,renewal.GetProperty("remainingPending").GetInt64());
        Assert.Equal(1,renewal.GetProperty("alreadyApplied").GetInt64());
        using(var blocked=await Resume(Version(await Plan()))) Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
        using(var self=await Decide(engineer,renewalId,"approve")) Assert.Equal(HttpStatusCode.Forbidden,self.StatusCode);
        await fixture.ExpireApprovalAsync(renewalId,ct);
        var expiredPlan=await Plan();
        Assert.Equal("Paused",expiredPlan.GetProperty("state").GetString());
        using(var blocked=await Resume(Version(expiredPlan))) Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
        using var retry=await Request(Version(expiredPlan));
        var successor=await ReadOk(retry);
        var successorId=successor.GetProperty("id").GetGuid();
        using(var approve=await Decide(reviewer,successorId,"approve")) await ReadOk(approve);
        using(var stale=await Decide(reviewer,successorId,"approve")) Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        var renewed=await Plan();
        Assert.Equal("Paused",renewed.GetProperty("state").GetString());
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary",first.Identity,ct));
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("secondary",second,ct));
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("secondary",second,ct));
        using(var stale=await Resume(Version(expiredPlan))) Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        using(var resume=await Resume(Version(renewed))) await ReadOk(resume);
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary",second,ct));
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary",first.Identity,ct));
        await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary",second+"-THIRD",ct));
        Assert.Equal(new[]{old,successorId,successorId},await fixture.AttemptApprovalsAsync(first,ct));
        var run=await oper.GetFromJsonAsync<JsonElement>(planRoute+"/run",ct);
        var rows=run.GetProperty("items").EnumerateArray().ToArray();
        var targetConnection=renewed.GetProperty("targetConnectionId").GetGuid();
        foreach(var row in rows)
        {
            var targetId=Uri.EscapeDataString(row.GetProperty("targetId").GetString()!);
            var trace=await oper.GetFromJsonAsync<JsonElement>($"/api/v1/trace/{targetConnection}/{targetId}/employeeNumber",ct);
            Assert.Equal(row.GetProperty("sourceRow").GetInt64()==2?old:successorId,trace.GetProperty("approvalId").GetGuid());
        }
        var historic=await engineer.GetFromJsonAsync<JsonElement>($"/api/v1/approvals/{successorId}",ct);
        Assert.Equal(2L,historic.GetProperty("remainingPending").GetInt64());
        Assert.Equal(1L,historic.GetProperty("alreadyApplied").GetInt64());
        var original=await engineer.GetFromJsonAsync<JsonElement>($"/api/v1/approvals/{old}",ct);
        Assert.Equal("Approved",original.GetProperty("state").GetString());
        Assert.Empty(original.GetProperty("allowedActions").EnumerateArray());
    }

    [Fact]
    public async Task Rejected_renewal_is_veto_and_current_role_target_and_tenant_are_required()
    {
        var ct=TestContext.Current.CancellationToken;
        var first=await fixture.SeedPlanAsync("secondary","VETO-FIRST","First",ct);
        await fixture.AddSecondAndExpirePartialAsync(first,"VETO-SECOND",ct);
        var engineer=new CurrentScope(fixture.Requester,fixture.Tenant,"Engineer","Synthetic",["Engineer"],false,"synthetic");
        var reviewer=new CurrentScope(fixture.Reviewer,fixture.Tenant,"Approver","Synthetic",["Approver"],false,"synthetic");
        var service=fixture.Approvals;
        var version=await fixture.VersionAsync(first,ct);
        var pending=await service.RequestAsync(engineer,first.Plan,version,"Renew remaining scope",ct);
        await fixture.SetRequesterRoleAsync(false,ct);
        try {
            await Assert.ThrowsAsync<ScopeException>(()=>service.DecideAsync(reviewer,pending.Id,1,"approve","Check current role",ct));
        } finally { await fixture.SetRequesterRoleAsync(true,ct); }
        fixture.DisableTargetBinding("secondary");
        try {
            await Assert.ThrowsAsync<ScopeException>(()=>service.DecideAsync(reviewer,pending.Id,1,"approve","Check target",ct));
        } finally { fixture.RestoreRenewalTargetBinding(); }
        var other=new CurrentScope(fixture.Reviewer,Guid.NewGuid(),"Approver","Other",["Approver"],false,"synthetic");
        await Assert.ThrowsAsync<ScopeException>(()=>service.DecideAsync(other,pending.Id,1,"approve","Wrong tenant",ct));
        var rejection=await service.DecideAsync(reviewer,pending.Id,1,"reject","Independent veto",ct);
        Assert.Equal("Rejected",rejection.State);
        Assert.Equal("Paused",await fixture.PlanStateAsync(first,ct));
        var after=await fixture.VersionAsync(first,ct);
        await Assert.ThrowsAsync<ScopeException>(()=>service.RequestAsync(engineer,first.Plan,after,"Must not shop rejection",ct));
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("secondary","VETO-SECOND",ct));
    }

    [Fact]
    public async Task Refused_exact_replay_preserves_original_uncertainty_and_owner_until_readback()
    {
        var ct=TestContext.Current.CancellationToken;
        var first=await fixture.SeedPlanAsync("primary","RENEW-ZOMBIE","Original",ct);
        await fixture.AddUnsentRowForReplayAsync(first,ct);
        var beforeOldSend=new FinalGateBarrier(first.Item);
        var old=fixture.Dispatcher(beforeOldSend).ProcessOneAsync(fixture.Tenant,ct);
        var beforeRetryGate=new IntentBarrier(first.Item);
        Task<bool>? retry=null;
        try
        {
            await beforeOldSend.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
            await fixture.ExpireAsync(first,ct);
            await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct);
            await fixture.MakeReplayDueAsync(first,ct);
            retry=fixture.Dispatcher(beforeRetryGate).ProcessOneAsync(fixture.Tenant,ct);
            await beforeRetryGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15),ct);
            await fixture.PauseAndExpireApprovalAsync(first,ct);
            beforeRetryGate.Release.TrySetResult();
            await retry.WaitAsync(TimeSpan.FromSeconds(20),ct);
            var unresolved=await fixture.LoadAsync(first,ct);
            Assert.Equal("Unknown",unresolved.State);
            Assert.NotNull(unresolved.Effect);
            Assert.Equal(unresolved.Effect,unresolved.Owner);
            Assert.Equal((0L,0L,0L),await fixture.StatsAsync("primary",first.Identity,ct));
            Assert.Equal(new[]{"Unknown","NotDispatched"},await fixture.AttemptStatesAsync(first,ct));
            var engineer=new CurrentScope(fixture.Requester,fixture.Tenant,"Engineer","Synthetic",["Engineer"],false,"synthetic");
            var version=await fixture.VersionAsync(first,ct);
            await Assert.ThrowsAsync<ScopeException>(()=>fixture.Approvals.RequestAsync(engineer,first.Plan,version,"Unsafe renewal",ct));
        }
        finally
        {
            beforeRetryGate.Release.TrySetResult();
            try { if(retry is not null) await retry.WaitAsync(TimeSpan.FromSeconds(20),ct); }
            finally
            {
                beforeOldSend.Release.TrySetResult();
                await old.WaitAsync(TimeSpan.FromSeconds(20),ct);
            }
        }
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("primary",first.Identity,ct));
        await fixture.Dispatcher().ProbeUncertainAsync(fixture.Tenant,first.Plan,ct);
        Assert.Equal("Applied",(await fixture.LoadAsync(first,ct)).State);
        Assert.Null((await fixture.LoadAsync(first,ct)).Owner);
        Assert.Equal(new[]{"Applied","NotDispatched"},await fixture.AttemptStatesAsync(first,ct));
    }

    private sealed class IntentBarrier(Guid item):IDispatchCheckpoint
    {
        internal TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task AfterIntentAsync(Guid itemId,CancellationToken ct)
        {
            if(itemId!=item) return;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
        }
        public Task AfterFinalGateAsync(Guid itemId,CancellationToken ct)=>Task.CompletedTask;
    }
}

public sealed partial class ExecutionArbitrationFixture
{
    internal Guid Operator=>operatorId;
    internal ApprovalService Approvals=>new(store,Reader);
    internal void RestoreRenewalTargetBinding()=>config[$"Coaequo:Targets:Tenants:{Tenant:D}:secondary:Route"]="secondary";
    internal async Task<long> VersionAsync(FixturePlan first,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        return await admin.QuerySingleAsync<long>("SELECT version FROM execution.migration_plan WHERE tenant_id=@Tenant AND id=@Plan",new{Tenant,first.Plan});
    }
    internal async Task SetRequesterRoleAsync(bool enabled,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("UPDATE access.membership SET enabled=@enabled WHERE tenant_id=@Tenant AND actor_id=@requester",new{Tenant,requester,enabled});
    }
    internal ITargetOutcomeReader Reader=>new SimulatorOutcomeReader(transport);

    internal async Task<Guid> AddSecondAndExpirePartialAsync(FixturePlan first,string identity,CancellationToken ct,bool addThird=false)
    {


        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        var payload=JsonSerializer.SerializeToUtf8Bytes(new {employeeNumber=identity,legalName="Second",status="active"});
        var approval=await admin.QuerySingleAsync<Guid>("SELECT approval_id FROM execution.migration_plan WHERE tenant_id=@Tenant AND id=@Plan",new{Tenant,first.Plan});
        await admin.ExecuteAsync("""
          INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,payload,payload_digest,operation,state)
          VALUES(@Tenant,@id,@Plan,3,@SnapshotHash,@identity,@identity,@payload,@digest,'create','Pending');
          UPDATE execution.migration_plan SET total=2,eligible=2 WHERE tenant_id=@Tenant AND id=@Plan;

          """,new{Tenant,first.Plan,id=Guid.CreateVersion7(),SnapshotHash,identity,payload,digest=ExecutionSafety.Digest(payload),approval});
        if(addThird)
        {
            var third=identity+"-THIRD";
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new {employeeNumber=third,legalName="Third",status="active"});
            await admin.ExecuteAsync("""
              INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,payload,payload_digest,operation,state)
              VALUES(@Tenant,@id,@Plan,4,@SnapshotHash,@third,@third,@bytes,@digest,'create','Pending');
              UPDATE execution.migration_plan SET total=3,eligible=3 WHERE tenant_id=@Tenant AND id=@Plan;
              """,new{Tenant,first.Plan,id=Guid.CreateVersion7(),SnapshotHash,third,bytes,digest=ExecutionSafety.Digest(bytes)});
        }
        var digests=(await admin.QueryAsync<string>("SELECT payload_digest FROM execution.migration_item WHERE tenant_id=@Tenant AND plan_id=@Plan ORDER BY source_row",new{Tenant,first.Plan})).ToArray();
        var pinnedHash=ExecutionSafety.Digest(first.Plan.ToString("D")+string.Concat(digests));
        await admin.ExecuteAsync("""
          UPDATE execution.migration_plan SET content_hash=@pinnedHash WHERE tenant_id=@Tenant AND id=@Plan;
          UPDATE review.approval SET content_hash=@pinnedHash WHERE tenant_id=@Tenant AND id=@approval;
          """,new{Tenant,first.Plan,pinnedHash,approval});
        await Dispatcher().ProcessOneAsync(Tenant,ct);
        Assert.Equal("Applied",(await LoadAsync(first,ct)).State);
        await admin.ExecuteAsync("""
            UPDATE execution.migration_plan SET state='Paused',version=version+1 WHERE tenant_id=@Tenant AND id=@Plan;
            UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 second' WHERE tenant_id=@Tenant AND id=@approval;
            """,new{Tenant,first.Plan,approval});
        return approval;
    }

    internal async Task ExpireApprovalAsync(Guid approval,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 second' WHERE tenant_id=@Tenant AND id=@approval",new{Tenant,approval});
    }
    internal async Task SetSecondStateAsync(FixturePlan first,string state,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("UPDATE execution.migration_item SET state=@state WHERE tenant_id=@Tenant AND plan_id=@Plan AND source_row=3",
            new{Tenant,first.Plan,state});
    }

    internal async Task AddUnsentRowForReplayAsync(FixturePlan first,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        var identity=first.Identity+"-PENDING";
        var payload=JsonSerializer.SerializeToUtf8Bytes(new {employeeNumber=identity,legalName="Untouched",status="active"});
        await admin.ExecuteAsync("""
            INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,payload,payload_digest,operation,state)
            VALUES(@Tenant,@id,@Plan,3,@SnapshotHash,@identity,@identity,@payload,@digest,'create','Pending');
            UPDATE execution.migration_plan SET total=2,eligible=2 WHERE tenant_id=@Tenant AND id=@Plan;
            """,new{Tenant,id=Guid.CreateVersion7(),first.Plan,SnapshotHash,identity,payload,digest=ExecutionSafety.Digest(payload)});
    }

    internal async Task PauseAndExpireApprovalAsync(FixturePlan first,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        await admin.ExecuteAsync("""
            UPDATE execution.migration_plan SET state='Paused',version=version+1 WHERE tenant_id=@Tenant AND id=@Plan;
            UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 second'
             WHERE tenant_id=@Tenant AND id=(SELECT approval_id FROM execution.migration_plan WHERE tenant_id=@Tenant AND id=@Plan);
            """,new{Tenant,first.Plan});
    }

    internal async Task<string[]> AttemptStatesAsync(FixturePlan first,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        return (await admin.QueryAsync<string>("""
            SELECT a.state FROM execution.migration_item i JOIN execution.write_attempt a ON a.tenant_id=i.tenant_id AND a.effect_id=i.effect_id
            WHERE i.tenant_id=@Tenant AND i.id=@Item ORDER BY a.number
            """,new{Tenant,first.Item})).ToArray();
    }
    internal async Task<Guid[]> AttemptApprovalsAsync(FixturePlan first,CancellationToken ct)
    {
        await using var admin=new NpgsqlConnection(Owner);
        await admin.OpenAsync(ct);
        return (await admin.QueryAsync<Guid>("""
            SELECT a.approval_id FROM execution.migration_item i JOIN execution.write_attempt a ON a.tenant_id=i.tenant_id AND a.effect_id=i.effect_id
            WHERE i.tenant_id=@Tenant AND i.plan_id=@Plan ORDER BY i.source_row,a.number
            """,new{Tenant,first.Plan})).ToArray();
    }
}
