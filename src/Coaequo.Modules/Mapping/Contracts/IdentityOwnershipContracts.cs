using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Contracts;

/// <summary>Scope must come from a verified sealed member and trusted execution namespace.</summary>
public sealed record IdentitySourceScope(Guid TenantId, Guid NamespaceId, EntityKind EntityKind,
    Guid SourceConnectionId, string SourceSystem);
public sealed record TargetIdentityScope(Guid TenantId, Guid NamespaceId, EntityKind EntityKind, string NaturalIdentity);
public enum LinkEvidenceState { Unavailable, Absent, Present }
/// <summary>Echoes the exact link lookup key, including the canonical identity checked against existing
/// source pins and aliases. A reader hold must remain unavailable, not be treated as an absent link.</summary>
public sealed record IdentityLinkEvidence(IdentitySourceScope Query, string SourceExternalId,
    string QueriedNaturalIdentity, LinkEvidenceState State, EntityLinkRef? Link, string? HoldReason = null)
{
    public static IdentityLinkEvidence FromLookup(IdentitySourceScope verifiedScope, EntityLinkQuery query, EntityLinkLookup lookup)
    {
        // Echo the actual queried fields, not the expected row or returned link. The matcher validates
        // that they are the intended source and canonical key before using any result.
        var actualScope = verifiedScope with
        {
            NamespaceId = query.NamespaceId, EntityKind = query.EntityKind, SourceConnectionId = query.SourceConnectionId
        };
        var state = lookup.HoldReason is not null ? LinkEvidenceState.Unavailable
            : lookup.Link is null ? LinkEvidenceState.Absent : LinkEvidenceState.Present;
        return new(actualScope, query.SourceExternalId, query.Identity, state, lookup.Link, lookup.HoldReason);
    }
}
public enum TargetReadbackState { Unavailable, Absent, Present }
public sealed record TargetIdentityCandidate(TargetIdentityScope Scope, string TargetId, long TargetVersion,
    string? LegalName = null, string? LoginEmail = null);
/// <summary>Query is the exact canonical key. Records may include other scoped similarity candidates.
/// Present/Absent are verified at-read evidence from a trusted reader, never inferred from an empty CSV.
/// This is not proof that old senders are fenced or a prior Unknown is settled.</summary>
public sealed record IdentityTargetReadback(TargetIdentityScope Query, TargetReadbackState State,
    bool VerifiedAtRead, IReadOnlyList<TargetIdentityCandidate> Records);
public enum IdentityOwnerState { NotVerified, Unresolved, Clear }
public sealed record IdentityOwnerEvidence(TargetIdentityScope Query, IdentityOwnerState State);
public sealed record IdentityMatchRequest(IdentitySourceScope Scope, SourceRecordRef Row, PolicyRevisionRef Policy,
    IdentityLinkEvidence Link, IdentityTargetReadback Readback, IdentityOwnerEvidence PriorOwner);
public enum IdentityDisposition { Held, Conflict, CreateCandidate, MatchedExisting }
/// <summary>Only a pure identity candidate; no link mutation, approval, or dispatch authority.</summary>
public sealed record IdentityMatchDecision(IdentityDisposition Disposition, string Reason, IdentitySourceScope Source,
    string? SourceExternalId, long SourceRowNumber, string SourceRowHash, string? NaturalIdentity,
    PolicyRevisionRef Policy, TargetIdentityCandidate? Target)
{
    public bool IsCandidate => Disposition is IdentityDisposition.CreateCandidate or IdentityDisposition.MatchedExisting;
}

/// <summary>Only versions in the very same trusted authority lineage and revision contract are comparable.
/// Target CAS version is deliberately absent.</summary>
public sealed record AuthorityVersionDomain(Guid TenantId, string AuthoritySystem, Guid SourceConnectionId, EntityKind EntityKind,
    string SourceExternalId, string RevisionContract);
public sealed record AuthorityRevision(AuthorityVersionDomain Domain, long? SourceRevision, bool Verified);
public sealed record FieldTargetEvidence(TargetIdentityScope Scope, string TargetId, long TargetVersion,
    string TargetField, SourceValueKind Presence, object? Value, AuthorityRevision? PriorAuthorityRevision);
public enum EnrollmentProgressState { Unknown, NotStarted, InProgress, MandatoryCompleted, Mismatch }
public sealed record EnrollmentProgressEvidence(TargetIdentityScope Scope, Guid SourceConnectionId, string SourceSystem,
    EnrollmentProgressState State, bool Verified, string EvidenceDigest);
public enum RequestedFieldAction { Set, Clear, Merge, Deactivate }
public sealed record FieldOwnershipRequest(IdentityMatchDecision Identity, SourceRecordRef Row, TransformOutcome Proposed,
    FieldTargetEvidence? Target, AuthorityRevision? SourceRevision,
    EnrollmentProgressEvidence? Progress = null, RequestedFieldAction Action = RequestedFieldAction.Set);
public enum FieldDisposition { HoldConflict, HoldRisk, Unchanged, RetainTarget, UseSource }
/// <summary>UseSource is a candidate for the later validated item payload, never authority to dispatch.
/// Other decisions carry no candidate field value.</summary>
public sealed record FieldOwnershipDecision(string TargetField, FieldDisposition Disposition, string Reason,
    PolicyRevisionRef Policy, string SourceRowHash, object? CandidateValue = null)
{
    public bool IsHeld => Disposition is FieldDisposition.HoldConflict or FieldDisposition.HoldRisk;
}
