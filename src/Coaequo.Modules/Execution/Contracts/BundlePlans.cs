using Coaequo.Modules.Access.Contracts;

namespace Coaequo.Modules.Execution.Contracts;

/// <summary>Bounded verified-at-read evidence, not an approval, reservation, or dispatch permission.
/// A future admission must recompute and compare this exact version and scope under its own CAS.</summary>
public sealed record BundleValidationPin(Guid TenantId,Guid NamespaceId,Guid PlanId,long Version,
 Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string ManifestHash,string ContentHash,string DigestContract);
public interface IBundleValidationReader
{
    Task<BundleValidationPin?> VerifyAsync(CurrentScope scope,Guid id,CancellationToken ct);
    Task<BundleValidationPin?> VerifyForApprovalAsync(CurrentScope scope,Guid id,CancellationToken ct);
}

public sealed record BundleMemberInput(Guid SnapshotId,Guid? MappingId=null,long? MappingVersion=null);
public sealed record BundleCreate(Guid TargetConnectionId,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,BundleMemberInput[] Members);
public sealed record BundleValidate(long ExpectedVersion);
public sealed record BundlePlanSummary(Guid Id,int PlanShape,string State,long Version,Guid CreatedBy,DateTime CreatedAt,
 Guid TargetConnectionId,Guid NamespaceId,string LearnerContract,string TypedContract,bool AtomicParentPreconditions,
 Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string? ContentHash,string DigestContract,
 long Total,long Eligible,long Held,long Blocked,long Unchanged,long Duplicate,long Rejected,bool IsStale,string[] AllowedActions,
 string ManifestHash="",Guid? ApprovalId=null,Guid? ParentPlanId=null);
public sealed record BundleMemberView(Guid Id,Guid SnapshotId,Guid SourceConnectionId,Guid DatasetId,string SourceSystem,string EntityKind,
 string InputRole,string SnapshotHash,long SnapshotRevision,int SchemaVersion,string SchemaDigest,int ParserVersion,string ProjectionRevision,
 Guid? MappingId,long? MappingVersion,string? MappingHash,long Accepted,long Rejected);
public sealed record BundleImpact(string EntityKind,long Create,long Update,long Unchanged,long Held,long Blocked,long Duplicate,long Rejected,long Total);
public sealed record BundlePlanDetail(Guid Id,int PlanShape,string State,long Version,Guid CreatedBy,DateTime CreatedAt,
 Guid TargetConnectionId,Guid NamespaceId,string LearnerContract,string TypedContract,bool AtomicParentPreconditions,
 Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string? ContentHash,string DigestContract,
 long Total,long Eligible,long Held,long Blocked,long Unchanged,long Duplicate,long Rejected,bool IsStale,string[] AllowedActions,
 BundleMemberView[] Members,BundleImpact[] Impact,
 string ManifestHash="",Guid? ApprovalId=null,Guid? ParentPlanId=null);
public sealed record BundleItemView(Guid Id,Guid MemberId,long SourceRow,string EntityKind,string State,string Operation,
 string? ReasonCode,string? LogicalDigest,Guid? CaseId,long? CaseVersion,long? ExpectedTargetVersion,Guid? DuplicateOfItemId);
public sealed record BundleDependencyView(Guid Id,Guid ChildItemId,string ParentKind,Guid? ParentItemId,
 string ReferenceType,string State,string? ReasonCode,long? TargetVersion);
public sealed class BundleCapException(int memberCount,long rowCount,long byteCount):Exception("bundle_validation_cap_exceeded")
{
    public int MemberCount=>memberCount;
    public long RowCount=>rowCount;
    public long ByteCount=>byteCount;
    public const int MaxMembers=12;
    public const long MaxRows=500;
    public const long MaxBytes=4194304;
}
