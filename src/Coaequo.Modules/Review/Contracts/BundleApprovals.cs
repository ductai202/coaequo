namespace Coaequo.Modules.Review.Contracts;

public sealed record BundleApprovalRequestInput(long ExpectedPlanVersion, string ContentHash, string Reason);

public sealed record BundleApprovalDecisionInput(long ExpectedPlanVersion, long ExpectedApprovalVersion,
    string ContentHash, string Decision, string Reason);

public sealed record BundleApprovalRenewInput(long ExpectedPlanVersion, long ExpectedApprovalVersion,
    string ContentHash, string Reason);

public sealed record BundleApprovalScopeItem(Guid ItemId, Guid MemberId, long SourceRow, string EntityKind,
    string State, string Operation, string? LogicalDigest, long? ExpectedTargetVersion, string? ReasonCode,
    Guid? CaseId, long? CaseVersion);

public sealed record BundleApprovalSummary(Guid Id, Guid PlanId, string State, string PlanState,
    long PlanVersion, long ApprovalVersion, string ContentHash, string ManifestHash, string ScopeHash,
    Guid PolicyRevisionId, long PolicyRevision, string PolicyDigest, Guid NamespaceId, Guid TargetConnectionId,
    Guid RequesterId, Guid CreatorId, Guid? ReviewerId, string Reason, string? DecisionReason,
    DateTime CreatedAt, DateTime ExpiresAt, DateTime? DecidedAt,
    long Total, long Eligible, long Held, long Blocked, long Unchanged, long Duplicate, long Rejected,
    bool IsStale, string[] AllowedActions,
    Guid? SupersedesApprovalId = null, int RecordThreshold = 0, bool ExceedsRecordThreshold = false);

public sealed record BundleApprovalView(Guid Id, Guid PlanId, string State, string PlanState,
    long PlanVersion, long ApprovalVersion, string ContentHash, string ManifestHash, string ScopeHash,
    Guid PolicyRevisionId, long PolicyRevision, string PolicyDigest, Guid NamespaceId, Guid TargetConnectionId,
    Guid RequesterId, Guid CreatorId, Guid? ReviewerId, string Reason, string? DecisionReason,
    DateTime CreatedAt, DateTime ExpiresAt, DateTime? DecidedAt,
    long Total, long Eligible, long Held, long Blocked, long Unchanged, long Duplicate, long Rejected,
    bool IsStale, string[] AllowedActions, BundleApprovalScopeItem[] ScopeItems,
    Guid? SupersedesApprovalId = null, int RecordThreshold = 0, bool ExceedsRecordThreshold = false);

public sealed record BundleSuccessorMappingInput(Guid SnapshotId, Guid MappingId, long MappingVersion);

public sealed record BundleSuccessorRequest(long ExpectedPlanVersion, string RequestFingerprint,
    Guid[] SelectedItemIds, Guid PolicyRevisionId, long PolicyRevision, string PolicyDigest,
    BundleSuccessorMappingInput[] Mappings, string Reason);
