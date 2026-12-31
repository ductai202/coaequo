using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Mapping;

public sealed class FieldOwnershipEvaluatorTests
{
    [Fact]
    public void Newer_verified_authority_lineage_allows_difference_and_target_CAS_is_not_comparator()
    {
        var request = Request("legalName", "New Name", "Old Name");
        var result = FieldOwnershipEvaluator.Evaluate(request);
        Assert.Equal(FieldDisposition.UseSource,result.Disposition);
        Assert.Equal("New Name",result.CandidateValue);
        Assert.Equal(request.Identity.Policy,result.Policy);
        Assert.Equal(request.Row.Hash,result.SourceRowHash);
        // Source 42 is older than unrelated CAS 91 but newer than same-authority source version 41.
        Assert.Equal(91L,request.Target!.TargetVersion);
        Assert.Equal(FieldDisposition.UseSource,FieldOwnershipEvaluator.Evaluate(request with
        {
            Target = request.Target with { TargetVersion = 912345L },
            Identity = request.Identity with { Target = request.Identity.Target! with { TargetVersion = 912345L } }
        }).Disposition);
    }

    [Fact]
    public void Equal_or_older_or_unverified_or_unrelated_versions_hold_a_difference()
    {
        var request = Request("legalName", "New Name", "Old Name");
        var prior = request.Target!.PriorAuthorityRevision!;
        foreach (var changedPrior in new AuthorityRevision?[]
        {
            null, prior with { SourceRevision = null }, prior with { SourceRevision = 0 }, prior with { SourceRevision = 42 },
            prior with { SourceRevision = 43 }, prior with { Verified = false },
            prior with { Domain = prior.Domain with { TenantId = Guid.NewGuid() } },
            prior with { Domain = prior.Domain with { SourceConnectionId = Guid.NewGuid() } },
            prior with { Domain = prior.Domain with { EntityKind = EntityKind.Course } },
            prior with { Domain = prior.Domain with { SourceExternalId = "other" } },
            prior with { Domain = prior.Domain with { AuthoritySystem = "LegacyLms" } },
            prior with { Domain = prior.Domain with { RevisionContract = "another-clock" } }
        })
        {
            AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
                { Target = request.Target with { PriorAuthorityRevision = changedPrior } }));
        }
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with { SourceRevision = null }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { SourceRevision = request.SourceRevision! with { SourceRevision = 99 } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { SourceRevision = request.SourceRevision! with { Verified = false } }));
    }

    [Fact]
    public void Identical_valid_authorized_value_needs_no_fabricated_version_comparator()
    {
        var request = Request("legalName", "Same Name", "Same Name");
        var result = FieldOwnershipEvaluator.Evaluate(request with
        {
            SourceRevision = null,
            Target = request.Target! with { PriorAuthorityRevision = null }
        });
        Assert.Equal(FieldDisposition.Unchanged,result.Disposition);
        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData("displayName")]
    [InlineData("language")]
    [InlineData("preferences")]
    public void Target_owned_fields_are_retained_and_never_payload(string field)
    {
        var result = FieldOwnershipEvaluator.Evaluate(Request(field,"Legacy","Target"));
        Assert.Equal(FieldDisposition.RetainTarget,result.Disposition);
        Assert.Null(result.CandidateValue);
    }

    [Theory]
    [InlineData(SourceValueKind.Missing)]
    [InlineData(SourceValueKind.Null)]
    [InlineData(SourceValueKind.Empty)]
    [InlineData(SourceValueKind.Placeholder)]
    public void Missing_null_empty_placeholder_never_clear_existing_and_required_creation_holds(SourceValueKind presence)
    {
        var request = Request("legalName", "New Name", "Old Name");
        var proposed = request.Proposed with { Presence = presence, Value = null };
        var retained = FieldOwnershipEvaluator.Evaluate(request with { Proposed = proposed });
        Assert.Equal(FieldDisposition.RetainTarget,retained.Disposition);
        Assert.Null(retained.CandidateValue);
        AssertHeld(FieldOwnershipEvaluator.Evaluate(CreateRequest("legalName","New Name") with { Proposed = proposed }));
    }

    [Theory]
    [InlineData(RequestedFieldAction.Clear)]
    [InlineData(RequestedFieldAction.Merge)]
    [InlineData(RequestedFieldAction.Deactivate)]
    public void Destructive_actions_stay_held_even_with_newer_authority(RequestedFieldAction action)
    {
        var result = FieldOwnershipEvaluator.Evaluate(Request("legalName","New Name","Old Name") with { Action=action });
        Assert.Equal(FieldDisposition.HoldRisk,result.Disposition);
        Assert.Null(result.CandidateValue);
    }

    [Fact]
    public void LoginEmail_and_deactivation_held_even_when_other_authority_checks_pass()
    {
        var email = Request("loginEmail","new@example.invalid","old@example.invalid");
        Assert.Equal(FieldDisposition.HoldRisk,FieldOwnershipEvaluator.Evaluate(email).Disposition);
        Assert.Equal(FieldDisposition.HoldRisk,FieldOwnershipEvaluator.Evaluate(Request("status","Inactive","Active")).Disposition);
        Assert.Equal(FieldDisposition.HoldRisk,FieldOwnershipEvaluator.Evaluate(CreateRequest("loginEmail","new@example.invalid")).Disposition);
        Assert.Equal(FieldDisposition.Unchanged,FieldOwnershipEvaluator.Evaluate(Request("status","Inactive","Inactive")).Disposition);
    }

    [Fact]
    public void Unknown_unsupported_invalid_or_evidence_only_fields_never_become_candidates()
    {
        foreach (var request in new[]
        {
            Request("hireDate","2024-04-03","2024-04-02"), // V1 maps this optional field; fictional T02 ownership is not defined.
            Request("unknown","new","old"),
            Request("status","9","Active"),
            Request("legalName",123,"Name"),
            Request("legalName","   ","Name"),
            Request("legalName","New","Old") with { Proposed = new("legalName",SourceValueKind.Value,"unsafe","invalid_transform") },
            Request("legalName","New","Old") with { Identity = Request("legalName","New","Old").Identity with
                { Source = Request("legalName","New","Old").Identity.Source with { SourceSystem = "TargetExport" } } },
            Request("legalName","New","Old") with { Identity = Request("legalName","New","Old").Identity with
                { Source = Request("legalName","New","Old").Identity.Source with { SourceSystem = "LegacyLms" } } }
        })
            AssertHeld(FieldOwnershipEvaluator.Evaluate(request));
    }

    [Fact]
    public void Natural_key_change_held_and_create_projection_not_silently_retargeted()
    {
        AssertHeld(FieldOwnershipEvaluator.Evaluate(Request("employeeNumber","000002","000001")));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(CreateRequest("employeeNumber","000002")));
        Assert.Equal(FieldDisposition.UseSource, FieldOwnershipEvaluator.Evaluate(CreateRequest("employeeNumber","000001")).Disposition);
        AssertHeld(FieldOwnershipEvaluator.Evaluate(CreateRequest("courseRevision","01",EntityKind.Course)));
        Assert.Equal(FieldDisposition.UseSource,FieldOwnershipEvaluator.Evaluate(CreateRequest("courseRevision","02",EntityKind.Course)).Disposition);
        AssertHeld(FieldOwnershipEvaluator.Evaluate(CreateRequest("sessionStartDate","03/04/2024",EntityKind.Enrollment)));
    }

    [Fact]
    public void Different_or_missing_scope_target_row_or_identity_proof_is_held()
    {
        var request = Request("legalName","New","Old");
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with { Target = null }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Target = request.Target! with { TargetId = "new-id" } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Target = request.Target! with { TargetVersion = 90 } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Target = request.Target! with { TargetField = "title" } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Target = request.Target! with { Presence = SourceValueKind.Missing, Value = "contradiction" } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Target = request.Target! with { Scope = request.Target.Scope with { TenantId = Guid.NewGuid() } } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Row = request.Row with { Hash = new string('d',64) } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with
            { Identity = request.Identity with { Disposition = IdentityDisposition.Held } }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(CreateRequest("legalName","Name") with { Target = request.Target }));
    }

    [Fact]
    public void Completion_needs_affirmative_same_scoped_verified_mandatory_progress_evidence()
    {
        var request = Request("enrollmentStatus","Completed","InProgress",EntityKind.Enrollment);
        var progress = new EnrollmentProgressEvidence(request.Identity.Target!.Scope,Guid.NewGuid(),"LegacyLms",
            EnrollmentProgressState.MandatoryCompleted,true,new string('e',64));
        Assert.Equal(FieldDisposition.UseSource,FieldOwnershipEvaluator.Evaluate(request with { Progress = progress }).Disposition);
        foreach (var unsupported in new EnrollmentProgressEvidence?[]
        {
            null, progress with { State = EnrollmentProgressState.InProgress }, progress with { State = EnrollmentProgressState.Unknown },
            progress with { State = EnrollmentProgressState.Mismatch }, progress with { Verified = false },
            progress with { SourceSystem = "LegacyTms" }, progress with { SourceConnectionId = Guid.Empty },
            progress with { EvidenceDigest = "unbound" },
            progress with { Scope = progress.Scope with { NaturalIdentity = new string('a',64) } }
        })
            AssertHeld(FieldOwnershipEvaluator.Evaluate(request with { Progress = unsupported }));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(Request("enrollmentStatus","Completed","Completed",EntityKind.Enrollment)));
        AssertHeld(FieldOwnershipEvaluator.Evaluate(Request("enrollmentStatus","InProgress","Completed",EntityKind.Enrollment)
            with { Progress = progress with { State = EnrollmentProgressState.InProgress } }));
    }

    [Fact]
    public void Source_version_metadata_is_pinned_separately_and_never_a_field_write()
    {
        var request = Request("sourceVersion",42L,41L);
        var result = FieldOwnershipEvaluator.Evaluate(request);
        Assert.Equal(FieldDisposition.RetainTarget,result.Disposition);
        Assert.Equal("source_version_metadata_only",result.Reason);
        Assert.Null(result.CandidateValue);
        AssertHeld(FieldOwnershipEvaluator.Evaluate(request with { Proposed = request.Proposed with { Value = 91L } }));
    }

    private static FieldOwnershipRequest Request(string field,object value,object old,EntityKind kind=EntityKind.Learner)
    {
        var request = IdentityMatcherTests.Request(kind);
        var matched = new IdentityMatchDecision(IdentityDisposition.MatchedExisting,"fixture",request.Scope,
            request.Row.ExternalId,request.Row.RowNumber,request.Row.Hash,request.Row.NaturalIdentity,request.Policy,
            IdentityMatcherTests.Candidate(request));
        var domain = new AuthorityVersionDomain(request.Scope.TenantId,request.Scope.SourceSystem,request.Scope.SourceConnectionId,kind,
            request.Row.ExternalId!,"synthetic-file-v1");
        return new(matched,request.Row,new(field,SourceValueKind.Value,value,null),
            new(matched.Target!.Scope,matched.Target.TargetId,matched.Target.TargetVersion,field,SourceValueKind.Value,old,new(domain,41L,true)),
            new(domain,42L,true));
    }

    private static FieldOwnershipRequest CreateRequest(string field,object value,EntityKind kind=EntityKind.Learner)
    {
        var request = Request(field,value,value,kind);
        return request with { Identity = request.Identity with { Disposition=IdentityDisposition.CreateCandidate,Target=null },Target=null };
    }

    private static void AssertHeld(FieldOwnershipDecision result)
    {
        Assert.True(result.IsHeld,result.Reason);
        Assert.Null(result.CandidateValue);
    }
}
