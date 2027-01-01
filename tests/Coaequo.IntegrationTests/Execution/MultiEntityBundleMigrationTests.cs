using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Infrastructure;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Execution;

public sealed class MultiEntityBundleMigrationTests
{
    private const string Required = "20261231001100_MultiEntityBundle";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Upgrade_010_preserves_renewal_lineage_and_unresolved_owner_and_guards_V2_draft(bool latest)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();
        await postgres.StartAsync(ct);
        var cs = postgres.GetConnectionString();
        await using var db = new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(ApprovalRenewalMigration.Id, ct);
        await using var owner = new NpgsqlConnection(cs);
        await owner.OpenAsync(ct);

        var args = new
        {
            tenant = Guid.NewGuid(), foreignTenant = Guid.NewGuid(), plan = Guid.NewGuid(), bundle = Guid.NewGuid(),
            source = Guid.NewGuid(), dataset = Guid.NewGuid(), snapshot = Guid.NewGuid(), mapping = Guid.NewGuid(),
            ns = Guid.NewGuid(), target = Guid.NewGuid(), item = Guid.NewGuid(), unsent = Guid.NewGuid(),
            effect = Guid.NewGuid(), original = Guid.NewGuid(), renewal = Guid.NewGuid(),
            actor = Guid.NewGuid(), reviewer = Guid.NewGuid(), hash = new string('a', 64),
            digest = new string('b', 64), key = new string('c', 64), payload = "{\"employeeNumber\":\"0007\"}"u8.ToArray()
        };
        await owner.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@tenant,'Synthetic upgrade fixture'),(@foreignTenant,'Different tenant');
            INSERT INTO sources.system_connection(tenant_id,id,name,kind) VALUES(@tenant,@source,'Legacy learner source','CsvSource');
            INSERT INTO sources.dataset(tenant_id,id,connection_id,name) VALUES(@tenant,@dataset,@source,'Legacy dataset');
            INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,
                content_length,encoding,delimiter,parser_version,schema_digest,requested_by,sealed_at)
            VALUES(@tenant,@snapshot,@dataset,1,'Sealed',replace(@tenant::text,'-','')||'/snapshots/upgrade',
                @hash,20,'utf-8',',',1,@hash,@actor,clock_timestamp());
            INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,revision,policy_version,created_by)
            VALUES(@tenant,@mapping,'Historical learner map',@snapshot,'Published',2,3,@actor);
            INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,schema_version,policy_version,fields,actor_id,reason)
            VALUES(@tenant,@mapping,2,@hash,@snapshot,@hash,1,3,'[]'::jsonb,@actor,'Historical fixture');
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,snapshot_id,mapping_id,mapping_version,
                target_connection_id,target_namespace,namespace_id,target_contract,target_atomic,target_keyed,
                target_retention_seconds,snapshot_hash,mapping_hash,policy_version,state,content_hash,total,eligible)
            VALUES(@tenant,@plan,@actor,@snapshot,@mapping,2,@target,'primary',@ns,'sim-learner-v1',
                true,true,86400,@hash,@hash,3,'Paused',@hash,2,2);
            INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,reviewer_id,
                decision_reason,state,expires_at,decided_at)
            VALUES(@tenant,@original,@plan,@actor,'Initial scope',@hash,@reviewer,'Independent','Approved',
                clock_timestamp()-interval '1 second',clock_timestamp()-interval '10 minutes');
            INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,reviewer_id,
                decision_reason,state,expires_at,decided_at,supersedes_approval_id,remaining_pending,already_applied)
            VALUES(@tenant,@renewal,@plan,@actor,'Renewed scope',@hash,@reviewer,'Independent','Approved',
                clock_timestamp()+interval '1 hour',clock_timestamp(),@original,1,0);
            UPDATE execution.migration_plan SET approval_id=@renewal WHERE tenant_id=@tenant AND id=@plan;
            INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,
                payload,payload_digest,operation,state,sequence)
            VALUES(@tenant,@item,@plan,2,@hash,'0007','ROW-001',@payload,@digest,'create','Unknown',1),
                  (@tenant,@unsent,@plan,3,@hash,'0008','ROW-002',@payload,@digest,'create','Pending',0);
            INSERT INTO review.approval_remaining_item(tenant_id,approval_id,item_id) VALUES(@tenant,@renewal,@unsent);
            INSERT INTO execution.target_identity_owner(tenant_id,namespace_id,identity) VALUES(@tenant,@ns,'0007');
            INSERT INTO execution.target_effect(tenant_id,id,namespace_id,identity,item_id,effect_key,payload_digest,operation,state,approval_id)
            VALUES(@tenant,@effect,@ns,'0007',@item,@key,@digest,'create','Unknown',@original);
            UPDATE execution.target_identity_owner SET active_effect_id=@effect WHERE tenant_id=@tenant AND namespace_id=@ns AND identity='0007';
            UPDATE execution.migration_item SET effect_id=@effect WHERE tenant_id=@tenant AND id=@item;
            INSERT INTO execution.write_attempt(tenant_id,effect_id,number,lease_epoch,state,approval_id)
            VALUES(@tenant,@effect,1,1,'Unknown',@original);
            INSERT INTO execution.source_identity_pin(tenant_id,namespace_id,source_connection_id,source_external_id,identity,first_item_id)
            VALUES(@tenant,@ns,@source,'ROW-001','0007',@item);
            """, args);

        await using var store = new Store(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:App"] = cs }).Build());
        Assert.False(await store.ReadyAsync(ct)); // 010 alone does not provide the new schema.
        // Privileged staged V2 fixtures below deliberately exercise the historical 011 gate only.
        // The separate latest row upgrades a populated, normal V1 database all the way forward.
        string? v1After016=null;
        if (latest)
        {
            await db.GetService<IMigrator>().MigrateAsync(BundleApprovalScopeMigration.Id,ct);
            Assert.False(await store.ReadyAsync(ct)); // 015 does not contain exact request identity evidence.
            await db.GetService<IMigrator>().MigrateAsync(BundleRequestIdentityMigration.Id,ct);
            Assert.False(await store.ReadyAsync(ct)); // 015a precedes audit-only candidate schema.
            await db.GetService<IMigrator>().MigrateAsync(ConflictMergeCandidateMigration.Id,ct);
            Assert.False(await store.ReadyAsync(ct)); // 015b precedes inert execution evidence.
            var v1Before=await V1SnapshotAsync();Assert.NotNull(v1Before);
            await db.GetService<IMigrator>().MigrateAsync(BundleExecutionEvidenceMigration.Id,ct);
            Assert.Equal(v1Before,await V1SnapshotAsync());
            Assert.False(await store.ReadyAsync(ct));
            v1After016=await V1SnapshotAsync();
        }
        var migration=latest?BundleLogicalContractPinMigration.Id:MultiEntityBundleMigration.Id;
        await db.GetService<IMigrator>().MigrateAsync(migration,ct);
        await db.GetService<IMigrator>().MigrateAsync(migration,ct);
        Assert.Equal(latest,await store.ReadyAsync(ct));
        Assert.Contains(Required, await db.Database.GetAppliedMigrationsAsync(ct));

        Task<string?> V1SnapshotAsync()=>owner.ExecuteScalarAsync<string?>("""
            SELECT jsonb_build_object('plans',(SELECT jsonb_agg(to_jsonb(p)-'bundle_logical_contract' ORDER BY p.id) FROM execution.migration_plan p WHERE tenant_id=@tenant),
              'items',(SELECT jsonb_agg(to_jsonb(i) ORDER BY i.id) FROM execution.migration_item i WHERE tenant_id=@tenant),
              'approvals',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM review.approval a WHERE tenant_id=@tenant),
              'remaining',(SELECT jsonb_agg(to_jsonb(r) ORDER BY r.approval_id,r.item_id) FROM review.approval_remaining_item r WHERE tenant_id=@tenant),
              'effects',(SELECT jsonb_agg(to_jsonb(e) ORDER BY e.id) FROM execution.target_effect e WHERE tenant_id=@tenant),
              'attempts',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.effect_id,a.number) FROM execution.write_attempt a WHERE tenant_id=@tenant),
              'owners',(SELECT jsonb_agg(to_jsonb(o) ORDER BY o.namespace_id,o.entity,o.identity) FROM execution.target_identity_owner o WHERE tenant_id=@tenant),
              'pins',(SELECT jsonb_agg(to_jsonb(p) ORDER BY p.namespace_id,p.entity,p.source_connection_id,p.source_external_id) FROM execution.source_identity_pin p WHERE tenant_id=@tenant))::text
            """,args);

        var history = await owner.QuerySingleAsync<Historical>("""
            SELECT p.plan_shape AS PlanShape,p.content_hash AS ContentHash,p.approval_id AS CurrentApproval,
                a.approval_id AS AttemptApproval,e.approval_id AS EffectApproval,e.effect_key AS EffectKey,
                e.payload_digest AS PayloadDigest,i.state AS ItemState,o.active_effect_id AS ActiveEffect,i.id AS ItemId,
                k.entity AS PinEntity,coalesce(s.source_connection_id,d.connection_id) AS SourceConnectionId
            FROM execution.migration_plan p
            JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id AND i.id=@item
            JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
            JOIN execution.write_attempt a ON a.tenant_id=e.tenant_id AND a.effect_id=e.id AND a.number=1
            JOIN execution.target_identity_owner o ON o.tenant_id=e.tenant_id AND o.namespace_id=e.namespace_id
                AND o.entity=e.entity AND o.identity=e.identity
            JOIN execution.source_identity_pin k ON k.tenant_id=p.tenant_id AND k.first_item_id=i.id
            JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
            JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
            WHERE p.tenant_id=@tenant AND p.id=@plan
            """, args);
        Assert.Equal(new Historical(1, args.hash, args.renewal, args.original, args.original, args.key,
            args.digest, "Unknown", args.effect, args.item, "learner", args.source), history);
        Assert.Equal(args.unsent, await owner.ExecuteScalarAsync<Guid>(
            "SELECT item_id FROM review.approval_remaining_item WHERE tenant_id=@tenant AND approval_id=@renewal", args));

        if(latest)
        {
            Assert.Contains(DependencyScopeMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Contains(BundleApprovalScopeMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Contains(BundleRequestIdentityMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Contains(ConflictMergeCandidateMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Contains(BundleExecutionEvidenceMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Contains(BundleLogicalContractPinMigration.Id,await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Equal(v1After016,await V1SnapshotAsync());
            Assert.Null(await owner.ExecuteScalarAsync<string?>("SELECT bundle_logical_contract FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@plan",args));
            var wrongLegacy=await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("UPDATE execution.migration_plan SET bundle_logical_contract='coaequo-bundle-logical-v1' WHERE tenant_id=@tenant AND id=@plan",args));
            Assert.Equal("55000",wrongLegacy.SqlState); Assert.Equal("bundle_logical_contract_immutable",wrongLegacy.MessageText);
            Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT approval_shape FROM review.approval WHERE tenant_id=@tenant AND id=@original",args));
            Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT approval_shape FROM review.approval WHERE tenant_id=@tenant AND id=@renewal",args));
            Assert.Equal(args.hash,await owner.ExecuteScalarAsync<string>("SELECT content_hash FROM mapping.mapping_version WHERE tenant_id=@tenant AND mapping_id=@mapping AND mapping_shape=1 AND policy_version=3",args));
            Assert.Equal(3L,await owner.ExecuteScalarAsync<long>("SELECT policy_version FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@plan AND plan_shape=1",args));
            return;
        }

        // A V2 draft is deliberately invisible to the V1 engine and cannot be admitted yet.
        await owner.ExecuteAsync("""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,plan_shape,target_connection_id,
                target_namespace,namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,policy_version)
            VALUES(@tenant,@bundle,@actor,2,@target,'primary',@ns,'sim-multi-v2',true,true,86400,4)
            """, args);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync(
            "UPDATE execution.migration_plan SET state='Scheduled' WHERE tenant_id=@tenant AND id=@bundle", args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
        var fakeLegacy = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync(
            "UPDATE execution.migration_plan SET snapshot_id=@snapshot WHERE tenant_id=@tenant AND id=@bundle", args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, fakeLegacy.SqlState);

        // Matching an immutable version record alone must not admit a draft/stale/policy-mismatched definition.
        foreach (var invalid in new[]
        {
            (State: "Draft", Revision: 2L, DefinitionPolicy: 4, VersionPolicy: 4),
            (State: "Published", Revision: 3L, DefinitionPolicy: 4, VersionPolicy: 4),
            (State: "Published", Revision: 2L, DefinitionPolicy: 5, VersionPolicy: 4),
            (State: "Published", Revision: 2L, DefinitionPolicy: 5, VersionPolicy: 5)
        })
        {
            var problem = await Assert.ThrowsAsync<PostgresException>(() => SeedMemberAsync(
                "LegacyTms", "course", invalid.State, invalid.Revision, invalid.DefinitionPolicy, invalid.VersionPolicy));
            Assert.Equal(PostgresErrorCodes.CheckViolation, problem.SqlState);
            Assert.Equal("bundle_input_provenance_invalid", problem.MessageText);
        }

        // A detached approval could otherwise enter the V1 approval queue for this V2 draft.
        await using (var approvalTx = await owner.BeginTransactionAsync(ct))
        {
            await owner.ExecuteAsync("SET LOCAL ROLE coaequo_app", transaction: approvalTx);
            await owner.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)", args, approvalTx);
            var orphan = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync("""
                INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,state,expires_at)
                VALUES(@tenant,@id,@bundle,@actor,'Synthetic detached V2 approval',@hash,'Pending',clock_timestamp()+interval '1 hour')
                """, new { args.tenant, args.bundle, args.actor, args.hash, id = Guid.NewGuid() }, approvalTx));
            Assert.Equal(PostgresErrorCodes.CheckViolation, orphan.SqlState);
            Assert.Equal("v2_approval_not_enabled", orphan.MessageText);
            await approvalTx.RollbackAsync(ct);
        }
        Assert.Equal(0, await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.approval WHERE tenant_id=@tenant AND plan_id=@bundle", args));

        var course = await SeedMemberAsync("LegacyTms", "course");
        var learner = await SeedMemberAsync("LegacyLms", "learner");
        var evidence = await SeedMemberAsync("TargetExport", "course");
        await InsertItemAsync(course, course.Snapshot);
        await InsertItemAsync(learner, learner.Snapshot); // both sources use local row 2 / SHARED-001

        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => InsertItemAsync(course, course.Snapshot));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var foreignMember = await Assert.ThrowsAsync<PostgresException>(() => InsertItemAsync(course, learner.Snapshot));
        Assert.Equal(PostgresErrorCodes.CheckViolation, foreignMember.SqlState);
        var evidenceWrite = await Assert.ThrowsAsync<PostgresException>(() => InsertItemAsync(evidence, evidence.Snapshot));
        Assert.Equal(PostgresErrorCodes.CheckViolation, evidenceWrite.SqlState);
        var mutateManifest = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync("""
            UPDATE execution.plan_input_member SET snapshot_hash=@hash WHERE tenant_id=@tenant AND plan_id=@bundle
            """, args));
        Assert.Equal("55000", mutateManifest.SqlState);
        var attemptFromDraft = await Assert.ThrowsAsync<PostgresException>(() => owner.ExecuteAsync("""
            UPDATE execution.migration_item SET state='Pending' WHERE tenant_id=@tenant AND plan_id=@bundle
            """, args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, attemptFromDraft.SqlState);

        await using var tx = await owner.BeginTransactionAsync(ct);
        await owner.ExecuteAsync("SET LOCAL ROLE coaequo_app", transaction: tx);
        await owner.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)", args, tx);
        Assert.Equal(3, await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.plan_input_member", transaction: tx));
        await owner.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@foreignTenant AS text),true)", args, tx);
        Assert.Equal(0, await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.plan_input_member", transaction: tx));
        await tx.RollbackAsync(ct);

        async Task<Member> SeedMemberAsync(string system, string entity, string mappingState = "Published",
            long definitionRevision = 2, int definitionPolicy = 4, int versionPolicy = 4)
        {
            var source = Guid.NewGuid();
            var dataset = Guid.NewGuid();
            var snapshot = Guid.NewGuid();
            var member = Guid.NewGuid();
            var evidenceOnly = system == "TargetExport";
            var label = system + " " + entity + " " + source.ToString("N");
            Guid? mapping = evidenceOnly ? null : Guid.NewGuid();
            long? mappingVersion = evidenceOnly ? null : 2;
            string? mappingHash = evidenceOnly ? null : args.hash;
            await owner.ExecuteAsync("""
                INSERT INTO sources.system_connection(tenant_id,id,name,kind,source_system,entity_kind)
                VALUES(@tenant,@source,@label,'CsvSource',@system,@entity);
                INSERT INTO sources.dataset(tenant_id,id,connection_id,name) VALUES(@tenant,@dataset,@source,@label);
                INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,
                    content_length,encoding,delimiter,parser_version,schema_digest,requested_by,sealed_at)
                VALUES(@tenant,@snapshot,@dataset,1,'Sealed',@objectKey,@hash,20,'utf-8',',',1,@hash,@actor,clock_timestamp());
                INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats)
                VALUES(@tenant,@snapshot,2,'SHARED-001',1,@hash,'{}','{}');
                INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,revision,policy_version,created_by)
                SELECT @tenant,@mapping,@label,@snapshot,@mappingState,@definitionRevision,@definitionPolicy,@actor
                WHERE CAST(@mapping AS uuid) IS NOT NULL;
                INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,
                    schema_version,policy_version,fields,actor_id,reason)
                SELECT @tenant,@mapping,2,@hash,@snapshot,@hash,1,@versionPolicy,'[]'::jsonb,@actor,'Synthetic fixture'
                   WHERE CAST(@mapping AS uuid) IS NOT NULL;
                INSERT INTO execution.plan_input_member(tenant_id,plan_id,id,source_connection_id,source_system,entity,
                    snapshot_id,snapshot_hash,snapshot_revision,schema_version,schema_digest,projection_revision,input_role,
                    mapping_id,mapping_version,mapping_hash)
                VALUES(@tenant,@bundle,@member,@source,@system,@entity,@snapshot,@hash,1,1,@hash,'typed-csv-v1',
                    @inputRole,@mapping,@mappingVersion,@mappingHash);
                """, new
                {
                    args.tenant, args.bundle, args.actor, args.hash, system, entity, source, dataset, snapshot,
                    label, member, mapping, mappingVersion, mappingHash, mappingState, definitionRevision,
                    definitionPolicy, versionPolicy,
                    objectKey = $"{args.tenant:N}/snapshots/{snapshot:N}",
                    inputRole = evidenceOnly ? "target_evidence" : "write_input"
                });
            return new(member, snapshot, entity);
        }

        Task<int> InsertItemAsync(Member member, Guid sourceSnapshot) => owner.ExecuteAsync("""
            INSERT INTO execution.migration_item(tenant_id,id,plan_id,plan_shape,entity,input_member_id,source_snapshot_id,
                source_row,source_hash,source_external_id,operation,state)
            VALUES(@tenant,@id,@bundle,2,@entity,@memberId,@sourceSnapshot,2,@hash,'SHARED-001','create','Candidate')
            """, new { args.tenant, args.bundle, args.hash, id = Guid.NewGuid(), member.Entity, memberId = member.Id, sourceSnapshot });
    }

    private sealed record Member(Guid Id, Guid Snapshot, string Entity);

    private sealed record Historical(int PlanShape, string ContentHash, Guid CurrentApproval, Guid AttemptApproval,
        Guid EffectApproval, string EffectKey, string PayloadDigest, string ItemState, Guid ActiveEffect, Guid ItemId,
        string PinEntity, Guid SourceConnectionId);
}
