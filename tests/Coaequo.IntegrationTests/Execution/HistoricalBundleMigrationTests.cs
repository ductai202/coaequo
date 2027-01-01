using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Coaequo.Api;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.TargetSimulator;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Coaequo.IntegrationTests.Execution.BundleApprovalEndpointTests;

namespace Coaequo.IntegrationTests.Execution;

/// <summary>Forward-only compatibility of actual populated synthetic bundle data. The 015 receipt shape is
/// staged through historical constraints; it is not a claim that an older executable was run.</summary>
public sealed class HistoricalBundleMigrationTests
{
    [Fact]
    public async Task Populated_v2_bundle_and_legacy_approval_scope_survive_014_015_015a()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var fixture=new SourcesIntegrationFixture();
        await fixture.InitializeAtMigrationAsync(DependencyScopeMigration.Id);
        Assert.False(await fixture.Store.ReadyAsync(ct));
        var tenant=fixture.TenantA;var creator=fixture.ActorA;var requester=Guid.NewGuid();var reviewer=Guid.NewGuid();var steward=Guid.NewGuid();
        await using var owner=new NpgsqlConnection(fixture.Owner);await owner.OpenAsync(ct);
        await owner.ExecuteAsync(new CommandDefinition("""
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@requester,'historical-fixture',@requester::text,'Synthetic requester'),
              (@reviewer,'historical-fixture',@reviewer::text,'Synthetic reviewer'),(@steward,'historical-fixture',@steward::text,'Synthetic steward');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenant,@requester,'Synthetic requester',ARRAY['Engineer']),(@tenant,@reviewer,'Synthetic reviewer',ARRAY['Approver']),
              (@tenant,@steward,'Synthetic steward',ARRAY['Steward']);
            """,new{tenant,requester,reviewer,steward},cancellationToken:ct));
        var policyService=new BusinessPolicyService(fixture.Store);
        var stewardship=new CurrentScope(steward,tenant,"Synthetic steward","A",["Steward"],false,"test");
        var policy=await policyService.ActivateSyntheticAsync(stewardship,0,100,"Historical synthetic policy",ct);
        await owner.ExecuteAsync(new CommandDefinition("CREATE DATABASE simulator_historical_bundle_fixture",cancellationToken:ct));
        var targetCs=new NpgsqlConnectionStringBuilder(fixture.Owner){Database="simulator_historical_bundle_fixture"}.ConnectionString;
        var ns=Guid.NewGuid();const string alias="primary";const string token="synthetic-historical-target-token";
        using var simulatorRoot=new WebApplicationFactory<SimulatorMarker>();
        using var simulator=simulatorRoot.WithWebHostBuilder(b=>{
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>{
                ["TargetSimulator:ConnectionString"]=targetCs,["TargetSimulator:Namespaces:primary:AccessToken"]=token,
                ["TargetSimulator:Namespaces:primary:PhysicalNamespaceId"]=ns.ToString()}));
        });
        var config=fixture.Config.AsEnumerable().ToDictionary(x=>x.Key,x=>x.Value);
        config["Coaequo:Targets:BaseAddress"]="http://localhost/";
        var prefix=$"Coaequo:Targets:Tenants:{tenant:D}:{alias}:";
        config[prefix+"Route"]=alias;config[prefix+"AccessToken"]=token;config[prefix+"CanonicalNamespaceId"]=ns.ToString();
        using var apiRoot=new WebApplicationFactory<ApiMarker>();
        using var api=apiRoot.WithWebHostBuilder(b=>{
            b.UseEnvironment("Testing");b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(config));
            b.ConfigureTestServices(s=>{
                s.AddSingleton(new Actors(tenant,creator,requester,reviewer,steward,Guid.NewGuid(),Guid.NewGuid(),fixture.TenantB,fixture.ActorB));
                s.AddAuthentication(o=>o.DefaultAuthenticateScheme=ApprovalAuth.Scheme).AddScheme<AuthenticationSchemeOptions,ApprovalAuth>(ApprovalAuth.Scheme,_=>{});
                s.AddHttpClient("coaequo-local-simulator").ConfigurePrimaryHttpMessageHandler(()=>simulator.Server.CreateHandler());
            });
        });
        using var engine=Client("creator");using var approving=Client("reviewer");using var asking=Client("requester");
        using var source=await engine.PostAsJsonAsync("/api/v1/connections",new{name="Historical synthetic source",kind="CsvSource",sourceSystem="LegacyTms",entityKind="course"},ct);
        Assert.Equal(HttpStatusCode.Created,source.StatusCode);
        var sourceId=(await source.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        using var form=new MultipartFormDataContent();
        form.Add(new StringContent("Historical synthetic courses"),"datasetName");form.Add(new StringContent(sourceId.ToString()),"sourceConnectionId");
        form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
        form.Add(new StringContent("tms_id,course_code,course_revision,title,source_version\nH1,009701,01,Historical course,4\n",Encoding.UTF8,"text/csv"),"file","historical.csv");
        using var imported=await engine.PostAsync("/api/v1/datasets/imports",form,ct);
        Assert.Equal(HttpStatusCode.Accepted,imported.StatusCode);
        var snap=(await imported.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
        Assert.True(await new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits).ProcessOneAsync(tenant,ct));
        using var map=await engine.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId=snap.Id,name="Historical mapping",expectedPolicy=policy.Pin},ct);
        Assert.Equal(HttpStatusCode.Created,map.StatusCode);
        var mapId=(await map.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long rev=1;
        foreach(var field in new[]{"courseCode","courseRevision","title"}){
            using var decision=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapId}/decisions",new{targetField=field,decision="Accept",expectedVersion=rev++,reason="Historical reviewed field"},ct);
            Assert.Equal(HttpStatusCode.OK,decision.StatusCode);
        }
        using var published=await engine.PostAsJsonAsync($"/api/v1/typed-mappings/{mapId}/publish",new{expectedVersion=rev,expectedPolicy=policy.Pin,reason="Historical published mapping"},ct);
        Assert.Equal(HttpStatusCode.OK,published.StatusCode);
        var mappingVersion=(await published.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64();
        using var target=await engine.PostAsJsonAsync("/api/v1/connections",new{name="Historical synthetic target",kind="LearnerSimulator",targetNamespace=alias},ct);
        Assert.Equal(HttpStatusCode.Created,target.StatusCode);
        var targetId=(await target.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        using var created=await engine.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=targetId,policyRevisionId=policy.Id,
            policyRevision=policy.Revision,policyDigest=policy.ContentHash,members=new[]{new{snapshotId=snap.Id,mappingId=mapId,mappingVersion}}},ct);
        Assert.Equal(HttpStatusCode.Created,created.StatusCode);
        var draft=await created.Content.ReadFromJsonAsync<JsonElement>(ct);var planId=draft.GetProperty("id").GetGuid();
        using var validatedResponse=await engine.PostAsJsonAsync($"/api/v1/bundle-plans/{planId}/validate",new{expectedVersion=draft.GetProperty("version").GetInt64()},ct);
        Assert.Equal(HttpStatusCode.OK,validatedResponse.StatusCode);
        var validated=await validatedResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(1,validated.GetProperty("eligible").GetInt32());
        Assert.Equal("Validated",validated.GetProperty("state").GetString());
        var historicalBundle=await BundleSnapshotAsync();
        Assert.NotNull(historicalBundle);
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(fixture.Owner).Options);
        Assert.Contains(DependencyScopeMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
        Assert.DoesNotContain(BundleApprovalScopeMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
        await db.GetService<IMigrator>().MigrateAsync(BundleApprovalScopeMigration.Id,ct);
        Assert.False(await fixture.Store.ReadyAsync(ct));
        Assert.Equal(historicalBundle,await BundleSnapshotAsync());

        // Historical 015-only receipt shape, created through the actual scoped role and historical
        // constraints; the digest is computed from the genuine 014 plan, not a fabricated hash.
        var initial=Guid.NewGuid();
        await using(var tx=await fixture.Store.OpenAsync(tenant,ct)){
            var plan=await BundleRepository.GetAsync(tx,planId,false,ct);
            var items=await BundleApprovalRepository.ReadPlanItemsAsync(tx,planId,ct);
            var scope=BundleApprovalScope.Create(new(tenant,planId,plan.TargetConnectionId,plan.NamespaceId,plan.ManifestHash,plan.ContentHash!,"coaequo-bundle-logical-v1",policy.Pin),policy,
                new(plan.Total,plan.Eligible,plan.Held,plan.Blocked,plan.Unchanged,plan.Duplicate,plan.Rejected),items);
            await Stage015ReceiptAsync(tx,initial,plan.Version,scope,requester,null,ct);
            await tx.CommitAsync(ct);
        }
        var pending=await approving.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-approvals/{initial}",ct);
        Assert.Equal("Pending",pending.GetProperty("state").GetString());
        using(var decided=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{initial}/decision",new{
            expectedPlanVersion=pending.GetProperty("planVersion").GetInt64(),expectedApprovalVersion=pending.GetProperty("approvalVersion").GetInt64(),
            contentHash=pending.GetProperty("contentHash").GetString(),decision="approve",reason="Historical independent approval"},ct))
            Assert.Equal(HttpStatusCode.OK,decided.StatusCode);
        // Advance only synthetic fixture time for the pre-dispatch expiry case; the original decision and scope remain intact.
        Assert.Equal(1,await owner.ExecuteAsync(new CommandDefinition("UPDATE review.approval SET expires_at=clock_timestamp()-interval '1 second' WHERE tenant_id=@tenant AND id=@initial",new{tenant,initial},cancellationToken:ct)));
        var renewal=Guid.NewGuid();long historicalPlanVersion;long historicalApprovalVersion;string historicalContentHash;
        await using(var tx=await fixture.Store.OpenAsync(tenant,ct)){
            var plan=await BundleRepository.GetAsync(tx,planId,false,ct);
            var prior=await BundleApprovalRepository.FindAsync(tx,initial,false,ct);
            var priorScope=await BundleApprovalRepository.GetScopeAsync(tx,initial,ct);
            var scope=BundleApprovalScope.Create(priorScope.ToPlanPin(),policy,priorScope.ToCounts(),await BundleApprovalRepository.ReadPlanItemsAsync(tx,planId,ct));
            Assert.Equal(priorScope.ScopeDigest,scope.ScopeDigest);
            historicalPlanVersion=plan.Version;historicalApprovalVersion=prior.Version;historicalContentHash=prior.ContentHash;
            await Stage015ReceiptAsync(tx,renewal,plan.Version,scope,requester,initial,ct);
            await tx.CommitAsync(ct);
        }
        var renewed=await approving.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-approvals/{renewal}",ct);
        Assert.Equal(initial,renewed.GetProperty("supersedesApprovalId").GetGuid());
        using(var decided=await approving.PostAsJsonAsync($"/api/v1/bundle-approvals/{renewal}/decision",new{
            expectedPlanVersion=renewed.GetProperty("planVersion").GetInt64(),expectedApprovalVersion=renewed.GetProperty("approvalVersion").GetInt64(),
            contentHash=renewed.GetProperty("contentHash").GetString(),decision="approve",reason="Historical independent renewal approval"},ct))
            Assert.Equal(HttpStatusCode.OK,decided.StatusCode);
        var historicalApproval=await ApprovalSnapshotAsync();
        Assert.NotNull(historicalApproval);
        await db.GetService<IMigrator>().MigrateAsync(BundleRequestIdentityMigration.Id,ct);
        Assert.True(await fixture.Store.ReadyAsync(ct));
        Assert.Equal(historicalApproval,await ApprovalSnapshotAsync());
        Assert.Null(await owner.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT renewal_request_digest FROM review.bundle_approval_scope WHERE tenant_id=@tenant AND approval_id=@initial",new{tenant,initial},cancellationToken:ct)));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM review.bundle_approval_scope WHERE tenant_id=@tenant AND plan_id=@planId AND renewal_request_digest IS NULL",new{tenant,planId},cancellationToken:ct)));
        using(var replay=await asking.PostAsJsonAsync($"/api/v1/bundle-approvals/{initial}/renewals",new{
            expectedPlanVersion=historicalPlanVersion,expectedApprovalVersion=historicalApprovalVersion,contentHash=historicalContentHash,reason="Synthetic historical scope"},ct))
            Assert.Equal(HttpStatusCode.Conflict,replay.StatusCode); // historical request identity is unproven, never fabricate it.
        await db.GetService<IMigrator>().MigrateAsync(BundleRequestIdentityMigration.Id,ct);
        Assert.Equal(historicalApproval,await ApprovalSnapshotAsync());
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt WHERE tenant_id=@tenant",new{tenant}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link WHERE tenant_id=@tenant",new{tenant}));

        HttpClient Client(string label){var c=api.CreateClient();c.DefaultRequestHeaders.Add("X-Approval-Fixture",label);c.DefaultRequestHeaders.Add("X-CSRF-Token",ApprovalAuth.Token);return c;}
        Task<string?> BundleSnapshotAsync()=>owner.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT jsonb_build_object('plan',(SELECT to_jsonb(p) FROM execution.migration_plan p WHERE tenant_id=@tenant AND id=@planId),
              'members',(SELECT jsonb_agg(to_jsonb(m) ORDER BY m.id) FROM execution.plan_input_member m WHERE tenant_id=@tenant AND plan_id=@planId),
              'items',(SELECT jsonb_agg(to_jsonb(i) ORDER BY i.id) FROM execution.migration_item i WHERE tenant_id=@tenant AND plan_id=@planId),
              'intents',(SELECT jsonb_agg(to_jsonb(x) ORDER BY x.item_id) FROM execution.bundle_item_intent x WHERE tenant_id=@tenant AND plan_id=@planId),
              'manifest',(SELECT to_jsonb(b) FROM execution.bundle_plan_manifest b WHERE tenant_id=@tenant AND plan_id=@planId))::text
            """,new{tenant,planId},cancellationToken:ct));
        Task<string?> ApprovalSnapshotAsync()=>owner.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT jsonb_build_object('plan',(SELECT to_jsonb(p) FROM execution.migration_plan p WHERE tenant_id=@tenant AND id=@planId),
              'approval',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM review.approval a WHERE tenant_id=@tenant AND plan_id=@planId),
              'scope',(SELECT jsonb_agg(to_jsonb(s)-'renewal_request_digest' ORDER BY s.approval_id) FROM review.bundle_approval_scope s WHERE tenant_id=@tenant AND plan_id=@planId),
              'items',(SELECT jsonb_agg(to_jsonb(i) ORDER BY i.approval_id,i.item_id) FROM review.bundle_approval_item i WHERE tenant_id=@tenant AND plan_id=@planId))::text
            """,new{tenant,planId},cancellationToken:ct));
    }

    private static async Task Stage015ReceiptAsync(ScopedTransaction tx,Guid approvalId,long version,BundleApprovalScope scope,Guid requester,Guid? predecessor,CancellationToken ct)
    {
        var pin=scope.Pin;var c=scope.Counts;var tenant=tx.TenantId;
        await tx.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO review.approval(tenant_id,id,plan_id,approval_shape,requester_id,request_reason,content_hash,state,expires_at,
              supersedes_approval_id,remaining_pending,already_applied)
            VALUES(@tenant,@approvalId,@PlanId,2,@requester,'Synthetic historical scope',@ContentHash,'Pending',clock_timestamp()+interval '1 hour',@predecessor,
              CASE WHEN @predecessor::uuid IS NULL THEN NULL ELSE @Eligible END,CASE WHEN @predecessor::uuid IS NULL THEN NULL ELSE 0 END)
            """,new{tenant,approvalId,pin.PlanId,requester,pin.ContentHash,predecessor,c.Eligible},tx.Transaction,cancellationToken:ct));
        await tx.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO review.bundle_approval_scope(tenant_id,plan_id,approval_id,approval_shape,request_plan_version,target_connection_id,namespace_id,
              manifest_hash,content_hash,plan_digest_contract,policy_revision_id,policy_revision,policy_digest,scope_contract,scope_digest,record_threshold,
              total,eligible,held,blocked,unchanged,duplicate,rejected)
            VALUES(@tenant,@PlanId,@approvalId,2,@version,@TargetConnectionId,@NamespaceId,@ManifestHash,@ContentHash,@DigestContract,
              @policyId,@policyRevision,@policyDigest,@scopeContract,@ScopeDigest,@RecordThreshold,@Total,@Eligible,@Held,@Blocked,@Unchanged,@Duplicate,@Rejected)
            """,new{tenant,pin.PlanId,approvalId,version,pin.TargetConnectionId,pin.NamespaceId,pin.ManifestHash,pin.ContentHash,pin.DigestContract,
              policyId=pin.Policy.RevisionId,policyRevision=pin.Policy.Revision,policyDigest=pin.Policy.Digest,scopeContract=BundleApprovalScope.Contract,scope.ScopeDigest,scope.RecordThreshold,
              c.Total,c.Eligible,c.Held,c.Blocked,c.Unchanged,c.Duplicate,c.Rejected},tx.Transaction,cancellationToken:ct));
        foreach(var item in scope.SelectedItems.Concat(scope.ExcludedItems))
            await tx.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO review.bundle_approval_item(tenant_id,plan_id,approval_id,approval_shape,item_id,member_id,source_row,entity,state,operation,
                    selected,logical_digest,reason_code,expected_target_version,case_id,case_version)
                VALUES(@tenant,@PlanId,@approvalId,2,@Id,@MemberId,@SourceRow,@EntityKind,@State,@Operation,@selected,@LogicalDigest,@ReasonCode,@ExpectedTargetVersion,@CaseId,@CaseVersion)
                """,new{tenant,pin.PlanId,approvalId,item.Id,item.MemberId,item.SourceRow,item.EntityKind,item.State,item.Operation,selected=item.State=="Pending",
                    item.LogicalDigest,item.ReasonCode,item.ExpectedTargetVersion,item.CaseId,item.CaseVersion},tx.Transaction,cancellationToken:ct));
        Assert.Equal(1,await tx.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE execution.migration_plan SET state='AwaitingApproval',version=version+1,approval_id=@approvalId,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@PlanId AND version=@version AND approval_id IS NOT DISTINCT FROM @predecessor::uuid
            """,new{tenant,pin.PlanId,approvalId,version,predecessor},tx.Transaction,cancellationToken:ct)));
    }
}