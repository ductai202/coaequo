using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Contracts;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using System.Security.Cryptography;
using Testcontainers.PostgreSql;

namespace Coaequo.IntegrationTests.Execution;

public sealed class EntityLinkConcurrencyTests
{
    [Fact]
    public async Task Established_link_reads_are_exact_scoped_and_unresolved_owner_or_alias_never_falls_back()
    {
        var ct=TestContext.Current.CancellationToken;
        await using var pg=new PostgreSqlBuilder("postgres:18-alpine").Build();
        await pg.StartAsync(ct);
        var cs=pg.GetConnectionString();
        await using var db=new CoaequoDbContext(new DbContextOptionsBuilder<CoaequoDbContext>().UseNpgsql(cs).Options);
        await db.Database.MigrateAsync(ct);
        await using var owner=new NpgsqlConnection(cs);
        await owner.OpenAsync(ct);

        var tenant=Guid.NewGuid(); var foreign=Guid.NewGuid(); var actor=Guid.NewGuid(); var actorB=Guid.NewGuid();
        var source=Guid.NewGuid(); var alternate=Guid.NewGuid(); var course=Guid.NewGuid();
        var nsA=Guid.NewGuid(); var nsB=Guid.NewGuid(); var nsRace=Guid.NewGuid();
        var identity=new string('A',64); var otherIdentity=new string('B',64); const string external="SHARED-001";
        var args=new {tenant,foreign,actor,actorB,source,alternate,course,identity,otherIdentity,nsA,nsB,nsRace,external};
        await owner.ExecuteAsync("""
            INSERT INTO access.tenant(id,name) VALUES(@tenant,'Synthetic links A'),(@foreign,'Synthetic links B');
            INSERT INTO access.account(id,issuer,subject,display_name)
            VALUES(@actor,'synthetic-test',@actor::text,'Steward A'),(@actorB,'synthetic-test',@actorB::text,'Steward B');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles)
            VALUES(@tenant,@actor,'Steward A',ARRAY['Steward']),(@foreign,@actorB,'Steward B',ARRAY['Steward']);
            INSERT INTO sources.system_connection(tenant_id,id,name,kind) VALUES
              (@tenant,@source,'TMS historical','CsvSource'),(@tenant,@alternate,'Alternate historical','CsvSource'),
              (@foreign,@source,'Other tenant historical','CsvSource');
            INSERT INTO sources.system_connection(tenant_id,id,name,kind,source_system,entity_kind)
            VALUES(@tenant,@course,'Typed courses','CsvSource','LegacyTms','course');
            """,args);
        var password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        await owner.ExecuteAsync($"ALTER ROLE coaequo_app LOGIN PASSWORD '{password}'");
        var appCs=new NpgsqlConnectionStringBuilder(cs){Username="coaequo_app",Password=password}.ConnectionString;
        await using var store=new Store(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string,string?>{["ConnectionStrings:App"]=appCs}).Build());

        var linkA=await SeedAppliedAsync(tenant,actor,source,nsA,"123",2,true);
        var linkB=await SeedAppliedAsync(tenant,actor,source,nsB,"123",7,true);
        var linkForeign=await SeedAppliedAsync(foreign,actorB,source,nsA,"123",9,true);

