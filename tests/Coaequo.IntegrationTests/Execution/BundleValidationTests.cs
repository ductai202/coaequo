using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coaequo.Api;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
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

public sealed class BundleValidationTests(SourcesIntegrationFixture fixture):IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Authenticated_typed_bundle_validates_logical_parents_without_approval_or_effects()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var owner=new NpgsqlConnection(fixture.Owner); await owner.OpenAsync(ct);
        var steward=Guid.NewGuid();
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@steward,'synthetic-bundle',@steward::text,'Synthetic Steward');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@TenantA,@steward,'Synthetic Steward',ARRAY['Steward']);
            """,new{fixture.TenantA,steward});
        var scope=new CurrentScope(steward,fixture.TenantA,"Synthetic Steward","Synthetic A",["Steward"],false,"test");
        var policy=(await new BusinessPolicyService(fixture.Store).ActivateSyntheticAsync(scope,0,100,"Synthetic bundle policy",ct)).Pin;

        // Separate target database, even though the disposable PostgreSQL server is shared to bound RAM.
        await owner.ExecuteAsync("CREATE DATABASE simulator_bundle_validation");
        var targetCs=new NpgsqlConnectionStringBuilder(fixture.Owner){Database="simulator_bundle_validation"}.ConnectionString;
        var ns=Guid.NewGuid(); const string alias="primary"; const string token="synthetic-bundle-target-token";
        var targetConfig=new Dictionary<string,string?>
        {
            ["TargetSimulator:ConnectionString"]=targetCs,
            ["TargetSimulator:Namespaces:primary:AccessToken"]=token,
            ["TargetSimulator:Namespaces:primary:PhysicalNamespaceId"]=ns.ToString()
        };
        using var simulatorRoot=new WebApplicationFactory<SimulatorMarker>();
        using var simulator=simulatorRoot.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(targetConfig));
        });
        var config=fixture.Config.AsEnumerable().ToDictionary(x=>x.Key,x=>x.Value);
        config["Coaequo:Targets:BaseAddress"]="http://localhost/";
        var prefix=$"Coaequo:Targets:Tenants:{fixture.TenantA:D}:{alias}:";
        config[prefix+"Route"]=alias; config[prefix+"AccessToken"]=token; config[prefix+"CanonicalNamespaceId"]=ns.ToString();
        using var root=new WebApplicationFactory<ApiMarker>();
        using var api=root.WithWebHostBuilder(b=>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(config));
            b.ConfigureTestServices(services=>
            {
                services.AddSingleton(new Actors(fixture.TenantA,fixture.ActorA,fixture.TenantB,fixture.ActorB,steward));
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=BundleAuth.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,BundleAuth>(BundleAuth.Scheme,_=>{});
                services.AddHttpClient("coaequo-local-simulator").ConfigurePrimaryHttpMessageHandler(()=>simulator.Server.CreateHandler());
            });
        });
        using var client=Client("engineer"); using var foreign=Client("foreign"); using var platform=Client("platform");
        var worker=new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);
        var learners=await ImportAsync("Synthetic learners","LegacyTms","learner",
            "tms_id,emp_no,legal_name,st_cd,source_version\nL4,000004,Synthetic learner D,1,4\nL4,000004,Synthetic learner D,1,4\nL3,000003,Synthetic learner C,9,3\n");
        var courses=await ImportAsync("Synthetic courses","LegacyTms","course",
            "tms_id,course_code,course_revision,title,source_version\nC2,000042,02,Synthetic safeguards revised,4\nC1,000042,01,Synthetic safeguards,3\n");
        var enrollment=await ImportAsync("Synthetic enrollments","LegacyTms","enrollment",
            "tms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version\nE4,000004,000042,02,2024-04-03,Completed,4\nE3,000003,000042,02,2024-05-01,Completed,3\nE9,000099,000042,02,2024-05-01,Completed,3\nEA,000004,000042,02,03/04/2024,Completed,3\n");
        var evidence=await ImportAsync("Synthetic LMS progress","LegacyLms","enrollment",
            "lms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version,progress_contract,intro_state,intro_version,assessment_state,assessment_version\nLMS4,000004,000042,02,2024-04-03,Completed,4,synthetic-mandatory-v1,Completed,4,Completed,3\n");

        var learnerMap=await PublishAsync(learners.Id,["employeeNumber","legalName","status"]);
        var courseMap=await PublishAsync(courses.Id,["courseCode","courseRevision","title"]);
        var enrollmentMap=await PublishAsync(enrollment.Id,["sessionStartDate","enrollmentStatus"]);
        using var targetCreate=await client.PostAsJsonAsync("/api/v1/connections",new{name="Synthetic target",kind="LearnerSimulator",targetNamespace=alias},ct);
        Assert.Equal(HttpStatusCode.Created,targetCreate.StatusCode);
        var targetId=(await targetCreate.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        var members=new[]{new Member(learners.Id,learnerMap.Id,learnerMap.Version),new Member(courses.Id,courseMap.Id,courseMap.Version),
            new Member(enrollment.Id,enrollmentMap.Id,enrollmentMap.Version),new Member(evidence.Id,null,null)};
        var command=new{targetConnectionId=targetId,policyRevisionId=policy.RevisionId,policyRevision=policy.Revision,
            policyDigest=policy.Digest,members};
        using var response=await client.PostAsJsonAsync("/api/v1/bundle-plans",command,ct);
        if(response.StatusCode==HttpStatusCode.InternalServerError)
        {
            using var serviceScope=api.Services.CreateScope();
            // Synthetic-only diagnostic: surface the exact exception in disposable test output, not production logging.
            await serviceScope.ServiceProvider.GetRequiredService<BundlePlanService>().CreateAsync(fixture.EngineerA,
                new BundleCreate(targetId,policy.RevisionId,policy.Revision,policy.Digest,
                    members.Select(m=>new BundleMemberInput(m.SnapshotId,m.MappingId,m.MappingVersion)).ToArray()),ct);
        }
        Assert.Equal(HttpStatusCode.Created,response.StatusCode); // RED: actual mapping/import succeed; bundle route absent.
        var draft=await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var id=draft.GetProperty("id").GetGuid();
        Assert.Equal("Draft",draft.GetProperty("state").GetString()); Assert.Equal(2,draft.GetProperty("planShape").GetInt32());
        Assert.Equal(4,draft.GetProperty("members").GetArrayLength());
        Assert.Equal("source_evidence",draft.GetProperty("members").EnumerateArray().Single(x=>x.GetProperty("snapshotId").GetGuid()==evidence.Id).GetProperty("inputRole").GetString());
        using(var denied=await foreign.GetAsync($"/api/v1/bundle-plans/{id}",ct)) Assert.Equal(HttpStatusCode.NotFound,denied.StatusCode);
        using(var denied=await platform.GetAsync("/api/v1/bundle-plans",ct)) Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using(var bad=await client.PostAsJsonAsync("/api/v1/bundle-plans",new{
            targetConnectionId=targetId,policyRevisionId=policy.RevisionId,policyRevision=policy.Revision,
            policyDigest=policy.Digest,members=new[]{members[0],new Member(evidence.Id,enrollmentMap.Id,enrollmentMap.Version)}},ct))
            Assert.Equal(HttpStatusCode.Conflict,bad.StatusCode);
        var version=draft.GetProperty("version").GetInt64();
        var competing=await Task.WhenAll(client.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=version},ct),
            client.PostAsJsonAsync($"/api/v1/bundle-plans/{id}/validate",new{expectedVersion=version},ct));
        if(competing.Any(r=>r.StatusCode==HttpStatusCode.InternalServerError))
        {
            var latest=await owner.ExecuteScalarAsync<long>("SELECT version FROM execution.migration_plan WHERE id=@id",new{id});
            using var serviceScope=api.Services.CreateScope();
            await serviceScope.ServiceProvider.GetRequiredService<BundlePlanService>().ValidateAsync(fixture.EngineerA,id,latest,ct);
        }
        JsonElement validated;
        try
        {
            validated=await Assert.Single(competing,r=>r.StatusCode==HttpStatusCode.OK).Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Single(competing,r=>r.StatusCode==HttpStatusCode.Conflict);
        }
        finally{foreach(var r in competing) r.Dispose();}
        Assert.Equal("Validated",validated.GetProperty("state").GetString());
        Assert.Equal(64,validated.GetProperty("contentHash").GetString()!.Length);
        Assert.Equal(["approval-requests"],validated.GetProperty("allowedActions").EnumerateArray().Select(x=>x.GetString()));
        Assert.Equal(9,validated.GetProperty("total").GetInt32());
        Assert.Equal(4,validated.GetProperty("eligible").GetInt32());
        Assert.Equal(1,validated.GetProperty("duplicate").GetInt32());
        Assert.Equal(2,validated.GetProperty("held").GetInt32());
        Assert.Equal(2,validated.GetProperty("blocked").GetInt32());
        var verifiedRead=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{id}",ct);
        Assert.False(verifiedRead.GetProperty("isStale").GetBoolean());
        using(var serviceScope=api.Services.CreateScope())
        {
            var reader=serviceScope.ServiceProvider.GetRequiredService<IBundleValidationReader>();
            var pin=await reader.VerifyAsync(fixture.EngineerA,id,ct);
            Assert.NotNull(pin);
            Assert.Equal(fixture.TenantA,pin.TenantId);Assert.Equal(ns,pin.NamespaceId);
            Assert.Equal(id,pin.PlanId);Assert.Equal(validated.GetProperty("version").GetInt64(),pin.Version);
            Assert.Equal(validated.GetProperty("contentHash").GetString(),pin.ContentHash);
            Assert.Equal(policy.Digest,pin.PolicyDigest);
            Assert.Equal(pin,await reader.VerifyAsync(scope,id,ct)); // current Steward read-only proof
        }
        var items=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{id}/items",ct);
        Assert.Equal(9,items.GetProperty("items").GetArrayLength());
        var pending=items.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("entityKind").GetString()=="enrollment"&&x.GetProperty("state").GetString()=="Pending");
        var dependencies=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{id}/dependencies",ct);
        var parentRefs=dependencies.GetProperty("items").EnumerateArray().Where(x=>x.GetProperty("childItemId").GetGuid()==pending.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal(2,parentRefs.Length);
        Assert.Equal(new[]{"course","learner"},parentRefs.Select(x=>x.GetProperty("parentKind").GetString()).Order());
        Assert.All(parentRefs,x=>Assert.Equal("PlannedItem",x.GetProperty("referenceType").GetString()));
        using(var v1=await client.GetAsync($"/api/v1/plans/{id}",ct)) Assert.Equal(HttpStatusCode.NotFound,v1.StatusCode);
        using(var unsupported=await client.PostAsJsonAsync($"/api/v1/plans/{id}/approval-requests",new{expectedVersion=validated.GetProperty("version").GetInt64(),reason="No early approval"},ct))
            Assert.Equal(HttpStatusCode.NotFound,unsupported.StatusCode);
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.migration_item WHERE plan_shape=2 AND (payload IS NOT NULL OR payload_digest IS NOT NULL OR effect_id IS NOT NULL)"));
        await using var targetDb=new NpgsqlConnection(targetCs);await targetDb.OpenAsync(ct);
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.dispatch_observation"));
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.effect_receipt"));
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.typed_effect_receipt"));

        // Actual syntactically complete raw app-role forgery: valid member/row accounting and a self-hashed
        // logical intent with a prohibited status/name, but no trusted mapping/ownership evaluation.
        var forgedDraft=await CreatePlanAsync(members);
        var forgedId=forgedDraft.GetProperty("id").GetGuid(); var forgedToken=Guid.CreateVersion7();
        await using(var tx=await fixture.Store.OpenAsync(fixture.TenantA,ct))
        {
            await SourcesService.LockAdmissionAsync(tx,ct);
            await tx.Connection.ExecuteAsync("""
                UPDATE execution.migration_plan SET state='Validating',version=version+1,validation_token=@forgedToken,
                    validation_actor_id=@ActorA,updated_at=clock_timestamp()
                WHERE tenant_id=@TenantA AND id=@forgedId
                """,new{fixture.TenantA,fixture.ActorA,forgedToken,forgedId},tx.Transaction);
            var h=await BundleRepository.GetAsync(tx,forgedId,true,ct);
            var pinned=await BundleRepository.MembersAsync(tx,forgedId,ct);
            var fake=new List<LogicalBundleItem>();
            foreach(var m in pinned.Where(x=>x.InputRole=="write_input"))
            foreach(var row in await fixture.Reader.ReadPageAsync(new(fixture.TenantA,m.SnapshotId),100,ct))
            {
                var item=new LogicalBundleItem(m,row,BundleHash.ItemId(forgedId,m.Id,row.RowNumber));
                if(m.EntityKind=="learner"&&row.RowNumber==2)
                {
                    item.State="Pending";item.Operation="create";item.Fields["employeeNumber"]=row.NaturalIdentity;
                    item.Fields["legalName"]="Fabricated unsafe name";item.Fields["status"]="Inactive";item.Fields["sourceVersion"]=4L;
                    BundleHash.FinishIntent(item);
                }
                else item.Hold("fabricated_hold");
                fake.Add(item);
            }
            var payload=BundleHash.Plan(fixture.TenantA,h,pinned,fake);
            await BundleRepository.WriteValidationAsync(tx,h,pinned,fake.ToArray(),payload,ct);
            await tx.CommitAsync(ct);
        }
        var forgedRead=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{forgedId}",ct);
        var forgedStale=forgedRead.GetProperty("isStale").GetBoolean();
        using(var serviceScope=api.Services.CreateScope())
            Assert.Null(await serviceScope.ServiceProvider.GetRequiredService<IBundleValidationReader>().VerifyAsync(fixture.EngineerA,forgedId,ct));

        // A/X,A/Y,B/X remap: all affected projected identities must be held, even if X was held by a
        // different duplicate/conflict pass before external ID reuse is detected.
        var remap=await ImportAsync("Synthetic remap","LegacyTms","learner",
            "tms_id,emp_no,legal_name,st_cd,source_version\nA,000070,Synthetic X,1,4\nA,000071,Synthetic Y,1,4\nB,000070,Synthetic X,1,4\n");
        var remapMap=await PublishAsync(remap.Id,["employeeNumber","legalName","status"]);
        var remapResult=await ValidatePlanAsync([new Member(remap.Id,remapMap.Id,remapMap.Version)]);
        var remapEligible=remapResult.GetProperty("eligible").GetInt32();

        // Alternate course revision under same learner/session is relevant mismatch evidence even though
        // its enrollment canonical hash differs. A historical export is never link or current target proof.
        var alternate=await ImportAsync("Synthetic alternate parent export","TargetExport","enrollment",
            "target_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version\nOLD-E4,000004,000042,01,2024-04-03,Completed,3\n");
        var alternateResult=await ValidatePlanAsync([..members,new Member(alternate.Id,null,null)]);
        var alternateItems=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{alternateResult.GetProperty("id").GetGuid()}/items",ct);
        var alternateChild=alternateItems.GetProperty("items").EnumerateArray().Single(x=>
            x.GetProperty("entityKind").GetString()=="enrollment"&&x.GetProperty("sourceRow").GetInt64()==2);
        var alternateState=alternateChild.GetProperty("state").GetString();

        // The export name belongs to another canonical identity. It only raises a review/hold, never a link.
        var exportSimilarity=await ImportAsync("Synthetic historical learner export","TargetExport","learner",
            "target_id,emp_no,legal_name,st_cd,source_version\nNOV5,000005,Synthetic learner D,1,4\n");
        var similarityResult=await ValidatePlanAsync([..members,new Member(exportSimilarity.Id,null,null)]);
        var similarityItems=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{similarityResult.GetProperty("id").GetGuid()}/items",ct);
        var similarityState=similarityItems.GetProperty("items").EnumerateArray().Single(x=>
            x.GetProperty("entityKind").GetString()=="learner"&&x.GetProperty("sourceRow").GetInt64()==2).GetProperty("state").GetString();
        // Real HTTP import of 501 tiny evidence rows. No privilege bypass of typed child/seal guards.
        var oversizedCsv="lms_id,emp_no,legal_name,st_cd,source_version\n"+string.Concat(Enumerable.Range(1,501)
            .Select(n=>$"CAP-{n},CAP-{n},Synthetic cap {n},1,1\n"));
        var oversizedSnapshot=(await ImportAsync("Synthetic cap evidence","LegacyLms","learner",oversizedCsv)).Id;
        var archivedBytes=(long)Encoding.UTF8.GetByteCount(oversizedCsv);
        var beforeCap=await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.migration_plan WHERE plan_shape=2");
        var learnerBytes=await owner.ExecuteScalarAsync<long>("SELECT content_length FROM sources.snapshot WHERE id=@id",new{id=learners.Id});
        using(var capResponse=await client.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=targetId,
            policyRevisionId=policy.RevisionId,policyRevision=policy.Revision,policyDigest=policy.Digest,
            members=new[]{members[0],new Member(oversizedSnapshot,null,null)}},ct))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests,capResponse.StatusCode);
            var e=await capResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("bundle_validation_cap_exceeded",e.GetProperty("code").GetString());
            Assert.Equal(2,e.GetProperty("memberCount").GetInt32());Assert.Equal(504,e.GetProperty("rowCount").GetInt64());
            Assert.Equal(learnerBytes+archivedBytes,e.GetProperty("byteCount").GetInt64());
            Assert.Equal(12,e.GetProperty("maxMembers").GetInt32());Assert.Equal(500,e.GetProperty("maxRows").GetInt64());
            Assert.Equal(4194304,e.GetProperty("maxBytes").GetInt64());
        }
        Assert.Equal(beforeCap,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.migration_plan WHERE plan_shape=2"));
        // Read-only recomputation must not open/reopen even when a selected export conflict exists.
        var beforeReview=await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_generation");
        var reviewed=await client.GetFromJsonAsync<JsonElement>($"/api/v1/bundle-plans/{similarityResult.GetProperty("id").GetGuid()}",ct);
        Assert.False(reviewed.GetProperty("isStale").GetBoolean());
        Assert.Equal(beforeReview,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_generation"));
        // Revoking a current role invalidates the read proof even if the captured claims are unchanged.
        await owner.ExecuteAsync("UPDATE access.membership SET roles=ARRAY['Auditor'] WHERE tenant_id=@TenantA AND actor_id=@steward",
            new{fixture.TenantA,steward});
        using(var serviceScope=api.Services.CreateScope())
        {
            var reader=serviceScope.ServiceProvider.GetRequiredService<IBundleValidationReader>();
            var denied=await Assert.ThrowsAsync<ScopeException>(()=>reader.VerifyAsync(scope,id,ct));
            Assert.Equal(403,denied.StatusCode);
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.write_attempt"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link"));
        Assert.Equal(0,await targetDb.ExecuteScalarAsync<int>("SELECT count(*)::int FROM simulator.typed_effect_receipt"));
        // Execute all adversarial scopes before asserting, to retain independent evidence of each failure.
        Assert.Multiple(()=>Assert.True(forgedStale,"Self-hashed fabricated validation must be stale/nonconsumable"),
            ()=>Assert.Equal(0,remapEligible),()=>Assert.Equal("Held",alternateState),()=>Assert.Equal("Held",similarityState));

        async Task<JsonElement> CreatePlanAsync(Member[] selection)
        {
            using var create=await client.PostAsJsonAsync("/api/v1/bundle-plans",new{targetConnectionId=targetId,
                policyRevisionId=policy.RevisionId,policyRevision=policy.Revision,policyDigest=policy.Digest,members=selection},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            return await create.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        async Task<JsonElement> ValidatePlanAsync(Member[] selection)
        {
            var plan=await CreatePlanAsync(selection);
            using var result=await client.PostAsJsonAsync($"/api/v1/bundle-plans/{plan.GetProperty("id").GetGuid()}/validate",
                new{expectedVersion=plan.GetProperty("version").GetInt64()},ct);
            Assert.Equal(HttpStatusCode.OK,result.StatusCode);
            return await result.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        HttpClient Client(string label)
        {
            var c=api.CreateClient(); c.DefaultRequestHeaders.Add("X-Bundle-Fixture",label);c.DefaultRequestHeaders.Add("X-CSRF-Token",BundleAuth.Token);return c;
        }
        async Task<SnapshotView> ImportAsync(string name,string sourceSystem,string entityKind,string csv)
        {
            using var c=await client.PostAsJsonAsync("/api/v1/connections",new{name,kind="CsvSource",sourceSystem,entityKind},ct);
            Assert.Equal(HttpStatusCode.Created,c.StatusCode);
            var connection=(await c.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
            using var form=new MultipartFormDataContent();
            form.Add(new StringContent(name),"datasetName");form.Add(new StringContent(connection.ToString()),"sourceConnectionId");
            form.Add(new StringContent("utf-8"),"encoding");form.Add(new StringContent(","),"delimiter");form.Add(new StringContent("true"),"hasHeader");
            form.Add(new StringContent(csv,Encoding.UTF8,"text/csv"),"file","fixture.csv");
            using var r=await client.PostAsync("/api/v1/datasets/imports",form,ct);
            Assert.Equal(HttpStatusCode.Accepted,r.StatusCode);
            var snapshot=(await r.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
            Assert.True(await worker.ProcessOneAsync(fixture.TenantA,ct));
            return snapshot;
        }
        async Task<(Guid Id,long Version)> PublishAsync(Guid snapshotId,string[] fields)
        {
            using var create=await client.PostAsJsonAsync("/api/v1/typed-mappings",new{snapshotId,name="Synthetic "+snapshotId,expectedPolicy=policy},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            var id=(await create.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();long rev=1;
            foreach(var field in fields)
            {
                using var result=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",
                    new{targetField=field,decision="Accept",expectedVersion=rev,reason="Reviewed exact field"},ct);
                Assert.Equal(HttpStatusCode.OK,result.StatusCode);rev++;
            }
            using var published=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",
                new{expectedVersion=rev,expectedPolicy=policy,reason="Reviewed synthetic map"},ct);
            Assert.Equal(HttpStatusCode.OK,published.StatusCode);
            return(id,(await published.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("publishedVersion").GetInt64());
        }
    }

    private sealed record Member(Guid SnapshotId,Guid? MappingId,long? MappingVersion);
    public sealed record Actors(Guid TenantA,Guid Engineer,Guid TenantB,Guid ForeignEngineer,Guid Steward);
    public sealed class BundleAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder,Actors actors)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        public new const string Scheme="bundle-synthetic-fixture";
        public const string Token="synthetic-bundle-csrf";
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var label=Request.Headers["X-Bundle-Fixture"].ToString();
            var(actor,tenant,role)=label switch
            {
                "engineer"=>(actors.Engineer,actors.TenantA,"Engineer"),
                "foreign"=>(actors.ForeignEngineer,actors.TenantB,"Engineer"),
                "platform"=>(actors.Steward,Guid.Empty,"PlatformAdmin"),
                _=>(Guid.Empty,Guid.Empty,"")
            };
            if(actor==Guid.Empty)return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims=[new("actor_id",actor.ToString()),new(ClaimTypes.Name,label),new(ClaimTypes.Role,role),new("csrf",Token)];
            if(tenant==Guid.Empty)claims.Add(new("platform","true"));else claims.Add(new("tenant_id",tenant.ToString()));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme)),Scheme)));
        }
    }
}
