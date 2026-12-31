using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Dapper;

namespace Coaequo.Modules.Review.Infrastructure;

internal sealed record ConflictHeader(Guid Id,Guid NamespaceId,Guid TargetConnectionId,string EntityKind,string ConflictKey,string ReasonCode,
    string Risk,string State,long CaseVersion,Guid GenerationId,string EvidenceDigest,Guid PolicyRevisionId,long PolicyRevision,
    string PolicyDigest,bool CanKeepSeparate);
internal sealed record ConflictEvidenceRow(Guid Id,string Kind,string EntityKind,string SourceSystem,Guid SourceConnectionId,
    Guid SnapshotId,long RowNumber,string RecordHash,string SnapshotHash,long SnapshotRevision,long? SourceVersion,string? NaturalIdentity)
{
    internal ConflictRecord Ref=>new(EntityKind,SourceSystem,SourceConnectionId,SnapshotId,RowNumber,RecordHash,SnapshotHash,SnapshotRevision,
        SourceVersion,NaturalIdentity,null);
    internal ConflictEvidence View=>new(Id,Kind,EntityKind,SourceSystem,SourceConnectionId,SnapshotId,RowNumber,RecordHash,SnapshotHash,SnapshotRevision,SourceVersion);
}
internal static class ConflictRepository
{
    private const string HeaderSql="""
        SELECT c.id,c.namespace_id AS NamespaceId,c.target_connection_id AS TargetConnectionId,c.entity_kind AS EntityKind,c.conflict_key AS ConflictKey,
            c.reason_code AS ReasonCode,c.risk,c.state,c.version AS CaseVersion,c.current_generation_id AS GenerationId,
            g.evidence_digest AS EvidenceDigest,g.policy_revision_id AS PolicyRevisionId,g.policy_revision AS PolicyRevision,
            g.policy_digest AS PolicyDigest,g.can_keep_separate AS CanKeepSeparate
        FROM review.conflict_case c JOIN review.conflict_generation g ON g.tenant_id=c.tenant_id AND g.case_id=c.id
            AND g.id=c.current_generation_id WHERE c.tenant_id=@tenant
        """;
    internal static CommandDefinition Sql(ScopedTransaction tx,string sql,object args,CancellationToken ct)=>
        new(sql,args,tx.Transaction,cancellationToken:ct);
    internal static Task<ConflictHeader?> FindAsync(ScopedTransaction tx,Guid id,bool lockCase,CancellationToken ct)=>
        tx.Connection.QuerySingleOrDefaultAsync<ConflictHeader>(Sql(tx,HeaderSql+" AND c.id=@id"+(lockCase?" FOR UPDATE OF c":""),
            new {tenant=tx.TenantId,id},ct));
    internal static async Task<ConflictHeader[]> ListAsync(ScopedTransaction tx,string? kind,string? state,Guid? cursor,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<ConflictHeader>(Sql(tx,HeaderSql+"""
             AND (@kind::text IS NULL OR c.entity_kind=@kind) AND (@state::text IS NULL OR c.state=@state)
             AND (@cursor::uuid IS NULL OR c.id<@cursor) ORDER BY c.id DESC LIMIT 101
            """,new{tenant=tx.TenantId,kind,state,cursor},ct))).ToArray();
    internal static async Task<ConflictEvidenceRow[]> EvidenceAsync(ScopedTransaction tx,ConflictHeader h,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<ConflictEvidenceRow>(Sql(tx,"""
            SELECT id,kind,entity_kind AS EntityKind,source_system AS SourceSystem,source_connection_id AS SourceConnectionId,
                snapshot_id AS SnapshotId,row_number AS RowNumber,record_hash AS RecordHash,snapshot_hash AS SnapshotHash,
                snapshot_revision AS SnapshotRevision,source_version AS SourceVersion,natural_identity AS NaturalIdentity
            FROM review.conflict_evidence WHERE tenant_id=@tenant AND case_id=@id AND generation_id=@generation
            ORDER BY snapshot_id,row_number LIMIT 21
            """,new{tenant=tx.TenantId,id=h.Id,generation=h.GenerationId},ct))).ToArray();
    private sealed record Receipt(Guid Id,Guid ActorId,string Action,string Reason,DateTime DecidedAt,long ExpectedCaseVersion,
        long CaseVersion,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string EvidenceDigest)
    {
        internal ConflictDecisionReceipt View=>new(Id,ActorId,Action,Reason,DecidedAt,ExpectedCaseVersion,CaseVersion,
            PolicyRevisionId,PolicyRevision,PolicyDigest,EvidenceDigest);
    }
    internal static async Task<ConflictDecisionReceipt[]> DecisionsAsync(ScopedTransaction tx,Guid id,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<Receipt>(Sql(tx,"""
            SELECT r.id,r.actor_id AS ActorId,r.action,r.reason,r.decided_at AS DecidedAt,r.expected_case_version AS ExpectedCaseVersion,
             r.case_version AS CaseVersion,g.policy_revision_id AS PolicyRevisionId,g.policy_revision AS PolicyRevision,
             g.policy_digest AS PolicyDigest,g.evidence_digest AS EvidenceDigest
            FROM review.conflict_resolution r JOIN review.conflict_generation g ON g.tenant_id=r.tenant_id
             AND g.case_id=r.case_id AND g.id=r.generation_id
            WHERE r.tenant_id=@tenant AND r.case_id=@id ORDER BY r.case_version DESC LIMIT 101
            """,new{tenant=tx.TenantId,id},ct))).Select(x=>x.View).ToArray();
    internal static Task<bool> LockActorAsync(ScopedTransaction tx,Guid actor,string role,CancellationToken ct)=>
        tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,"SELECT review.lock_conflict_actor(@tenant,@actor,@role)",
            new {tenant=tx.TenantId,actor,role},ct));
    internal static Task<ConflictRecord?> ReadRecordAsync(ScopedTransaction tx,ConflictRecordKey key,CancellationToken ct)=>
        tx.Connection.QuerySingleOrDefaultAsync<ConflictRecord>(Sql(tx,"""
            SELECT s.entity_kind AS EntityKind,s.source_system AS SourceSystem,s.source_connection_id AS SourceConnectionId,
                s.id AS SnapshotId,r.row_number AS RowNumber,r.content_hash AS RecordHash,s.content_hash AS SnapshotHash,
                s.revision AS SnapshotRevision,r.source_version AS SourceVersion,r.natural_identity AS NaturalIdentity,
                r.payload::text AS Payload
            FROM sources.snapshot s JOIN sources.source_record r ON r.tenant_id=s.tenant_id AND r.snapshot_id=s.id
            WHERE s.tenant_id=@tenant AND s.id=@snapshot AND r.row_number=@row AND s.state='Sealed'
                AND s.source_system IS NOT NULL AND r.identity_problem IS NULL AND octet_length(r.payload::text)<=262144
            """,new{tenant=tx.TenantId,snapshot=key.SnapshotId,row=key.RowNumber},ct));
}
