using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coaequo.Api;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Review;

public sealed class ConflictCaseIsolationTests
{
    [Fact]
    public async Task Scoped_conflict_queue_has_current_schema_and_permissions()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var pg=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await pg.StartAsync(ct);
        var cs=pg.GetConnectionString();
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(BusinessPolicyMigration.Id,ct);
        await using var owner=new NpgsqlConnection(cs); await owner.OpenAsync(ct);
        var tenant=Guid.NewGuid(); var foreign=Guid.NewGuid(); var steward=Guid.NewGuid();
        var engineer=Guid.NewGuid(); var stewardB=Guid.NewGuid(); var platform=Guid.NewGuid();
        var actors=new Actors(tenant,foreign,steward,engineer,stewardB,platform);
        await owner.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@Tenant,'Synthetic A'),(@Foreign,'Synthetic B');
            INSERT INTO access.account(id,issuer,subject,display_name) VALUES
             (@Steward,'synthetic-conflict',@Steward::text,'Steward A'),
             (@Engineer,'synthetic-conflict',@Engineer::text,'Engineer A'),
             (@StewardB,'synthetic-conflict',@StewardB::text,'Steward B'),
             (@Platform,'synthetic-conflict',@Platform::text,'Platform');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles) VALUES
             (@Tenant,@Steward,'Steward A',ARRAY['Steward']),(@Tenant,@Engineer,'Engineer A',ARRAY['Engineer']),
             (@Foreign,@StewardB,'Steward B',ARRAY['Steward']);
            """,actors);
        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await owner.ExecuteAsync($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}'");
        var appCs=new NpgsqlConnectionStringBuilder(cs){Username="coaequo_app",Password=password}.ConnectionString;
        var config=new Dictionary<string,string?>{["ConnectionStrings:App"]=appCs};
        await using var store=new Store(new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        Assert.False(await store.ReadyAsync(ct));
        await db.GetService<IMigrator>().MigrateAsync(BundleRequestIdentityMigration.Id,ct);
        Assert.Contains("20261231001300_ConflictResolution",await db.Database.GetAppliedMigrationsAsync(ct));
        Assert.False(await store.ReadyAsync(ct)); // 015a precedes audit-only candidate readiness.

        var ns=Guid.NewGuid();
        var target=new FixtureOutcomeReader(tenant,ns);
        using var root=new WebApplicationFactory<ApiMarker>();
        using var factory=root.WithWebHostBuilder(builder=>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(config));
            builder.ConfigureTestServices(services=>
            {
                services.AddSingleton(actors);
                services.AddSingleton<ITargetOutcomeReader>(target);
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=FixtureAuth.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,FixtureAuth>(FixtureAuth.Scheme,_=>{});
            });
        });
        using var read=Client("engineer"); using var admin=Client("platform");
        var page=await read.GetFromJsonAsync<JsonElement>("/api/v1/conflicts",ct);
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,page.GetProperty("nextCursor").ValueKind);
        using var denied=await admin.GetAsync("/api/v1/conflicts",ct);
        Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        using var missing=await read.GetAsync($"/api/v1/cases/{Guid.NewGuid()}",ct);
        Assert.Equal(HttpStatusCode.NotFound,missing.StatusCode);

        var scope=new CurrentScope(steward,tenant,"Synthetic steward","Synthetic A",["Steward"],false,FixtureAuth.Token);
        var engineerScope=new CurrentScope(engineer,tenant,"Synthetic engineer","Synthetic A",["Engineer"],false,FixtureAuth.Token);
        var policyService=new BusinessPolicyService(store);
        var policy=await policyService.ActivateSyntheticAsync(scope,0,100,"Synthetic policy",ct);
        var destination=Guid.NewGuid();
        var foreignDestination=Guid.NewGuid();
        await owner.ExecuteAsync("""
            INSERT INTO sources.system_connection(tenant_id,id,name,kind,target_namespace) VALUES
                (@tenant,@destination,'Synthetic target','LearnerSimulator','primary'),
                (@foreign,@foreignDestination,'Synthetic foreign target','LearnerSimulator','primary');
            """,new{tenant,destination,foreign,foreignDestination});
        var first=await SeedAsync(tenant,engineer,"LegacyTms","000001","Synthetic Person A"," \tSHARED@example.invalid\u00a0",1);
        var second=await SeedAsync(tenant,engineer,"LegacyLms","000002","Synthetic Person B","shared@example.invalid",1);
        var foreignRow=await SeedAsync(foreign,stewardB,"LegacyTms","000002","Foreign Person","shared@example.invalid",1);
        var cases=new ConflictCaseService(store,target);
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>cases.OpenFromSealedRowsAsync(engineerScope,destination,[first,foreignRow],ct))).StatusCode);
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>cases.OpenFromSealedRowsAsync(engineerScope,foreignDestination,[first,second],ct))).StatusCode);
        var caseId=Assert.IsType<Guid>(await cases.OpenFromSealedRowsAsync(engineerScope,destination,[first,second],ct));
        Assert.Equal(caseId,await cases.OpenFromSealedRowsAsync(engineerScope,destination,[second,first],ct));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_case"));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_generation"));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE action='conflict.opened'"));
        using var write=Client("steward"); using var other=Client("foreign");
        var route=$"/api/v1/cases/{caseId}";
        var queue=await read.GetFromJsonAsync<JsonElement>("/api/v1/conflicts?kind=learner&state=Open",ct);
        Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Empty((await read.GetFromJsonAsync<JsonElement>("/api/v1/conflicts?kind=course",ct)).GetProperty("items").EnumerateArray());
        Assert.Empty((await read.GetFromJsonAsync<JsonElement>($"/api/v1/conflicts?cursor={caseId}",ct)).GetProperty("items").EnumerateArray());
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/api/v1/conflicts",ct)).GetProperty("items").EnumerateArray());
        using(var forbiddenCase=await other.GetAsync(route,ct)) Assert.Equal(HttpStatusCode.NotFound,forbiddenCase.StatusCode);
        var initial=await Detail(write);
        Assert.Equal("similarity_requires_review",initial.ReasonCode);
        Assert.Equal("Open",initial.State);
        Assert.Equal(1L,initial.CaseVersion);
        Assert.Contains("Hold",initial.AllowedActions); Assert.Contains("KeepSeparate",initial.AllowedActions);
        Assert.Empty((await Detail(read)).AllowedActions);
        Assert.All(initial.Evidence,x=>{Assert.False(x.IsSelectable);Assert.Contains("****",x.IdentityDisplay);Assert.Equal("usr_mail",x.FieldCode);});
        var reason=new ConflictDecisionInput(initial.CaseVersion,initial.PolicyRevisionId,initial.PolicyRevision,
            initial.PolicyDigest,initial.EvidenceDigest,"Hold","Checked fictional evidence");
        await Expect(read,reason,HttpStatusCode.Forbidden);
        await Expect(other,reason,HttpStatusCode.NotFound);
        await Expect(write,reason with {Reason="  "},HttpStatusCode.BadRequest);
        await Expect(write,reason with {EvidenceDigest=new string('f',64)},HttpStatusCode.Conflict,"conflict_evidence_changed");
        await Expect(write,reason with {Action="SelectVerifiedLink",SelectedEvidenceId=initial.Evidence[0].Id},
            HttpStatusCode.Conflict,"verified_link_required");
        // Two simultaneous decisions with the identical CAS: exactly one append and a single audit event.
        var responses=await Task.WhenAll(write.PostAsJsonAsync(route+"/decisions",reason,ct),
            write.PostAsJsonAsync(route+"/decisions",reason,ct));
        try
        {
            Assert.Single(responses,r=>r.StatusCode==HttpStatusCode.OK);
            Assert.Single(responses,r=>r.StatusCode==HttpStatusCode.Conflict);
        }
        finally {foreach(var response in responses) response.Dispose();}
        var held=await Detail(write);
        Assert.Equal("Held",held.State); Assert.Equal(2L,held.CaseVersion);
        Assert.Single(held.Decisions); Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE action='conflict.decided'"));
        Assert.Null(await cases.GetCurrentResolutionAsync(scope,caseId,ct));
        // Populate legacy Hold and KeepSeparate receipts on 015a, then exercise the additive migration.
        var oldOne=await SeedAsync(tenant,engineer,"LegacyTms","000011","Synthetic Old A","historical@example.invalid",1);
        var oldTwo=await SeedAsync(tenant,engineer,"LegacyLms","000012","Synthetic Old B","historical@example.invalid",1);
        var historicalCase=Assert.IsType<Guid>(await cases.OpenFromSealedRowsAsync(engineerScope,destination,[oldOne,oldTwo],ct));
        var oldDetail=await cases.GetAsync(scope,historicalCase,ct);
        await cases.DecideAsync(scope,historicalCase,new(oldDetail.CaseVersion,oldDetail.PolicyRevisionId,oldDetail.PolicyRevision,
            oldDetail.PolicyDigest,oldDetail.EvidenceDigest,"KeepSeparate","Historical distinct learners"),ct);
        var before=await ConflictHistoryAsync();Assert.NotNull(before);
        await db.GetService<IMigrator>().MigrateAsync(ConflictMergeCandidateMigration.Id,ct);
        Assert.False(await store.ReadyAsync(ct));
        Assert.Equal(before,await ConflictHistoryAsync());
        await db.GetService<IMigrator>().MigrateAsync(ConflictMergeCandidateMigration.Id,ct);
        Assert.Equal(before,await ConflictHistoryAsync());
        Assert.NotNull(await cases.GetCurrentResolutionAsync(scope,historicalCase,ct));
        var afterUpgrade=await Detail(write);
        Assert.Equal("Held",afterUpgrade.State);Assert.Equal(held.CaseVersion,afterUpgrade.CaseVersion);
        Assert.Equal(new[]{"Hold","KeepSeparate","MergeCandidate"},afterUpgrade.AllowedActions);
        var candidate=reason with {ExpectedCaseVersion=held.CaseVersion,Action="MergeCandidate",Reason="Record possible duplicate only"};
        await Expect(read,candidate,HttpStatusCode.Forbidden);
        await Expect(other,candidate,HttpStatusCode.NotFound);
        await Expect(write,candidate with {SelectedEvidenceId=initial.Evidence[0].Id},HttpStatusCode.BadRequest);
        await Expect(write,candidate with {ExpectedCaseVersion=initial.CaseVersion},HttpStatusCode.Conflict,"conflict_case_changed");
        await Expect(write,candidate with {EvidenceDigest=new string('f',64)},HttpStatusCode.Conflict,"conflict_evidence_changed");
        var candidates=await Task.WhenAll(write.PostAsJsonAsync(route+"/decisions",candidate,ct),write.PostAsJsonAsync(route+"/decisions",candidate,ct));
        try{Assert.Single(candidates,r=>r.StatusCode==HttpStatusCode.OK);Assert.Single(candidates,r=>r.StatusCode==HttpStatusCode.Conflict);}
        finally{foreach(var response in candidates)response.Dispose();}
        var candidateHeld=await Detail(write);
        Assert.Equal("Held",candidateHeld.State);Assert.Equal(3L,candidateHeld.CaseVersion);
        var candidateReceipt=Assert.Single(candidateHeld.Decisions,x=>x.Action=="MergeCandidate");
        Assert.Equal(steward,candidateReceipt.ActorId);Assert.Equal(held.EvidenceDigest,candidateReceipt.EvidenceDigest);
        Assert.Equal(held.PolicyRevisionId,candidateReceipt.PolicyRevisionId);Assert.True(candidateReceipt.RequiresIndependentApproval);
        Assert.Null(candidateReceipt.SelectedEvidenceId);Assert.Null(await cases.GetCurrentResolutionAsync(scope,caseId,ct));
        Assert.Equal(3,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE action='conflict.decided'"));
        var separate=reason with {ExpectedCaseVersion=candidateHeld.CaseVersion,Action="KeepSeparate",Reason="Distinct canonical learner identities"};
        await Expect(write,separate,HttpStatusCode.OK);
        var resolved=await Detail(write);
        Assert.Equal("Resolved",resolved.State); Assert.Equal(4L,resolved.CaseVersion); Assert.Equal(3,resolved.Decisions.Length);
        Assert.Empty(resolved.AllowedActions); Assert.All(resolved.Decisions,r=>Assert.True(r.RequiresIndependentApproval));
        Assert.NotNull(await cases.GetCurrentResolutionAsync(scope,caseId,ct));

        // Policy change alone makes the prior receipt historic, not effective. New evaluation appends generation.
        var revised=await policyService.ActivateSyntheticAsync(scope,policy.Revision,50,"Synthetic revised policy",ct);
        Assert.True((await Detail(write)).IsStale);
        Assert.Null(await cases.GetCurrentResolutionAsync(scope,caseId,ct));
        Assert.Equal(caseId,await cases.OpenFromSealedRowsAsync(engineerScope,destination,[first,second],ct));
        var reopened=await Detail(write);
        Assert.Equal("Open",reopened.State); Assert.False(reopened.IsStale); Assert.Equal(revised.Id,reopened.PolicyRevisionId);
        Assert.Equal(5L,reopened.CaseVersion); Assert.Equal(3,reopened.Decisions.Length);
        await Expect(write,reason with {ExpectedCaseVersion=reopened.CaseVersion},HttpStatusCode.Conflict,"conflict_policy_changed");
        var changed=await SeedAsync(tenant,engineer,"LegacyLms","000002","Synthetic Person B revised","shared@example.invalid",2);
        Assert.Equal(caseId,await cases.OpenFromSealedRowsAsync(engineerScope,destination,[first,changed],ct));
        var fresh=await Detail(write);
        Assert.NotEqual(reopened.EvidenceDigest,fresh.EvidenceDigest); Assert.Equal(6L,fresh.CaseVersion);
        var freshDecision=new ConflictDecisionInput(fresh.CaseVersion,fresh.PolicyRevisionId,fresh.PolicyRevision,
            fresh.PolicyDigest,fresh.EvidenceDigest,"Hold","Reviewed fresh synthetic rows");
        await Expect(write,freshDecision with {EvidenceDigest=reopened.EvidenceDigest},HttpStatusCode.Conflict,"conflict_evidence_changed");
        // Claimed session role remains in TestServer authentication but its database grant has been revoked.
        await using(var revokeTx=await owner.BeginTransactionAsync(ct))
        {
            await owner.ExecuteAsync("UPDATE access.membership SET enabled=false WHERE tenant_id=@tenant AND actor_id=@steward",
                new{tenant,steward},revokeTx);
            var pending=write.PostAsJsonAsync(route+"/decisions",freshDecision,ct);
            var committed=false;
            try
            {
                await using var observer=new NpgsqlConnection(cs); await observer.OpenAsync(ct);
                var until=DateTime.UtcNow.AddSeconds(5);
                var blocked=false;
                while(DateTime.UtcNow<until && !pending.IsCompleted)
                {
                    blocked=await observer.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE @pid=ANY(pg_blocking_pids(pid)))",
                        new{pid=owner.ProcessID});
                    if(blocked) break;
                    await Task.Delay(50,ct);
                }
                Assert.True(blocked,"Decision must wait on concurrent current grant revocation.");
                // Tenant FK KEY SHARE must not deadlock with the decision's tenant SHARE lock.
                await owner.ExecuteAsync("""
                    INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
                    VALUES(@tenant,uuidv7(),@engineer,'member.roles_changed',@steward,'Synthetic revoke race')
                    """,new{tenant,engineer,steward},revokeTx);
                await revokeTx.CommitAsync(ct); committed=true;
                using var deniedRace=await pending.WaitAsync(TimeSpan.FromSeconds(7),ct);
                Assert.Equal(HttpStatusCode.Forbidden,deniedRace.StatusCode);
            }
            finally
            {
                if(!committed) await revokeTx.RollbackAsync(CancellationToken.None);
                if(!pending.IsCompleted) try{using var ignored=await pending.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(pending.IsCompleted){}
            }
        }
        await Expect(write,freshDecision,HttpStatusCode.Forbidden);
        await Expect(write,freshDecision with {Action="MergeCandidate"},HttpStatusCode.Forbidden);
        using(var revokedRead=await write.GetAsync(route,ct)) Assert.Equal(HttpStatusCode.Forbidden,revokedRead.StatusCode);
        Assert.Equal(4,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_resolution"));
        Assert.Equal(4,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE action='conflict.decided'"));
        Assert.Equal(4,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_generation"));
        Assert.Equal("55000",(await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("UPDATE review.conflict_resolution SET reason='Rewritten'"))).SqlState);
        Assert.Equal("55000",(await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("UPDATE review.conflict_evidence SET row_number=3"))).SqlState);
        Assert.Equal("55000",(await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("DELETE FROM review.conflict_generation"))).SqlState);
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.entity_link"));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval"));
        Assert.Equal(0,target.LookupCalls);

        // A raw app-role caller can supply real scoped sealed refs and a syntactically correct digest,
        // but unrelated source identities must not become a trusted similarity resolution.
        await owner.ExecuteAsync("UPDATE access.membership SET enabled=true WHERE tenant_id=@tenant AND actor_id=@steward",new{tenant,steward});
        var unrelatedOne=await SeedAsync(tenant,engineer,"LegacyTms","000010","Unrelated A","a@example.invalid",1);
        var unrelatedTwo=await SeedAsync(tenant,engineer,"LegacyLms","000011","Unrelated B","b@example.invalid",1);
        var forgedId=Guid.CreateVersion7(); var forgedGeneration=Guid.CreateVersion7();
        string forgedDigest;
        await using(var tx=await store.OpenAsync(tenant,ct))
        {
            var refs=new[]{(await ConflictRepository.ReadRecordAsync(tx,unrelatedOne,ct))!,
                (await ConflictRepository.ReadRecordAsync(tx,unrelatedTwo,ct))!};
            forgedDigest=ConflictRules.EvidenceDigest(refs);
            var key=ConflictRules.Key(ns,"learner","similarity_requires_review",refs);
            await tx.Connection.ExecuteAsync("""
                INSERT INTO review.conflict_case(tenant_id,id,namespace_id,target_connection_id,entity_kind,conflict_key,
                   reason_code,risk,state,version,current_generation_id) VALUES(@tenant,@forgedId,@ns,@destination,'learner',
                   @key,'similarity_requires_review','Review','Open',1,@forgedGeneration);
                INSERT INTO review.conflict_generation(tenant_id,case_id,id,opened_case_version,policy_revision_id,
                   policy_revision,policy_digest,evidence_digest,can_keep_separate,evidence_count)
                VALUES(@tenant,@forgedId,@forgedGeneration,1,@policyId,@policyRev,@policyHash,@forgedDigest,true,2);
                """,new{tenant,forgedId,ns,destination,key,forgedGeneration,policyId=revised.Id,policyRev=revised.Revision,
                    policyHash=revised.ContentHash,forgedDigest},tx.Transaction);
            foreach(var r in refs)
                await tx.Connection.ExecuteAsync("""
                    INSERT INTO review.conflict_evidence(tenant_id,case_id,generation_id,id,kind,entity_kind,source_system,
                     source_connection_id,snapshot_id,row_number,snapshot_hash,snapshot_revision,record_hash,source_version,natural_identity)
                    VALUES(@tenant,@forgedId,@forgedGeneration,@refId,'SourceRecord',@EntityKind,@SourceSystem,
                    @SourceConnectionId,@SnapshotId,@RowNumber,@SnapshotHash,@SnapshotRevision,@RecordHash,@SourceVersion,@NaturalIdentity)
                    """,new{tenant,forgedId,forgedGeneration,refId=Guid.CreateVersion7(),r.EntityKind,r.SourceSystem,r.SourceConnectionId,
                        r.SnapshotId,r.RowNumber,r.SnapshotHash,r.SnapshotRevision,r.RecordHash,r.SourceVersion,r.NaturalIdentity},tx.Transaction);
            await tx.CommitAsync(ct);
        }
        var forged=await cases.GetAsync(scope,forgedId,ct);
        Assert.True(forged.IsStale);
        Assert.Empty(forged.AllowedActions);
        var forgedCommand=new ConflictDecisionInput(1,revised.Id,revised.Revision,revised.ContentHash,forgedDigest,"KeepSeparate","Unrelated learner claim");
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>cases.DecideAsync(scope,forgedId,forgedCommand,ct))).StatusCode);
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>cases.DecideAsync(scope,forgedId,forgedCommand with {Action="MergeCandidate"},ct))).StatusCode);
        await using(var candidateTx=await store.OpenAsync(tenant,ct)){
            var invalid=await Assert.ThrowsAsync<PostgresException>(()=>candidateTx.Connection.ExecuteAsync("""
                INSERT INTO review.conflict_resolution(tenant_id,case_id,generation_id,id,actor_id,expected_case_version,case_version,action,reason)
                VALUES(@tenant,@forgedId,@forgedGeneration,@rid,@steward,1,2,'MergeCandidate','Synthetic unrelated learner claim')
                """,new{tenant,forgedId,forgedGeneration,rid=Guid.CreateVersion7(),steward},candidateTx.Transaction));
            Assert.Equal(PostgresErrorCodes.CheckViolation,invalid.SqlState);Assert.Equal("conflict_merge_candidate_invalid",invalid.MessageText);
            await candidateTx.Transaction.RollbackAsync(ct);
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.conflict_resolution WHERE tenant_id=@tenant AND case_id=@forgedId",new{tenant,forgedId}));
        await using(var tx=await store.OpenAsync(tenant,ct))
        {
            await tx.Connection.ExecuteAsync("""
                INSERT INTO review.conflict_resolution(tenant_id,case_id,generation_id,id,actor_id,expected_case_version,case_version,action,reason)
                VALUES(@tenant,@forgedId,@forgedGeneration,@rid,@steward,1,2,'KeepSeparate','Raw fabricated decision')
                """,new{tenant,forgedId,forgedGeneration,rid=Guid.CreateVersion7(),steward},tx.Transaction);
            await tx.CommitAsync(ct);
        }
        Assert.Null(await cases.GetCurrentResolutionAsync(scope,forgedId,ct));
        // Candidate-only normalization is identical across app and PostgreSQL, even for Vietnamese and whitespace.
        var viOne=await SeedAsync(tenant,engineer,"LegacyTms","000020","\u00a0Nguyễn An\t","one@example.invalid",1);
        var viTwo=await SeedAsync(tenant,engineer,"LegacyLms","000021","nguyễn an","two@example.invalid",1);
        var viUpper=await SeedAsync(tenant,engineer,"LegacyLms","000022","NGUYỄN AN","three@example.invalid",1);
        var acceptedId=Assert.IsType<Guid>(await cases.OpenFromSealedRowsAsync(engineerScope,destination,[viOne,viTwo],ct));
        var viDetail=await cases.GetAsync(scope,acceptedId,ct);
        Assert.Contains("MergeCandidate",viDetail.AllowedActions);
        var viInput=new ConflictDecisionInput(viDetail.CaseVersion,viDetail.PolicyRevisionId,viDetail.PolicyRevision,viDetail.PolicyDigest,viDetail.EvidenceDigest,"MergeCandidate","Synthetic Vietnamese evidence");
        var viHeld=await cases.DecideAsync(scope,acceptedId,viInput,ct);
        Assert.Equal("Held",viHeld.State);
        Assert.Null(await cases.GetCurrentResolutionAsync(scope,acceptedId,ct));
        var conservativeId=Assert.IsType<Guid>(await cases.OpenFromSealedRowsAsync(engineerScope,destination,[viOne,viUpper],ct));
        var conservative=await cases.GetAsync(scope,conservativeId,ct);
        Assert.Contains("Hold",conservative.AllowedActions);
        Assert.DoesNotContain("MergeCandidate",conservative.AllowedActions);
        var rejected=viInput with {ExpectedCaseVersion=conservative.CaseVersion,EvidenceDigest=conservative.EvidenceDigest};
        Assert.Equal(400,(await Assert.ThrowsAsync<ScopeException>(()=>cases.DecideAsync(scope,conservativeId,rejected,ct))).StatusCode);
        target.CurrentNamespace=Guid.NewGuid();
        var wrongNamespace=await cases.GetAsync(scope,caseId,ct);
        Assert.True(wrongNamespace.IsStale); Assert.Empty(wrongNamespace.AllowedActions);
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>cases.DecideAsync(scope,caseId,freshDecision,ct))).StatusCode);
        target.CurrentNamespace=ns;
        var before016=await ConflictHistoryAsync();Assert.NotNull(before016);
        await db.GetService<IMigrator>().MigrateAsync(BundleExecutionEvidenceMigration.Id,ct);
        Assert.False(await store.ReadyAsync(ct));
        Assert.Equal(before016,await ConflictHistoryAsync());
        await db.GetService<IMigrator>().MigrateAsync(BundleLogicalContractPinMigration.Id,ct);
        Assert.True(await store.ReadyAsync(ct));
        Assert.Equal(before016,await ConflictHistoryAsync());
        await db.GetService<IMigrator>().MigrateAsync(BundleLogicalContractPinMigration.Id,ct);
        Assert.Equal(before016,await ConflictHistoryAsync());
        Task<string?> ConflictHistoryAsync()=>owner.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT jsonb_build_object('cases',(SELECT jsonb_agg(to_jsonb(c) ORDER BY c.id) FROM review.conflict_case c WHERE tenant_id=@tenant),
                 'generations',(SELECT jsonb_agg(to_jsonb(g) ORDER BY g.case_id,g.id) FROM review.conflict_generation g WHERE tenant_id=@tenant),
                 'evidence',(SELECT jsonb_agg(to_jsonb(e) ORDER BY e.case_id,e.generation_id,e.id) FROM review.conflict_evidence e WHERE tenant_id=@tenant),
                 'receipts',(SELECT jsonb_agg(to_jsonb(r) ORDER BY r.case_id,r.id) FROM review.conflict_resolution r WHERE tenant_id=@tenant),
                 'audit',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM audit.audit_event a WHERE tenant_id=@tenant AND action LIKE 'conflict.%'))::text
            """,new{tenant},cancellationToken:ct));
        async Task<ConflictCaseDetail> Detail(HttpClient client)=>
            (await client.GetFromJsonAsync<ConflictCaseDetail>(route,ct))!;
        async Task Expect(HttpClient client,ConflictDecisionInput command,HttpStatusCode status,string? code=null)
        {
            using var response=await client.PostAsJsonAsync(route+"/decisions",command,ct);
            Assert.Equal(status,response.StatusCode);
            if(code is not null)
                Assert.Equal(code,(await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
        }
        async Task<ConflictRecordKey> SeedAsync(Guid tenantId,Guid actorId,string system,string identity,string name,string email,long sourceVersion)
        {
            var connectionId=Guid.NewGuid(); var datasetId=Guid.NewGuid(); var snapshotId=Guid.NewGuid();
            var payload=JsonSerializer.Serialize(new Dictionary<string,object>
            {
                ["emp_no"]=new{kind=4,text=identity},["legal_name"]=new{kind=4,text=name},["usr_mail"]=new{kind=4,text=email}
            },new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var hash=Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)));
            await owner.ExecuteAsync("""
                INSERT INTO sources.system_connection(tenant_id,id,name,kind,source_system,entity_kind)
                VALUES(@tenantId,@connectionId,@connectionId::text,'CsvSource',@system,'learner');
                INSERT INTO sources.dataset(tenant_id,id,connection_id,name) VALUES(@tenantId,@datasetId,@connectionId,'Synthetic data');
                INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,content_length,
                    encoding,delimiter,parser_version,requested_by)
                VALUES(@tenantId,@snapshotId,@datasetId,1,'Importing',replace(@tenantId::text,'-','')||'/snapshots/'||@snapshotId::text,
                    @hash,100,'utf-8',',',1,@actorId);
                INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats,natural_identity)
                VALUES(@tenantId,@snapshotId,2,@identity,@sourceVersion,@hash,@payload::jsonb,'{}'::jsonb,@identity);
                UPDATE sources.snapshot SET state='Sealed',sealed_at=clock_timestamp(),read_count=1,accepted_count=1,
                    checkpoint_row=2,schema_digest=@hash WHERE tenant_id=@tenantId AND id=@snapshotId;
                """,new{tenantId,actorId,system,identity,sourceVersion,connectionId,datasetId,snapshotId,payload,hash});
            return new(snapshotId,2);
        }
        HttpClient Client(string actor)
        {
            var client=factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Conflict-Fixture",actor);
            client.DefaultRequestHeaders.Add("X-CSRF-Token",FixtureAuth.Token);
            return client;
        }
    }

    private sealed class FixtureOutcomeReader(Guid tenant,Guid ns):ITargetOutcomeReader
    {
        public int LookupCalls {get;private set;}
        public Guid CurrentNamespace {get;set;}=ns;
        public Task<TargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct)
        {
            if(tenantId!=tenant || alias!="primary") throw new TargetUnavailableException("fixture_scope");
            return Task.FromResult(new TargetCapability(CurrentNamespace,"sim-learner-v1",true,86400,true,false));
        }
        public Task<TargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string identity,CancellationToken ct)
        {
            LookupCalls++;
            throw new InvalidOperationException("T03 source conflict generation never claims target lookup proof.");
        }
    }
    public sealed record Actors(Guid Tenant,Guid Foreign,Guid Steward,Guid Engineer,Guid StewardB,Guid Platform);
    public sealed class FixtureAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logs,
        UrlEncoder encoder,Actors actors) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logs,encoder)
    {
        public new const string Scheme="synthetic-conflict-test";
        public const string Token="synthetic-conflict-csrf";
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var label=Request.Headers["X-Conflict-Fixture"].ToString();
            var (id,tenant,role)=label switch
            {
                "steward"=>(actors.Steward,actors.Tenant,"Steward"),
                "engineer"=>(actors.Engineer,actors.Tenant,"Engineer"),
                "foreign"=>(actors.StewardB,actors.Foreign,"Steward"),
                "platform"=>(actors.Platform,Guid.Empty,"PlatformAdmin"),
                _=>(Guid.Empty,Guid.Empty,"")
            };
            if(id==Guid.Empty) return Task.FromResult(AuthenticateResult.NoResult());
            List<Claim> claims=[new("actor_id",id.ToString()),new(ClaimTypes.Name,label),new(ClaimTypes.Role,role),new("csrf",Token)];
            if(tenant==Guid.Empty) claims.Add(new("platform","true"));
            else claims.Add(new("tenant_id",tenant.ToString()));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme)),Scheme)));
        }
    }
}
