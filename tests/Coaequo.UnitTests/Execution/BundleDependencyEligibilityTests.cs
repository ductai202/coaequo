using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Execution;

public sealed class BundleDependencyEligibilityTests
{
    private static readonly Guid Tenant=Guid.NewGuid(), Namespace=Guid.NewGuid(), Plan=Guid.NewGuid(), Parent=Guid.NewGuid(), Child=Guid.NewGuid(), Connection=Guid.NewGuid();
    private const string Identity="000042", ExternalId="source-42";
    private static BundleParentPin Pin()=>new(Tenant,Namespace,Plan,Child,EntityKind.Enrollment,EntityKind.Learner,Identity,
        Connection,ExternalId,Parent,null,null,null);
    private static EntityLinkRef Link()=>new(Tenant,Namespace,EntityKind.Learner,Connection,ExternalId,Identity,"42",5,Parent);
    private static BundleTargetLookup Readback()=>new(Namespace,"learner",Identity,"found",false,false,
        [new("42",5,new string('a',64),JsonSerializer.SerializeToElement(new{synthetic=true}),"create",null,null)]);
    private static BundleParentFacts Proven()=>new(Tenant,Plan,Parent,"Applied",true,false,true,Link(),Readback());

    [Fact]
    public void Exact_applied_parent_proof_is_a_read_reference_not_a_dispatch_grant()
    {
        Assert.Equal(BundleParentEligibility.VerifiedReference,BundleDependencyEligibility.Evaluate(Pin(),Proven()));
        Assert.Equal(BundleParentEligibility.UnsupportedCapability,BundleDependencyEligibility.Evaluate(Pin(),Proven() with {AtomicParentPreconditions=false}));
        Assert.Equal(BundleParentEligibility.Unverified,BundleDependencyEligibility.Evaluate(Pin(),Proven() with {CurrentEvidenceVerified=false}));
        Assert.Equal(BundleParentEligibility.ParentUncertain,BundleDependencyEligibility.Evaluate(Pin(),Proven() with {ParentPossiblyUnsettled=true}));
    }

    [Theory]
    [InlineData("Pending","WaitingForParent")]
    [InlineData("Sending","WaitingForParent")]
    [InlineData("Unknown","ParentUncertain")]
    [InlineData("Held","ParentBlocked")]
    [InlineData("Blocked","ParentBlocked")]
    [InlineData("Rejected","ParentBlocked")]
    [InlineData("Transferred","ParentBlocked")]
    [InlineData("Unchanged","MissingReference")]
    public void Non_applied_planned_parent_does_not_unlock_child(string state,string expected)=>
        Assert.Equal(expected,BundleDependencyEligibility.Evaluate(Pin(),Proven() with {ParentState=state}).ToString());

    [Fact]
    public void Wrong_scope_link_or_plan_is_never_a_reference()
    {
        var p=Pin();var f=Proven();var l=Link();
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {TenantId=Guid.NewGuid()}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {ParentPlanId=Guid.NewGuid()}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {ParentItemId=Guid.NewGuid()}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Link=l with {NamespaceId=Guid.NewGuid()}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Link=l with {EntityKind=EntityKind.Course}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Link=l with {Identity="000043"}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Link=l with {SourceConnectionId=Guid.NewGuid()}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Link=l with {SourceExternalId="other"}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Lookup=Readback() with {CanonicalNamespaceId=Guid.NewGuid()}}));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p,f with {Lookup=Readback() with {EntityKind="course"}}));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p,f with {Link=null}));
    }

    [Theory]
    [InlineData("-000042","source-42")]
    [InlineData("abc","source-42")]
    [InlineData("000042","-source")]
    [InlineData("000042","source/42")]
    [InlineData("000042","nguồn")]
    public void Matched_but_invalid_V2_source_tokens_are_not_references(string identity,string sourceExternalId)
    {
        var pin=Pin() with {ParentIdentity=identity,SourceExternalId=sourceExternalId};
        var facts=Proven() with {Link=Link() with {Identity=identity,SourceExternalId=sourceExternalId},
            Lookup=Readback() with {Identity=identity}};
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(pin,facts));
    }

    [Fact]
    public void Stale_ambiguous_and_absent_target_readback_fail_closed()
    {
        var p=Pin();var f=Proven();var r=Readback();
        Assert.Equal(BundleParentEligibility.ReferenceChanged,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Records=[r.Records[0] with {TargetVersion=6}]}}));
        Assert.Equal(BundleParentEligibility.ReferenceChanged,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Records=[r.Records[0] with {TargetId="43"}]}}));
        Assert.Equal(BundleParentEligibility.Unverified,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Proof="duplicate",Records=[r.Records[0],r.Records[0]]}}));
        Assert.Equal(BundleParentEligibility.Unverified,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Proof="inconclusive",Records=[]}}));
        Assert.Equal(BundleParentEligibility.ReferenceChanged,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Proof="absentAtRead",Records=[]}}));
        Assert.Equal(BundleParentEligibility.Unverified,BundleDependencyEligibility.Evaluate(p,f with {Lookup=r with {Records=[]}}));
    }

    [Fact]
    public void Existing_parent_requires_explicit_separately_approved_link_and_current_exact_version()
    {
        var oldPlan=Guid.NewGuid();var p=Pin() with {PlannedParentItemId=null,ApprovedLinkItemId=Parent,ApprovedTargetId="42",ApprovedTargetVersion=5};
        var f=Proven() with {ParentPlanId=oldPlan,ParentState="Unchanged"};
        Assert.Equal(BundleParentEligibility.VerifiedReference,BundleDependencyEligibility.Evaluate(p,f));
        Assert.Equal(BundleParentEligibility.ReferenceChanged,BundleDependencyEligibility.Evaluate(p with {ApprovedTargetVersion=4},f));
        Assert.Equal(BundleParentEligibility.ScopeMismatch,BundleDependencyEligibility.Evaluate(p with {ApprovedLinkItemId=Guid.NewGuid()},f));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {ApprovedLinkItemId=null},f));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {PlannedParentItemId=Parent},f));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {ApprovedTargetVersion=null},f));
    }

    [Fact]
    public void Only_learner_or_course_to_enrollment_layers_and_independent_branches()
    {
        var p=Pin();var f=Proven();
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {ChildKind=EntityKind.Course},f));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {ParentKind=EntityKind.Enrollment},f));
        Assert.Equal(BundleParentEligibility.MissingReference,BundleDependencyEligibility.Evaluate(p with {ChildItemId=Parent},f));
        var courseIdentity=new string('A',64);
        var course=p with {ParentKind=EntityKind.Course,ParentIdentity=courseIdentity};
        var courseFacts=f with {Link=Link() with {EntityKind=EntityKind.Course,Identity=courseIdentity},
            Lookup=Readback() with {EntityKind="course",Identity=courseIdentity}};
        Assert.Equal(BundleParentEligibility.VerifiedReference,BundleDependencyEligibility.Evaluate(course,courseFacts));
        Assert.Equal(BundleParentEligibility.ParentUncertain,BundleDependencyEligibility.Evaluate(p,f with {ParentState="Unknown"}));
        Assert.Equal(BundleParentEligibility.VerifiedReference,BundleDependencyEligibility.Evaluate(course,courseFacts));
    }
}
