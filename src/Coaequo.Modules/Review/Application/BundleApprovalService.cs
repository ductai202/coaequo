using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;
using Coaequo.Modules.Sources.Application;
using Dapper;
using Npgsql;

namespace Coaequo.Modules.Review.Application;

/// <summary>T05-A immutable V2 bundle approval and ADR0051 pre-dispatch same-scope renewal.
/// No V2 dispatch, target mutation, wire intent, attempt, or link writes.</summary>
public sealed class BundleApprovalService(Store store, IBundleValidationReader verifier)
{
    private static readonly string[] ReadRoles = ["Engineer", "Steward", "Auditor", "Approver", "Operator"];

    public async Task<BundleApprovalView> RequestAsync(CurrentScope scope, Guid planId, BundleApprovalRequestInput input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        if (input is null || input.ExpectedPlanVersion <= 0 || !ValidDigest(input.ContentHash))
            throw new ScopeException("bundle_approval_request_invalid", 400);
        var reason = CheckReason(input.Reason);

        var pin = await verifier.VerifyForApprovalAsync(scope, planId, ct);
        await using var tx = await MutationScopeAsync(scope, "Engineer", ct);
        var plan = await BundleRepository.GetAsync(tx, planId, lockRow: true, ct);
        if (plan.State != "Validated" || plan.ApprovalId is not null || plan.Version != input.ExpectedPlanVersion ||
            plan.ContentHash != input.ContentHash || plan.Eligible < 1)
            throw new ScopeException("approval_scope_changed", 409);

        var policy = await CurrentPolicyAsync(tx, plan.Policy, ct);
        if (!await BundleRepository.InputsCurrentAsync(tx, planId, ct) ||
            pin is null || pin.PlanId != planId || pin.Version != plan.Version || pin.ContentHash != plan.ContentHash ||
            pin.ManifestHash != plan.ManifestHash || pin.PolicyRevisionId != policy.Id || pin.PolicyRevision != policy.Revision ||
            pin.PolicyDigest != policy.ContentHash || pin.NamespaceId != plan.NamespaceId)
            throw new ScopeException("approval_scope_changed", 409);

        var approvalScope = BuildScope(tx.TenantId, plan, policy, await BundleApprovalRepository.ReadPlanItemsAsync(tx, planId, ct));
        var approvalId = Guid.CreateVersion7();
        try
        {
            await tx.Connection.ExecuteAsync(Sql(tx, """
                INSERT INTO review.approval(tenant_id,id,plan_id,approval_shape,requester_id,request_reason,content_hash,state,expires_at)
                VALUES(@tenant,@approvalId,@planId,2,@actor,@reason,@contentHash,'Pending',clock_timestamp()+interval '4 hours')
                """, new { tenant = tx.TenantId, approvalId, planId, actor = scope.ActorId, reason, contentHash = plan.ContentHash }, ct));
            await BundleApprovalRepository.InsertScopeAsync(tx, approvalId, plan.Version, approvalScope, ct);
            var changed = await tx.Connection.ExecuteAsync(Sql(tx, """
                UPDATE execution.migration_plan SET state='AwaitingApproval',version=version+1,approval_id=@approvalId,updated_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@planId AND plan_shape=2 AND state='Validated' AND version=@expected AND approval_id IS NULL
                """, new { tenant = tx.TenantId, planId, approvalId, expected = input.ExpectedPlanVersion }, ct));
            if (changed != 1) throw new ScopeException("approval_scope_changed", 409);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.LockNotAvailable)
        {
            throw new ScopeException("approval_scope_changed", 409);
        }

        await AuditWriter.AppendAsync(tx, tx.TenantId, scope.ActorId, "bundle_approval.requested", approvalId, reason, ct);
        var view = await LoadViewAsync(tx, approvalId, scope, freshOverride: true, ct);
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<BundleApprovalView> DecideAsync(CurrentScope scope, Guid approvalId, BundleApprovalDecisionInput input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Approver");
        if (input is null || input.ExpectedPlanVersion <= 0 || input.ExpectedApprovalVersion <= 0 ||
            !ValidDigest(input.ContentHash) || input.Decision is not ("approve" or "reject"))
            throw new ScopeException("bundle_approval_decision_invalid", 400);
        var reason = CheckReason(input.Reason);

        BundleApprovalRecord preview;
        BundleHeader previewPlan;
        await using (var read = await ReadScopeAsync(scope, ct))
        {
            preview = await BundleApprovalRepository.FindAsync(read, approvalId, lockRow: false, ct);
            previewPlan = await BundleRepository.GetAsync(read, preview.PlanId, lockRow: false, ct);
        }
        if (!BundleApprovalDecisionRules.IsIndependent(previewPlan.CreatedBy, preview.RequesterId, scope.ActorId))
            throw new ScopeException("independent_approver_required", 403);

        var pin = await verifier.VerifyForApprovalAsync(scope, preview.PlanId, ct);
        await using var tx = await MutationScopeAsync(scope, "Approver", ct);
        var plan = await BundleRepository.GetAsync(tx, preview.PlanId, lockRow: true, ct);
        var approval = await BundleApprovalRepository.FindAsync(tx, approvalId, lockRow: true, ct);
        if (!BundleApprovalDecisionRules.IsIndependent(plan.CreatedBy, approval.RequesterId, scope.ActorId))
            throw new ScopeException("independent_approver_required", 403);

        if (plan.State != "AwaitingApproval" || plan.ApprovalId != approvalId || plan.Version != input.ExpectedPlanVersion ||
            plan.ContentHash != input.ContentHash || approval.ContentHash != input.ContentHash ||
            approval.Version != input.ExpectedApprovalVersion || approval.State != "Pending")
            throw new ScopeException("approval_scope_changed", 409);

        var now = await BundleApprovalRepository.NowAsync(tx, ct);
        var rule = BundleApprovalDecisionRules.Check(plan.CreatedBy, approval.RequesterId, scope.ActorId,
            plan.State, approval.State, input.Decision, reason,
            new DateTimeOffset(DateTime.SpecifyKind(approval.ExpiresAt, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)));
        if (!rule.IsValid || rule.ResultingApprovalState is null)
            throw new ScopeException(rule.Code, rule.Code == "approval_not_independent" ? 403 : 409);

        var policy = await CurrentPolicyAsync(tx, plan.Policy, ct);
        if (!await BundleRepository.InputsCurrentAsync(tx, plan.Id, ct) ||
            pin is null || pin.PlanId != plan.Id || pin.Version != plan.Version || pin.ContentHash != plan.ContentHash ||
            pin.ManifestHash != plan.ManifestHash || pin.PolicyRevisionId != policy.Id || pin.PolicyRevision != policy.Revision ||
            pin.PolicyDigest != policy.ContentHash || pin.NamespaceId != plan.NamespaceId)
            throw new ScopeException("approval_scope_changed", 409);

        var storedScope = await BundleApprovalRepository.GetScopeAsync(tx, approvalId, ct);
        var currentScope = BuildScope(tx.TenantId, plan, policy, await BundleApprovalRepository.ReadPlanItemsAsync(tx, plan.Id, ct));
        if (storedScope.ScopeDigest != currentScope.ScopeDigest)
            throw new ScopeException("approval_scope_changed", 409);

        var resultingState = rule.ResultingApprovalState;
        try
        {
            var updatedApproval = await tx.Connection.ExecuteAsync(Sql(tx, """
                UPDATE review.approval SET state=@state,reviewer_id=@actor,decision_reason=@reason,decided_at=clock_timestamp(),version=version+1
                WHERE tenant_id=@tenant AND id=@approvalId AND approval_shape=2 AND state='Pending' AND version=@expected
                  AND expires_at>clock_timestamp()
                """, new { tenant = tx.TenantId, approvalId, state = resultingState, actor = scope.ActorId, reason, expected = input.ExpectedApprovalVersion }, ct));
            if (updatedApproval != 1) throw new ScopeException("approval_scope_changed", 409);

            var updatedPlan = await tx.Connection.ExecuteAsync(Sql(tx, """
                UPDATE execution.migration_plan SET state=@state,version=version+1,updated_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@planId AND plan_shape=2 AND state='AwaitingApproval' AND version=@expected AND approval_id=@approvalId
                """, new { tenant = tx.TenantId, planId = plan.Id, state = resultingState, expected = input.ExpectedPlanVersion, approvalId }, ct));
            if (updatedPlan != 1) throw new ScopeException("approval_scope_changed", 409);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.CheckViolation or PostgresErrorCodes.LockNotAvailable)
        {
            throw new ScopeException("approval_scope_changed", 409);
        }

        await AuditWriter.AppendAsync(tx, tx.TenantId, scope.ActorId,
            input.Decision == "approve" ? "bundle_approval.approved" : "bundle_approval.rejected", approvalId, reason, ct);
        var view = await LoadViewAsync(tx, approvalId, scope, freshOverride: true, ct);
        await tx.CommitAsync(ct);
        return view;
    }

    /// <summary>ADR0051 Option B: explicit pre-dispatch same-scope reauthorization after expiry only.</summary>
    public async Task<BundleApprovalView> RenewAsync(CurrentScope scope, Guid priorApprovalId, BundleApprovalRenewInput input, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, "Engineer");
        if (input is null || input.ExpectedPlanVersion <= 0 || input.ExpectedApprovalVersion <= 0 || !ValidDigest(input.ContentHash))
            throw new ScopeException("bundle_approval_request_invalid", 400);
        var reason = CheckReason(input.Reason);
        var requestDigest = BundleRequestIdentity.Renewal(scope.TenantId!.Value, scope.ActorId, priorApprovalId, input, reason);

        await using (var replayTx = await MutationScopeAsync(scope, "Engineer", ct))
        {
            var replay = await TryReplayRenewalAsync(replayTx, priorApprovalId, scope, requestDigest, ct);
            if (replay is not null)
            {
                await replayTx.CommitAsync(ct);
                return replay;
            }
        }

        BundleApprovalRecord preview;
        await using (var read = await ReadScopeAsync(scope, ct))
            preview = await BundleApprovalRepository.FindAsync(read, priorApprovalId, lockRow: false, ct);

        var pin = await verifier.VerifyForApprovalAsync(scope, preview.PlanId, ct);
        await using var tx = await MutationScopeAsync(scope, "Engineer", ct);
        var plan = await BundleRepository.GetAsync(tx, preview.PlanId, lockRow: true, ct);
        var concurrentReplay = await TryReplayRenewalAsync(tx, priorApprovalId, scope, requestDigest, ct);
        if (concurrentReplay is not null)
        {
            await tx.CommitAsync(ct);
            return concurrentReplay;
        }
        var prior = await BundleApprovalRepository.FindAsync(tx, priorApprovalId, lockRow: true, ct);
        var now = await BundleApprovalRepository.NowAsync(tx, ct);

        if (plan.State is not ("AwaitingApproval" or "Approved") || plan.ApprovalId != priorApprovalId ||
            plan.Version != input.ExpectedPlanVersion || plan.ContentHash != input.ContentHash ||
            prior.State is not ("Pending" or "Approved") || prior.Version != input.ExpectedApprovalVersion ||
            prior.ContentHash != input.ContentHash || prior.ExpiresAt > now ||
            await BundleApprovalRepository.HasExecutionOrTransferAsync(tx, plan.Id, ct))
            throw new ScopeException("approval_renewal_not_allowed", 409);

        var policy = await CurrentPolicyAsync(tx, plan.Policy, ct);
        if (!await BundleRepository.InputsCurrentAsync(tx, plan.Id, ct) ||
            pin is null || pin.PlanId != plan.Id || pin.Version != plan.Version || pin.ContentHash != plan.ContentHash ||
            pin.ManifestHash != plan.ManifestHash || pin.PolicyRevisionId != policy.Id || pin.PolicyRevision != policy.Revision ||
            pin.PolicyDigest != policy.ContentHash || pin.NamespaceId != plan.NamespaceId)
            throw new ScopeException("approval_scope_changed", 409);

        var priorScope = await BundleApprovalRepository.GetScopeAsync(tx, priorApprovalId, ct);
        var currentScope = BuildScope(tx.TenantId, plan, policy, await BundleApprovalRepository.ReadPlanItemsAsync(tx, plan.Id, ct));
        if (priorScope.ScopeDigest != currentScope.ScopeDigest)
            throw new ScopeException("approval_scope_changed", 409);

        var renewalId = Guid.CreateVersion7();
        try
        {
            await tx.Connection.ExecuteAsync(Sql(tx, """
                INSERT INTO review.approval(tenant_id,id,plan_id,approval_shape,requester_id,request_reason,content_hash,state,expires_at,
                  supersedes_approval_id,remaining_pending,already_applied)
                VALUES(@tenant,@renewalId,@planId,2,@actor,@reason,@contentHash,'Pending',clock_timestamp()+interval '4 hours',
                  @priorApprovalId,@eligible,0)
                """, new
            {
                tenant = tx.TenantId, renewalId, planId = plan.Id, actor = scope.ActorId, reason,
                contentHash = plan.ContentHash, priorApprovalId, eligible = currentScope.Counts.Eligible
            }, ct));
            await BundleApprovalRepository.InsertScopeAsync(tx, renewalId, plan.Version, currentScope, ct, requestDigest);
            var changed = await tx.Connection.ExecuteAsync(Sql(tx, """
                UPDATE execution.migration_plan SET state='AwaitingApproval',version=version+1,approval_id=@renewalId,updated_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@planId AND plan_shape=2 AND state IN ('AwaitingApproval','Approved')
                  AND version=@expected AND approval_id=@priorApprovalId
                """, new { tenant = tx.TenantId, planId = plan.Id, renewalId, expected = input.ExpectedPlanVersion, priorApprovalId }, ct));
            if (changed != 1) throw new ScopeException("approval_scope_changed", 409);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.LockNotAvailable)
        {
            throw new ScopeException("approval_scope_changed", 409);
        }

        await AuditWriter.AppendAsync(tx, tx.TenantId, scope.ActorId, "bundle_approval.renewal_requested", renewalId, reason, ct);
        var view = await LoadViewAsync(tx, renewalId, scope, freshOverride: true, ct);
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<BundleApprovalView> GetAsync(CurrentScope scope, Guid approvalId, CancellationToken ct)
    {
        BundleApprovalView view;
        await using (var tx = await ReadScopeAsync(scope, ct))
            view = await LoadViewAsync(tx, approvalId, scope, freshOverride: null, ct);

        if (!view.IsStale && view.State is "Pending" or "Approved" && view.AllowedActions.Length > 0)
        {
            var pin = await verifier.VerifyForApprovalAsync(scope, view.PlanId, ct);
            if (pin is null || pin.Version != view.PlanVersion || pin.ContentHash != view.ContentHash ||
                pin.ManifestHash != view.ManifestHash || pin.PolicyRevisionId != view.PolicyRevisionId ||
                pin.PolicyRevision != view.PolicyRevision || pin.PolicyDigest != view.PolicyDigest)
            {
                view = view with { IsStale = true, AllowedActions = [] };
            }
        }
        return view;
    }

    public async Task<IReadOnlyList<BundleApprovalSummary>> ListAsync(CurrentScope scope, Guid? cursor, CancellationToken ct)
    {
        await using var tx = await ReadScopeAsync(scope, ct);
        var rows = await BundleApprovalRepository.ListAsync(tx, cursor, ct);
        if(rows.Length==0)return [];
        var now = await BundleApprovalRepository.NowAsync(tx, ct);
        var canApprover = scope.HasRole("Approver") && await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx, scope.ActorId, ["Approver"], ct);
        var canEngineer = scope.HasRole("Engineer") && await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx, scope.ActorId, ["Engineer"], ct);
        // The page is bounded to 101 approval rows. Read distinct plan/currentness/execution sets once,
        // and retain the existing exact row order, current-role checks, and fail-closed action hints.
        var planIds=rows.Select(row=>row.PlanId).Distinct().ToArray();
        var plans=(await BundleRepository.GetManyAsync(tx,planIds,ct)).ToDictionary(plan=>plan.Id);
        var receipts=(await BundleApprovalRepository.GetScopesAsync(tx,rows.Select(row=>row.Id).ToArray(),ct))
            .ToDictionary(receipt=>receipt.ApprovalId);
        var current=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        var matchingPolicyIds=current is {IsVerified:true}
            ? plans.Values.Where(plan=>plan.Policy==current.Pin).Select(plan=>plan.Id).ToArray() : [];
        var currentInputIds=matchingPolicyIds.Length==0 ? new HashSet<Guid>() :
            await BundleRepository.CurrentInputPlanIdsAsync(tx,matchingPolicyIds,ct);
        var executedOrTransferred=await BundleApprovalRepository.PlansWithExecutionOrTransferAsync(tx,planIds,ct);
        var list = new List<BundleApprovalSummary>(rows.Length);
        foreach (var row in rows)
        {
            if(!plans.TryGetValue(row.PlanId,out var plan))throw new ScopeException("bundle_plan_not_found",404);
            if(!receipts.TryGetValue(row.Id,out var scopeRec))throw new ScopeException("bundle_approval_not_found",404);
            list.Add(ToSummary(row, plan, scopeRec, scope, now, currentInputIds.Contains(plan.Id),
                executedOrTransferred.Contains(plan.Id), canApprover, canEngineer));
        }
        return list;
    }

    private sealed record RenewalReceipt(Guid Id, string? RequestDigest);

    private static async Task<BundleApprovalView?> TryReplayRenewalAsync(ScopedTransaction tx, Guid priorApprovalId,
        CurrentScope scope, string requestDigest, CancellationToken ct)
    {
        var receipt = await tx.Connection.QuerySingleOrDefaultAsync<RenewalReceipt>(Sql(tx, """
            SELECT a.id AS Id,s.renewal_request_digest AS RequestDigest
            FROM review.approval a
            LEFT JOIN review.bundle_approval_scope s ON s.tenant_id=a.tenant_id AND s.approval_id=a.id
            WHERE a.tenant_id=@tenant AND a.approval_shape=2 AND a.supersedes_approval_id=@priorApprovalId
            """, new { tenant = tx.TenantId, priorApprovalId }, ct));
        if (receipt is null) return null;
        if (receipt.RequestDigest != requestDigest)
            throw new ScopeException("approval_renewal_not_allowed", 409);
        return await LoadViewAsync(tx, receipt.Id, scope, freshOverride: null, ct);
    }

    private static async Task<BundleApprovalView> LoadViewAsync(ScopedTransaction tx, Guid approvalId, CurrentScope scope,
        bool? freshOverride, CancellationToken ct)
    {
        var row = await BundleApprovalRepository.FindAsync(tx, approvalId, lockRow: false, ct);
        var plan = await BundleRepository.GetAsync(tx, row.PlanId, lockRow: false, ct);
        var scopeRec = await BundleApprovalRepository.GetScopeAsync(tx, approvalId, ct);
        var items = await BundleApprovalRepository.GetItemsAsync(tx, approvalId, ct);
        var now = await BundleApprovalRepository.NowAsync(tx, ct);
        var fresh = freshOverride ?? await IsFreshAsync(tx, plan, ct);
        var hasExecOrTransfer = await BundleApprovalRepository.HasExecutionOrTransferAsync(tx, plan.Id, ct);
        var canApprover = scope.HasRole("Approver") && await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx, scope.ActorId, ["Approver"], ct);
        var canEngineer = scope.HasRole("Engineer") && await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx, scope.ActorId, ["Engineer"], ct);
        var summary = ToSummary(row, plan, scopeRec, scope, now, fresh, hasExecOrTransfer, canApprover, canEngineer);
        return new(summary.Id, summary.PlanId, summary.State, summary.PlanState, summary.PlanVersion, summary.ApprovalVersion,
            summary.ContentHash, summary.ManifestHash, summary.ScopeHash, summary.PolicyRevisionId, summary.PolicyRevision,
            summary.PolicyDigest, summary.NamespaceId, summary.TargetConnectionId, summary.RequesterId, summary.CreatorId,
            summary.ReviewerId, summary.Reason, summary.DecisionReason, summary.CreatedAt, summary.ExpiresAt, summary.DecidedAt,
            summary.Total, summary.Eligible, summary.Held, summary.Blocked, summary.Unchanged, summary.Duplicate, summary.Rejected,
            summary.IsStale, summary.AllowedActions, items.Select(x => x.ToView()).ToArray(),
            summary.SupersedesApprovalId, summary.RecordThreshold, summary.ExceedsRecordThreshold);
    }

    private static BundleApprovalSummary ToSummary(BundleApprovalRecord row, BundleHeader plan, BundleApprovalScopeRecord scopeRec,
        CurrentScope actor, DateTime now, bool fresh, bool hasExecOrTransfer, bool canApprover, bool canEngineer)
    {
        var isCurrent = plan.ApprovalId == row.Id;
        var expired = row.ExpiresAt <= now;
        var isStale = !fresh;
        List<string> actions = [];
        if (isCurrent && !isStale && !expired && row.State == "Pending" && plan.State == "AwaitingApproval" &&
            canApprover && BundleApprovalDecisionRules.IsIndependent(plan.CreatedBy, row.RequesterId, actor.ActorId))
        {
            actions.Add("approve");
            actions.Add("reject");
        }
        else if (isCurrent && !isStale && expired && !hasExecOrTransfer &&
                 row.State is "Pending" or "Approved" && plan.State is "AwaitingApproval" or "Approved" && canEngineer)
        {
            actions.Add("renew");
        }

        return new(row.Id, row.PlanId, row.State, plan.State, plan.Version, row.Version,
            row.ContentHash, scopeRec.ManifestHash, scopeRec.ScopeDigest,
            scopeRec.PolicyRevisionId, scopeRec.PolicyRevision, scopeRec.PolicyDigest,
            scopeRec.NamespaceId, scopeRec.TargetConnectionId,
            row.RequesterId, plan.CreatedBy, row.ReviewerId, row.RequestReason, row.DecisionReason,
            row.CreatedAt, row.ExpiresAt, row.DecidedAt,
            scopeRec.Total, scopeRec.Eligible, scopeRec.Held, scopeRec.Blocked, scopeRec.Unchanged,
            scopeRec.Duplicate, scopeRec.Rejected, isStale, [.. actions],
            row.SupersedesApprovalId, scopeRec.RecordThreshold, scopeRec.Eligible > scopeRec.RecordThreshold);
    }

    private static BundleApprovalScope BuildScope(Guid tenantId, BundleHeader plan, BusinessPolicyRevision policy,
        BundleApprovalItem[] items)
    {
        try
        {
            var pin = new BundleApprovalPlanPin(tenantId, plan.Id, plan.TargetConnectionId, plan.NamespaceId,
                plan.ManifestHash, plan.ContentHash!, BundleHash.Contract, plan.Policy);
            var counts = new BundleApprovalCounts(plan.Total, plan.Eligible, plan.Held, plan.Blocked,
                plan.Unchanged, plan.Duplicate, plan.Rejected);
            return BundleApprovalScope.Create(pin, policy, counts, items);
        }
        catch (BundleApprovalScopeException ex)
        {
            throw new ScopeException(ex.Code, 409);
        }
    }

    private static async Task<bool> IsFreshAsync(ScopedTransaction tx, BundleHeader plan, CancellationToken ct) =>
        await BusinessPolicyRepository.CurrentAsync(tx, ct) is { IsVerified: true } p && p.Pin == plan.Policy &&
        await BundleRepository.InputsCurrentAsync(tx, plan.Id, ct);

    private static async Task<BusinessPolicyRevision> CurrentPolicyAsync(ScopedTransaction tx, PolicyRevisionRef expected, CancellationToken ct)
    {
        var current = await BusinessPolicyRepository.CurrentAsync(tx, ct);
        if (current is not { IsVerified: true } || current.Pin != expected)
            throw new ScopeException("approval_scope_changed", 409);
        return current;
    }

    private async Task<ScopedTransaction> ReadScopeAsync(CurrentScope scope, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, ReadRoles);
        var tx = await store.OpenAsync(scope.TenantId!.Value, ct);
        try
        {
            if (!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx, scope.ActorId, ReadRoles.Where(scope.HasRole).ToArray(), ct))
                throw new ScopeException("scope_denied", 403);
            return tx;
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private async Task<ScopedTransaction> MutationScopeAsync(CurrentScope scope, string role, CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope, role);
        var tx = await store.OpenAsync(scope.TenantId!.Value, ct);
        try
        {
            var locked = await tx.Connection.ExecuteScalarAsync<bool>(Sql(tx,
                "SELECT review.lock_bundle_reader(@tenant,@actor,@role)",
                new { tenant = tx.TenantId, actor = scope.ActorId, role }, ct));
            if (!locked)
                throw new ScopeException("scope_denied", 403);
            await SourcesService.LockAdmissionAsync(tx, ct);
            return tx;
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private static string CheckReason(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 256 || trimmed.Any(char.IsControl))
            throw new ScopeException("reason_required", 400);
        return trimmed;
    }

    private static bool ValidDigest(string? digest) => digest is { Length: 64 } &&
        digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static CommandDefinition Sql(ScopedTransaction tx, string sql, object? args, CancellationToken ct) =>
        new(sql, args, tx.Transaction, cancellationToken: ct);
}
