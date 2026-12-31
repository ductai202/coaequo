using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Contracts;

/// <summary>Server-derived current source_evidence member, not a request body. LegacyLms enrollment only.</summary>
internal sealed record LmsEvidenceMemberPin(Guid TenantId, Guid NamespaceId, Guid MemberId, Guid SourceConnectionId,
    Guid DatasetId, Guid SnapshotId, string ContentHash, int SchemaVersion, long SnapshotVersion,
    string SchemaDigest, int ParserVersion, string ProjectionRevision);

internal enum LmsEvidenceReadState { Unavailable, Stale, CurrentSealedComplete }

/// <summary>Echo of the exact server-scoped query. CurrentSealedComplete attests the actual current sealed snapshot
/// and a complete identity lookup (including any duplicates), not simply a nonempty CSV or a client claim.</summary>
internal sealed record ScopedLmsEvidenceRead(Guid MemberId, TargetIdentityScope Query, SealedSnapshot Snapshot,
    LmsEvidenceReadState State, IReadOnlyList<SourceRecordRef> MatchingRows);

/// <summary>Constructed only by validation with all declared scoped, selected LMS enrollment evidence members.
/// The calling validation service verifies the TMS row from its sealed source member, resolves actual current
/// membership and policy, and rechecks pins under its normal admission control. This pure validator does not query the DB.</summary>
internal sealed record SyntheticProgressEvidenceRequest(IdentitySourceScope EnrollmentSource, SourceRecordRef EnrollmentRow,
    string LearnerIdentity, string CourseIdentity, PolicyRevisionRef Policy, BusinessPolicyRevision CurrentPolicy,
    IReadOnlyList<LmsEvidenceMemberPin> Members, IReadOnlyList<ScopedLmsEvidenceRead> Reads);

internal sealed record SyntheticModuleEvidence(string ModuleCode, string State, long Version);

/// <summary>Immutable references for later manifest hashing/audit. No target write, approval, or progress operation.</summary>
internal sealed record SyntheticProgressProof(TargetIdentityScope Scope, PolicyRevisionRef Policy,
    string Contract, string LearnerIdentity, string CourseIdentity, string CourseCode, string CourseRevision, string SessionStartDate,
    Guid EnrollmentSourceConnectionId, string EnrollmentSourceExternalId, long EnrollmentSourceRowNumber,
    string EnrollmentSourceRowHash, long EnrollmentSourceVersion, LmsEvidenceMemberPin EvidenceMember,
    string EvidenceExternalId, long EvidenceRowNumber, string EvidenceRowHash, long EvidenceSourceVersion,
    IReadOnlyList<SyntheticModuleEvidence> RequiredModules, IReadOnlyList<LmsEvidenceMemberPin> QueriedMembers, string Digest);

internal sealed record SyntheticProgressEvidenceDecision(string Reason, EnrollmentProgressEvidence? Evidence = null,
    SyntheticProgressProof? Proof = null);
