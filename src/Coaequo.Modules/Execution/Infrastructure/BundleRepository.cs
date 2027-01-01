using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Execution.Infrastructure;

internal static class BundleRepository
{
    internal static CommandDefinition Sql(ScopedTransaction tx,string sql,object? args,CancellationToken ct)=>new(sql,args,tx.Transaction,cancellationToken:ct);
    private const string HeaderColumns="""
        id,created_by AS CreatedBy,created_at AS CreatedAt,target_connection_id AS TargetConnectionId,target_namespace AS Alias,
        namespace_id AS NamespaceId,target_contract AS LearnerContract,target_atomic AS LearnerAtomic,target_keyed AS LearnerKeyed,
        target_retention_seconds AS LearnerRetention,typed_contract AS TypedContract,typed_atomic AS TypedAtomic,
        typed_parent_atomic AS AtomicParentPreconditions,typed_keyed AS TypedKeyed,typed_retention_seconds AS TypedRetention,
        typed_writable_kinds AS TypedKindsRaw,business_policy_revision_id AS PolicyRevisionId,business_policy_revision AS PolicyRevision,
        business_policy_digest AS PolicyDigest,bundle_member_count AS MemberCount,bundle_manifest_hash AS ManifestHash,
        state,version,validation_token AS ValidationToken,validation_actor_id AS ValidationActorId,content_hash AS ContentHash,
        total,eligible,held,blocked,unchanged,duplicate,rejected,approval_id AS ApprovalId,parent_plan_id AS ParentPlanId
        """;
    private const string MemberColumns="""
        id,snapshot_id AS SnapshotId,source_connection_id AS SourceConnectionId,dataset_id AS DatasetId,source_system AS SourceSystem,
        entity AS EntityKind,input_role AS InputRole,snapshot_hash AS SnapshotHash,snapshot_revision AS SnapshotRevision,
        schema_version AS SchemaVersion,schema_digest AS SchemaDigest,parser_version AS ParserVersion,
        projection_revision AS ProjectionRevision,mapping_id AS MappingId,mapping_version AS MappingVersion,mapping_hash AS MappingHash,
        accepted_rows AS Accepted,rejected_rows AS Rejected,content_bytes AS ContentBytes
        """;
    internal static async Task<BundleHeader> GetAsync(ScopedTransaction tx,Guid id,bool lockRow,CancellationToken ct)=>
        await tx.Connection.QuerySingleOrDefaultAsync<BundleHeader>(Sql(tx,"SELECT "+HeaderColumns+"""
         FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@id AND plan_shape=2
        """+(lockRow?" FOR UPDATE":""),new{tenant=tx.TenantId,id},ct))??throw new ScopeException("bundle_plan_not_found",404);
    internal static async Task<BundleHeader[]> ListAsync(ScopedTransaction tx,Guid? cursor,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleHeader>(Sql(tx,"SELECT "+HeaderColumns+"""
         FROM execution.migration_plan WHERE tenant_id=@tenant AND plan_shape=2 AND (@cursor::uuid IS NULL OR id<@cursor)
         ORDER BY id DESC LIMIT 101
        """,new{tenant=tx.TenantId,cursor},ct))).ToArray();
    internal static async Task<BundleHeader[]> GetManyAsync(ScopedTransaction tx,Guid[] ids,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleHeader>(Sql(tx,"SELECT "+HeaderColumns+"""
         FROM execution.migration_plan WHERE tenant_id=@tenant AND plan_shape=2 AND id=ANY(@ids)
        """,new{tenant=tx.TenantId,ids},ct))).ToArray();
    internal static async Task<HashSet<Guid>> CurrentInputPlanIdsAsync(ScopedTransaction tx,Guid[] ids,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<Guid>(Sql(tx,"""
            SELECT id FROM execution.migration_plan WHERE tenant_id=@tenant AND plan_shape=2 AND id=ANY(@ids)
              AND execution.bundle_inputs_current_014(@tenant,id)
            """,new{tenant=tx.TenantId,ids},ct))).ToHashSet();
    internal static async Task<BundleMember[]> MembersAsync(ScopedTransaction tx,Guid id,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleMember>(Sql(tx,"SELECT "+MemberColumns+"""
         FROM execution.plan_input_member WHERE tenant_id=@tenant AND plan_id=@id ORDER BY id
        """,new{tenant=tx.TenantId,id},ct))).ToArray();
    internal sealed record Totals(int MemberCount,long RowCount,long ByteCount);
    internal static Task<Totals> CountInputsAsync(ScopedTransaction tx,Guid[] snapshots,CancellationToken ct)=>
        tx.Connection.QuerySingleAsync<Totals>(Sql(tx,"""
            SELECT count(*)::int AS MemberCount,coalesce(sum(read_count),0)::bigint AS RowCount,
                coalesce(sum(content_length),0)::bigint AS ByteCount
            FROM sources.snapshot WHERE tenant_id=@tenant AND id=ANY(@snapshots) AND state='Sealed' AND source_system IS NOT NULL
            """,new{tenant=tx.TenantId,snapshots},ct));
    internal static async Task<string> AliasAsync(ScopedTransaction tx,Guid targetConnectionId,CancellationToken ct)=>
        await tx.Connection.ExecuteScalarAsync<string?>(Sql(tx,"""
            SELECT target_namespace FROM sources.system_connection WHERE tenant_id=@tenant AND id=@targetConnectionId AND kind='LearnerSimulator'
            """,new{tenant=tx.TenantId,targetConnectionId},ct))??throw new ScopeException("bundle_input_invalid",409);
    internal static Task<long> ContentBytesAsync(ScopedTransaction tx,Guid snapshotId,CancellationToken ct)=>
        tx.Connection.ExecuteScalarAsync<long>(Sql(tx,"SELECT content_length FROM sources.snapshot WHERE tenant_id=@tenant AND id=@snapshotId",
            new{tenant=tx.TenantId,snapshotId},ct));
    internal static Task<bool> InputsCurrentAsync(ScopedTransaction tx,Guid id,CancellationToken ct)=>
        tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,"SELECT execution.bundle_inputs_current_014(@tenant,@id)",new{tenant=tx.TenantId,id},ct));
    internal static async Task<BundleItemView[]> ItemsAsync(ScopedTransaction tx,Guid id,string? kind,string? state,Guid? cursor,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleItemView>(Sql(tx,"""
            SELECT i.id,i.input_member_id AS MemberId,i.source_row AS SourceRow,i.entity AS EntityKind,i.state,i.operation,
              i.reason AS ReasonCode,x.logical_digest AS LogicalDigest,i.bundle_conflict_case_id AS CaseId,
              i.bundle_conflict_case_version AS CaseVersion,i.expected_version AS ExpectedTargetVersion,i.duplicate_of_item_id AS DuplicateOfItemId
            FROM execution.migration_item i LEFT JOIN execution.bundle_item_intent x
              ON x.tenant_id=i.tenant_id AND x.plan_id=i.plan_id AND x.item_id=i.id
            WHERE i.tenant_id=@tenant AND i.plan_id=@id AND i.plan_shape=2
             AND (@kind::text IS NULL OR i.entity=@kind) AND (@state::text IS NULL OR i.state=@state)
             AND (@cursor::uuid IS NULL OR i.id<@cursor) ORDER BY i.id DESC LIMIT 101
            """,new{tenant=tx.TenantId,id,kind,state,cursor},ct))).ToArray();
    internal static async Task<BundleDependencyView[]> DependenciesAsync(ScopedTransaction tx,Guid id,Guid? cursor,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleDependencyView>(Sql(tx,"""
            SELECT id,child_item_id AS ChildItemId,parent_kind AS ParentKind,parent_item_id AS ParentItemId,
              reference_type AS ReferenceType,state,reason_code AS ReasonCode,NULL::bigint AS TargetVersion
            FROM execution.plan_dependency WHERE tenant_id=@tenant AND plan_id=@id AND (@cursor::uuid IS NULL OR id<@cursor)
            ORDER BY id DESC LIMIT 101
            """,new{tenant=tx.TenantId,id,cursor},ct))).ToArray();
    internal static async Task<BundleImpact[]> ImpactAsync(ScopedTransaction tx,Guid id,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleImpact>(Sql(tx,"""
            WITH kinds AS (SELECT DISTINCT entity FROM execution.plan_input_member WHERE tenant_id=@tenant AND plan_id=@id AND input_role='write_input')
            SELECT k.entity AS EntityKind,
             count(i.id) FILTER(WHERE i.state='Pending' AND i.operation='create') AS Create,
             count(i.id) FILTER(WHERE i.state='Pending' AND i.operation='update') AS Update,
             count(i.id) FILTER(WHERE i.state='Unchanged') AS Unchanged,count(i.id) FILTER(WHERE i.state='Held') AS Held,
             count(i.id) FILTER(WHERE i.state='Blocked') AS Blocked,count(i.id) FILTER(WHERE i.state='Duplicate') AS Duplicate,
             (SELECT coalesce(sum(m.rejected_rows),0)::bigint FROM execution.plan_input_member m WHERE m.tenant_id=@tenant
                AND m.plan_id=@id AND m.entity=k.entity AND m.input_role='write_input') AS Rejected,count(i.id) AS Total
            FROM kinds k LEFT JOIN execution.migration_item i ON i.tenant_id=@tenant AND i.plan_id=@id AND i.entity=k.entity
            GROUP BY k.entity ORDER BY k.entity
            """,new{tenant=tx.TenantId,id},ct))).ToArray();
    internal static async Task InsertAsync(ScopedTransaction tx,BundleHeader h,BundleMember[] members,CancellationToken ct)
    {
        await tx.Connection.ExecuteAsync(Sql(tx,"""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,plan_shape,parent_plan_id,target_connection_id,target_namespace,
             namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,typed_contract,typed_atomic,
             typed_parent_atomic,typed_keyed,typed_retention_seconds,typed_writable_kinds,business_policy_revision_id,
             business_policy_revision,business_policy_digest,bundle_member_count,bundle_manifest_hash)
            VALUES(@tenant,@Id,@CreatedBy,2,@ParentPlanId,@TargetConnectionId,@Alias,@NamespaceId,@LearnerContract,@LearnerAtomic,@LearnerKeyed,@LearnerRetention,
             @TypedContract,@TypedAtomic,@AtomicParentPreconditions,@TypedKeyed,@TypedRetention,@TypedKinds,
             @PolicyRevisionId,@PolicyRevision,@PolicyDigest,@MemberCount,@ManifestHash)
            """,Args(h,tx.TenantId),ct));
        foreach(var m in members)
            await tx.Connection.ExecuteAsync(Sql(tx,"""
                INSERT INTO execution.plan_input_member(tenant_id,plan_id,id,source_connection_id,dataset_id,source_system,entity,
                  snapshot_id,snapshot_hash,snapshot_revision,schema_version,schema_digest,parser_version,projection_revision,input_role,
                  mapping_id,mapping_version,mapping_hash,accepted_rows,rejected_rows,content_bytes)
                VALUES(@tenant,@planId,@Id,@SourceConnectionId,@DatasetId,@SourceSystem,@EntityKind,@SnapshotId,@SnapshotHash,
                  @SnapshotRevision,@SchemaVersion,@SchemaDigest,@ParserVersion,@ProjectionRevision,@InputRole,@MappingId,@MappingVersion,@MappingHash,
                  @Accepted,@Rejected,@ContentBytes)
                """,new{tenant=tx.TenantId,planId=h.Id,m.Id,m.SourceConnectionId,m.DatasetId,m.SourceSystem,m.EntityKind,m.SnapshotId,m.SnapshotHash,
                    m.SnapshotRevision,m.SchemaVersion,m.SchemaDigest,m.ParserVersion,m.ProjectionRevision,m.InputRole,m.MappingId,m.MappingVersion,m.MappingHash,
                    m.Accepted,m.Rejected,m.ContentBytes},ct));
    }
    private static DynamicParameters Args(BundleHeader h,Guid tenant){var p=new DynamicParameters(h);p.Add("tenant",tenant);p.Add("TypedKinds",h.TypedKinds);return p;}
    private sealed record VerifiedItem(Guid Id,string Entity,Guid Member,Guid Snapshot,long SourceRow,string Hash,string? External,
        string? Identity,string Operation,long? ExpectedVersion,string State,string? Reason,Guid? Duplicate,Guid? CaseId,long? CaseVersion,bool LogicalOnly);
    private sealed record VerifiedIntent(Guid ItemId,string Entity,string Contract,string Digest);
    private sealed record VerifiedEvidence(Guid ItemId,string ItemEntity,Guid MemberId,Guid SnapshotId,string Entity,long RowNumber,string RecordHash,string Purpose);
    private sealed record VerifiedResolution(Guid ItemId,string Entity,Guid CaseId,Guid GenerationId,Guid ReceiptId,long CaseVersion,
        Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string EvidenceDigest);

    // Compare independently recomputed canonical bytes AND normalized persisted children. A self-hashed
    // manifest is an integrity checksum only; it cannot establish trusted mapping or graph semantics.
    internal static async Task<bool> VerifyPersistedAsync(ScopedTransaction tx,BundleHeader h,BundleMember[] members,
        LogicalBundleItem[] items,byte[] bytes,CancellationToken ct)
    {
        var tenant=tx.TenantId;var id=h.Id;
        var digest=BundleHash.Digest(bytes);
        var expectedRejected=h.ParentPlanId.HasValue?0L:members.Where(m=>m.InputRole=="write_input").Sum(m=>m.Rejected);
        if(h.ContentHash!=digest || h.Total!=items.LongLength || h.Eligible!=items.Count(x=>x.State=="Pending") ||
           h.Held!=items.Count(x=>x.State=="Held") || h.Blocked!=items.Count(x=>x.State=="Blocked") ||
           h.Unchanged!=items.Count(x=>x.State=="Unchanged") || h.Duplicate!=items.Count(x=>x.State=="Duplicate") ||
           h.Rejected!=expectedRejected)return false;
        if(!await tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM execution.bundle_plan_manifest WHERE tenant_id=@tenant AND plan_id=@id
                AND plan_shape=2 AND contract=@contract AND digest=@digest AND canonical_bytes=@bytes)
            """,new{tenant,id,contract=BundleHash.Contract,digest,bytes},ct)))return false;
        var expectedItems=items.Select(i=>new VerifiedItem(i.Id,i.Member.EntityKind,i.Member.Id,i.Member.SnapshotId,
            i.Row.RowNumber,i.Row.Hash,i.Row.ExternalId,i.Row.NaturalIdentity,i.Operation,i.ExpectedVersion,i.State,i.Reason,
            i.DuplicateOf,i.CaseId,i.CaseVersion,true)).ToArray();
        var actualItems=await tx.Connection.QueryAsync<VerifiedItem>(Sql(tx,"""
            SELECT id,entity,input_member_id AS Member,source_snapshot_id AS Snapshot,source_row AS SourceRow,source_hash AS Hash,
                source_external_id AS External,identity,operation,expected_version AS ExpectedVersion,state,reason,
                duplicate_of_item_id AS Duplicate,bundle_conflict_case_id AS CaseId,bundle_conflict_case_version AS CaseVersion,
                (plan_shape=2 AND payload IS NULL AND payload_digest IS NULL AND effect_id IS NULL AND sequence=0 AND lease_epoch=0
                 AND lease_until IS NULL AND retry_not_before IS NULL AND target_id IS NULL AND target_version IS NULL) AS LogicalOnly
            FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id LIMIT @limit
            """,new{tenant,id,limit=expectedItems.Length+1},ct));
        if(!Exact(expectedItems,actualItems))return false;
        var expectedIntents=items.Where(i=>i.LogicalBytes is not null).Select(i=>new VerifiedIntent(i.Id,i.Member.EntityKind,
            "coaequo-logical-intent-v1",i.LogicalDigest!)).ToArray();
        var actualIntents=await tx.Connection.QueryAsync<VerifiedIntent>(Sql(tx,"""
            SELECT item_id AS ItemId,entity,contract,logical_digest AS Digest FROM execution.bundle_item_intent
            WHERE tenant_id=@tenant AND plan_id=@id LIMIT @limit
            """,new{tenant,id,limit=expectedIntents.Length+1},ct));
        if(!Exact(expectedIntents,actualIntents))return false;
        foreach(var intent in items.Where(i=>i.LogicalBytes is not null))
        {
            if(!await tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,"""
                SELECT EXISTS(SELECT 1 FROM execution.bundle_item_intent WHERE tenant_id=@tenant AND plan_id=@id
                    AND item_id=@item AND plan_shape=2 AND logical_bytes=@logicalBytes)
                """,new{tenant,id,item=intent.Id,logicalBytes=intent.LogicalBytes},ct)))return false;
        }
        var expectedDependencies=items.SelectMany(i=>i.Dependencies).ToArray();
        var actualDependencies=await tx.Connection.QueryAsync<Dependency>(Sql(tx,"""
            SELECT id,child_item_id AS ChildItemId,parent_kind AS ParentKind,parent_identity AS ParentIdentity,
                parent_item_id AS ParentItemId,reference_type AS ReferenceType,state,reason_code AS ReasonCode
            FROM execution.plan_dependency WHERE tenant_id=@tenant AND plan_id=@id LIMIT @limit
            """,new{tenant,id,limit=expectedDependencies.Length+1},ct));
        if(!Exact(expectedDependencies,actualDependencies))return false;
        var expectedEvidence=items.SelectMany(i=>i.Evidence.DistinctBy(e=>(e.Member.Id,e.Row.RowNumber,e.Purpose))
            .Select(e=>new VerifiedEvidence(i.Id,i.Member.EntityKind,e.Member.Id,e.Member.SnapshotId,e.Member.EntityKind,
                e.Row.RowNumber,e.Row.Hash,e.Purpose))).ToArray();
        var actualEvidence=await tx.Connection.QueryAsync<VerifiedEvidence>(Sql(tx,"""
            SELECT item_id AS ItemId,item_entity AS ItemEntity,member_id AS MemberId,snapshot_id AS SnapshotId,entity,
                row_number AS RowNumber,record_hash AS RecordHash,purpose FROM execution.bundle_item_evidence
            WHERE tenant_id=@tenant AND plan_id=@id LIMIT @limit
            """,new{tenant,id,limit=expectedEvidence.Length+1},ct));
        if(!Exact(expectedEvidence,actualEvidence))return false;
        var expectedResolutions=items.Where(i=>i.Resolution is not null).Select(i=>
        {
            var p=i.Resolution!;
            return new VerifiedResolution(i.Id,i.Member.EntityKind,p.CaseId,p.GenerationId,p.Receipt.Id,p.CaseVersion,
                p.Receipt.PolicyRevisionId,p.Receipt.PolicyRevision,p.Receipt.PolicyDigest,p.Receipt.EvidenceDigest);
        }).ToArray();
        var actualResolutions=await tx.Connection.QueryAsync<VerifiedResolution>(Sql(tx,"""
            SELECT item_id AS ItemId,entity,case_id AS CaseId,generation_id AS GenerationId,receipt_id AS ReceiptId,case_version AS CaseVersion,
                policy_revision_id AS PolicyRevisionId,policy_revision AS PolicyRevision,policy_digest AS PolicyDigest,evidence_digest AS EvidenceDigest
            FROM execution.bundle_item_resolution WHERE tenant_id=@tenant AND plan_id=@id LIMIT @limit
            """,new{tenant,id,limit=expectedResolutions.Length+1},ct));
        return Exact(expectedResolutions,actualResolutions);
    }
    private static bool Exact<T>(T[] expected,IEnumerable<T> actual)
    {
        var rows=actual.ToArray();
        return expected.Length==rows.Length&&expected.ToHashSet().SetEquals(rows);
    }
    internal static async Task WriteValidationAsync(ScopedTransaction tx,BundleHeader h,BundleMember[] members,LogicalBundleItem[] items,byte[] bytes,CancellationToken ct)
    {
        // Representatives precede duplicates, all child/parent item rows precede dependency inserts.
        foreach(var i in items.OrderBy(i=>i.DuplicateOf.HasValue))
            await tx.Connection.ExecuteAsync(Sql(tx,"""
                INSERT INTO execution.migration_item(tenant_id,id,plan_id,plan_shape,entity,input_member_id,source_snapshot_id,source_row,source_hash,
                  source_external_id,identity,operation,expected_version,state,reason,duplicate_of_item_id,bundle_conflict_case_id,bundle_conflict_case_version)
                VALUES(@tenant,@id,@plan,2,@entity,@member,@snapshot,@row,@hash,@external,@identity,@operation,@expected,@state,@reason,@duplicate,@caseId,@caseVersion)
                """,new{tenant=tx.TenantId,id=i.Id,plan=h.Id,entity=i.Member.EntityKind,member=i.Member.Id,snapshot=i.Member.SnapshotId,
                    row=i.Row.RowNumber,hash=i.Row.Hash,external=i.Row.ExternalId,identity=i.Row.NaturalIdentity,operation=i.Operation,
                    expected=i.ExpectedVersion,state=i.State,reason=i.Reason,duplicate=i.DuplicateOf,caseId=i.CaseId,caseVersion=i.CaseVersion},ct));
        foreach(var i in items)
        {
            if(i.LogicalBytes is not null)
                await tx.Connection.ExecuteAsync(Sql(tx,"""
                    INSERT INTO execution.bundle_item_intent(tenant_id,plan_id,item_id,entity,contract,logical_bytes,logical_digest)
                    VALUES(@tenant,@plan,@item,@entity,'coaequo-logical-intent-v1',@bytes,@digest)
                    """,new{tenant=tx.TenantId,plan=h.Id,item=i.Id,entity=i.Member.EntityKind,bytes=i.LogicalBytes,digest=i.LogicalDigest},ct));
            foreach(var d in i.Dependencies)
                await tx.Connection.ExecuteAsync(Sql(tx,"""
                    INSERT INTO execution.plan_dependency(tenant_id,plan_id,id,child_item_id,parent_kind,parent_identity,parent_item_id,reference_type,state,reason_code)
                    VALUES(@tenant,@plan,@Id,@ChildItemId,@ParentKind,@ParentIdentity,@ParentItemId,@ReferenceType,@State,@ReasonCode)
                    """,new{tenant=tx.TenantId,plan=h.Id,d.Id,d.ChildItemId,d.ParentKind,d.ParentIdentity,d.ParentItemId,d.ReferenceType,d.State,d.ReasonCode},ct));
            foreach(var e in i.Evidence.DistinctBy(x=>(x.Member.Id,x.Row.RowNumber,x.Purpose)))
                await tx.Connection.ExecuteAsync(Sql(tx,"""
                    INSERT INTO execution.bundle_item_evidence(tenant_id,plan_id,item_id,item_entity,member_id,snapshot_id,entity,row_number,record_hash,purpose)
                    VALUES(@tenant,@plan,@item,@itemEntity,@member,@snapshot,@entity,@row,@hash,@purpose)
                    """,new{tenant=tx.TenantId,plan=h.Id,item=i.Id,itemEntity=i.Member.EntityKind,member=e.Member.Id,snapshot=e.Member.SnapshotId,
                        entity=e.Member.EntityKind,row=e.Row.RowNumber,hash=e.Row.Hash,purpose=e.Purpose},ct));
            if(i.Resolution is { } p)
                await tx.Connection.ExecuteAsync(Sql(tx,"""
                    INSERT INTO execution.bundle_item_resolution(tenant_id,plan_id,item_id,entity,case_id,generation_id,receipt_id,case_version,
                      policy_revision_id,policy_revision,policy_digest,evidence_digest)
                    VALUES(@tenant,@plan,@item,@entity,@CaseId,@GenerationId,@receiptId,@CaseVersion,@PolicyRevisionId,@PolicyRevision,@PolicyDigest,@EvidenceDigest)
                    """,new{tenant=tx.TenantId,plan=h.Id,item=i.Id,entity=i.Member.EntityKind,p.CaseId,p.GenerationId,receiptId=p.Receipt.Id,p.CaseVersion,
                        p.Receipt.PolicyRevisionId,p.Receipt.PolicyRevision,p.Receipt.PolicyDigest,p.Receipt.EvidenceDigest},ct));
        }
        var digest=BundleHash.Digest(bytes);
        await tx.Connection.ExecuteAsync(Sql(tx,"""
            INSERT INTO execution.bundle_plan_manifest(tenant_id,plan_id,contract,canonical_bytes,digest)
            VALUES(@tenant,@id,@contract,@bytes,@digest)
            """,new{tenant=tx.TenantId,id=h.Id,contract=BundleHash.Contract,bytes,digest},ct));
        var rejectedCount=h.ParentPlanId.HasValue?0L:members.Where(m=>m.InputRole=="write_input").Sum(m=>m.Rejected);
        var updated=await tx.Connection.ExecuteAsync(Sql(tx,"""
            UPDATE execution.migration_plan SET state='Validated',version=version+1,validation_token=NULL,validation_actor_id=NULL,
              content_hash=@digest,total=@total,eligible=@eligible,held=@held,blocked=@blocked,unchanged=@unchanged,duplicate=@duplicate,
              rejected=@rejected,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@id AND plan_shape=2 AND state='Validating' AND version=@version AND validation_token=@token
            """,new{tenant=tx.TenantId,id=h.Id,version=h.Version,token=h.ValidationToken,digest,total=items.Length,
                eligible=items.Count(i=>i.State=="Pending"),held=items.Count(i=>i.State=="Held"),blocked=items.Count(i=>i.State=="Blocked"),
                unchanged=items.Count(i=>i.State=="Unchanged"),duplicate=items.Count(i=>i.State=="Duplicate"),
                rejected=rejectedCount},ct));
        if(updated!=1)throw new ScopeException("bundle_plan_changed",409);
    }
    internal static async Task<HashSet<(Guid SnapshotId,long RowNumber)>?> TransferredRowsAsync(ScopedTransaction tx,BundleHeader h,CancellationToken ct)
    {
        if(!h.ParentPlanId.HasValue) return null;
        var rows=await tx.Connection.QueryAsync<(Guid SnapshotId,long RowNumber)>(Sql(tx,"""
            SELECT source_snapshot_id AS SnapshotId,source_row AS RowNumber
            FROM execution.bundle_item_transfer
            WHERE tenant_id=@tenant AND successor_plan_id=@planId
            """,new{tenant=tx.TenantId,planId=h.Id},ct));
        return rows.ToHashSet();
    }
}
