using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Review.Contracts;

namespace Coaequo.Modules.Review.Domain;

/// <summary>Immutable content pins for the initial V2 approval. Workflow version and role CAS are
/// separate admission guards: moving Validated to AwaitingApproval must not change this scope digest.</summary>
internal sealed record BundleApprovalPlanPin(Guid TenantId, Guid PlanId, Guid TargetConnectionId, Guid NamespaceId,
    string ManifestHash, string ContentHash, string DigestContract, PolicyRevisionRef Policy);

/// <summary>Total is normalized migration items, not parser-rejected source rows. Rejected is counted separately.</summary>
internal sealed record BundleApprovalCounts(long Total, long Eligible, long Held, long Blocked, long Unchanged,
    long Duplicate, long Rejected);

/// <summary>Audit membership from the independently verified normalized bundle. A logical digest binds the
/// separately pinned payload/graph; none of these fields authorizes a target operation.</summary>
internal sealed record BundleApprovalItem(Guid Id, string State, string Operation, string? LogicalDigest, string? ReasonCode,
    Guid? MemberId = null, long? SourceRow = null, string? EntityKind = null, long? ExpectedTargetVersion = null,
    Guid? CaseId = null, long? CaseVersion = null);

internal sealed class BundleApprovalScopeException(string code) : InvalidOperationException(code)
{
    public string Code => Message;
}

/// <summary>Exact initial authorization candidate: every verified Pending create/update, never Held, Blocked,
/// Unchanged, Duplicate or rejected source rows. This domain model is an integrity fingerprint, not proof
/// that input membership was current, authentic, semantically verified, or that an actor is authorized.
/// Application must independently reverify current bundle and locked scope under its own CAS before persisting.</summary>
internal sealed class BundleApprovalScope
{
    public const string Contract = "coaequo-bundle-approval-scope-v1";
    private const string BundleDigestContract = "coaequo-bundle-logical-v1";

    public BundleApprovalPlanPin Pin { get; }
    public BundleApprovalCounts Counts { get; }
    public IReadOnlyList<BundleApprovalItem> SelectedItems { get; }
    public IReadOnlyList<BundleApprovalItem> ExcludedItems { get; }
    public int RecordThreshold { get; }
    public bool ExceedsRecordThreshold => Counts.Eligible > RecordThreshold;
    public string ScopeDigest { get; }

    private BundleApprovalScope(BundleApprovalPlanPin pin, BundleApprovalCounts counts, BundleApprovalItem[] ordered,
        int threshold)
    {
        Pin = pin;
        Counts = counts;
        RecordThreshold = threshold;
        SelectedItems = Array.AsReadOnly(ordered.Where(x => x.State == "Pending").ToArray());
        ExcludedItems = Array.AsReadOnly(ordered.Where(x => x.State != "Pending").ToArray());
        ScopeDigest = Digest(pin, counts, ordered, threshold);
    }

    public static BundleApprovalScope Create(BundleApprovalPlanPin pin, BusinessPolicyRevision currentPolicy,
        BundleApprovalCounts counts, IEnumerable<BundleApprovalItem> items)
    {
        if (pin.TenantId == Guid.Empty || pin.PlanId == Guid.Empty || pin.TargetConnectionId == Guid.Empty ||
            pin.NamespaceId == Guid.Empty || pin.DigestContract != BundleDigestContract ||
            !ValidDigest(pin.ManifestHash) || !ValidDigest(pin.ContentHash))
            throw new BundleApprovalScopeException("approval_plan_pin_invalid");
        if (!currentPolicy.IsVerified || currentPolicy.TenantId != pin.TenantId || currentPolicy.Pin != pin.Policy)
            throw new BundleApprovalScopeException("approval_policy_pin_invalid");

        // Keep the bounded synthetic Slice 2 envelope. Compare individual counts before summing to avoid overflow.
        var values = new[] { counts.Total, counts.Eligible, counts.Held, counts.Blocked, counts.Unchanged,
            counts.Duplicate, counts.Rejected };
        if (values.Any(x => x < 0 || x > BundleCapException.MaxRows) ||
            counts.Total + counts.Rejected > BundleCapException.MaxRows ||
            counts.Total != counts.Eligible + counts.Held + counts.Blocked + counts.Unchanged + counts.Duplicate)
            throw new BundleApprovalScopeException("approval_scope_counts_invalid");
        if (counts.Eligible == 0)
            throw new BundleApprovalScopeException("approval_scope_empty");

        var materialized = items.Take((int)BundleCapException.MaxRows + 1).ToArray();
        if (materialized.LongLength != counts.Total)
            throw new BundleApprovalScopeException("approval_scope_counts_invalid");
        if (materialized.Any(i => i is null || !ValidItem(i)) ||
            materialized.Select(i => i.Id).Distinct().Count() != materialized.Length ||
            materialized.Where(i => i.MemberId is not null).GroupBy(i => (i.MemberId,i.SourceRow)).Any(g => g.Skip(1).Any()))
            throw new BundleApprovalScopeException("approval_scope_item_invalid");
        if (materialized.LongCount(i => i.State == "Pending") != counts.Eligible ||
            materialized.LongCount(i => i.State == "Held") != counts.Held ||
            materialized.LongCount(i => i.State == "Blocked") != counts.Blocked ||
            materialized.LongCount(i => i.State == "Unchanged") != counts.Unchanged ||
            materialized.LongCount(i => i.State == "Duplicate") != counts.Duplicate)
            throw new BundleApprovalScopeException("approval_scope_counts_invalid");

        var ordered = materialized.OrderBy(i => i.Id.ToString("D"),StringComparer.Ordinal).ToArray();
        return new(pin,counts,ordered,currentPolicy.RecordThreshold);
    }

