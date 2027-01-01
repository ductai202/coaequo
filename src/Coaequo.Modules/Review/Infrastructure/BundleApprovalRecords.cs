using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Dapper;

namespace Coaequo.Modules.Review.Infrastructure;

internal sealed record BundleApprovalRecord(Guid TenantId, Guid Id, Guid PlanId, int ApprovalShape, string State,
    long Version, string ContentHash, Guid RequesterId, Guid? ReviewerId, string RequestReason, string? DecisionReason,
    DateTime ExpiresAt, DateTime CreatedAt, DateTime? DecidedAt, Guid? SupersedesApprovalId,
    long? RemainingPending, long? AlreadyApplied);

internal sealed record BundleApprovalScopeRecord(Guid TenantId, Guid PlanId, Guid ApprovalId, int ApprovalShape,
    long RequestPlanVersion, Guid TargetConnectionId, Guid NamespaceId, string ManifestHash, string ContentHash,
    string PlanDigestContract, Guid PolicyRevisionId, long PolicyRevision, string PolicyDigest, string ScopeContract,
    string ScopeDigest, int RecordThreshold, long Total, long Eligible, long Held, long Blocked, long Unchanged,
    long Duplicate, long Rejected, DateTime CreatedAt)
{
    internal BundleApprovalPlanPin ToPlanPin() => new(TenantId, PlanId, TargetConnectionId, NamespaceId, ManifestHash,
        ContentHash, PlanDigestContract, new PolicyRevisionRef(PolicyRevisionId, PolicyRevision, PolicyDigest));
    internal BundleApprovalCounts ToCounts() => new(Total, Eligible, Held, Blocked, Unchanged, Duplicate, Rejected);
}

internal sealed record BundleApprovalItemRecord(Guid TenantId, Guid PlanId, Guid ApprovalId, int ApprovalShape,
    Guid ItemId, Guid MemberId, long SourceRow, string Entity, string State, string Operation, bool Selected,
    string? LogicalDigest, string? ReasonCode, long? ExpectedTargetVersion, Guid? CaseId, long? CaseVersion)
{
    internal BundleApprovalItem ToApprovalItem() => new(ItemId, State, Operation, LogicalDigest, ReasonCode, MemberId, SourceRow,
        Entity, ExpectedTargetVersion, CaseId, CaseVersion);
    internal BundleApprovalScopeItem ToView() => new(ItemId, MemberId, SourceRow, Entity, State, Operation,
        LogicalDigest, ExpectedTargetVersion, ReasonCode, CaseId, CaseVersion);
}

internal static class BundleApprovalRepository
{
    private const string ApprovalColumns = """
        tenant_id AS TenantId,id AS Id,plan_id AS PlanId,approval_shape AS ApprovalShape,state AS State,
        version AS Version,content_hash AS ContentHash,requester_id AS RequesterId,reviewer_id AS ReviewerId,
        request_reason AS RequestReason,decision_reason AS DecisionReason,expires_at AS ExpiresAt,
        created_at AS CreatedAt,decided_at AS DecidedAt,supersedes_approval_id AS SupersedesApprovalId,
        remaining_pending AS RemainingPending,already_applied AS AlreadyApplied
        """;

    private const string ScopeColumns = """
        tenant_id AS TenantId,plan_id AS PlanId,approval_id AS ApprovalId,approval_shape AS ApprovalShape,
        request_plan_version AS RequestPlanVersion,target_connection_id AS TargetConnectionId,namespace_id AS NamespaceId,
        manifest_hash AS ManifestHash,content_hash AS ContentHash,plan_digest_contract AS PlanDigestContract,
        policy_revision_id AS PolicyRevisionId,policy_revision AS PolicyRevision,policy_digest AS PolicyDigest,
        scope_contract AS ScopeContract,scope_digest AS ScopeDigest,record_threshold AS RecordThreshold,
        total AS Total,eligible AS Eligible,held AS Held,blocked AS Blocked,unchanged AS Unchanged,
        duplicate AS Duplicate,rejected AS Rejected,created_at AS CreatedAt
        """;

