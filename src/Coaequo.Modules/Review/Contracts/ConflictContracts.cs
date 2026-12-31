using Coaequo.Modules.Access.Contracts;

namespace Coaequo.Modules.Review.Contracts;

public record ConflictSummary(Guid Id,string EntityKind,string ReasonCode,string Risk,string State,long CaseVersion,
    string EvidenceDigest,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,bool IsStale,string[] AllowedActions);
public sealed record ConflictEvidence(Guid Id,string Kind,string EntityKind,string SourceSystem,Guid SourceConnectionId,
    Guid SnapshotId,long RowNumber,string RecordHash,string SnapshotHash,long SnapshotRevision,long? SourceVersion,
    string? IdentityDisplay=null,string? FieldCode=null,string? TargetId=null,long? TargetVersion=null,bool IsSelectable=false);
public sealed record ConflictDecisionReceipt(Guid Id,Guid ActorId,string Action,string Reason,DateTime DecidedAt,
    long ExpectedCaseVersion,long CaseVersion,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,string EvidenceDigest,
    Guid? SelectedEvidenceId=null,bool RequiresIndependentApproval=true);
public sealed record ConflictCaseDetail(Guid Id,string EntityKind,string ReasonCode,string Risk,string State,long CaseVersion,
    string EvidenceDigest,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,bool IsStale,string[] AllowedActions,
    ConflictEvidence[] Evidence,ConflictDecisionReceipt[] Decisions,bool DecisionsTruncated)
    : ConflictSummary(Id,EntityKind,ReasonCode,Risk,State,CaseVersion,EvidenceDigest,PolicyRevisionId,PolicyRevision,PolicyDigest,IsStale,AllowedActions);
public sealed record ConflictDecisionInput(long ExpectedCaseVersion,Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,
    string EvidenceDigest,string Action,string Reason,Guid? SelectedEvidenceId=null);

public interface IConflictCaseReader
{
    Task<ConflictCaseDetail> GetAsync(CurrentScope scope,Guid id,CancellationToken ct);
}
public sealed record ConflictResolutionPin(Guid TenantId,Guid NamespaceId,Guid CaseId,Guid GenerationId,long CaseVersion,
    ConflictDecisionReceipt Receipt);
public interface IConflictResolutionReader
{
    /// <summary>Current decision evidence only, never authority to link, approve or dispatch.</summary>
    Task<ConflictResolutionPin?> GetCurrentResolutionAsync(CurrentScope scope,Guid id,CancellationToken ct);
}
