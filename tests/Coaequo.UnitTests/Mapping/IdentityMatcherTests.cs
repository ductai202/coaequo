using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Mapping;

public sealed class IdentityMatcherTests
{
    private static readonly Guid Tenant = Guid.Parse("42424242-0000-4000-8000-000000000001");
    private static readonly Guid Namespace = Guid.Parse("42424242-0000-4000-8000-000000000002");
    private static readonly Guid Connection = Guid.Parse("42424242-0000-4000-8000-000000000003");
    private static readonly PolicyRevisionRef Policy = new(Guid.Parse("42424242-0000-4000-8000-000000000004"), 1, new string('a', 64));
    private static readonly Guid Item = Guid.Parse("42424242-0000-4000-8000-000000000005");

    [Fact]
    public void Unique_canonical_learner_and_equivalent_unicode_name_match()
    {
        var input = Request();
        var result = IdentityMatcher.Match(input with
        {
            Readback = Present(input, Candidate(input, name: "Nguye\u0302\u0303n AN"))
        });
        Assert.Equal(IdentityDisposition.MatchedExisting, result.Disposition);
        Assert.Equal("unique_canonical_match", result.Reason);
        Assert.Equal("target-1", result.Target!.TargetId);
        Assert.Equal(91L, result.Target.TargetVersion);
        Assert.Equal(Policy, result.Policy);
        Assert.Equal(input.Row.Hash, result.SourceRowHash);
        Assert.Equal("000001", result.Target.Scope.NaturalIdentity);
    }

