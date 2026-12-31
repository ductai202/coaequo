using System.Security.Cryptography;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Dapper;

namespace Coaequo.Modules.Execution.Application;

public sealed partial class PlanService(Store store,ISnapshotReader snapshots,IPublishedMappingReader mappings,
    SourcesService sources,ITargetOutcomeReader target)
{
    public async Task<PlanView> CreateAsync(CurrentScope scope,PlanCreate input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var tenant=scope.TenantId!.Value;
        var (snapshot,mapping)=await InputsAsync(tenant,input.SnapshotId,input.MappingId,input.MappingVersion,ct);
        if(snapshot.AcceptedRows>150000) throw new ScopeException("plan_row_cap_exceeded",429);
        var connection=await sources.FindConnectionAsync(tenant,input.TargetConnectionId,ct);
        if (connection is null || connection.Kind!="LearnerSimulator" || connection.TargetNamespace is not { } alias)
        {
            throw new ScopeException("target_connection_invalid",409);
        }
        var capability=await target.GetCapabilityAsync(tenant,alias,ct);
        var id=Guid.CreateVersion7();
        await using var tx=await store.OpenAsync(tenant,ct);
        await PlanQueries.AssertTenantActiveAsync(tx,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,snapshot_id,mapping_id,mapping_version,
                target_connection_id,target_namespace,namespace_id,target_contract,target_atomic,target_keyed,
                target_retention_seconds,snapshot_hash,mapping_hash,policy_version,rejected)
            VALUES (@tenant,@id,@actor,@snapshotId,@mappingId,@mappingVersion,@targetConnectionId,@alias,
                @canonicalNamespaceId,@identityContractRevision,@atomicPreconditions,@supportsIdempotency,
                @idempotencyRetentionSeconds,@snapshotHash,@mappingHash,@policyVersion,@rejectedRows)
            """,new {tenant,id,actor=scope.ActorId,input.SnapshotId,input.MappingId,input.MappingVersion,input.TargetConnectionId,alias,
                capability.CanonicalNamespaceId,capability.IdentityContractRevision,capability.AtomicPreconditions,
                capability.SupportsIdempotency,capability.IdempotencyRetentionSeconds,
                snapshotHash=snapshot.Sha256,mappingHash=mapping.Hash,mapping.PolicyVersion,snapshot.RejectedRows},ct));
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"plan.created",id,null,ct);
        var row=await PlanQueries.GetAsync(tx,id,ct);
        await tx.CommitAsync(ct);
        return row.ToView(scope);
    }

    public async Task<IReadOnlyList<PlanView>> ListAsync(CurrentScope scope,Guid? cursor,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        var rows=(await tx.Connection.QueryAsync<PlanRow>(PlanQueries.Sql(tx,"SELECT "+PlanQueries.Columns+" "+"""
             FROM execution.migration_plan WHERE tenant_id=@tenant AND plan_shape=1 AND (@cursor::uuid IS NULL OR id<@cursor)
             ORDER BY id DESC LIMIT 101
             """,new {tenant=tx.TenantId,cursor},ct))).AsList();
        var result=new List<PlanView>(rows.Count);
        foreach(var row in rows) result.Add(await PlanQueries.ViewAsync(tx,row,scope,ct));
        return result;
    }

    public async Task<PlanView> GetAsync(CurrentScope scope,Guid id,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        return await PlanQueries.ViewAsync(tx,await PlanQueries.GetAsync(tx,id,ct),scope,ct);
    }

    public async Task<PlanView> ValidateAsync(CurrentScope scope,Guid id,long expectedVersion,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var tenant=scope.TenantId!.Value;
        PlanRow plan;
        var pin=Guid.CreateVersion7();
        await using(var tx=await store.OpenAsync(tenant,ct))
        {
            plan=await PlanQueries.GetAsync(tx,id,ct,true);
            if (plan.Version!=expectedVersion || plan.State is not ("Draft" or "Validating"))
            {
                throw new ScopeException("plan_changed_or_not_editable",409);
            }
            var updates=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE execution.migration_plan SET state='Validating',version=version+1,updated_at=clock_timestamp(),validation_token=@pin
                WHERE tenant_id=@tenant AND id=@id
                  AND (state='Draft' OR (state='Validating' AND updated_at<clock_timestamp()-interval '2 hours'))
                """,new {tenant,id,pin},ct));
            if (updates!=1) throw new ScopeException("validation_in_progress",409);
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,
                "DELETE FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id",new {tenant,id},ct));
            await tx.CommitAsync(ct);
        }
        try
        {
            var (snapshot,mapping)=await InputsAsync(tenant,plan.SnapshotId,plan.MappingId,plan.MappingVersion,ct);
            var capability=await target.GetCapabilityAsync(tenant,plan.TargetNamespace,ct);
            if (snapshot.Sha256!=plan.SnapshotHash || mapping.Hash!=plan.MappingHash || mapping.PolicyVersion!=plan.PolicyVersion || !Matches(plan,capability))
            {
                throw new ScopeException("validation_scope_changed",409);
            }

            var selection=await ChildRowsAsync(tenant,plan,ct);
            long processed=0;
            for (var cursor=new SourceReadCursor(tenant,snapshot.Id);;)
            {
                var page=await snapshots.ReadPageAsync(cursor,500,ct);
                if (page.Count==0) break;
                cursor=cursor with {AfterRow=page[^1].RowNumber};
                IReadOnlyList<SourceRecordRef> rows=selection is null?page:page.Where(r=>selection.Contains(r.RowNumber)).ToArray();
                if (rows.Count==0) continue;
                var items=new ValidatedItem[rows.Count];
                await Parallel.ForEachAsync(Enumerable.Range(0,rows.Count),
                    new ParallelOptions{MaxDegreeOfParallelism=8,CancellationToken=ct},
                    async (i,token)=>items[i]=await BuildItemAsync(plan,mapping,rows[i],tenant,token));
                await IngestPageAsync(tenant,id,pin,items,ct);
                processed+=rows.Count;
                if (selection is not null && processed==selection.Count) break;
            }
            if (processed!=(selection?.Count??snapshot.AcceptedRows)) throw new ScopeException("unaccounted_source_rows",409);
            return await FinalizeAsync(scope,plan,snapshot,pin,ct);
        }
        catch
        {
            await ResetAsync(tenant,id,pin);
            throw;
        }
    }

    private async Task<PlanView> FinalizeAsync(CurrentScope scope,PlanRow plan,SealedSnapshot snapshot,Guid pin,CancellationToken ct)
    {
        var tenant=scope.TenantId!.Value; var id=plan.Id;
        await using var tx=await store.OpenAsync(tenant,ct);
        await AssertPinAsync(tx,id,pin,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            WITH dup AS (
               SELECT identity,count(DISTINCT source_hash) AS versions,min(source_row) AS first
               FROM execution.migration_item
               WHERE tenant_id=@tenant AND plan_id=@id AND identity IS NOT NULL GROUP BY identity HAVING count(*)>1
            )
            UPDATE execution.migration_item i
            SET state=CASE WHEN d.versions=1 AND i.source_row<>d.first THEN 'Duplicate'
                           WHEN d.versions>1 THEN 'Held' ELSE i.state END,
                reason=CASE WHEN d.versions=1 AND i.source_row<>d.first THEN 'duplicate_exact'
                            WHEN d.versions>1 THEN 'duplicate_conflicting_identity' ELSE i.reason END
            FROM dup d WHERE i.tenant_id=@tenant AND i.plan_id=@id AND i.identity=d.identity
            """,new {tenant,id},ct));
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            WITH conflicting AS (
               SELECT source_external_id FROM execution.migration_item
               WHERE tenant_id=@tenant AND plan_id=@id AND source_external_id IS NOT NULL
               GROUP BY source_external_id HAVING count(DISTINCT identity)>1
            )
            UPDATE execution.migration_item i SET state='Held',reason='source_identity_maps_to_multiple_targets'
            FROM conflicting c WHERE i.tenant_id=@tenant AND i.plan_id=@id AND i.source_external_id=c.source_external_id
            """,new {tenant,id},ct));
        var counts=await tx.Connection.QuerySingleAsync<ValidationCounts>(PlanQueries.Sql(tx,"""
            SELECT count(*) AS Total,count(*) FILTER (WHERE state='Pending') AS Eligible,
                   count(*) FILTER(WHERE state='Held') AS Held,count(*) FILTER (WHERE state='Unchanged') AS Unchanged,
                   count(*) FILTER(WHERE state='Duplicate') AS Duplicate
            FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id
            """,new {tenant,id},ct));
        if (counts.Total!=counts.Eligible+counts.Held+counts.Unchanged+counts.Duplicate)
        {
            throw new ScopeException("unaccounted_plan_items",409);
        }

        var hash=await HashAsync(tx,plan,snapshot,counts,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan SET state='Validated',version=version+1,updated_at=clock_timestamp(),
                content_hash=@hash,total=@total,eligible=@eligible,held=@held,unchanged=@unchanged,duplicate=@duplicate,validation_token=NULL
            WHERE tenant_id=@tenant AND id=@id AND validation_token=@pin
            """,new {tenant,id,pin,hash,counts.Total,counts.Eligible,counts.Held,counts.Unchanged,counts.Duplicate},ct));
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"plan.validated",id,null,ct);
        var after=await PlanQueries.GetAsync(tx,id,ct);
        await tx.CommitAsync(ct);
        return after.ToView(scope);
    }

    private async Task ResetAsync(Guid tenant,Guid id,Guid pin)
    {
        using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await using var tx=await store.OpenAsync(tenant,cleanup.Token);
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE execution.migration_plan SET state='Draft',version=version+1,validation_token=NULL
                WHERE tenant_id=@tenant AND id=@id AND state='Validating' AND validation_token=@pin
                """,new {tenant,id,pin},cleanup.Token));
            await tx.CommitAsync(cleanup.Token);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            // Durable pin may only be reclaimed at its configured expiry.
        }
    }

    private static async Task AssertPinAsync(ScopedTransaction tx,Guid id,Guid pin,CancellationToken ct)
    {
        var current=await tx.Connection.ExecuteScalarAsync<Guid?>(PlanQueries.Sql(tx,"""
            SELECT validation_token FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@id AND state='Validating' FOR UPDATE
            """,new {tenant=tx.TenantId,id},ct));
        if (current!=pin) throw new ScopeException("validation_owner_changed",409);
    }

    private async Task IngestPageAsync(Guid tenant,Guid id,Guid pin,ValidatedItem[] items,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(tenant,ct);
        await AssertPinAsync(tx,id,pin,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
           INSERT INTO execution.migration_item(tenant_id,id,plan_id,source_row,source_hash,identity,payload,payload_digest,
               operation,expected_version,state,reason,target_id,target_version,source_external_id)
           SELECT @tenant,q.id,@id,q.source_row,q.source_hash,q.identity,q.payload,q.payload_digest,q.operation,
                  q.expected_version,q.state,q.reason,q.target_id,q.target_version,q.source_external_id
           FROM unnest(@ids::uuid[],@rs::bigint[],@hs::text[],@ks::text[],@bytes::bytea[],@ds::text[],@os::text[],
                       @vs::bigint[],@ss::text[],@qs::text[],@ts::text[],@tvs::bigint[],@externalIds::text[])
             AS q(id,source_row,source_hash,identity,payload,payload_digest,operation,expected_version,state,reason,target_id,target_version,source_external_id)
           """,new { tenant,id,ids=items.Select(_=>Guid.CreateVersion7()).ToArray(),
              rs=items.Select(x=>x.SourceRow).ToArray(),hs=items.Select(x=>x.SourceHash).ToArray(),
              ks=items.Select(x=>x.Identity).ToArray(),bytes=items.Select(x=>x.Payload).ToArray(),
              ds=items.Select(x=>x.Digest).ToArray(),os=items.Select(x=>x.Operation).ToArray(),
              vs=items.Select(x=>x.ExpectedVersion).ToArray(),ss=items.Select(x=>x.State).ToArray(),
              qs=items.Select(x=>x.Reason).ToArray(),ts=items.Select(x=>x.TargetId).ToArray(),
              tvs=items.Select(x=>x.TargetVersion).ToArray(),externalIds=items.Select(x=>x.SourceExternalId).ToArray()},ct));
        await tx.CommitAsync(ct);
    }

    private async Task<(SealedSnapshot,MappingVersion)> InputsAsync(Guid tenant,Guid snapshotId,Guid mappingId,long mappingVersion,CancellationToken ct)
    {
        var snapshot=await snapshots.FindSealedAsync(tenant,snapshotId,ct)
            ?? throw new ScopeException("sealed_snapshot_required",409);
        if (snapshot.IsTyped)
            throw new ScopeException("typed_snapshot_requires_v2",409);
        var mapping=await mappings.FindPublishedAsync(tenant,mappingId,mappingVersion,ct)
            ?? throw new ScopeException("published_mapping_required",409);
        if (mapping.SnapshotId!=snapshotId || mapping.SnapshotHash!=snapshot.Sha256 || mapping.SchemaVersion!=snapshot.SchemaVersion)
        {
            throw new ScopeException("snapshot_mapping_mismatch",409);
        }
        return (snapshot,mapping);
    }

    internal static bool Matches(PlanRow row,TargetCapability c) =>
        row.NamespaceId==c.CanonicalNamespaceId && row.TargetContract==c.IdentityContractRevision
        && row.TargetAtomic==c.AtomicPreconditions && row.TargetKeyed==c.SupportsIdempotency
        && row.TargetRetentionSeconds==c.IdempotencyRetentionSeconds;

    private static async Task<string> HashAsync(ScopedTransaction tx,PlanRow plan,SealedSnapshot snapshot,
        ValidationCounts counts,CancellationToken ct)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Format="coaequo-plan-v1",Tenant=tx.TenantId,plan.Id,plan.ParentPlanId,plan.TargetConnectionId,plan.NamespaceId,plan.TargetContract,
            plan.TargetAtomic,plan.TargetKeyed,plan.TargetRetentionSeconds,plan.SnapshotId,snapshot.Sha256,snapshot.Version,
            snapshot.SchemaVersion,plan.MappingId,plan.MappingVersion,plan.MappingHash,plan.PolicyVersion,counts,snapshot.RejectedRows
        }));
        long after=0;
        while (true)
        {
            var page=(await tx.Connection.QueryAsync<ManifestItem>(PlanQueries.Sql(tx,"""
                SELECT source_row AS SourceRow,source_hash AS SourceHash,identity,payload_digest AS Digest,operation,
                       expected_version AS ExpectedVersion,state,reason,target_id AS TargetId,source_external_id AS SourceExternalId
                FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id AND source_row>@after
                ORDER BY source_row LIMIT 500
                """,new {tenant=tx.TenantId,id=plan.Id,after},ct))).AsList();
            if (page.Count==0) break;
            foreach (var item in page)
            {
                hash.AppendData("\n"u8);
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(item));
            }
            after=page[^1].SourceRow;
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private sealed record ValidationCounts(long Total,long Eligible,long Held,long Unchanged,long Duplicate);
    private sealed record ManifestItem(long SourceRow,string SourceHash,string? Identity,string? Digest,string Operation,
        long? ExpectedVersion,string State,string? Reason,string? TargetId,string? SourceExternalId);
    private sealed record ValidatedItem(long SourceRow,string SourceHash,string? Identity,byte[]? Payload,string? Digest,
        string Operation,long? ExpectedVersion,string State,string? Reason,string? TargetId,long? TargetVersion,string? SourceExternalId=null);
}