    private static bool ValidItem(BundleApprovalItem item)
    {
        if (item.Id == Guid.Empty || (item.MemberId is null) != (item.SourceRow is null) ||
            item.MemberId == Guid.Empty || item.SourceRow is < 2 ||
            (item.CaseId is null) != (item.CaseVersion is null) || item.CaseId == Guid.Empty || item.CaseVersion is <= 0 ||
            item.ExpectedTargetVersion is <= 0 ||
            (item.EntityKind is not null && item.EntityKind is not ("learner" or "course" or "enrollment")))
            return false;

        return item.State switch
        {
            "Pending" => item.Operation is "create" or "update" && item.ReasonCode is null &&
                ValidDigest(item.LogicalDigest) && (item.Operation != "create" || item.ExpectedTargetVersion is null),
            "Unchanged" => item.Operation == "unchanged" && item.ReasonCode is null && ValidDigest(item.LogicalDigest),
            "Held" or "Blocked" or "Duplicate" => item.Operation == "none" && item.LogicalDigest is null &&
                item.ExpectedTargetVersion is null && ValidReasonCode(item.ReasonCode),
            _ => false
        };
    }

    private static bool ValidDigest(string? digest) => digest is { Length: 64 } &&
        digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidReasonCode(string? reason) => reason is { Length: >= 1 and <= 128 } &&
        reason.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static string Digest(BundleApprovalPlanPin pin, BundleApprovalCounts counts,
        IReadOnlyList<BundleApprovalItem> ordered, int threshold)
    {
        // Explicit field order, domain/version, null vs non-null length prefixes, invariant numbers and
        // canonical GUID strings. Row order is ordinal by canonical item UUID. No workflow state/version
        // or mutable approval decision is in this immutable content fingerprint.
        var canonical = new StringBuilder(Contract).Append('\n');
        void Add(string? value)
        {
            if (value is null) { canonical.Append("-1:"); return; }
            canonical.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
        void Id(Guid? value) => Add(value?.ToString("D"));
        void Number(long? value) => Add(value?.ToString(CultureInfo.InvariantCulture));

        Id(pin.TenantId); Id(pin.PlanId); Id(pin.TargetConnectionId); Id(pin.NamespaceId);
        Add(pin.DigestContract); Add(pin.ManifestHash); Add(pin.ContentHash);
        Id(pin.Policy.RevisionId); Number(pin.Policy.Revision); Add(pin.Policy.Digest); Number(threshold);
        Number(counts.Total); Number(counts.Eligible); Number(counts.Held); Number(counts.Blocked);
        Number(counts.Unchanged); Number(counts.Duplicate); Number(counts.Rejected);
        Number(ordered.Count);
        foreach (var item in ordered)
        {
            Id(item.Id); Add(item.State); Add(item.Operation); Add(item.LogicalDigest); Add(item.ReasonCode);
            Id(item.MemberId); Number(item.SourceRow); Add(item.EntityKind); Number(item.ExpectedTargetVersion);
            Id(item.CaseId); Number(item.CaseVersion);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }
}

internal sealed record BundleApprovalDecisionRuleResult(bool IsValid, string Code, string? ResultingApprovalState = null);

/// <summary>Pure normal initial decision constraints only. This does not check membership, role, verifier freshness,
/// plan/approval CAS, or database clock. Those application gates remain mandatory. No expiry renewal or successor.</summary>
internal static class BundleApprovalDecisionRules
{
    public static bool IsIndependent(Guid planCreatorId, Guid requesterId, Guid reviewerId) =>
        planCreatorId != Guid.Empty && requesterId != Guid.Empty && reviewerId != Guid.Empty &&
        reviewerId != planCreatorId && reviewerId != requesterId;

    public static BundleApprovalDecisionRuleResult Check(Guid planCreatorId, Guid requesterId, Guid reviewerId,
        string planState, string approvalState, string decision, string? reason,
        DateTimeOffset expiresAt, DateTimeOffset observedAt)
    {
        if (!IsIndependent(planCreatorId,requesterId,reviewerId))
            return new(false,"approval_not_independent");
        if (planState != "AwaitingApproval" || approvalState != "Pending")
            return new(false,"approval_not_pending");
        if (decision is not ("approve" or "reject"))
            return new(false,"invalid_decision");
        var normalizedReason = reason?.Trim();
        if (string.IsNullOrEmpty(normalizedReason) || normalizedReason.Length > 256 || normalizedReason.Any(char.IsControl))
            return new(false,"reason_required");
        if (observedAt == default || expiresAt <= observedAt)
            return new(false,"approval_expired");
        return new(true,"approval_business_rules_satisfied",decision == "approve" ? "Approved" : "Rejected");
    }
}