    [Fact]
    public void Verified_link_wins_over_other_similarity_but_only_same_current_target_id()
    {
        var input = Request();
        var link = Link(input);
        var same = Candidate(input, name: "Renamed Person");
        var competing = Candidate(input, identity: "000002", id: "target-2", name: "Nguyễn An");
        var result = IdentityMatcher.Match(input with
        {
            Link = input.Link with { State = LinkEvidenceState.Present, Link = link },
            Readback = Present(input, same, competing)
        });
        Assert.Equal(IdentityDisposition.MatchedExisting, result.Disposition);
        Assert.Equal("established_link_match", result.Reason);
        Assert.Equal(91L, result.Target!.TargetVersion); // historical link version is 7, current CAS is 91
        var replaced = IdentityMatcher.Match(input with
        {
            Link = input.Link with { State = LinkEvidenceState.Present, Link = link },
            Readback = Present(input, same with { TargetId = "new-id" })
        });
        AssertHeld(replaced, "established_link_conflict");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { State = LinkEvidenceState.Present, Link = link },
            Readback = Absent(input) }), "established_link_unproven");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { State = LinkEvidenceState.Present, Link = link with { TargetVersion = 99 } },
            Readback = Present(input, same) }), "established_link_unproven");
    }

    [Fact]
    public void Conflicting_names_and_duplicate_canonical_targets_never_auto_link()
    {
        var input = Request();
        AssertHeld(IdentityMatcher.Match(input with { Readback = Present(input, Candidate(input, name: "Someone else")) }),
            "learner_name_conflict");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Present(input, Candidate(input, name: null)) }),
            "learner_name_conflict");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Present(input, Candidate(input), Candidate(input,id: "duplicate")) }),
            "multiple_canonical_targets");
    }

    [Fact]
    public void Equal_name_or_shared_mailbox_across_distinct_natural_keys_only_creates_manual_candidate()
    {
        var input = Request();
        foreach (var alternative in new[]
        {
            Candidate(input, identity: "000002", name: "Unrelated", email: "SHARED@EXAMPLE.INVALID"),
            Candidate(input, identity: "000003", name: "Nguyễn An", email: "other@example.invalid")
        })
        {
            var result = IdentityMatcher.Match(input with { Readback = Absent(input, alternative) });
            AssertHeld(result, "similarity_requires_review");
        }
        var unique = IdentityMatcher.Match(input with { Readback = Absent(input) });
        Assert.Equal(IdentityDisposition.CreateCandidate, unique.Disposition);
        Assert.Null(unique.Target);
    }

    [Fact]
    public void Scope_and_ownership_and_missing_evidence_fail_closed()
    {
        var input = Request();
        AssertHeld(IdentityMatcher.Match(input with { PriorOwner = input.PriorOwner with { State = IdentityOwnerState.Unresolved } }), "unresolved_identity_owner");
        AssertHeld(IdentityMatcher.Match(input with { PriorOwner = input.PriorOwner with { State = IdentityOwnerState.NotVerified } }), "unresolved_identity_owner");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { State = LinkEvidenceState.Unavailable } }), "link_evidence_unavailable");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { Query = input.Scope with { TenantId = Guid.NewGuid() } } }), "link_evidence_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { SourceExternalId = "different" } }), "link_evidence_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(input with { PriorOwner = input.PriorOwner with { Query = Query(input) with { EntityKind = EntityKind.Course } } }), "owner_evidence_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Absent(input) with { VerifiedAtRead = false } }), "target_readback_unproven");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Absent(input) with
            { Query = Query(input) with { NamespaceId = Guid.NewGuid() } } }), "target_readback_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Present(input,
            Candidate(input) with { Scope = Query(input) with { TenantId = Guid.NewGuid() } }) }), "target_candidate_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(input with { Link = input.Link with { State = LinkEvidenceState.Present,
            Link = Link(input) with { SourceConnectionId = Guid.NewGuid() } } }), "established_link_conflict");
        AssertHeld(IdentityMatcher.Match(input with { Row = input.Row with { IdentityProblem = "session_date_ambiguous", NaturalIdentity = null } }),
            "invalid_source_identity");
        AssertHeld(IdentityMatcher.Match(input with { Scope = input.Scope with { SourceSystem = "TargetExport" } }), "source_not_writable");
        AssertHeld(IdentityMatcher.Match(input with { Readback = Present(input, []) }), "target_readback_inconsistent");
    }

    [Fact]
    public void Absence_for_old_natural_identity_cannot_authorize_reused_external_id_at_new_identity()
    {
        var oldIdentity = Request(EntityKind.Course, revision: "01");
        var newIdentity = Request(EntityKind.Course, revision: "02");
        Assert.Equal(oldIdentity.Scope, newIdentity.Scope);
        Assert.Equal(oldIdentity.Row.ExternalId, newIdentity.Row.ExternalId);
        Assert.NotEqual(oldIdentity.Row.NaturalIdentity, newIdentity.Row.NaturalIdentity);

        // Link evidence was queried for the old canonical key. The new target readback and owner evidence
        // are valid for the new key, but do not establish that the old source pin or link can be ignored.
        AssertHeld(IdentityMatcher.Match(newIdentity with { Link = oldIdentity.Link }), "link_evidence_scope_mismatch");
        AssertHeld(IdentityMatcher.Match(newIdentity with
        {
            Link = oldIdentity.Link with { State = LinkEvidenceState.Present, Link = Link(newIdentity) },
            Readback = Present(newIdentity, Candidate(newIdentity))
        }), "link_evidence_scope_mismatch");
        Assert.Equal(IdentityDisposition.CreateCandidate, IdentityMatcher.Match(newIdentity).Disposition);
    }

    [Fact]
    public void Link_reader_hold_never_becomes_absence_or_fallback_even_if_result_has_no_link()
    {
        var input = Request();
        var query = new EntityLinkQuery(input.Scope.NamespaceId,input.Scope.EntityKind,input.Scope.SourceConnectionId,
            input.Row.ExternalId!,input.Row.NaturalIdentity!);
        foreach (var lookup in new EntityLinkLookup[]
        {
            new(null,"OwnerUnresolved"), new(null,""), new(Link(input),"provenance_unverified")
        })
        {
            var evidence = IdentityLinkEvidence.FromLookup(input.Scope,query,lookup);
            Assert.Equal(LinkEvidenceState.Unavailable,evidence.State);
            Assert.Equal(query.Identity,evidence.QueriedNaturalIdentity);
            AssertHeld(IdentityMatcher.Match(input with { Link = evidence }),"link_evidence_unavailable");
            AssertHeld(IdentityMatcher.Match(input with { Link = evidence with
                { State = LinkEvidenceState.Absent, Link = null } }),"link_evidence_unavailable");
        }
        var absent = IdentityLinkEvidence.FromLookup(input.Scope,query,new(null,null));
        Assert.Equal(LinkEvidenceState.Absent,absent.State);
        Assert.Equal(IdentityDisposition.CreateCandidate,IdentityMatcher.Match(input with { Link = absent }).Disposition);
        var present = IdentityLinkEvidence.FromLookup(input.Scope,query,new(Link(input),null));
        Assert.Equal(LinkEvidenceState.Present,present.State);
        Assert.Equal(IdentityDisposition.MatchedExisting,IdentityMatcher.Match(input with
            { Link = present, Readback = Present(input,Candidate(input)) }).Disposition);
        var foreignQuery = IdentityLinkEvidence.FromLookup(input.Scope,query with { NamespaceId = Guid.NewGuid() },new(null,null));
        AssertHeld(IdentityMatcher.Match(input with { Link = foreignQuery }),"link_evidence_scope_mismatch");
    }

    [Fact]
    public void Course_revision_and_enrollment_date_use_projected_composite_identity_without_rederiving_it()
    {
        var courseOne = Request(EntityKind.Course, revision: "01");
        var courseTwo = Request(EntityKind.Course, revision: "02");
        Assert.NotEqual(courseOne.Row.NaturalIdentity, courseTwo.Row.NaturalIdentity);
        Assert.Equal(IdentityDisposition.CreateCandidate, IdentityMatcher.Match(courseTwo with
        {
            Readback = Absent(courseTwo, Candidate(courseOne))
        }).Disposition);
        var sessionOne = Request(EntityKind.Enrollment, date: "2024-04-03");
        var sessionTwo = Request(EntityKind.Enrollment, date: "2024-04-04");
        Assert.NotEqual(sessionOne.Row.NaturalIdentity, sessionTwo.Row.NaturalIdentity);
        Assert.Equal(IdentityDisposition.MatchedExisting, IdentityMatcher.Match(sessionTwo with
        {
            Readback = Present(sessionTwo, Candidate(sessionOne), Candidate(sessionTwo, id: "target-2"))
        }).Disposition);
        var ambiguous = Request(EntityKind.Enrollment, date: "03/04/2024");
        Assert.Equal("session_date_ambiguous", ambiguous.Row.IdentityProblem);
        AssertHeld(IdentityMatcher.Match(ambiguous), "invalid_source_identity");
    }

    internal static IdentityMatchRequest Request(EntityKind kind = EntityKind.Learner, string revision = "02", string date = "2024-04-03")
    {
        var cells = new Dictionary<string, SourceValue>
        {
            ["tms_id"] = SourceValue.FromCell("SHARED-001"),
            ["emp_no"] = SourceValue.FromCell("000001"),
            ["legal_name"] = SourceValue.FromCell("Nguyễn An"),
            ["usr_mail"] = SourceValue.FromCell("shared@example.invalid"),
            ["course_code"] = SourceValue.FromCell("000042"),
            ["course_revision"] = SourceValue.FromCell(revision),
            ["session_start_date"] = SourceValue.FromCell(date)
        };
        var projection = EntityIdentityProjector.Project(new("LegacyTms",kind),cells);
        var row = new SourceRecordRef(2,new string('b',64),cells)
        {
            ExternalId = projection.ExternalId,
            NaturalIdentity = projection.NaturalIdentity,
            IdentityProblem = projection.IdentityProblem,
            SourceVersion = 42
        };
        var scope = new IdentitySourceScope(Tenant, Namespace, kind, Connection, "LegacyTms");
        var query = new TargetIdentityScope(Tenant, Namespace, kind, row.NaturalIdentity ?? "invalid");
        return new(scope, row, Policy, new(scope,row.ExternalId!,query.NaturalIdentity,LinkEvidenceState.Absent,null),
            new(query, TargetReadbackState.Absent,true,[]), new(query,IdentityOwnerState.Clear));
    }

    internal static TargetIdentityScope Query(IdentityMatchRequest input) =>
        new(input.Scope.TenantId, input.Scope.NamespaceId, input.Scope.EntityKind,input.Row.NaturalIdentity!);
    internal static TargetIdentityCandidate Candidate(IdentityMatchRequest input, string? identity = null,
        string id = "target-1", string? name = "Nguyễn An", string email = "shared@example.invalid") =>
        new(Query(input) with { NaturalIdentity = identity ?? input.Row.NaturalIdentity! },id,91L,name,email);
    internal static IdentityTargetReadback Present(IdentityMatchRequest input, params TargetIdentityCandidate[] records) =>
        new(Query(input),TargetReadbackState.Present,true,records);
    internal static IdentityTargetReadback Absent(IdentityMatchRequest input, params TargetIdentityCandidate[] records) =>
        new(Query(input),TargetReadbackState.Absent,true,records);
    private static EntityLinkRef Link(IdentityMatchRequest input) =>
        new(input.Scope.TenantId,input.Scope.NamespaceId,input.Scope.EntityKind,input.Scope.SourceConnectionId,
            input.Row.ExternalId!,input.Row.NaturalIdentity!,"target-1",7L,Item);
    private static void AssertHeld(IdentityMatchDecision decision,string reason)
    {
        Assert.Contains(decision.Disposition,new[]{IdentityDisposition.Held,IdentityDisposition.Conflict});
        Assert.Equal(reason,decision.Reason);
        Assert.Null(decision.Target);
    }
}
