using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Review.Application;
using System.Security.Cryptography;
using System.Text;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Review;

public sealed class PolicyRevisionTests
{
    [Fact]
    public async Task Upgrade_011_policy_activation_is_scoped_current_atomic_and_immutable()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var pg=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await pg.StartAsync(ct);
        var cs=pg.GetConnectionString();
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(MultiEntityBundleMigration.Id,ct);
        await using var owner=new NpgsqlConnection(cs);
        await owner.OpenAsync(ct);
        await using var readiness=new Store(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?> {["ConnectionStrings:App"]=cs}).Build());
        Assert.False(await readiness.ReadyAsync(ct));
        await db.Database.MigrateAsync(ct);
        Assert.True(await readiness.ReadyAsync(ct));
        Assert.Contains("20261231001200_BusinessPolicy",await db.Database.GetAppliedMigrationsAsync(ct));

        var tenant=Guid.NewGuid(); var foreign=Guid.NewGuid(); var actor=Guid.NewGuid(); var engineer=Guid.NewGuid(); var actorB=Guid.NewGuid();
        var args=new {tenant,foreign,actor,engineer,actorB};
        await owner.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@tenant,'Synthetic policy A'),(@foreign,'Synthetic policy B');
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@actor,'synthetic-test',@actor::text,'Steward A'),(@engineer,'synthetic-test',@engineer::text,'Engineer A'),
                (@actorB,'synthetic-test',@actorB::text,'Steward B');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenant,@actor,'Steward A',ARRAY['Steward']),(@tenant,@engineer,'Engineer A',ARRAY['Engineer']),
                (@foreign,@actorB,'Steward B',ARRAY['Steward']);
            """,args);

        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await owner.ExecuteAsync($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}'");
        var appCs=new NpgsqlConnectionStringBuilder(cs){Username="coaequo_app",Password=password}.ConnectionString;
        await using var store=new Store(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?>{["ConnectionStrings:App"]=appCs}).Build());
        var service=new BusinessPolicyService(store);
        var scope=new CurrentScope(actor,tenant,"Synthetic Steward","Policy A",["Steward"],false,"test");
        var scopeB=new CurrentScope(actorB,foreign,"Synthetic Steward B","Policy B",["Steward"],false,"test");
        Assert.Null(await service.GetCurrentAsync(scope,ct));
        Assert.Null(await service.GetCurrentAsync(scopeB,ct));
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>service.GetCurrentAsync(
            new CurrentScope(actor,null,"Synthetic Platform","",["PlatformAdmin"],true,"test"),ct))).StatusCode);
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>service.ActivateSyntheticAsync(
            scope with { ActorId=engineer },0,100,"Claimed role without current grant",ct))).StatusCode);
        Assert.Equal(400,(await Assert.ThrowsAsync<ScopeException>(()=>service.ActivateSyntheticAsync(
            scope,0,0,"Invalid threshold",ct))).StatusCode);
        await using(var tx=await owner.BeginTransactionAsync(ct))
        {
            await owner.ExecuteAsync("SET LOCAL ROLE coaequo_app",transaction:tx);
            await owner.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)",args,tx);
            var rawWrite=await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("""
                INSERT INTO review.business_policy_current(tenant_id,revision,revision_id) VALUES(@tenant,1,@actor)
                """,args,tx));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,rawWrite.SqlState);
            await tx.RollbackAsync(ct);
        }

        Assert.Null(await ActivateAsync(tenant,foreign,actorB,0,100));
        Assert.Null(await ActivateAsync(tenant,tenant,engineer,0,100));
        Assert.Null(await ActivateAsync(tenant,tenant,actorB,0,100));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.business_policy_revision"));

        var races=await Task.WhenAll(ActivateAsync(tenant,tenant,actor,0,100),ActivateAsync(tenant,tenant,actor,0,200));
        Assert.Single(races.OfType<long>());
        Assert.Equal(1L,Assert.Single(races.OfType<long>()));
        Assert.Equal(1L,await owner.ExecuteScalarAsync<long>("SELECT revision FROM review.business_policy_current WHERE tenant_id=@tenant",args));
        Assert.Null(await ActivateAsync(tenant,tenant,actor,0,300));
        Assert.Equal(2L,await ActivateAsync(tenant,tenant,actor,1,50));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.business_policy_revision WHERE tenant_id=@tenant",args));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE tenant_id=@tenant AND action='business_policy.activated'",args));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("SELECT count(DISTINCT content_hash)::int FROM review.business_policy_revision WHERE tenant_id=@tenant",args));

        var mutate=await Assert.ThrowsAsync<PostgresException>(()=>owner.ExecuteAsync("""
            UPDATE review.business_policy_revision SET record_threshold=51 WHERE tenant_id=@tenant AND revision=2
            """,args));
        Assert.Equal("55000",mutate.SqlState);
        await using(var tx=await owner.BeginTransactionAsync(ct))
        {
            await owner.ExecuteAsync("SET LOCAL ROLE coaequo_app",transaction:tx);
            await owner.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@foreign AS text),true)",args,tx);
            Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.business_policy_revision",transaction:tx));
            Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.business_policy_current",transaction:tx));
            await tx.RollbackAsync(ct);
        }
        Assert.Null(await service.GetCurrentAsync(scopeB,ct));
        Assert.Equal(409,(await Assert.ThrowsAsync<ScopeException>(()=>service.ActivateSyntheticAsync(
            scope,1,30,"Stale revision",ct))).StatusCode);
        var third=await service.ActivateSyntheticAsync(scope,2,25,"Synthetic threshold revision",ct);
        Assert.Equal(3L,third.Revision);
        Assert.Equal(25,third.RecordThreshold);
        Assert.Equal("synthetic-br-v1",third.PolicyContract);
        var expectedHash=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"coaequo-business-policy-v1\n{tenant:D}\n3\nsynthetic-br-v1\n25\n")));
        Assert.Equal(expectedHash,third.Pin.Digest);
        Assert.Equal(third,await service.GetCurrentAsync(scope,ct));
        Assert.Equal(3,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE tenant_id=@tenant AND action='business_policy.activated'",args));

        await owner.ExecuteAsync("UPDATE access.membership SET enabled=false WHERE tenant_id=@tenant AND actor_id=@actor",args);
        Assert.Null(await ActivateAsync(tenant,tenant,actor,3,10));
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>service.ActivateSyntheticAsync(
            scope,3,10,"Revoked stewardship",ct))).StatusCode);
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>service.GetCurrentAsync(scope,ct))).StatusCode);
        Assert.Equal(3L,await owner.ExecuteScalarAsync<long>("SELECT revision FROM review.business_policy_current WHERE tenant_id=@tenant",args));

        async Task<long?> ActivateAsync(Guid scope,Guid requestedTenant,Guid requestActor,long expected,int threshold)
        {
            await using var conn=new NpgsqlConnection(cs); await conn.OpenAsync(ct);
            await using var tx=await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync("SET LOCAL ROLE coaequo_app",transaction:tx);
            await conn.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@scope AS text),true)",new {scope},tx);
            var revision=await conn.ExecuteScalarAsync<long?>("""
                SELECT review.activate_synthetic_policy(@requestedTenant,@requestActor,@expected,@id,@threshold,'Synthetic policy test')
                """,new {requestedTenant,requestActor,expected,id=Guid.CreateVersion7(),threshold},tx);
            await tx.CommitAsync(ct);
            return revision;
        }
    }
    [Fact]
    public async Task Activation_and_role_revocation_with_audit_do_not_deadlock()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var pg=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await pg.StartAsync(ct);
        var cs=pg.GetConnectionString();
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        await db.Database.MigrateAsync(ct);
        await using var owner=new NpgsqlConnection(cs);
        await owner.OpenAsync(ct);
        var tenant=Guid.NewGuid(); var actor=Guid.NewGuid(); var admin=Guid.NewGuid();
        var args=new {tenant,actor,admin};
        await owner.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@tenant,'Synthetic role race');
            INSERT INTO access.account(id,issuer,subject,display_name) VALUES
                (@actor,'synthetic-lock',@actor::text,'Steward'),(@admin,'synthetic-lock',@admin::text,'Tenant Admin');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles) VALUES
                (@tenant,@actor,'Steward',ARRAY['Steward']),(@tenant,@admin,'Tenant Admin',ARRAY['TenantAdmin']);
            """,args);
        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await owner.ExecuteAsync($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}'");
        var appCs=new NpgsqlConnectionStringBuilder(cs){Username="coaequo_app",Password=password,CommandTimeout=10}.ConnectionString;
        await using var revoke=new NpgsqlConnection(appCs); await revoke.OpenAsync(ct);
        await using var activate=new NpgsqlConnection(appCs); await activate.OpenAsync(ct);
        var revokePid=revoke.ProcessID; var activatePid=activate.ProcessID;

        // Same transaction order as WorkspaceEndpoints: first membership UPDATE, then audit tenant FK.
        // Activation has to wait on that membership row without obstructing the audit's tenant KEY SHARE.
        await using(var revokeTx=await BeginScopedAsync(revoke))
        await using(var activateTx=await BeginScopedAsync(activate))
        {
            Assert.Equal(1,await RevokeAsync(revokeTx));
            var activation=ActivateAsync(activateTx);
            var revokeCommitted=false;
            try
            {
                await WaitBlockedByAsync(activatePid,revokePid);
                await AuditRoleChangeAsync(revokeTx);
                await revokeTx.CommitAsync(ct);
                revokeCommitted=true;
                Assert.Null(await activation.WaitAsync(TimeSpan.FromSeconds(7),ct));
                await activateTx.CommitAsync(ct);
            }
            finally
            {
                // Release the blocker before disposing or waiting on a command still in flight on failure.
                if(!revokeCommitted) await revokeTx.RollbackAsync(CancellationToken.None);
                try{await activation.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(activation.IsCompleted){ /* original assertion retained */ }
            }
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM review.business_policy_revision WHERE tenant_id=@tenant",args));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE tenant_id=@tenant AND action='member.roles_changed'",args));

        // Reverse order: activation holds current grant locks through its immutable revision/audit commit.
        await owner.ExecuteAsync("UPDATE access.membership SET enabled=true WHERE tenant_id=@tenant AND actor_id=@actor",args);
        await using(var activateTx=await BeginScopedAsync(activate))
        await using(var revokeTx=await BeginScopedAsync(revoke))
        {
            Assert.Equal(1L,await ActivateAsync(activateTx));
            var revocation=RevokeAsync(revokeTx);
            var activationCommitted=false;
            try
            {
                await WaitBlockedByAsync(revokePid,activatePid);
                await activateTx.CommitAsync(ct);
                activationCommitted=true;
                Assert.Equal(1,await revocation.WaitAsync(TimeSpan.FromSeconds(7),ct));
                await AuditRoleChangeAsync(revokeTx);
                await revokeTx.CommitAsync(ct);
            }
            finally
            {
                if(!activationCommitted) await activateTx.RollbackAsync(CancellationToken.None);
                try{await revocation.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(revocation.IsCompleted){ /* original assertion retained */ }
            }
        }
        Assert.Equal(1L,await owner.ExecuteScalarAsync<long>("SELECT revision FROM review.business_policy_current WHERE tenant_id=@tenant",args));
        Assert.Equal(1,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE tenant_id=@tenant AND action='business_policy.activated'",args));
        Assert.Equal(2,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM audit.audit_event WHERE tenant_id=@tenant AND action='member.roles_changed'",args));

        async Task<NpgsqlTransaction> BeginScopedAsync(NpgsqlConnection conn)
        {
            var tx=await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync("SET LOCAL lock_timeout='5s'",transaction:tx);
            await conn.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)",args,tx);
            return tx;
        }
        Task<int> RevokeAsync(NpgsqlTransaction tx)=>revoke.ExecuteAsync("""
            UPDATE access.membership SET enabled=false,version=version+1 WHERE tenant_id=@tenant AND actor_id=@actor
              AND access.actor_has_role(@tenant,@admin,'TenantAdmin')
            """,args,tx);
        Task<int> AuditRoleChangeAsync(NpgsqlTransaction tx)=>revoke.ExecuteAsync("""
            INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
            VALUES(@tenant,@id,@admin,'member.roles_changed',@actor,'Synthetic revocation race')
            """,new {tenant,actor,admin,id=Guid.CreateVersion7()},tx);
        Task<long?> ActivateAsync(NpgsqlTransaction tx)=>activate.ExecuteScalarAsync<long?>("""
            SELECT review.activate_synthetic_policy(@tenant,@actor,0,@id,100,'Synthetic activation race')
            """,new {tenant,actor,id=Guid.CreateVersion7()},tx);
        async Task WaitBlockedByAsync(int waiter,int blocker)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            while(!await owner.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT @blocker=ANY(pg_blocking_pids(@waiter))",new {blocker,waiter},cancellationToken:timeout.Token)))
                await Task.Delay(20,timeout.Token);
        }
    }
}
