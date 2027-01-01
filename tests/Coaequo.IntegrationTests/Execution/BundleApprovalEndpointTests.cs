using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coaequo.Api;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.TargetSimulator;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Coaequo.IntegrationTests.Execution;

/// <summary>Initial independent approval via normal scoped synthetic HTTP workflows, no target writes.</summary>
public sealed class BundleApprovalEndpointTests
{
    [Fact]
    public async Task Exact_initial_bundle_approval_is_independent_current_immutable_and_validation_only()
    {
        var ct=TestContext.Current.CancellationToken;
        // Both cases mutate business-policy revisions and approval history. Never share the database.
        await using var fixture=new SourcesIntegrationFixture();
        await fixture.InitializeAsync();
        var tenant=fixture.TenantA; var creator=fixture.ActorA; var requester=Guid.NewGuid();
        var reviewer=Guid.NewGuid();var steward=Guid.NewGuid();var admin=Guid.NewGuid();var oper=Guid.NewGuid();
        await using var owner=new NpgsqlConnection(fixture.Owner);await owner.OpenAsync(ct);
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@requester,'approval-fixture',@requester::text,'Requester'),(@reviewer,'approval-fixture',@reviewer::text,'Reviewer'),
              (@steward,'approval-fixture',@steward::text,'Steward'),(@admin,'approval-fixture',@admin::text,'Tenant Admin'),
              (@oper,'approval-fixture',@oper::text,'Operator');
            UPDATE access.membership SET roles=ARRAY['Engineer','Approver'] WHERE tenant_id=@tenant AND actor_id=@creator;
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenant,@requester,'Requester',ARRAY['Engineer','Approver']),(@tenant,@reviewer,'Reviewer',ARRAY['Approver']),
              (@tenant,@steward,'Steward',ARRAY['Steward']),(@tenant,@admin,'Tenant Admin',ARRAY['TenantAdmin']),
              (@tenant,@oper,'Operator',ARRAY['Operator']);
            """,new{tenant,creator,requester,reviewer,steward,admin,oper});
        var stewardship=new CurrentScope(steward,tenant,"Synthetic Steward","Tenant A",["Steward"],false,"test");
        var policyService=new BusinessPolicyService(fixture.Store);
        // Each case must begin with independent policy history, regardless of execution order.
        Assert.Null(await policyService.GetCurrentAsync(stewardship,ct));
        var policy=(await policyService.ActivateSyntheticAsync(stewardship,0,100,"Synthetic initial policy",ct)).Pin;

        await owner.ExecuteAsync("CREATE DATABASE simulator_bundle_approval_fixture");
        var targetCs=new NpgsqlConnectionStringBuilder(fixture.Owner){Database="simulator_bundle_approval_fixture"}.ConnectionString;
        var ns=Guid.NewGuid();const string alias="primary";const string token="synthetic-approval-target-token";
        using var simulatorRoot=new WebApplicationFactory<SimulatorMarker>();
        using var simulator=simulatorRoot.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["TargetSimulator:ConnectionString"]=targetCs,
                ["TargetSimulator:Namespaces:primary:AccessToken"]=token,
                ["TargetSimulator:Namespaces:primary:PhysicalNamespaceId"]=ns.ToString()
            }));
        });
        var config=fixture.Config.AsEnumerable().ToDictionary(x=>x.Key,x=>x.Value);
        config["Coaequo:Targets:BaseAddress"]="http://localhost/";
        // Even with the legacy V1 admission flag on in this disposable fixture, V2 is not supported.
        config["Coaequo:Execution:DispatchEnabled"]="true";
        var prefix=$"Coaequo:Targets:Tenants:{tenant:D}:{alias}:";
        config[prefix+"Route"]=alias;config[prefix+"AccessToken"]=token;config[prefix+"CanonicalNamespaceId"]=ns.ToString();
        var targetUnavailable=false;
        var offlineTargetCalls=0;
        using var root=new WebApplicationFactory<ApiMarker>();
        using var api=root.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(config));
            b.ConfigureTestServices(services=>
            {
                services.AddSingleton(new Actors(tenant,creator,requester,reviewer,steward,admin,oper,fixture.TenantB,fixture.ActorB));
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=ApprovalAuth.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,ApprovalAuth>(ApprovalAuth.Scheme,_=>{});
                services.AddHttpClient("coaequo-local-simulator").ConfigurePrimaryHttpMessageHandler(()=>
                    new SyntheticTargetAvailabilityHandler(simulator.Server.CreateHandler(),()=>
                    {
                        if(!targetUnavailable)return false;
                        Interlocked.Increment(ref offlineTargetCalls);
                        return true;
                    }));
            });
        });
        using var engine=Client("creator");using var asking=Client("requester");using var approving=Client("reviewer");
        using var reviewing=Client("steward");using var managing=Client("admin");using var operating=Client("operator");using var foreign=Client("foreign");using var platform=Client("platform");
        using var noCsrf=Client("requester",false);
        var worker=new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);
        var snapshot=await ImportAsync();
        var mapping=await PublishAsync(snapshot.Id);
        using var target=await engine.PostAsJsonAsync("/api/v1/connections",new{name="Synthetic approval target",kind="LearnerSimulator",targetNamespace=alias},ct);
        Assert.Equal(HttpStatusCode.Created,target.StatusCode);
        var targetId=(await target.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();

        var plan=await ValidatedAsync();
        var planId=plan.GetProperty("id").GetGuid();var planVersion=plan.GetProperty("version").GetInt64();
        var hash=plan.GetProperty("contentHash").GetString()!;
        var createUrl=$"/api/v1/bundle-plans/{planId}/approval-requests";
        var request=new{expectedPlanVersion=planVersion,contentHash=hash,reason="Independent review requested"};
        using(var denied=await noCsrf.PostAsJsonAsync(createUrl,request,ct))Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var denied=await approving.PostAsJsonAsync(createUrl,request,ct))Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var denied=await foreign.PostAsJsonAsync(createUrl,request,ct))Assert.Equal(HttpStatusCode.NotFound,denied.StatusCode);
        using(var wrong=await asking.PostAsJsonAsync(createUrl,new{expectedPlanVersion=planVersion-1,contentHash=hash,reason="Stale version"},ct))
            Assert.Equal(HttpStatusCode.Conflict,wrong.StatusCode); // expected RED: initial route absent
        using(var wrong=await asking.PostAsJsonAsync(createUrl,new{expectedPlanVersion=planVersion,contentHash=new string('0',64),reason="Wrong hash"},ct))
            Assert.Equal(HttpStatusCode.Conflict,wrong.StatusCode);

        var race=await Task.WhenAll(asking.PostAsJsonAsync(createUrl,request,ct),asking.PostAsJsonAsync(createUrl,request,ct));
        JsonElement pending;
        try
        {
            pending=await Assert.Single(race,r=>r.StatusCode==HttpStatusCode.OK).Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Single(race,r=>r.StatusCode==HttpStatusCode.Conflict);
        }
        finally{foreach(var response in race)response.Dispose();}
        var approvalId=pending.GetProperty("id").GetGuid();
        Assert.Equal("Pending",pending.GetProperty("state").GetString());Assert.Equal("AwaitingApproval",pending.GetProperty("planState").GetString());
        Assert.Equal(planVersion+1,pending.GetProperty("planVersion").GetInt64());
        Assert.Equal(1L,pending.GetProperty("approvalVersion").GetInt64());
        Assert.Equal(requester,pending.GetProperty("requesterId").GetGuid());Assert.Equal(creator,pending.GetProperty("creatorId").GetGuid());
        Assert.Equal(ns,pending.GetProperty("namespaceId").GetGuid());Assert.Equal(hash,pending.GetProperty("contentHash").GetString());
        Assert.Equal(64,pending.GetProperty("scopeHash").GetString()!.Length);
        Assert.Equal(2,pending.GetProperty("scopeItems").GetArrayLength());
        Assert.Equal(1,pending.GetProperty("eligible").GetInt32());
        Assert.Single(pending.GetProperty("scopeItems").EnumerateArray(),x=>x.GetProperty("state").GetString()=="Pending");
        Assert.Single(pending.GetProperty("scopeItems").EnumerateArray(),x=>x.GetProperty("state").GetString()=="Held");
        var approvalUrl=$"/api/v1/bundle-approvals/{approvalId}";
        var decideUrl=approvalUrl+"/decision";
        var command=new{expectedPlanVersion=planVersion+1,expectedApprovalVersion=1L,contentHash=hash,decision="approve",reason="Independent exact scope review"};
        using(var self=await asking.PostAsJsonAsync(decideUrl,command,ct))Assert.Equal(HttpStatusCode.Forbidden,self.StatusCode);
        using(var self=await engine.PostAsJsonAsync(decideUrl,command,ct))Assert.Equal(HttpStatusCode.Forbidden,self.StatusCode);
        using(var denied=await platform.GetAsync(approvalUrl,ct))Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var denied=await foreign.GetAsync(approvalUrl,ct))Assert.Equal(HttpStatusCode.NotFound,denied.StatusCode);
        var review=await approving.GetFromJsonAsync<JsonElement>(approvalUrl,ct);
        Assert.Equal(new[]{"approve","reject"},review.GetProperty("allowedActions").EnumerateArray().Select(x=>x.GetString()));
        using(var stale=await approving.PostAsJsonAsync(decideUrl,new{expectedPlanVersion=planVersion+1,expectedApprovalVersion=2L,contentHash=hash,decision="approve",reason="Wrong version"},ct))
            Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        using(var approved=await approving.PostAsJsonAsync(decideUrl,command,ct))
        {
            Assert.Equal(HttpStatusCode.OK,approved.StatusCode);
            var result=await approved.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Approved",result.GetProperty("state").GetString());Assert.Equal("Approved",result.GetProperty("planState").GetString());
            Assert.Equal(planVersion+2,result.GetProperty("planVersion").GetInt64());Assert.Equal(2L,result.GetProperty("approvalVersion").GetInt64());
            Assert.Equal(reviewer,result.GetProperty("reviewerId").GetGuid());Assert.Equal(hash,result.GetProperty("contentHash").GetString());
            Assert.Equal(pending.GetProperty("scopeHash").GetString(),result.GetProperty("scopeHash").GetString());
            Assert.Empty(result.GetProperty("allowedActions").EnumerateArray());
        }
        using(var v1=await approving.GetAsync($"/api/v1/approvals/{approvalId}",ct))Assert.Equal(HttpStatusCode.NotFound,v1.StatusCode);
        var legacyList=await approving.GetFromJsonAsync<JsonElement>("/api/v1/approvals",ct);
        Assert.Empty(legacyList.GetProperty("items").EnumerateArray());
        using(var v1plan=await operating.GetAsync($"/api/v1/plans/{planId}",ct))
            Assert.Equal(HttpStatusCode.NotFound,v1plan.StatusCode);
        using(var v1start=await operating.PostAsJsonAsync($"/api/v1/plans/{planId}/start",new{expectedVersion=planVersion+2,reason="Not supported"},ct))
            Assert.Equal(HttpStatusCode.NotFound,v1start.StatusCode);
        var historical=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{planId}",ct);
        Assert.Equal("Approved",historical.GetProperty("state").GetString());Assert.Empty(historical.GetProperty("allowedActions").EnumerateArray());

        var rejection=await RequestedAsync(await ValidatedAsync());
        var rejectId=rejection.GetProperty("id").GetGuid();
        using(var result=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{rejectId}/decision",Decide(rejection,"reject"),ct))
        {
            Assert.Equal(HttpStatusCode.OK,result.StatusCode);
            var rejected=await result.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Rejected",rejected.GetProperty("state").GetString());Assert.Equal("Rejected",rejected.GetProperty("planState").GetString());
            Assert.Empty(rejected.GetProperty("allowedActions").EnumerateArray());
        }
        using(var retry=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{rejectId}/decision",Decide(rejection,"approve"),ct))
            Assert.Equal(HttpStatusCode.Conflict,retry.StatusCode);

        var revoke=await RequestedAsync(await ValidatedAsync());
        var revokeId=revoke.GetProperty("id").GetGuid();
        using(var change=await managing.PostAsJsonAsync($"/api/v1/members/{reviewer}/role-changes",new{roles=new[]{"Auditor"},enabled=true,expectedVersion=1,reason="Synthetic current role revoke"},ct))
            Assert.Equal(HttpStatusCode.OK,change.StatusCode);
        using(var denied=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{revokeId}/decision",Decide(revoke,"approve"),ct))
            Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var change=await managing.PostAsJsonAsync($"/api/v1/members/{reviewer}/role-changes",new{roles=new[]{"Approver"},enabled=true,expectedVersion=2,reason="Synthetic current role restored"},ct))
            Assert.Equal(HttpStatusCode.OK,change.StatusCode);

        var staleApproval=await RequestedAsync(await ValidatedAsync());
        var staleId=staleApproval.GetProperty("id").GetGuid();
        await policyService.ActivateSyntheticAsync(stewardship,policy.Revision,200,"Synthetic changed policy",ct);
        using(var stale=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{staleId}/decision",Decide(staleApproval,"approve"),ct))
            Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        using(var stale=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{staleId}/decision",Decide(staleApproval,"reject"),ct))
            Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        var staleDetail=await approving.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-approvals/{staleId}",ct);
        Assert.True(staleDetail.GetProperty("isStale").GetBoolean());Assert.Empty(staleDetail.GetProperty("allowedActions").EnumerateArray());
        Assert.Equal("Pending",staleDetail.GetProperty("state").GetString());
        Assert.Equal(4,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link WHERE tenant_id=@tenant",new{tenant}));
        await using var targetDb=new NpgsqlConnection(targetCs);await targetDb.OpenAsync(ct);
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.typed_effect_receipt"));

        // --- ADR0051 Option B: Pre-dispatch same-scope renewal after expiry ---
        // Restore policy rev 1? No, policy is now rev 2 (200); create a fresh plan under rev 2!
        var policy2=(await policyService.GetCurrentAsync(stewardship,ct))!.Pin;
        var mapping2=await PublishUnderPolicyAsync(snapshot.Id,policy2);
        var planForRenewal=await ValidatedUnderPolicyAsync(snapshot.Id,policy2,mapping2);
        var renewalReq=await RequestedAsync(planForRenewal);
        var firstApprovalId=renewalReq.GetProperty("id").GetGuid();
        using(var approveFirst=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/decision",Decide(renewalReq,"approve"),ct))
            Assert.Equal(HttpStatusCode.OK,approveFirst.StatusCode);
        var approvedPlanVersion=planForRenewal.GetProperty("version").GetInt64()+2;
        var approvedHash=planForRenewal.GetProperty("contentHash").GetString()!;
        // Non-expired Approved cannot be renewed (409).
        using(var tooEarly=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/renewals",
            new{expectedPlanVersion=approvedPlanVersion,expectedApprovalVersion=2L,contentHash=approvedHash,reason="Too early"},ct))
            Assert.Equal(HttpStatusCode.Conflict,tooEarly.StatusCode);
        // Simulate expiry of the Approved V2 approval (owner fixture update).
        await owner.ExecuteAsync("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 minute' WHERE tenant_id=@tenant AND id=@firstApprovalId",
            new{tenant,firstApprovalId});
        var expiredDetail=await asking.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-approvals/{firstApprovalId}",ct);
        Assert.Contains("renew",expiredDetail.GetProperty("allowedActions").EnumerateArray().Select(x=>x.GetString()));
        // Concurrent exact renewal retry: a single durable result may be returned twice.
        var renewBody=new{expectedPlanVersion=approvedPlanVersion,expectedApprovalVersion=2L,contentHash=approvedHash,reason="ADR0051 unchanged pre-dispatch renewal"};
        var renewRace=await Task.WhenAll(
            asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/renewals",renewBody,ct),
            asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/renewals",renewBody,ct));
        JsonElement renewed;
        try
        {
            Assert.All(renewRace,r=>Assert.Equal(HttpStatusCode.OK,r.StatusCode));
            renewed=await renewRace[0].Content.ReadFromJsonAsync<JsonElement>(ct);
            var duplicate=await renewRace[1].Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(renewed.GetProperty("id").GetGuid(),duplicate.GetProperty("id").GetGuid());
        }
        finally{foreach(var r in renewRace)r.Dispose();}
        var renewedId=renewed.GetProperty("id").GetGuid();
        Assert.NotEqual(firstApprovalId,renewedId);
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval WHERE tenant_id=@tenant AND supersedes_approval_id=@firstApprovalId",new{tenant,firstApprovalId}));
        using(var replay=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/renewals",renewBody,ct))
        {
            Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
            Assert.Equal(renewedId,(await replay.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid());
        }
        using(var mismatch=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{firstApprovalId}/renewals",
            new{expectedPlanVersion=approvedPlanVersion,expectedApprovalVersion=2L,contentHash=approvedHash,reason="Different request"},ct))
            Assert.Equal(HttpStatusCode.Conflict,mismatch.StatusCode);
        Assert.Equal(firstApprovalId,renewed.GetProperty("supersedesApprovalId").GetGuid());
        Assert.Equal("Pending",renewed.GetProperty("state").GetString());
        Assert.Equal("AwaitingApproval",renewed.GetProperty("planState").GetString());
        Assert.Equal(renewalReq.GetProperty("scopeHash").GetString(),renewed.GetProperty("scopeHash").GetString());
        // Independent Approver approves the renewed scope; prior approval history remains intact.
        using(var approveRenewed=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{renewedId}/decision",Decide(renewed,"approve"),ct))
        {
            Assert.Equal(HttpStatusCode.OK,approveRenewed.StatusCode);
            var body=await approveRenewed.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Approved",body.GetProperty("state").GetString());
            Assert.Equal(firstApprovalId,body.GetProperty("supersedesApprovalId").GetGuid());
        }
        // Expired Pending renewal is also explicit, independent and preserves the old receipt.
        var pendingPlan=await ValidatedUnderPolicyAsync(snapshot.Id,policy2,mapping2);
        var pendingApproval=await RequestedAsync(pendingPlan);
        var pendingApprovalId=pendingApproval.GetProperty("id").GetGuid();
        await owner.ExecuteAsync("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 minute' WHERE tenant_id=@tenant AND id=@pendingApprovalId",
            new{tenant,pendingApprovalId});
        using(var pendingRenewal=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{pendingApprovalId}/renewals",
            new{expectedPlanVersion=pendingApproval.GetProperty("planVersion").GetInt64(),expectedApprovalVersion=pendingApproval.GetProperty("approvalVersion").GetInt64(),
                contentHash=pendingApproval.GetProperty("contentHash").GetString(),reason="Expired Pending renewal"},ct))
        {
            Assert.Equal(HttpStatusCode.OK,pendingRenewal.StatusCode);
            var pendingReceipt=await pendingRenewal.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Pending",pendingReceipt.GetProperty("state").GetString());
            Assert.Equal(pendingApprovalId,pendingReceipt.GetProperty("supersedesApprovalId").GetGuid());
            Assert.Equal(pendingApproval.GetProperty("scopeHash").GetString(),pendingReceipt.GetProperty("scopeHash").GetString());
        }

        // Rejected approval veto: even if expired, Rejected can NEVER be renewed.
        await owner.ExecuteAsync("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 minute' WHERE tenant_id=@tenant AND id=@rejectId",
            new{tenant,rejectId});
        using(var veto=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{rejectId}/renewals",
            new{expectedPlanVersion=rejection.GetProperty("planVersion").GetInt64()+1,expectedApprovalVersion=2L,
                contentHash=rejection.GetProperty("contentHash").GetString(),reason="Attempt bypass veto"},ct))
            Assert.Equal(HttpStatusCode.Conflict,veto.StatusCode);

        // --- T05-B: Policy-change successor transfer ---
        var predPlanId=planForRenewal.GetProperty("id").GetGuid();
        var predItems=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{predPlanId}/items",ct);
        var pendingItemId=predItems.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("state").GetString()=="Pending").GetProperty("id").GetGuid();
        var heldItemId=predItems.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("state").GetString()=="Held").GetProperty("id").GetGuid();
        // Activate newer policy rev 3 and publish new mapping for unchanged sealed snapshot.
        var policy3=(await policyService.ActivateSyntheticAsync(stewardship,policy2.Revision,300,"Synthetic policy rev 3",ct)).Pin;
        var mapping3=await PublishUnderPolicyAsync(snapshot.Id,policy3);
        var predDetail=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{predPlanId}",ct);
        var predVersion=predDetail.GetProperty("version").GetInt64();
        var fp1=new string('1',64);var fp2=new string('2',64);var fp3=new string('3',64);
        // Selecting a Held item is rejected (409).
        using(var badSel=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",new
        {
            expectedPlanVersion=predVersion,requestFingerprint=fp1,selectedItemIds=new[]{heldItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Invalid held transfer"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,badSel.StatusCode);
        // Transferring from a Rejected plan is denied (409).
        var rejectedPlanId=rejection.GetProperty("planId").GetGuid();
        var rejItems=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{rejectedPlanId}/items",ct);
        var rejPending=rejItems.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("state").GetString()=="Pending").GetProperty("id").GetGuid();
        using(var badPred=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{rejectedPlanId}/successors",new
        {
            expectedPlanVersion=rejection.GetProperty("planVersion").GetInt64()+1,requestFingerprint=fp1,selectedItemIds=new[]{rejPending},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Bypass rejected plan"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,badPred.StatusCode);
        // Valid transfer of provably never-sent Pending item (201 Created).
        var succRequest=new
        {
            expectedPlanVersion=predVersion,requestFingerprint=fp2,selectedItemIds=new[]{pendingItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Policy rev 3 successor"
        };
        Guid successorId;
        using(var created=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",succRequest,ct))
        {
            Assert.Equal(HttpStatusCode.Created,created.StatusCode);
            var succ=await created.Content.ReadFromJsonAsync<JsonElement>(ct);
            successorId=succ.GetProperty("id").GetGuid();
            Assert.Equal(predPlanId,succ.GetProperty("parentPlanId").GetGuid());
            Assert.Equal("Draft",succ.GetProperty("state").GetString());
        }
        // Idempotent replay with exact same fingerprint returns 200 OK and same successorId.
        using(var replay=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",succRequest,ct))
        {
            Assert.Equal(HttpStatusCode.OK,replay.StatusCode);
            Assert.Equal(successorId,(await replay.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid());
        }
        targetUnavailable=true;
        try
        {
            using var offlineReplay=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",succRequest,ct);
            Assert.Equal(HttpStatusCode.OK,offlineReplay.StatusCode);
            Assert.Equal(successorId,(await offlineReplay.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid());
            Assert.Equal(0,offlineTargetCalls);
        }
        finally{targetUnavailable=false;}

        // Fingerprint collision with different reason returns 409 Conflict.
        using(var collision=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",new
        {
            expectedPlanVersion=predVersion,requestFingerprint=fp2,selectedItemIds=new[]{pendingItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Different reason"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,collision.StatusCode);
        using(var changedVersion=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",new
        {
            expectedPlanVersion=predVersion+1,requestFingerprint=fp2,selectedItemIds=new[]{pendingItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Policy rev 3 successor"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,changedVersion.StatusCode);
        using(var changedMapping=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",new
        {
            expectedPlanVersion=predVersion,requestFingerprint=fp2,selectedItemIds=new[]{pendingItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version+1}},reason="Policy rev 3 successor"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,changedMapping.StatusCode);
        // Second transfer of already-transferred item with new fingerprint returns 409 Conflict.
        using(var doubleTransfer=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{predPlanId}/successors",new
        {
            expectedPlanVersion=predVersion,requestFingerprint=fp3,selectedItemIds=new[]{pendingItemId},
            policyRevisionId=policy3.RevisionId,policyRevision=policy3.Revision,policyDigest=policy3.Digest,
            mappings=new[]{new{snapshotId=snapshot.Id,mappingId=mapping3.Id,mappingVersion=mapping3.Version}},reason="Double transfer"
        },ct)) Assert.Equal(HttpStatusCode.Conflict,doubleTransfer.StatusCode);
        // Predecessor item is now Transferred (non-dispatchable) while predecessor plan header remains intact.
        Assert.Equal("Transferred",await owner.ExecuteScalarAsync<string>(
            "SELECT state FROM execution.migration_item WHERE tenant_id=@tenant AND id=@pendingItemId",new{tenant,pendingItemId}));
        // Validate successor plan: ONLY the 1 transferred row is materialized (not the unselected Held row!), rejected=0.
        using(var valSucc=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{successorId}/validate",new{expectedVersion=1L},ct))
        {
            Assert.Equal(HttpStatusCode.OK,valSucc.StatusCode);
            var validatedSucc=await valSucc.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(1,validatedSucc.GetProperty("total").GetInt32());
            Assert.Equal(1,validatedSucc.GetProperty("eligible").GetInt32());
            Assert.Equal(0,validatedSucc.GetProperty("held").GetInt32());
            Assert.Equal(0,validatedSucc.GetProperty("rejected").GetInt32());
            // Fresh independent approval on successor!
            var succApproval=await RequestedAsync(validatedSucc);
            using(var appSucc=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{succApproval.GetProperty("id").GetGuid()}/decision",
                Decide(succApproval,"approve"),ct))
                Assert.Equal(HttpStatusCode.OK,appSucc.StatusCode);
        }
        // Record threshold high-risk check: policy3 has threshold=300 (eligible=1 <= 300 => false).
        // Activate policy rev 4 with threshold=1 and test a 2-eligible-row bundle => exceedsRecordThreshold=true.
        var policy4=(await policyService.ActivateSyntheticAsync(stewardship,policy3.Revision,1,"Synthetic low threshold policy",ct)).Pin;
        var twoRowSnap=await ImportTwoValidAsync();
        var twoRowMap=await PublishUnderPolicyAsync(twoRowSnap.Id,policy4);
        var twoRowPlan=await ValidatedUnderPolicyAsync(twoRowSnap.Id,policy4,twoRowMap,expectedEligible:2);
        var highRiskReq=await RequestedAsync(twoRowPlan);
        Assert.Equal(1,highRiskReq.GetProperty("recordThreshold").GetInt32());
        Assert.True(highRiskReq.GetProperty("exceedsRecordThreshold").GetBoolean());
        var highRiskId=highRiskReq.GetProperty("id").GetGuid();
        var highRiskPlanId=twoRowPlan.GetProperty("id").GetGuid();
        using(var approveHr=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{highRiskId}/decision",Decide(highRiskReq,"approve"),ct))
            Assert.Equal(HttpStatusCode.OK,approveHr.StatusCode);

        // High-risk learner action is visible as an immutable exclusion, not an eligible write.
        // Synthetic TMS status 2 maps to Inactive; 9 is deliberately unmapped by the published contract.
        var riskLearnerSnap=await ImportRiskLearnersAsync();
        var riskEvidenceSnap=await ImportRiskLearnersAsync(sourceEvidence:true);
        var riskLearnerMap=await PublishUnderPolicyAsync(riskLearnerSnap.Id,policy4,["employeeNumber","legalName","status"]);
        var riskLearnerPlan=await ValidatedUnderPolicyAsync(riskLearnerSnap.Id,policy4,riskLearnerMap,expectedEligible:1,evidenceSnapshot:riskEvidenceSnap.Id);
        Assert.Equal(5,riskLearnerPlan.GetProperty("total").GetInt32());
        Assert.Equal(4,riskLearnerPlan.GetProperty("held").GetInt32());
        // A candidate receipt changes the exact case pin but does not supply a resolution.
        var oldRiskId=riskLearnerPlan.GetProperty("id").GetGuid();
        var oldRiskItems=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{oldRiskId}/items",ct);
        var similarity=Assert.Single(oldRiskItems.GetProperty("items").EnumerateArray(),x=>x.GetProperty("reasonCode").GetString()=="similarity_requires_review");
        var similarityId=similarity.GetProperty("caseId").GetGuid();
        var similarityDetail=await reviewing.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{similarityId}",ct);
        Assert.Contains(similarityDetail.GetProperty("allowedActions").EnumerateArray(),x=>x.GetString()=="MergeCandidate");
        using(var candidate=await reviewing.PostAsJsonAsync($"/api/v1/cases/{similarityId}/decisions",new
        {
            expectedCaseVersion=similarityDetail.GetProperty("caseVersion").GetInt64(),
            policyRevisionId=policy4.RevisionId,policyRevision=policy4.Revision,policyDigest=policy4.Digest,
            evidenceDigest=similarityDetail.GetProperty("evidenceDigest").GetString(),action="MergeCandidate",reason="Synthetic possible duplicate evidence"
        },ct))
        {
            Assert.Equal(HttpStatusCode.OK,candidate.StatusCode);
            var receipt=await candidate.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Held",receipt.GetProperty("state").GetString());
            Assert.Equal(similarity.GetProperty("caseVersion").GetInt64()+1,receipt.GetProperty("caseVersion").GetInt64());
        }
        using(var staleCandidate=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{oldRiskId}/approval-requests",new
        {expectedPlanVersion=riskLearnerPlan.GetProperty("version").GetInt64(),contentHash=riskLearnerPlan.GetProperty("contentHash").GetString(),reason="Old case version"},ct))
            Assert.Equal(HttpStatusCode.Conflict,staleCandidate.StatusCode);
        riskLearnerPlan=await ValidatedUnderPolicyAsync(riskLearnerSnap.Id,policy4,riskLearnerMap,expectedEligible:1,evidenceSnapshot:riskEvidenceSnap.Id);
        Assert.Equal(5,riskLearnerPlan.GetProperty("total").GetInt32());
        Assert.Equal(4,riskLearnerPlan.GetProperty("held").GetInt32());
        var riskLearnerApproval=await RequestedAsync(riskLearnerPlan);
        var riskScope=riskLearnerApproval.GetProperty("scopeItems").EnumerateArray().ToArray();
        Assert.Equal(5,riskScope.Length);
        var candidateExclusion=Assert.Single(riskScope,x=>x.GetProperty("reasonCode").GetString()=="similarity_requires_review");
        Assert.Equal("Held",candidateExclusion.GetProperty("state").GetString());
        Assert.Equal("none",candidateExclusion.GetProperty("operation").GetString());
        Assert.Equal(similarityId,candidateExclusion.GetProperty("caseId").GetGuid());
        Assert.Equal(similarity.GetProperty("caseVersion").GetInt64()+1,candidateExclusion.GetProperty("caseVersion").GetInt64());
        Assert.Single(riskScope,x=>x.GetProperty("state").GetString()=="Pending"&&x.GetProperty("operation").GetString()=="create");
        var deactivation=Assert.Single(riskScope,x=>x.GetProperty("state").GetString()=="Held"&&x.GetProperty("reasonCode").GetString()=="deactivation_held");
        Assert.Equal("none",deactivation.GetProperty("operation").GetString());
        Assert.True(!deactivation.TryGetProperty("logicalDigest",out var heldDigest)||heldDigest.ValueKind==JsonValueKind.Null);
        var unknownStatus=Assert.Single(riskScope,x=>x.GetProperty("state").GetString()=="Held"&&x.GetProperty("sourceRow").GetInt64()==4);
        Assert.Equal("none",unknownStatus.GetProperty("operation").GetString());
        Assert.True(!unknownStatus.TryGetProperty("logicalDigest",out var unknownDigest)||unknownDigest.ValueKind==JsonValueKind.Null);
        var identityConflict=Assert.Single(riskScope,x=>x.GetProperty("state").GetString()=="Held"&&x.GetProperty("reasonCode").GetString()=="learner_name_conflict");
        Assert.Equal("none",identityConflict.GetProperty("operation").GetString());
        var conflictCaseId=identityConflict.GetProperty("caseId").GetGuid();
        var caseDetail=await reviewing.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{conflictCaseId}",ct);
        Assert.DoesNotContain(caseDetail.GetProperty("allowedActions").EnumerateArray(),x=>x.GetString()=="MergeCandidate");
        Assert.Equal("High",caseDetail.GetProperty("risk").GetString());
        Assert.Equal(identityConflict.GetProperty("caseVersion").GetInt64(),caseDetail.GetProperty("caseVersion").GetInt64());
        Assert.Equal(policy4.Digest,caseDetail.GetProperty("policyDigest").GetString());
        Assert.Equal(2,caseDetail.GetProperty("evidence").GetArrayLength());
        Assert.Contains(caseDetail.GetProperty("evidence").EnumerateArray(),e=>e.GetProperty("snapshotId").GetGuid()==riskLearnerSnap.Id);
        Assert.Contains(caseDetail.GetProperty("evidence").EnumerateArray(),e=>e.GetProperty("snapshotId").GetGuid()==riskEvidenceSnap.Id);
        Assert.True(!identityConflict.TryGetProperty("logicalDigest",out var conflictDigest)||conflictDigest.ValueKind==JsonValueKind.Null);
        var riskMappingView=await engine.GetFromJsonAsync<JsonElement>($"/api/v1/typed-mappings/{riskLearnerMap.Id}",ct);
        Assert.DoesNotContain(riskMappingView.GetProperty("fields").EnumerateArray(),f=>f.GetProperty("targetField").GetString()=="loginEmail");
        var riskLearnerApprovalId=riskLearnerApproval.GetProperty("id").GetGuid();
        using(var approvedRisk=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{riskLearnerApprovalId}/decision",Decide(riskLearnerApproval,"approve"),ct))
            Assert.Equal(HttpStatusCode.OK,approvedRisk.StatusCode);
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.bundle_approval_item WHERE tenant_id=@tenant AND approval_id=@id AND selected",new{tenant,id=riskLearnerApprovalId}));
        Assert.Equal(4,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.bundle_approval_item WHERE tenant_id=@tenant AND approval_id=@id AND NOT selected AND state='Held'",new{tenant,id=riskLearnerApprovalId}));
        // Queue read round-trips must stay bounded as page membership grows, without changing scope/action hints.
        var fullPage=await MeasureQueueAsync(null);
        Assert.True(fullPage.Items.Length>=8,"Fixture must contain several real approval records, not just one.");
        var onePage=await MeasureQueueAsync(fullPage.Items[^2].Id);
        Assert.Single(onePage.Items);
        Assert.Equal(fullPage.Items[^1].Id,onePage.Items[0].Id);
        Assert.Equal(fullPage.Items[^1].ScopeHash,onePage.Items[0].ScopeHash);
        Assert.Equal(fullPage.Items[^1].IsStale,onePage.Items[0].IsStale);
        Assert.Equal(fullPage.Items[^1].AllowedActions,onePage.Items[0].AllowedActions);
        Assert.True(fullPage.Commands>0&&onePage.Commands>0,"Npgsql command activities must be observable; zero is not a pass.");
        TestContext.Current.TestOutputHelper?.WriteLine($"Queue command count: {fullPage.Items.Length} rows -> {fullPage.Commands}, one row -> {onePage.Commands}");
        Assert.True(fullPage.Commands<=onePage.Commands+3,$"Queue command growth: {fullPage.Commands} vs {onePage.Commands}");
        // Compare freshness/actions of current, expired historical and policy-stale/transfer receipts to single-detail reads.
        foreach(var checkId in new[]{highRiskId,firstApprovalId,renewedId,staleId})
        {
            var row=Assert.Single(fullPage.Items,x=>x.Id==checkId);
            var detail=await approving.GetFromJsonAsync<Coaequo.Modules.Review.Contracts.BundleApprovalView>($"/api/v1/bundle-approvals/{checkId}",ct);
            Assert.NotNull(detail);
            Assert.Equal(detail.State,row.State);Assert.Equal(detail.IsStale,row.IsStale);
            Assert.Equal(detail.ScopeHash,row.ScopeHash);Assert.Equal(detail.AllowedActions,row.AllowedActions);
        }
        var queueHttp=await approving.GetFromJsonAsync<JsonElement>("/api/v1/bundle-approvals",ct);
        Assert.Equal(fullPage.Items.Select(x=>x.Id),queueHttp.GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("id").GetGuid()));
        var foreignQueue=await foreign.GetFromJsonAsync<JsonElement>("/api/v1/bundle-approvals",ct);
        Assert.Empty(foreignQueue.GetProperty("items").EnumerateArray());
        // 016 owner-only structural fixture. These bytes are deliberately not a target request.
        // Roll back every probe; no app privilege, effect or dispatch is involved.
        const string wireProbeSql="""
            INSERT INTO execution.bundle_wire_intent(tenant_id,id,plan_id,item_id,entity,canonical_identity,
                namespace_id,approval_id,selected,scope_digest,logical_digest,wire_contract,target_contract,wire_bytes,wire_digest)
            SELECT @insertTenant,@wireId,x.plan_id,x.item_id,x.entity,i.identity,s.namespace_id,@insertApproval,@selected,
                s.scope_digest,coalesce(@logical::text,x.logical_digest),'coaequo-bundle-wire-v1',
                CASE WHEN x.entity='learner' THEN 'sim-learner-v1' ELSE 'sim-typed-v2' END,@bytes,@digest
            FROM review.bundle_approval_item x
            JOIN execution.migration_item i ON i.tenant_id=x.tenant_id AND i.id=x.item_id
            JOIN review.bundle_approval_scope s ON s.tenant_id=x.tenant_id AND s.approval_id=x.approval_id
            WHERE x.tenant_id=@tenant AND x.approval_id=@highRiskId AND x.selected ORDER BY x.item_id LIMIT 1
            """;
        var bytes=Encoding.UTF8.GetBytes("{\"fixture\":\"structural-only\"}");
        var digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        async Task ProbeWireAsync(Guid insertTenant,Guid insertApproval,bool selected,string? logical,string? deniedCode,
            string? mutation=null)
        {
            await using var tx=await owner.BeginTransactionAsync(ct);
            var wireId=Guid.NewGuid();
            var args=new{tenant,highRiskId,insertTenant,insertApproval,selected,logical,bytes,digest,wireId};
            try
            {
                if(deniedCode is not null && mutation is null)
                {
                    var ex=await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync(wireProbeSql,args,tx));
                    Assert.Equal(deniedCode,ex.SqlState);
                }
                else
                {
                    Assert.Equal(1,await owner.ExecuteAsync(wireProbeSql,args,tx));
                    if(mutation is not null)
                    {
                        var ex=await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync(mutation,new{tenant,wireId},tx));
                        Assert.Equal("55000",ex.SqlState);Assert.Equal("bundle_wire_evidence_immutable",ex.MessageText);
                    }
                }
            }
            finally{await tx.RollbackAsync(ct);}
        }
        await ProbeWireAsync(tenant,highRiskId,true,null,null);
        await ProbeWireAsync(fixture.TenantB,highRiskId,true,null,PostgresErrorCodes.ForeignKeyViolation);
        await ProbeWireAsync(tenant,firstApprovalId,true,null,PostgresErrorCodes.ForeignKeyViolation);
        await ProbeWireAsync(tenant,highRiskId,true,new string('0',64),PostgresErrorCodes.ForeignKeyViolation);
        await ProbeWireAsync(tenant,highRiskId,false,null,PostgresErrorCodes.CheckViolation);
        await ProbeWireAsync(tenant,highRiskId,true,null,"55000","UPDATE execution.bundle_wire_intent SET wire_bytes=wire_bytes WHERE tenant_id=@tenant AND id=@wireId");
        await ProbeWireAsync(tenant,highRiskId,true,null,"55000","DELETE FROM execution.bundle_wire_intent WHERE tenant_id=@tenant AND id=@wireId");
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.bundle_wire_intent"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.bundle_wire_parent_reference"));
        // --- Raw coaequo_app SQL guard checks remain closed after 016 ---
        await using (var raw=new NpgsqlConnection(fixture.Owner))
        {
            await raw.OpenAsync(ct);
            async Task AssertRawDeniedAsync(string sql,object param,string expectedSqlState,string? expectedMessage=null)
            {
                await using var tx=await raw.BeginTransactionAsync(ct);
                await raw.ExecuteAsync("SET LOCAL ROLE coaequo_app",transaction:tx);
                await raw.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)",new{tenant},tx);
                var ex=await Assert.ThrowsAsync<PostgresException>(()=>raw.ExecuteAsync(sql,param,tx));
                Assert.Equal(expectedSqlState,ex.SqlState);
                if(expectedMessage is not null) Assert.Equal(expectedMessage,ex.MessageText);
                await tx.RollbackAsync(ct);
            }
            // Immutable scope/item/transfer metadata cannot be updated or deleted by coaequo_app (privilege + trigger defense-in-depth).
            await AssertRawDeniedAsync("UPDATE review.bundle_approval_scope SET eligible=99 WHERE tenant_id=@tenant AND approval_id=@id",
                new{tenant,id=highRiskId},PostgresErrorCodes.InsufficientPrivilege);
            await AssertRawDeniedAsync("DELETE FROM review.bundle_approval_item WHERE tenant_id=@tenant AND approval_id=@id",
                new{tenant,id=highRiskId},PostgresErrorCodes.InsufficientPrivilege);
            await AssertRawDeniedAsync("DELETE FROM execution.bundle_plan_transfer WHERE tenant_id=@tenant AND successor_plan_id=@successorId",
                new{tenant,successorId},PostgresErrorCodes.InsufficientPrivilege);
            await AssertRawDeniedAsync("DELETE FROM execution.bundle_item_transfer WHERE tenant_id=@tenant AND predecessor_item_id=@pendingItemId",
                new{tenant,pendingItemId},PostgresErrorCodes.InsufficientPrivilege);
            // V2 Approved plan cannot be started/scheduled or have started_by set in 015.
            await AssertRawDeniedAsync("UPDATE execution.migration_plan SET state='Scheduled',version=version+1 WHERE tenant_id=@tenant AND id=@highRiskPlanId",
                new{tenant,highRiskPlanId},PostgresErrorCodes.CheckViolation);
            await AssertRawDeniedAsync("UPDATE execution.migration_plan SET started_by=@oper,version=version+1 WHERE tenant_id=@tenant AND id=@highRiskPlanId",
                new{tenant,highRiskPlanId,oper},"55000","bundle_plan_scope_immutable");
            // V2 Approved plan item cannot receive a target_effect in 015.
            var hrItem=await owner.ExecuteScalarAsync<Guid>("SELECT id FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@highRiskPlanId LIMIT 1",new{tenant,highRiskPlanId});
            await AssertRawDeniedAsync("""
                INSERT INTO execution.target_effect(tenant_id,id,namespace_id,entity,identity,item_id,effect_key,payload_digest,operation,state,approval_id)
                VALUES(@tenant,@eid,@ns,'course','000042|02',@hrItem,@k,@d,'create','Sending',@highRiskId)
                """,new{tenant,eid=Guid.NewGuid(),ns,hrItem,k=new string('e',64),d=new string('f',64),highRiskId},
                PostgresErrorCodes.CheckViolation,"v2_dispatch_not_enabled");
            // Rejected V2 approval cannot be renewed directly via raw SQL.
            await AssertRawDeniedAsync("""
                INSERT INTO review.approval(tenant_id,id,plan_id,approval_shape,requester_id,request_reason,content_hash,state,expires_at,
                  supersedes_approval_id,remaining_pending,already_applied)
                VALUES(@tenant,@id,@rejectedPlanId,2,@requester,'Raw bypass',@h,'Pending',clock_timestamp()+interval '1 hour',@rejectId,1,0)
                """,new{tenant,id=Guid.NewGuid(),rejectedPlanId,requester,h=rejection.GetProperty("contentHash").GetString(),rejectId},
                PostgresErrorCodes.CheckViolation,"v2_approval_renewal_invalid");
            // Transferred predecessor item cannot re-enter Pending via raw SQL.
            await AssertRawDeniedAsync("UPDATE execution.migration_item SET state='Pending' WHERE tenant_id=@tenant AND id=@pendingItemId",
                new{tenant,pendingItemId},"55000","bundle_item_immutable");
        }

        // Zero target effects, attempts, links, or simulator receipts across all initial, renewed, and successor approvals.
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.typed_effect_receipt"));

        async Task<(Coaequo.Modules.Review.Contracts.BundleApprovalSummary[] Items,int Commands)> MeasureQueueAsync(Guid? cursor)
        {
            using var marker=new Activity("synthetic.queue.probe").SetIdFormat(ActivityIdFormat.W3C).Start();
            var commands=0;
            using var listener=new ActivityListener
            {
                ShouldListenTo=source=>source.Name.StartsWith("Npgsql",StringComparison.Ordinal),
                Sample=(ref ActivityCreationOptions<ActivityContext> _)=>ActivitySamplingResult.AllData,
                ActivityStopped=activity=>{if(activity.TraceId==marker.TraceId&&activity.Kind==ActivityKind.Client)Interlocked.Increment(ref commands);}
            };
            ActivitySource.AddActivityListener(listener);
            using var serviceScope=api.Services.CreateScope();
            var service=serviceScope.ServiceProvider.GetRequiredService<BundleApprovalService>();
            var page=await service.ListAsync(new CurrentScope(reviewer,tenant,"Synthetic reviewer","A",["Approver"],false,"test"),cursor,ct);
            return(page.ToArray(),commands);
        }
        async Task<SnapshotView> ImportTwoValidAsync()
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/connections",new{name="Synthetic two courses",kind="CsvSource",sourceSystem="LegacyTms",entityKind="course"},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var source=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
            using var form=new MultipartFormDataContent();
            form.Add(new StringContent("Synthetic threshold courses"),"datasetName");form.Add(new StringContent(source.ToString()),"sourceConnectionId");
            form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
            form.Add(new StringContent("tms_id,course_code,course_revision,title,source_version\nC10,000051,01,Course One,4\nC11,000052,01,Course Two,4\n",Encoding.UTF8,"text/csv"),"file","fixture2.csv");
            using var response=await engine.PostAsync("/api/v1/datasets/imports",form,ct);
            Assert.Equal(HttpStatusCode.Accepted,response.StatusCode);
            var snap=(await response.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
            Assert.True(await worker.ProcessOneAsync(tenant,ct));return snap;
        }
        async Task<SnapshotView> ImportRiskLearnersAsync(bool sourceEvidence=false)
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/connections",new{name=sourceEvidence?"Synthetic learner evidence":"Synthetic high-risk learners",kind="CsvSource",sourceSystem=sourceEvidence?"LegacyLms":"LegacyTms",entityKind="learner"},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var source=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
            using var form=new MultipartFormDataContent();
            form.Add(new StringContent(sourceEvidence?"Synthetic learner evidence":"Synthetic high-risk learners"),"datasetName");form.Add(new StringContent(source.ToString()),"sourceConnectionId");
            form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
            var csv=sourceEvidence?"lms_id,emp_no,legal_name,st_cd,source_version,usr_mail\nX4,009904,Synthetic Different,1,4,\nX5,009906,Synthetic Similar Evidence,1,4,shared@example.invalid\n":
                "tms_id,emp_no,legal_name,st_cd,source_version,usr_mail\nR1,009901,Synthetic Active,1,4,\nR2,009902,Synthetic Inactive,2,4,\nR3,009903,Synthetic Unknown,9,4,\nR4,009904,Synthetic Conflict,1,4,\nR5,009905,Synthetic Similar Input,1,4,shared@example.invalid\n";
            form.Add(new StringContent(csv,Encoding.UTF8,"text/csv"),"file","risk-learners.csv");
            using var response=await engine.PostAsync("/api/v1/datasets/imports",form,ct);
            Assert.Equal(HttpStatusCode.Accepted,response.StatusCode);
            var snap=(await response.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
            Assert.True(await worker.ProcessOneAsync(tenant,ct));return snap;
        }
        async Task<(Guid Id,long Version)> PublishUnderPolicyAsync(Guid snapshotId,Coaequo.Modules.Review.Contracts.PolicyRevisionRef p,string[]? fields=null)
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId,name="Synthetic typed map rev "+p.Revision,expectedPolicy=p},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var id=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long rev=1;
            foreach(var field in fields??new[]{"courseCode","courseRevision","title"})
            {
                using var accepted=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",new{targetField=field,decision="Accept",expectedVersion=rev,reason="Review exact rule"},ct);
                Assert.Equal(HttpStatusCode.OK,accepted.StatusCode);rev++;
            }
            using var published=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",new{expectedVersion=rev,expectedPolicy=p,reason="Reviewed map"},ct);
            Assert.Equal(HttpStatusCode.OK,published.StatusCode);
            return(id,(await published.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64());
        }
        async Task<JsonElement> ValidatedUnderPolicyAsync(Guid snapId,Coaequo.Modules.Review.Contracts.PolicyRevisionRef p,(Guid Id,long Version) map,int expectedEligible=1,Guid? evidenceSnapshot=null)
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=targetId,policyRevisionId=p.RevisionId,
                policyRevision=p.Revision,policyDigest=p.Digest,members=evidenceSnapshot.HasValue?new Coaequo.Modules.Execution.Contracts.BundleMemberInput[]{new(snapId,map.Id,map.Version),new(evidenceSnapshot.Value)}:new Coaequo.Modules.Execution.Contracts.BundleMemberInput[]{new(snapId,map.Id,map.Version)}},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var draft=await create.Content.ReadFromJsonAsync<JsonElement>(ct);var id=draft.GetProperty("id").GetGuid();
            using var validated=await engine.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=draft.GetProperty("version").GetInt64()},ct);
            Assert.Equal(HttpStatusCode.OK,validated.StatusCode);
            var result=await validated.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(expectedEligible,result.GetProperty("eligible").GetInt32());return result;
        }

        HttpClient Client(string label,bool csrf=true)
        {
            var c=api.CreateClient();c.DefaultRequestHeaders.Add("X-Approval-Fixture",label);
            if(csrf)c.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalAuth.Token);return c;
        }
        async Task<SnapshotView> ImportAsync()
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/connections",new{name="Synthetic courses",kind="CsvSource",sourceSystem="LegacyTms",entityKind="course"},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var source=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
            using var form=new MultipartFormDataContent();
            form.Add(new StringContent("Synthetic approval courses"),"datasetName");form.Add(new StringContent(source.ToString()),"sourceConnectionId");
            form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
            form.Add(new StringContent("tms_id,course_code,course_revision,title,source_version\nC1,000042,02,Synthetic course,4\nC2,??,03,Synthetic unresolved,4\n",Encoding.UTF8,"text/csv"),"file","fixture.csv");
            using var response=await engine.PostAsync("/api/v1/datasets/imports",form,ct);
            Assert.Equal(HttpStatusCode.Accepted,response.StatusCode);
            var snap=(await response.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
            Assert.True(await worker.ProcessOneAsync(tenant,ct));return snap;
        }
        async Task<(Guid Id,long Version)> PublishAsync(Guid snapshotId)
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId,name="Synthetic reviewed course map",expectedPolicy=policy},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var id=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long rev=1;
            foreach(var field in new[]{"courseCode","courseRevision","title"})
            {
                using var accepted=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",new{targetField=field,decision="Accept",expectedVersion=rev,reason="Review exact rule"},ct);
                Assert.Equal(HttpStatusCode.OK,accepted.StatusCode);rev++;
            }
            using var published=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",new{expectedVersion=rev,expectedPolicy=policy,reason="Reviewed map"},ct);
            Assert.Equal(HttpStatusCode.OK,published.StatusCode);
            return(id,(await published.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64());
        }
        async Task<JsonElement> ValidatedAsync()
        {
            using var create=await engine.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=targetId,policyRevisionId=policy.RevisionId,
                policyRevision=policy.Revision,policyDigest=policy.Digest,members=new[]{new{snapshotId=snapshot.Id,mappingId=mapping.Id,mappingVersion=mapping.Version}}},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var draft=await create.Content.ReadFromJsonAsync<JsonElement>(ct);var id=draft.GetProperty("id").GetGuid();
            using var validated=await engine.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=draft.GetProperty("version").GetInt64()},ct);
            Assert.Equal(HttpStatusCode.OK,validated.StatusCode);
            var result=await validated.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(1,result.GetProperty("eligible").GetInt32());return result;
        }
        async Task<JsonElement> RequestedAsync(JsonElement current)
        {
            using var result=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{current.GetProperty("id").GetGuid()}/approval-requests",
                new{expectedPlanVersion=current.GetProperty("version").GetInt64(),contentHash=current.GetProperty("contentHash").GetString(),reason="Reviewed exact scope"},ct);
            Assert.Equal(HttpStatusCode.OK,result.StatusCode);return await result.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        static object Decide(JsonElement approval,string decision)=>new{expectedPlanVersion=approval.GetProperty("planVersion").GetInt64(),
            expectedApprovalVersion=approval.GetProperty("approvalVersion").GetInt64(),contentHash=approval.GetProperty("contentHash").GetString(),decision,reason="Independent synthetic decision"};
    }

    [Fact]
    public async Task Live_browser_full_T05_approval_and_ADR0051_renewal_e2e()
    {
        var webRoot=Environment.GetEnvironmentVariable("COAEQUO_T05_WEBROOT");
        if (string.IsNullOrWhiteSpace(webRoot))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase),
                "CI must supply COAEQUO_T05_WEBROOT for the full live-browser T05 gate.");
            Assert.Skip("Set COAEQUO_T05_WEBROOT to a built Angular browser directory to run live T05 E2E.");
            return;
        }
        Assert.True(File.Exists(Path.Combine(webRoot, "index.html")), "COAEQUO_T05_WEBROOT must contain the built Angular index.html.");
        var ct=TestContext.Current.CancellationToken;
        // Both cases mutate business-policy revisions and approval history. Never share the database.
        await using var fixture=new SourcesIntegrationFixture();
        await fixture.InitializeAsync();
        var tenant=fixture.TenantA; var creator=fixture.ActorA; var requester=Guid.NewGuid();
        var reviewer=Guid.NewGuid(); var steward=Guid.NewGuid(); var admin=Guid.NewGuid(); var oper=Guid.NewGuid();
        await using var owner=new NpgsqlConnection(fixture.Owner);await owner.OpenAsync(ct);
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@requester,'e2e-fixture',@requester::text,'E2E Requester'),(@reviewer,'e2e-fixture',@reviewer::text,'E2E Reviewer'),
              (@steward,'e2e-fixture',@steward::text,'E2E Steward'),(@admin,'e2e-fixture',@admin::text,'E2E Admin'),
              (@oper,'e2e-fixture',@oper::text,'E2E Operator');
            UPDATE access.membership SET roles=ARRAY['Engineer','Approver'] WHERE tenant_id=@tenant AND actor_id=@creator;
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenant,@requester,'E2E Requester',ARRAY['Engineer','Approver']),(@tenant,@reviewer,'E2E Reviewer',ARRAY['Approver']),
              (@tenant,@steward,'E2E Steward',ARRAY['Steward']),(@tenant,@admin,'E2E Admin',ARRAY['TenantAdmin']),
              (@tenant,@oper,'E2E Operator',ARRAY['Operator']);
            """,new{tenant,creator,requester,reviewer,steward,admin,oper});
        var stewardship=new CurrentScope(steward,tenant,"E2E Steward","Tenant A",["Steward"],false,"test");
        var policyService=new BusinessPolicyService(fixture.Store);
        // Each case must begin with independent policy history, regardless of execution order.
        Assert.Null(await policyService.GetCurrentAsync(stewardship,ct));
        var policy=(await policyService.ActivateSyntheticAsync(stewardship,0,100,"E2E synthetic policy",ct)).Pin;

        var simDbName="simulator_t05_e2e_"+Guid.NewGuid().ToString("N")[..8];
        await owner.ExecuteAsync($"CREATE DATABASE {simDbName}");
        var targetCs=new NpgsqlConnectionStringBuilder(fixture.Owner){Database=simDbName}.ConnectionString;
        var ns=Guid.NewGuid();const string alias="primary";const string token="synthetic-e2e-target-token";
        using var simulatorRoot=new WebApplicationFactory<SimulatorMarker>();
        using var simulator=simulatorRoot.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["TargetSimulator:ConnectionString"]=targetCs,
                ["TargetSimulator:Namespaces:primary:AccessToken"]=token,
                ["TargetSimulator:Namespaces:primary:PhysicalNamespaceId"]=ns.ToString()
            }));
        });
        var config=fixture.Config.AsEnumerable().ToDictionary(x=>x.Key,x=>x.Value);
        config["Coaequo:Targets:BaseAddress"]="http://localhost/";
        var prefix=$"Coaequo:Targets:Tenants:{tenant:D}:{alias}:";
        config[prefix+"Route"]=alias;config[prefix+"AccessToken"]=token;config[prefix+"CanonicalNamespaceId"]=ns.ToString();
        using var root=new WebApplicationFactory<ApiMarker>();
        using var api=root.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.UseWebRoot(webRoot);
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(config));
            b.ConfigureTestServices(services=>
            {
                services.AddSingleton(new Actors(tenant,creator,requester,reviewer,steward,admin,oper,fixture.TenantB,fixture.ActorB));
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=ApprovalAuth.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,ApprovalAuth>(ApprovalAuth.Scheme,_=>{});
                services.AddHttpClient("coaequo-local-simulator").ConfigurePrimaryHttpMessageHandler(()=>simulator.Server.CreateHandler());
            });
        });
        api.UseKestrel(0);
        api.StartServer();
        var stackUrl=api.ClientOptions.BaseAddress.ToString().TrimEnd('/');

        using var engine=api.CreateClient();engine.DefaultRequestHeaders.Add("X-Approval-Fixture","creator");engine.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalAuth.Token);
        using var asking=api.CreateClient();asking.DefaultRequestHeaders.Add("X-Approval-Fixture","requester");asking.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalAuth.Token);
        using var approving=api.CreateClient();approving.DefaultRequestHeaders.Add("X-Approval-Fixture","reviewer");approving.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalAuth.Token);
        var worker=new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);

        using var srcConn=await engine.PostAsJsonAsync("/api/v1/connections",new{name="E2E courses "+simDbName,kind="CsvSource",sourceSystem="LegacyTms",entityKind="course"},ct);
        Assert.Equal(HttpStatusCode.Created,srcConn.StatusCode);
        var sourceId=(await srcConn.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        using var form=new MultipartFormDataContent();
        form.Add(new StringContent("E2E approval courses "+simDbName),"datasetName");form.Add(new StringContent(sourceId.ToString()),"sourceConnectionId");
        form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
        form.Add(new StringContent("tms_id,course_code,course_revision,title,source_version\nC1,000042,02,E2E Course,4\nC2,??,03,E2E Held,4\n",Encoding.UTF8,"text/csv"),"file","e2e.csv");
        using var imp=await engine.PostAsync("/api/v1/datasets/imports",form,ct);
        Assert.Equal(HttpStatusCode.Accepted,imp.StatusCode);
        var snap=(await imp.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
        Assert.True(await worker.ProcessOneAsync(tenant,ct));

        using var mapCreate=await engine.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId=snap.Id,name="E2E map "+simDbName,expectedPolicy=policy},ct);
        Assert.Equal(HttpStatusCode.Created,mapCreate.StatusCode);
        var mapId=(await mapCreate.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long rev=1;
        foreach(var f in new[]{"courseCode","courseRevision","title"})
        {
            using var dec=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapId}/decisions",new{targetField=f,decision="Accept",expectedVersion=rev,reason="E2E rule"},ct);
            Assert.Equal(HttpStatusCode.OK,dec.StatusCode);rev++;
        }
        using var pub=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapId}/publish",new{expectedVersion=rev,expectedPolicy=policy,reason="E2E publish"},ct);
        Assert.Equal(HttpStatusCode.OK,pub.StatusCode);
        var mapVer=(await pub.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64();

        using var tgtConn=await engine.PostAsJsonAsync("/api/v1/connections",new{name="E2E target "+simDbName,kind="LearnerSimulator",targetNamespace=alias},ct);
        Assert.Equal(HttpStatusCode.Created,tgtConn.StatusCode);
        var tgtId=(await tgtConn.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();

        async Task<JsonElement> MakeValidatedPlanAsync()
        {
            using var c=await engine.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=tgtId,policyRevisionId=policy.RevisionId,
                policyRevision=policy.Revision,policyDigest=policy.Digest,members=new[]{new{snapshotId=snap.Id,mappingId=mapId,mappingVersion=mapVer}}},ct);
            Assert.Equal(HttpStatusCode.Created,c.StatusCode);
            var d=await c.Content.ReadFromJsonAsync<JsonElement>(ct);var id=d.GetProperty("id").GetGuid();
            using var v=await engine.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=d.GetProperty("version").GetInt64()},ct);
            Assert.Equal(HttpStatusCode.OK,v.StatusCode);
            return await v.Content.ReadFromJsonAsync<JsonElement>(ct);
        }

        // Plan 3: Created & validated under old policy, then a newer policy is activated + new mapping published
        // so browser Engineer can exercise the full T05-B policy-change successor UI flow!
        var plan3=await MakeValidatedPlanAsync();
        var plan3Id=plan3.GetProperty("id").GetGuid();
        var policyNext=(await policyService.ActivateSyntheticAsync(stewardship,policy.Revision,250,"E2E newer policy for successor",ct)).Pin;
        using var mapCreateNext=await engine.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId=snap.Id,name="E2E map next "+simDbName,expectedPolicy=policyNext},ct);
        Assert.Equal(HttpStatusCode.Created,mapCreateNext.StatusCode);
        var mapNextId=(await mapCreateNext.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long revNext=1;
        foreach(var f in new[]{"courseCode","courseRevision","title"})
        {
            using var dec=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapNextId}/decisions",new{targetField=f,decision="Accept",expectedVersion=revNext,reason="E2E next rule"},ct);
            Assert.Equal(HttpStatusCode.OK,dec.StatusCode);revNext++;
        }
        using var pubNext=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapNextId}/publish",new{expectedVersion=revNext,expectedPolicy=policyNext,reason="E2E next publish"},ct);
        Assert.Equal(HttpStatusCode.OK,pubNext.StatusCode);
        var mapNextVer=(await pubNext.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64();
        // Recreate Plan 1 & Plan 2 under current policyNext so Steps 1-4 run against current policy while Plan 3 stays stale (policy.Revision < policyNext.Revision)!
        async Task<JsonElement> MakeValidatedUnderNextAsync()
        {
            using var c=await engine.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=tgtId,policyRevisionId=policyNext.RevisionId,
                policyRevision=policyNext.Revision,policyDigest=policyNext.Digest,members=new[]{new{snapshotId=snap.Id,mappingId=mapNextId,mappingVersion=mapNextVer}}},ct);
            Assert.Equal(HttpStatusCode.Created,c.StatusCode);
            var d=await c.Content.ReadFromJsonAsync<JsonElement>(ct);var id=d.GetProperty("id").GetGuid();
            using var v=await engine.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=d.GetProperty("version").GetInt64()},ct);
            Assert.Equal(HttpStatusCode.OK,v.StatusCode);
            return await v.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        var plan1=await MakeValidatedUnderNextAsync();
        var plan1Id=plan1.GetProperty("id").GetGuid();
        var plan2=await MakeValidatedUnderNextAsync();
        using var req2=await asking.PostAsJsonAsync($"/api/v1/bundle-plans/{plan2.GetProperty("id").GetGuid()}/approval-requests",
            new{expectedPlanVersion=plan2.GetProperty("version").GetInt64(),contentHash=plan2.GetProperty("contentHash").GetString(),reason="E2E pre-expired"},ct);
        Assert.Equal(HttpStatusCode.OK,req2.StatusCode);
        var app2=await req2.Content.ReadFromJsonAsync<JsonElement>(ct);
        var expiredId=app2.GetProperty("id").GetGuid();
        using var dec2=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{expiredId}/decision",
            new{expectedPlanVersion=app2.GetProperty("planVersion").GetInt64(),expectedApprovalVersion=app2.GetProperty("approvalVersion").GetInt64(),
                contentHash=app2.GetProperty("contentHash").GetString(),decision="approve",reason="E2E initial approve"},ct);
        Assert.Equal(HttpStatusCode.OK,dec2.StatusCode);
        await owner.ExecuteAsync("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 minute' WHERE tenant_id=@tenant AND id=@expiredId",new{tenant,expiredId});

        // Invoke real Playwright browser against live Kestrel API serving the production Angular SPA.
        var repoRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..",".."));
        var browserDir=Path.Combine(repoRoot,"tests","browser");
        var psi=new System.Diagnostics.ProcessStartInfo("node",
            "node_modules/@playwright/test/cli.js test bundle-approval.stack.spec.ts --config=playwright.config.ts --project=chromium-stack --workers=1 --timeout=45000")
        {
            WorkingDirectory=browserDir,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false
        };
        psi.Environment["COAEQUO_T05_LIVE_ONLY"]="1";
        psi.Environment["COAEQUO_STACK_URL"]=stackUrl;
        psi.Environment["COAEQUO_T05_PLAN_ID"]=plan1Id.ToString("D");
        psi.Environment["COAEQUO_T05_EXPIRED_APPROVAL_ID"]=expiredId.ToString("D");
        psi.Environment["COAEQUO_T05_SUCCESSOR_PRED_ID"]=plan3Id.ToString("D");
        psi.Environment["COAEQUO_T05_SUCCESSOR_MAP_ID"]=mapNextId.ToString("D");
        psi.Environment["COAEQUO_T05_SUCCESSOR_SNAP_ID"]=snap.Id.ToString("D");
        using var proc=System.Diagnostics.Process.Start(psi)!;
        var stdoutTask=proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask=proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stdout=await stdoutTask;
        var stderr=await stderrTask;
        Assert.True(proc.ExitCode==0,$"Playwright live E2E failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");

        // Verify zero V2 target effects/attempts/links/receipts after full live-browser E2E!
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link WHERE tenant_id=@tenant",new{tenant}));
        await using var targetDb=new NpgsqlConnection(targetCs);await targetDb.OpenAsync(ct);
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.typed_effect_receipt"));
    }

    private sealed class SyntheticTargetAvailabilityHandler(HttpMessageHandler inner,Func<bool> unavailable):DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken) =>
            unavailable()?Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)):base.SendAsync(request,cancellationToken);
    }

    public sealed record Actors(Guid Tenant,Guid Creator,Guid Requester,Guid Reviewer,Guid Steward,Guid Admin,Guid Operator,Guid ForeignTenant,Guid Foreign);
    public sealed class ApprovalAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder,Actors actors)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        public new const string Scheme="bundle-approval-synthetic-fixture";
        public const string Token="synthetic-bundle-approval-csrf";
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var label=Request.Headers["X-Approval-Fixture"].ToString();
            var (actor,tenant,roles)=label switch
            {
                "creator"=>(actors.Creator,actors.Tenant,new[]{"Engineer","Approver"}),
                "requester"=>(actors.Requester,actors.Tenant,new[]{"Engineer","Approver"}),
                "reviewer"=>(actors.Reviewer,actors.Tenant,new[]{"Approver"}),
                "steward"=>(actors.Steward,actors.Tenant,new[]{"Steward"}),
                "admin"=>(actors.Admin,actors.Tenant,new[]{"TenantAdmin"}),
                "operator"=>(actors.Operator,actors.Tenant,new[]{"Operator"}),
                "foreign"=>(actors.Foreign,actors.ForeignTenant,new[]{"Engineer"}),
                "platform"=>(actors.Steward,Guid.Empty,new[]{"PlatformAdmin"}),
                _=>(Guid.Empty,Guid.Empty,Array.Empty<string>())
            };
            if(actor==Guid.Empty)return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims=[new("actor_id",actor.ToString()),new(ClaimTypes.Name,label),new("csrf",Token)];
            claims.AddRange(roles.Select(role=>new Claim(ClaimTypes.Role,role)));
            if(tenant==Guid.Empty)claims.Add(new("platform","true"));else claims.Add(new("tenant_id",tenant.ToString()));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme)),Scheme)));
        }
    }
}
