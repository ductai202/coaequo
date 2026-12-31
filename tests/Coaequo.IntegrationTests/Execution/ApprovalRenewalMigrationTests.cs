using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Execution;

public sealed class ApprovalRenewalMigrationTests
{
    [Fact]
    public async Task Upgrade_009_to_010_fails_closed_for_ambiguous_provenance_and_preserves_valid_history()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var postgres=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await postgres.StartAsync(ct);
        var connectionString=postgres.GetConnectionString();
        async Task Migrate(string revision)
        {
            await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>()
                .UseNpgsql(connectionString).Options);
            await db.GetService<IMigrator>().MigrateAsync(revision,ct);
        }
        await Migrate(WorkIndexesMigration.Id);
        var tenant=Guid.NewGuid();
        var plan=Guid.NewGuid();
        var item=Guid.NewGuid();
        var effect=Guid.NewGuid();
        var approval=Guid.NewGuid();
        var requester=Guid.NewGuid();
        var reviewer=Guid.NewGuid();
        var ns=Guid.NewGuid();
        var hash=new string('a',64);
        var digest=new string('b',64);
        var key=new string('c',64);
        var payload=System.Text.Encoding.UTF8.GetBytes("""{"employeeNumber":"MIGRATION-010","legalName":"Synthetic"}""");
        await using var owner=new NpgsqlConnection(connectionString);
        await owner.OpenAsync(ct);
        // Old schema's only approval pointer was immutable. Seed one historical,
        // already-applied effect using the 009 schema, before any new columns exist.
        await owner.ExecuteAsync("""
          INSERT INTO access.tenant(id,name) VALUES(@tenant,'Approval forward migration fixture');
          INSERT INTO execution.migration_plan(tenant_id,id,created_by,snapshot_id,mapping_id,mapping_version,target_connection_id,
              target_namespace,namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,
              snapshot_hash,mapping_hash,policy_version,state,content_hash,total,eligible)
          VALUES(@tenant,@plan,@requester,@snapshot,@mapping,2,@connection,'primary',@ns,'sim-learner-v1',
              true,true,86400,@hash,@hash,3,'Paused',@hash,1,1);
          INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,reviewer_id,
              decision_reason,state,expires_at,decided_at)
          VALUES(@tenant,@approval,@plan,@requester,'Original',@hash,@reviewer,'Independent','Approved',
              clock_timestamp()-interval '1 second',clock_timestamp()-interval '2 minutes');
          UPDATE execution.migration_plan SET approval_id=@approval WHERE tenant_id=@tenant AND id=@plan;
          INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,payload,
              payload_digest,operation,state,sequence,target_id,target_version)
          VALUES(@tenant,@item,@plan,2,@hash,'MIGRATION-010','MIGRATION-010',@payload,@digest,'create','Applied',1,'synthetic-target',1);
          INSERT INTO execution.target_identity_owner(tenant_id,namespace_id,identity) VALUES(@tenant,@ns,'MIGRATION-010');
          INSERT INTO execution.target_effect(tenant_id,id,namespace_id,identity,item_id,effect_key,payload_digest,operation,state,created_at)
          VALUES(@tenant,@effect,@ns,'MIGRATION-010',@item,@key,@digest,'create','Applied',clock_timestamp()-interval '1 minute');
          UPDATE execution.migration_item SET effect_id=@effect WHERE tenant_id=@tenant AND id=@item;
          INSERT INTO execution.write_attempt(tenant_id,effect_id,number,lease_epoch,state,happened_at)
          VALUES(@tenant,@effect,1,1,'Applied',clock_timestamp()-interval '1 minute');
          -- Simulate corrupt historical evidence: cannot assign an approval decided
          -- after this attempt. The migration must fail as a single transaction.
          INSERT INTO execution.write_attempt(tenant_id,effect_id,number,lease_epoch,state,happened_at)
          VALUES(@tenant,@effect,2,2,'Unknown',clock_timestamp()-interval '10 minutes');
          """,new{tenant,plan,item,effect,approval,requester,reviewer,ns,hash,digest,key,payload,
              snapshot=Guid.NewGuid(),mapping=Guid.NewGuid(),connection=Guid.NewGuid()});

        var failure=await Assert.ThrowsAsync<PostgresException>(()=>Migrate(ApprovalRenewalMigration.Id));
        Assert.Equal(PostgresErrorCodes.NotNullViolation,failure.SqlState);
        Assert.False(await owner.ExecuteScalarAsync<bool>("""
            SELECT EXISTS(SELECT 1 FROM public."__EFMigrationsHistory" WHERE "MigrationId"=@revision)
            """,new{revision=ApprovalRenewalMigration.Id}));
        // Only the deliberately corrupt fixture is removed, never a real ledger.
        await owner.ExecuteAsync("DELETE FROM execution.write_attempt WHERE tenant_id=@tenant AND effect_id=@effect AND number=2",new{tenant,effect});
        await Migrate(ApprovalRenewalMigration.Id);
        var original=await owner.QuerySingleAsync<Historical>("""
            SELECT e.approval_id AS EffectApproval,a.approval_id AS AttemptApproval,e.state AS EffectState,a.state AS AttemptState,
                   p.approval_id AS PlanApproval,r.state AS ApprovalState
              FROM execution.target_effect e JOIN execution.write_attempt a ON a.tenant_id=e.tenant_id AND a.effect_id=e.id
              JOIN execution.migration_item i ON i.tenant_id=e.tenant_id AND i.id=e.item_id
              JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id
              JOIN review.approval r ON r.tenant_id=p.tenant_id AND r.id=p.approval_id
            WHERE e.tenant_id=@tenant AND e.id=@effect AND a.number=1
            """,new{tenant,effect});
        Assert.Equal(new Historical(approval,approval,"Applied","Applied",approval,"Approved"),original);
    }

    private sealed record Historical(Guid EffectApproval,Guid AttemptApproval,string EffectState,string AttemptState,Guid PlanApproval,string ApprovalState);
}
