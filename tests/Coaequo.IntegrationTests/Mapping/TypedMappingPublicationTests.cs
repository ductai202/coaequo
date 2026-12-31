using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.IntegrationTests.Sources;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Coaequo.IntegrationTests.Mapping;

public sealed class TypedMappingPublicationTests(SourcesIntegrationFixture fixture) : IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Http_import_publish_and_isolation_use_current_policy_and_exact_typed_source()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var owner=new NpgsqlConnection(fixture.Owner);
        await owner.OpenAsync(ct);
        var stewardId=Guid.NewGuid(); var adminId=Guid.NewGuid();
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@stewardId,'synthetic-test',@stewardId::text,'Synthetic Steward'),
                (@adminId,'synthetic-test',@adminId::text,'Synthetic Tenant Admin');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenantA,@stewardId,'Synthetic Steward',ARRAY['Steward']),
                (@tenantA,@adminId,'Synthetic Tenant Admin',ARRAY['TenantAdmin']);
            """,new {stewardId,adminId,fixture.TenantA});
        var steward=new CurrentScope(stewardId,fixture.TenantA,"Synthetic Steward","Tenant A",["Steward"],false,"test");
        var policyService=new BusinessPolicyService(fixture.Store);
        var policy=(await policyService.ActivateSyntheticAsync(steward,0,100,"Synthetic mapping fixture",ct)).Pin;
        var builder=WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(fixture.Store);
        builder.Services.AddSourcesMapping(fixture.Config);
        await using var app=builder.Build();
        app.Use(async (http,next)=>
        {
            try
            {
                http.Items[typeof(CurrentScope)] = http.Request.Headers["X-Test-Scope"].ToString() switch
                {
                    "foreign"=>fixture.EngineerB,
                    "platform"=>new CurrentScope(stewardId,null,"Synthetic Platform","",["PlatformAdmin"],true,"test"),
                    _=>fixture.EngineerA
                };
                await next(http);
            }
            catch(ScopeException ex)
            {
                await Results.Problem(statusCode:ex.StatusCode,extensions:new Dictionary<string,object?>{["code"]=ex.Code}).ExecuteAsync(http);
            }
        });
        app.MapGroup("/api/v1").MapSourcesMapping();
        await app.StartAsync(ct);
        using var client=app.GetTestClient();

        var worker=new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits);
        var learners=await ImportAsync("Learners","LegacyTms","learner","tms_id,emp_no,legal_name,st_cd,source_version\nL1,0001,Synthetic A,1,3\nL2,0002,Synthetic B,9,3\n");
        var courses=await ImportAsync("Courses","LegacyTms","course","tms_id,course_code,course_revision,title,source_version\nC1,000042,02,Synthetic course,4\n");
        var enrollment=await ImportAsync("Enrollment","LegacyTms","enrollment","tms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version\nE1,0001,000042,02,2024-04-03,Completed,4\nE2,0001,000042,02,03/04/2024,Completed,4\n");
        var evidence=await ImportAsync("LMS evidence","LegacyLms","enrollment","lms_id,emp_no,course_code,course_revision,session_start_date,enrollment_status,source_version\nE1,0001,000042,02,2024-04-03,Completed,4\n");
        var target=await ImportAsync("Target evidence","TargetExport","course","target_id,course_code,course_revision,title,source_version\nC1,000042,02,Synthetic course,4\n");


        Guid rawDraft;
        using(var first=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=courses.Id,name="Course mapping",expectedPolicy=policy},ct))
        {
            Assert.Equal(HttpStatusCode.Created,first.StatusCode); // expected RED before typed routes exist
            using var doc=JsonDocument.Parse(await first.Content.ReadAsStringAsync(ct));
            rawDraft=doc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("course",doc.RootElement.GetProperty("entityKind").GetString());
            Assert.Equal(policy.RevisionId,doc.RootElement.GetProperty("policy").GetProperty("revisionId").GetGuid());
            Assert.Equal(64,doc.RootElement.GetProperty("schemaDigest").GetString()!.Length);
        }

        // Raw app-role data access cannot skip typed decision/version/current-scope gates.
        var rawArgs=new {tenant=fixture.TenantA,actor=fixture.ActorA,id=rawDraft,
            snapshot=courses.Id,hash=new string('a',64),plan=Guid.NewGuid(),ns=Guid.NewGuid(),target=Guid.NewGuid(),
            member=Guid.NewGuid(),policyId=policy.RevisionId,policyRev=policy.Revision,policyDigest=policy.Digest};
        await RejectRawAsync("""
            UPDATE mapping.mapping_definition SET state='Published',revision=2 WHERE tenant_id=@tenant AND id=@id
            """,rawArgs,PostgresErrorCodes.CheckViolation,"typed_mapping_revision_evidence_required");
        await RejectRawAsync("""
            INSERT INTO mapping.mapping_decision(tenant_id,mapping_id,revision,target_field,decision,reason,pipeline,actor_id,mapping_shape,entity_kind)
            VALUES(@tenant,@id,2,'courseCode','Change','Raw forged value','[{"op":"constant","value":"999"}]'::jsonb,@actor,2,'course')
            """,rawArgs,PostgresErrorCodes.CheckViolation,"typed_mapping_decision_invalid");
        await RejectRawAsync("""
            INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,schema_version,
                  fields,actor_id,reason,mapping_shape,entity_kind,source_connection_id,source_system,snapshot_revision,schema_digest,
                  parser_version,projection_revision,business_policy_revision_id,business_policy_revision,business_policy_digest)
            SELECT tenant_id,id,2,@hash,snapshot_id,snapshot_hash,schema_version,'[]'::jsonb,@actor,'Raw invalid version',2,
                  entity_kind,source_connection_id,source_system,snapshot_revision,schema_digest,parser_version,projection_revision,
                  business_policy_revision_id,business_policy_revision,business_policy_digest
            FROM mapping.mapping_definition WHERE tenant_id=@tenant AND id=@id
            """,rawArgs,PostgresErrorCodes.CheckViolation,"typed_mapping_version_invalid");
        await RejectRawAsync("""
            INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,policy_version,created_by)
            VALUES(@tenant,@member,'Raw V1 bypass',@snapshot,'Draft',3,@actor)
            """,rawArgs,PostgresErrorCodes.CheckViolation,"typed_snapshot_requires_v2");
        await RejectRawAsync("""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,plan_shape,target_connection_id,target_namespace,namespace_id,
              target_contract,target_atomic,target_keyed,target_retention_seconds,business_policy_revision_id,business_policy_revision,business_policy_digest)
            VALUES(@tenant,@plan,@actor,2,@target,'primary',@ns,'sim-typed-v2',true,true,86400,@policyId,@policyRev,@policyDigest)
            """,rawArgs,PostgresErrorCodes.CheckViolation,"bundle_plan_admission_invalid");
        await RejectRawAsync("""
            INSERT INTO execution.plan_input_member(tenant_id,plan_id,id,source_connection_id,source_system,entity,snapshot_id,snapshot_hash,
               snapshot_revision,schema_version,schema_digest,parser_version,projection_revision,input_role,mapping_id,mapping_version,mapping_hash)
            SELECT @tenant,@plan,@member,source_connection_id,source_system,entity_kind,snapshot_id,snapshot_hash,
               snapshot_revision,schema_version,schema_digest,parser_version,projection_revision,'write_input',id,2,@hash
            FROM mapping.mapping_definition WHERE tenant_id=@tenant AND id=@id
            """,rawArgs,PostgresErrorCodes.CheckViolation,"bundle_input_provenance_invalid");
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.migration_plan WHERE id=@plan",rawArgs));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.plan_input_member WHERE id=@member",rawArgs));

        var typedReader=new TypedMappingService(fixture.Store,fixture.Reader);
        var publications=new List<(Guid Id,long Version)>();
        foreach(var entry in new[]
        {
            (Snapshot:learners,Fields:new[]{"employeeNumber","legalName","status"},HeldField:"status",Held:1),
            (Snapshot:courses,Fields:new[]{"courseCode","courseRevision","title"},HeldField:"courseCode",Held:0),
            (Snapshot:enrollment,Fields:new[]{"sessionStartDate","enrollmentStatus"},HeldField:"sessionStartDate",Held:1)
        })
        {
            using var create=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=entry.Snapshot.Id,name="Synthetic "+entry.Snapshot.Id,expectedPolicy=policy},ct);
            Assert.Equal(HttpStatusCode.Created,create.StatusCode);
            using var initial=JsonDocument.Parse(await create.Content.ReadAsStringAsync(ct));
            var id=initial.RootElement.GetProperty("id").GetGuid(); long rev=1;
            Assert.Equal(entry.Fields,initial.RootElement.GetProperty("fields").EnumerateArray().Select(x=>x.GetProperty("targetField").GetString()));
            using var early=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",new {expectedVersion=rev,expectedPolicy=policy,reason="Missing fields"},ct);
            Assert.Equal(HttpStatusCode.Conflict,early.StatusCode);
            using var invented=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",new {
                targetField=entry.Fields[0],decision="Change",expectedVersion=rev,reason="Invented value",
                pipeline=new[]{new {op="constant",value="fake"}}
            },ct);
            Assert.Equal(HttpStatusCode.BadRequest,invented.StatusCode);
            using var foreignField=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",new {
                targetField="displayName",decision="Accept",expectedVersion=rev,reason="Target owned"
            },ct);
            Assert.Equal(HttpStatusCode.BadRequest,foreignField.StatusCode);
            foreach(var field in entry.Fields)
            {
                var response=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",new {
                    targetField=field,decision="Accept",expectedVersion=rev,reason="Review exact source transform"
                },ct);
                using(response)
                {
                    Assert.Equal(HttpStatusCode.OK,response.StatusCode);
                    using var accepted=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    Assert.Equal(++rev,accepted.RootElement.GetProperty("revision").GetInt64());
                }
            }
            using var preview=JsonDocument.Parse(await client.GetStringAsync($"/api/v1/typed-mappings/{id}/versions/{rev}/fields/{entry.HeldField}/preview",ct));
            Assert.Equal(entry.Held,preview.RootElement.GetProperty("held").GetInt32());
            using var publish=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",new {expectedVersion=rev,expectedPolicy=policy,reason="Reviewed synthetic mapping"},ct);
            Assert.Equal(HttpStatusCode.OK,publish.StatusCode);
            using var published=JsonDocument.Parse(await publish.Content.ReadAsStringAsync(ct));
            Assert.Equal("Published",published.RootElement.GetProperty("status").GetString());
            var hash=published.RootElement.GetProperty("hash").GetString()!;
            Assert.Equal(64,hash.Length);
            Assert.Equal(++rev,published.RootElement.GetProperty("publishedVersion").GetInt64());
            var immutable=await typedReader.FindPublishedAsync(fixture.TenantA,id,rev,ct);
            Assert.NotNull(immutable);
            Assert.Equal(hash,immutable.Hash);
            Assert.Equal(policy,immutable.Policy);
            Assert.Equal(entry.Snapshot.Id,immutable.SnapshotId);
            Assert.Equal(entry.Fields,immutable.Fields.Select(x=>x.TargetField));
            if(immutable.EntityKind=="course")
            {
                var row=Assert.Single(await fixture.Reader.ReadPageAsync(new(fixture.TenantA,immutable.SnapshotId),10,ct));
                Assert.Equal("000042",TransformExecutor.Transform(immutable.Fields[0],row).Value);
                Assert.Equal("02",TransformExecutor.Transform(immutable.Fields[1],row).Value);
            }
            publications.Add((id,rev));
            using var oldGet=await client.GetAsync($"/api/v1/mappings/{id}",ct);
            Assert.Equal(HttpStatusCode.NotFound,oldGet.StatusCode);
            Assert.Null(await new MappingReviewService(fixture.Store,fixture.Reader,new RuleMappingSuggestionService()).FindPublishedAsync(fixture.TenantA,id,rev,ct));
            using var foreignReq=new HttpRequestMessage(HttpMethod.Get,$"/api/v1/typed-mappings/{id}");
            foreignReq.Headers.Add("X-Test-Scope","foreign");
            using var foreignResp=await client.SendAsync(foreignReq,ct);
            Assert.Equal(HttpStatusCode.NotFound,foreignResp.StatusCode);
            using var stale=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/publish",new {expectedVersion=rev-1,expectedPolicy=policy,reason="Retry stale"},ct);
            Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);
        }
        foreach(var blocked in new[]{evidence,target})
        {
            using var resp=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=blocked.Id,name="Not writable",expectedPolicy=policy},ct);
            Assert.Equal(HttpStatusCode.Conflict,resp.StatusCode);
        }
        using(var oldCreate=await client.PostAsJsonAsync("/api/v1/mappings",new {snapshotId=courses.Id,name="V1 bypass"},ct))
            Assert.Equal(HttpStatusCode.Conflict,oldCreate.StatusCode);
        using(var oldList=JsonDocument.Parse(await client.GetStringAsync("/api/v1/mappings",ct)))
            Assert.Empty(oldList.RootElement.EnumerateArray());
        // Policy-first: actual scoped activation holds tenant NO KEY UPDATE; publish must wait for
        // tenant SHARE and then deny the stale draft, never insert a version under old policy.
        var (policyDraft,policyDraftRevision)=await PrepareCourseDraftAsync("Policy race",policy);
        await using(var activation=await fixture.Store.OpenAsync(fixture.TenantA,ct))
        {
            var acted=await activation.Connection.ExecuteScalarAsync<long>(new CommandDefinition("""
                SELECT review.activate_synthetic_policy(@tenant,@actor,@expected,@id,200,'Synthetic revised threshold')
                """,new {tenant=fixture.TenantA,actor=stewardId,expected=policy.Revision,id=Guid.CreateVersion7()},
                activation.Transaction,cancellationToken:ct));
            Assert.Equal(policy.Revision+1,acted);
            var publishing=client.PostAsJsonAsync($"/api/v1/typed-mappings/{policyDraft}/publish",
                new {expectedVersion=policyDraftRevision,expectedPolicy=policy,reason="Race old policy"},ct);
            var committed=false;
            try
            {
                await WaitBlockedByAsync(activation.Connection.ProcessID);
                await activation.CommitAsync(ct); committed=true;
                using var denied=await publishing.WaitAsync(TimeSpan.FromSeconds(8),ct);
                Assert.Equal(HttpStatusCode.Conflict,denied.StatusCode);
            }
            finally
            {
                if(!committed) await activation.Transaction.RollbackAsync(CancellationToken.None);
                try{using var response=await publishing.WaitAsync(TimeSpan.FromSeconds(8),ct);}catch(Exception) when(publishing.IsCompleted){ }
            }
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM mapping.mapping_version WHERE tenant_id=@TenantA AND mapping_id=@policyDraft",new {fixture.TenantA,policyDraft}));
        var nextPolicy=await policyService.GetCurrentAsync(steward,ct)??throw new InvalidOperationException("Policy missing");
        foreach(var oldPublication in publications)
            Assert.Null(await typedReader.FindPublishedAsync(fixture.TenantA,oldPublication.Id,oldPublication.Version,ct));
        using(var stale=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=courses.Id,name="Stale policy",expectedPolicy=policy},ct))
            Assert.Equal(HttpStatusCode.Conflict,stale.StatusCode);

        // Publish-first: the publisher has current actor SHARE (and source advisory) while waiting on
        // its definition row. A legitimate admin revocation then waits on the actor membership lock.
        var (roleDraft,roleRevision)=await PrepareCourseDraftAsync("Role race",nextPolicy.Pin);
        await using(var blocker=await fixture.Store.OpenAsync(fixture.TenantA,ct))
        await using(var revoke=await fixture.Store.OpenAsync(fixture.TenantA,ct))
        {
            await blocker.Connection.ExecuteAsync(new CommandDefinition("""
                SELECT id FROM mapping.mapping_definition WHERE tenant_id=@TenantA AND id=@roleDraft FOR UPDATE
                """,new {fixture.TenantA,roleDraft},blocker.Transaction,cancellationToken:ct));
            var publishing=client.PostAsJsonAsync($"/api/v1/typed-mappings/{roleDraft}/publish",
                new {expectedVersion=roleRevision,expectedPolicy=nextPolicy.Pin,reason="Race current grant"},ct);
            var released=false; var revokedCommit=false;
            Task<int>? revoking=null;
            try
            {
                var publisherPid=await WaitBlockedByAsync(blocker.Connection.ProcessID);
                revoking=revoke.Connection.ExecuteAsync(new CommandDefinition("""
                    UPDATE access.membership SET enabled=false,version=version+1 WHERE tenant_id=@TenantA AND actor_id=@ActorA
                      AND access.actor_has_role(@TenantA,@adminId,'TenantAdmin')
                    """,new {fixture.TenantA,fixture.ActorA,adminId},revoke.Transaction,cancellationToken:ct));
                Assert.Equal(revoke.Connection.ProcessID,await WaitBlockedByAsync(publisherPid));
                await blocker.CommitAsync(ct); released=true;
                using var accepted=await publishing.WaitAsync(TimeSpan.FromSeconds(8),ct);
                Assert.Equal(HttpStatusCode.OK,accepted.StatusCode);
                Assert.Equal(1,await revoking.WaitAsync(TimeSpan.FromSeconds(8),ct));
                await AuditWriter.AppendAsync(revoke,fixture.TenantA,adminId,"member.roles_changed",fixture.ActorA,"Synthetic revocation race",ct);
                await revoke.CommitAsync(ct); revokedCommit=true;
            }
            finally
            {
                if(!released) await blocker.Transaction.RollbackAsync(CancellationToken.None);
                try{using var response=await publishing.WaitAsync(TimeSpan.FromSeconds(8),ct);}catch(Exception) when(publishing.IsCompleted){ }
                if(revoking is not null) try{await revoking.WaitAsync(TimeSpan.FromSeconds(8),ct);}catch(Exception) when(revoking.IsCompleted){ }
                if(!revokedCommit) await revoke.Transaction.RollbackAsync(CancellationToken.None);
            }
        }
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM mapping.mapping_version WHERE tenant_id=@TenantA AND mapping_id=@roleDraft",new {fixture.TenantA,roleDraft}));
        using(var revoked=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=courses.Id,name="Revoked",expectedPolicy=nextPolicy.Pin},ct))
            Assert.Equal(HttpStatusCode.Forbidden,revoked.StatusCode);
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@TenantA",new {fixture.TenantA}));

        async Task RejectRawAsync(string sql,object args,string state,string? reason)
        {
            await using var tx=await fixture.Store.OpenAsync(fixture.TenantA,ct);
            var failure=await Assert.ThrowsAsync<PostgresException>(()=>tx.Connection.ExecuteAsync(new CommandDefinition(
                sql,args,tx.Transaction,cancellationToken:ct)));
            Assert.Equal(state,failure.SqlState);
            if(reason is not null) Assert.Equal(reason,failure.MessageText);
        }

        async Task<(Guid Id,long Revision)> PrepareCourseDraftAsync(string name,Coaequo.Modules.Review.Contracts.PolicyRevisionRef expected)
        {
            using var created=await client.PostAsJsonAsync("/api/v1/typed-mappings",new {snapshotId=courses.Id,name,expectedPolicy=expected},ct);
            Assert.Equal(HttpStatusCode.Created,created.StatusCode);
            using var initial=JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
            var id=initial.RootElement.GetProperty("id").GetGuid(); long rev=1;
            foreach(var field in new[]{"courseCode","courseRevision","title"})
            {
                using var accepted=await client.PostAsJsonAsync($"/api/v1/typed-mappings/{id}/decisions",
                    new {targetField=field,decision="Accept",expectedVersion=rev,reason="Race setup"},ct);
                Assert.Equal(HttpStatusCode.OK,accepted.StatusCode); rev++;
            }
            return (id,rev);
        }

        async Task<int> WaitBlockedByAsync(int blockerPid)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            while(true)
            {
                var waiter=await owner.ExecuteScalarAsync<int?>(new CommandDefinition("""
                    SELECT pid FROM pg_stat_activity WHERE @blockerPid=ANY(pg_blocking_pids(pid)) LIMIT 1
                    """,new {blockerPid},cancellationToken:timeout.Token));
                if(waiter is not null) return waiter.Value;
                await Task.Delay(20,timeout.Token);
            }
        }

        async Task<SnapshotView> ImportAsync(string name,string sourceSystem,string entityKind,string csv)
        {
            using var c=await client.PostAsJsonAsync("/api/v1/connections",new {name,kind="CsvSource",sourceSystem,entityKind},ct);
            Assert.Equal(HttpStatusCode.Created,c.StatusCode);
            using var doc=JsonDocument.Parse(await c.Content.ReadAsStringAsync(ct));
            using var form=new MultipartFormDataContent();
            form.Add(new StringContent(name),"datasetName");
            form.Add(new StringContent(doc.RootElement.GetProperty("id").GetGuid().ToString()),"sourceConnectionId");
            form.Add(new StringContent("utf-8"),"encoding");
            form.Add(new StringContent(","),"delimiter");
            form.Add(new StringContent("true"),"hasHeader");
            form.Add(new StringContent(csv,Encoding.UTF8,"text/csv"),"file","fixture.csv");
            using var r=await client.PostAsync("/api/v1/datasets/imports",form,ct);
            Assert.Equal(HttpStatusCode.Accepted,r.StatusCode);
            var snapshot=(await r.Content.ReadFromJsonAsync<SnapshotView>(ct))!;
            Assert.True(await worker.ProcessOneAsync(fixture.TenantA,ct));
            return snapshot;
        }
    }
}