        IEntityLinkReader reader=new EntityLinkRepository(store);
        var scope=new CurrentScope(actor,tenant,"Synthetic A","Tenant A",["Steward"],false,"test");
        var scopeB=new CurrentScope(actorB,foreign,"Synthetic B","Tenant B",["Steward"],false,"test");
        EntityLinkQuery Query(Guid ns,Guid connection=default,EntityKind kind=EntityKind.Learner,string? key=null) =>
            new(ns,kind,connection==default?source:connection,external,key??identity);
        Assert.Equal(new EntityLinkRef(tenant,nsA,EntityKind.Learner,source,external,identity,"123",2,linkA.Item),
            (await reader.FindAsync(scope,Query(nsA),ct)).Link);
        Assert.Equal(linkB.Item,(await reader.FindAsync(scope,Query(nsB),ct)).Link?.ItemId);
        Assert.Equal(7L,(await reader.FindAsync(scope,Query(nsB),ct)).Link?.TargetVersion);
        Assert.Equal(9L,(await reader.FindAsync(scopeB,Query(nsA),ct)).Link?.TargetVersion);
        Assert.Equal(linkForeign.Item,(await reader.FindAsync(scopeB,Query(nsA),ct)).Link?.ItemId);
        Assert.Equal(new EntityLinkLookup(null,null),await reader.FindAsync(scopeB,Query(nsB),ct));
        Assert.Equal(new EntityLinkLookup(null,null),await reader.FindAsync(scope,Query(nsA,course,EntityKind.Course),ct));
        Assert.Equal(new EntityLinkLookup(null,"source_provenance_unverified"),await reader.FindAsync(scopeB,Query(nsA,course,EntityKind.Course),ct));
        Assert.Equal(new EntityLinkLookup(null,"entity_link_identity_conflict"),await reader.FindAsync(scope,Query(nsA,alternate),ct));
        Assert.Equal(new EntityLinkLookup(null,"entity_link_identity_conflict"),await reader.FindAsync(scope,Query(nsA,key:otherIdentity),ct));
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>reader.FindAsync(
            scope with {ActorId=actorB},Query(nsA),ct))).StatusCode);
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>reader.FindAsync(
            new CurrentScope(actor,null,"Platform","",["PlatformAdmin"],true,"test"),Query(nsA),ct))).StatusCode);

        // Same identity in another physical namespace is independent. Simultaneous aliases in one namespace cannot
        // invent a second canonical target link; exactly one unique insert wins, and the loser is held.
        var raceA=await SeedAppliedAsync(tenant,actor,source,nsRace,"123",1,false);
        var raceB=await SeedAppliedAsync(tenant,actor,alternate,nsRace,"456",1,false);
        var races=await Task.WhenAll(OfferLinkAsync(source,raceA.Item,"123"),OfferLinkAsync(alternate,raceB.Item,"456"));
        Assert.Single(races,x=>x);
        var rejectedSource=races[0]?alternate:source;
        Assert.Equal("entity_link_identity_conflict",(await reader.FindAsync(scope,Query(nsRace,rejectedSource),ct)).HoldReason);

        // A later unknown effect for this same identity retains its durable owner despite earlier applied link history.
        var effect=Guid.NewGuid(); var pending=Guid.NewGuid(); var approval=Guid.NewGuid(); var reviewer=Guid.NewGuid();
        var hash=new string('a',64); var digest=new string('d',64); var key=new string('e',64); var payload="{}"u8.ToArray();
        await owner.ExecuteAsync("""
            INSERT INTO review.approval(tenant_id,id,plan_id,requester_id,request_reason,content_hash,reviewer_id,
              decision_reason,state,expires_at,decided_at)
            VALUES(@tenant,@approval,@plan,@actor,'Synthetic prior approval',@hash,@reviewer,'Independent','Approved',
               clock_timestamp()+interval '1 hour',clock_timestamp());
            INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,
                payload,payload_digest,operation,state)
            VALUES(@tenant,@pending,@plan,3,@hash,@identity,@external,@payload,@digest,'update','Unknown');
            INSERT INTO execution.target_identity_owner(tenant_id,namespace_id,identity) VALUES(@tenant,@nsA,@identity);
            INSERT INTO execution.target_effect(tenant_id,id,namespace_id,identity,item_id,effect_key,payload_digest,operation,state,approval_id)
            VALUES(@tenant,@effect,@nsA,@identity,@pending,@key,@digest,'update','Unknown',@approval);
            UPDATE execution.target_identity_owner SET active_effect_id=@effect WHERE tenant_id=@tenant AND namespace_id=@nsA AND identity=@identity;
            UPDATE execution.migration_item SET effect_id=@effect WHERE tenant_id=@tenant AND id=@pending;
            """,new {tenant,actor,nsA,identity,external,effect,pending,approval,reviewer,hash,digest,key,payload,plan=linkA.Plan});
        Assert.Equal(new EntityLinkLookup(null,"target_identity_owner_unresolved"),await reader.FindAsync(scope,Query(nsA),ct));
        Assert.Equal(7L,(await reader.FindAsync(scope,Query(nsB),ct)).Link?.TargetVersion);

        await owner.ExecuteAsync("UPDATE access.membership SET enabled=false WHERE tenant_id=@tenant AND actor_id=@actor",args);
        Assert.Equal(403,(await Assert.ThrowsAsync<ScopeException>(()=>reader.FindAsync(scope,Query(nsB),ct))).StatusCode);

        async Task<(Guid Plan,Guid Item)> SeedAppliedAsync(Guid ownerTenant,Guid creator,Guid connection,Guid ns,string targetId,long version,bool insertLink)
        {
            var plan=Guid.NewGuid(); var item=Guid.NewGuid(); var dataset=Guid.NewGuid(); var snapshot=Guid.NewGuid();
            var mapping=Guid.NewGuid(); var target=Guid.NewGuid(); var hash=new string('a',64); var digest=new string('b',64); var payload="{}"u8.ToArray();
            await owner.ExecuteAsync("""
                INSERT INTO sources.dataset(tenant_id,id,connection_id,name) VALUES(@ownerTenant,@dataset,@connection,@name);
                INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,content_length,
                  encoding,delimiter,parser_version,schema_digest,requested_by,sealed_at)
                VALUES(@ownerTenant,@snapshot,@dataset,1,'Sealed',@objectKey,@hash,20,'utf-8',',',1,@hash,@creator,clock_timestamp());
                INSERT INTO execution.migration_plan(tenant_id,id,created_by,snapshot_id,mapping_id,mapping_version,
                  target_connection_id,target_namespace,namespace_id,target_contract,target_atomic,target_keyed,
                  target_retention_seconds,snapshot_hash,mapping_hash,policy_version,state,content_hash,total,eligible)
                VALUES(@ownerTenant,@plan,@creator,@snapshot,@mapping,2,@target,'primary',@ns,'sim-learner-v1',
                  true,true,86400,@hash,@hash,3,'Completed',@hash,1,1);
                INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,source_external_id,
                  payload,payload_digest,operation,state,target_id,target_version)
                VALUES(@ownerTenant,@item,@plan,2,@hash,@identity,@external,@payload,@digest,'create','Applied',@targetId,@version);
                INSERT INTO execution.entity_link(tenant_id,namespace_id,source_connection_id,source_external_id,
                  identity,target_id,target_version,item_id)
                SELECT @ownerTenant,@ns,@connection,@external,@identity,@targetId,@version,@item WHERE @insertLink;
                """,new {ownerTenant,creator,connection,ns,targetId,version,insertLink,plan,item,dataset,snapshot,mapping,target,
                    hash,digest,payload,identity,external,name=dataset.ToString("N"),objectKey=$"{ownerTenant:N}/snapshots/{snapshot:N}"});
            return (plan,item);
        }

        async Task<bool> OfferLinkAsync(Guid connection,Guid item,string targetId)
        {
            await using var conn=new NpgsqlConnection(appCs); await conn.OpenAsync(ct);
            await using var tx=await conn.BeginTransactionAsync(ct);
            await conn.ExecuteScalarAsync("SELECT set_config('coaequo.tenant_id',CAST(@tenant AS text),true)",args,tx);
            try
            {
                await conn.ExecuteAsync("""
                    INSERT INTO execution.entity_link(tenant_id,namespace_id,source_connection_id,source_external_id,identity,target_id,target_version,item_id)
                    VALUES(@tenant,@nsRace,@connection,@external,@identity,@targetId,1,@item)
                    """,new {tenant,nsRace,connection,external,identity,targetId,item},tx);
                await tx.CommitAsync(ct);
                return true;
            }
            catch(PostgresException ex) when(ex.SqlState==PostgresErrorCodes.UniqueViolation)
            {
                await tx.RollbackAsync(ct);
                return false;
            }
        }
    }
}