    private const string ItemColumns = """
        tenant_id AS TenantId,plan_id AS PlanId,approval_id AS ApprovalId,approval_shape AS ApprovalShape,
        item_id AS ItemId,member_id AS MemberId,source_row AS SourceRow,entity AS Entity,state AS State,
        operation AS Operation,selected AS Selected,logical_digest AS LogicalDigest,reason_code AS ReasonCode,
        expected_target_version AS ExpectedTargetVersion,case_id AS CaseId,case_version AS CaseVersion
        """;

    private static CommandDefinition Sql(ScopedTransaction tx, string sql, object? args, CancellationToken ct) =>
        new(sql, args, tx.Transaction, cancellationToken: ct);

    internal static Task<DateTime> NowAsync(ScopedTransaction tx, CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<DateTime>(Sql(tx, "SELECT clock_timestamp() AT TIME ZONE 'UTC'", null, ct));

    internal static async Task<BundleApprovalRecord> FindAsync(ScopedTransaction tx, Guid id, bool lockRow, CancellationToken ct) =>
        await tx.Connection.QuerySingleOrDefaultAsync<BundleApprovalRecord>(Sql(tx,
            "SELECT " + ApprovalColumns + " FROM review.approval WHERE tenant_id=@tenant AND id=@id AND approval_shape=2"
            + (lockRow ? " FOR UPDATE" : ""), new { tenant = tx.TenantId, id }, ct))
        ?? throw new ScopeException("bundle_approval_not_found", 404);

    internal static async Task<BundleApprovalRecord[]> ListAsync(ScopedTransaction tx, Guid? cursor, CancellationToken ct) =>
        (await tx.Connection.QueryAsync<BundleApprovalRecord>(Sql(tx,
            "SELECT " + ApprovalColumns + """
             FROM review.approval WHERE tenant_id=@tenant AND approval_shape=2 AND (@cursor::uuid IS NULL OR id<@cursor)
             ORDER BY id DESC LIMIT 101
            """, new { tenant = tx.TenantId, cursor }, ct))).ToArray();

    internal static async Task<BundleApprovalScopeRecord> GetScopeAsync(ScopedTransaction tx, Guid approvalId, CancellationToken ct) =>
        await tx.Connection.QuerySingleOrDefaultAsync<BundleApprovalScopeRecord>(Sql(tx,
            "SELECT " + ScopeColumns + " FROM review.bundle_approval_scope WHERE tenant_id=@tenant AND approval_id=@approvalId",
            new { tenant = tx.TenantId, approvalId }, ct))
        ?? throw new ScopeException("bundle_approval_not_found", 404);

    internal static async Task<BundleApprovalScopeRecord[]> GetScopesAsync(ScopedTransaction tx,Guid[] ids,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<BundleApprovalScopeRecord>(Sql(tx,
            "SELECT "+ScopeColumns+" FROM review.bundle_approval_scope WHERE tenant_id=@tenant AND approval_id=ANY(@ids)",
            new{tenant=tx.TenantId,ids},ct))).ToArray();

    internal static async Task<HashSet<Guid>> PlansWithExecutionOrTransferAsync(ScopedTransaction tx,Guid[] ids,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<Guid>(Sql(tx,"""
            SELECT predecessor_plan_id FROM execution.bundle_item_transfer WHERE tenant_id=@tenant AND predecessor_plan_id=ANY(@ids)
            UNION
            SELECT i.plan_id FROM execution.target_effect e JOIN execution.migration_item i
                ON i.tenant_id=e.tenant_id AND i.id=e.item_id WHERE i.tenant_id=@tenant AND i.plan_id=ANY(@ids)
            """,new{tenant=tx.TenantId,ids},ct))).ToHashSet();
    internal static async Task<BundleApprovalItemRecord[]> GetItemsAsync(ScopedTransaction tx, Guid approvalId, CancellationToken ct) =>
        (await tx.Connection.QueryAsync<BundleApprovalItemRecord>(Sql(tx,
            "SELECT " + ItemColumns + """
             FROM review.bundle_approval_item WHERE tenant_id=@tenant AND approval_id=@approvalId
             ORDER BY item_id
            """, new { tenant = tx.TenantId, approvalId }, ct))).ToArray();

    internal static async Task<BundleApprovalItem[]> ReadPlanItemsAsync(ScopedTransaction tx, Guid planId, CancellationToken ct) =>
        (await tx.Connection.QueryAsync<BundleApprovalItem>(Sql(tx, """
            SELECT i.id AS Id,i.state AS State,i.operation AS Operation,x.logical_digest AS LogicalDigest,
              i.reason AS ReasonCode,i.input_member_id AS MemberId,i.source_row AS SourceRow,i.entity AS EntityKind,
              i.expected_version AS ExpectedTargetVersion,i.bundle_conflict_case_id AS CaseId,
              i.bundle_conflict_case_version AS CaseVersion
            FROM execution.migration_item i
            LEFT JOIN execution.bundle_item_intent x ON x.tenant_id=i.tenant_id AND x.plan_id=i.plan_id AND x.item_id=i.id
            WHERE i.tenant_id=@tenant AND i.plan_id=@planId AND i.plan_shape=2
            ORDER BY i.id
            """, new { tenant = tx.TenantId, planId }, ct))).ToArray();

    internal static Task<bool> HasExecutionOrTransferAsync(ScopedTransaction tx, Guid planId, CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<bool>(Sql(tx, """
            SELECT EXISTS(SELECT 1 FROM execution.bundle_item_transfer WHERE tenant_id=@tenant AND predecessor_plan_id=@planId)
                OR EXISTS(SELECT 1 FROM execution.target_effect e JOIN execution.migration_item i
                    ON i.tenant_id=e.tenant_id AND i.id=e.item_id WHERE i.tenant_id=@tenant AND i.plan_id=@planId)
            """, new { tenant = tx.TenantId, planId }, ct));

    internal static async Task InsertScopeAsync(ScopedTransaction tx, Guid approvalId, long requestPlanVersion,
        BundleApprovalScope scope, CancellationToken ct, string? renewalRequestDigest = null)
    {
        var pin = scope.Pin;
        var c = scope.Counts;
        await tx.Connection.ExecuteAsync(Sql(tx, """
            INSERT INTO review.bundle_approval_scope(tenant_id,plan_id,approval_id,approval_shape,request_plan_version,
              target_connection_id,namespace_id,manifest_hash,content_hash,plan_digest_contract,
              policy_revision_id,policy_revision,policy_digest,scope_contract,scope_digest,record_threshold,
              total,eligible,held,blocked,unchanged,duplicate,rejected,renewal_request_digest)
            VALUES(@tenant,@PlanId,@approvalId,2,@requestPlanVersion,@TargetConnectionId,@NamespaceId,@ManifestHash,@ContentHash,
              @DigestContract,@PolicyRevisionId,@PolicyRevision,@PolicyDigest,@ScopeContract,@ScopeDigest,@RecordThreshold,
              @Total,@Eligible,@Held,@Blocked,@Unchanged,@Duplicate,@Rejected,@renewalRequestDigest)
            """, new
        {
            tenant = tx.TenantId, pin.PlanId, approvalId, requestPlanVersion, pin.TargetConnectionId, pin.NamespaceId,
            pin.ManifestHash, pin.ContentHash, pin.DigestContract,
            PolicyRevisionId = pin.Policy.RevisionId, PolicyRevision = pin.Policy.Revision, PolicyDigest = pin.Policy.Digest,
            ScopeContract = BundleApprovalScope.Contract, scope.ScopeDigest, scope.RecordThreshold,
            c.Total, c.Eligible, c.Held, c.Blocked, c.Unchanged, c.Duplicate, c.Rejected, renewalRequestDigest
        }, ct));

        foreach (var item in scope.SelectedItems.Concat(scope.ExcludedItems))
        {
            await tx.Connection.ExecuteAsync(Sql(tx, """
                INSERT INTO review.bundle_approval_item(tenant_id,plan_id,approval_id,approval_shape,item_id,member_id,
                  source_row,entity,state,operation,selected,logical_digest,reason_code,expected_target_version,case_id,case_version)
                VALUES(@tenant,@PlanId,@approvalId,2,@Id,@MemberId,@SourceRow,@EntityKind,@State,@Operation,@Selected,
                  @LogicalDigest,@ReasonCode,@ExpectedTargetVersion,@CaseId,@CaseVersion)
                """, new
            {
                tenant = tx.TenantId, pin.PlanId, approvalId, item.Id, item.MemberId, item.SourceRow, item.EntityKind,
                item.State, item.Operation, Selected = item.State == "Pending", item.LogicalDigest, item.ReasonCode,
                item.ExpectedTargetVersion, item.CaseId, item.CaseVersion
            }, ct));
        }
    }
}
