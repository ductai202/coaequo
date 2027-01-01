using Coaequo.Modules.Execution.Domain;

namespace Coaequo.UnitTests.Execution;

public sealed class BundleRunLifecycleTests
{
    private static readonly DateTimeOffset Now=new(2027,1,1,0,0,0,TimeSpan.Zero);
    private static BundleExpiryFacts Expired()=>new(BundleApprovalDisposition.Approved,BundleRunPhase.Started,
        BundlePolicyRelation.Current,Now,Now,true,true,false);

    [Fact]
    public void Started_scope_parks_at_expiry_and_never_uses_pre_dispatch_renewal()
    {
        var facts=Expired();
        Assert.Equal(BundleExpiryPath.NoExpiryAction,BundleRunLifecycle.ClassifyExpiry(facts with {ExpiresAt=Now.AddTicks(1)}));
        Assert.Equal(BundleExpiryPath.ParkForFreshSuccessor,BundleRunLifecycle.ClassifyExpiry(facts));
        Assert.Equal(BundleExpiryPath.ParkForFreshSuccessor,BundleRunLifecycle.ClassifyExpiry(facts with {ExpiresAt=Now.AddTicks(-1)}));
        Assert.Equal(BundleExpiryPath.ParkForFreshSuccessor,BundleRunLifecycle.ClassifyExpiry(facts with {HasPriorExecution=false}));
    }

    [Fact]
    public void Only_verified_never_started_unchanged_scope_is_a_pre_dispatch_renewal_candidate()
    {
        var facts=Expired() with {RunPhase=BundleRunPhase.NotStarted,HasPriorExecution=false};
        Assert.Equal(BundleExpiryPath.PreDispatchRenewalCandidate,BundleRunLifecycle.ClassifyExpiry(facts));
        Assert.Equal(BundleExpiryPath.PreDispatchRenewalCandidate,BundleRunLifecycle.ClassifyExpiry(facts with {Approval=BundleApprovalDisposition.Pending}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(facts with {HasPriorExecution=true}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(facts with {HasPriorTransfer=true}));
        Assert.Equal(BundleExpiryPath.PolicyChangeRequired,BundleRunLifecycle.ClassifyExpiry(facts with {HasPriorTransfer=true,Policy=BundlePolicyRelation.Changed}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(facts with {HasPriorExecution=true,Policy=BundlePolicyRelation.Changed}));
    }

    [Fact]
    public void Rejection_policy_change_terminal_and_uncertainty_are_distinct()
    {
        var f=Expired();
        Assert.Equal(BundleExpiryPath.RejectedVeto,BundleRunLifecycle.ClassifyExpiry(f with {Approval=BundleApprovalDisposition.Rejected,Policy=BundlePolicyRelation.Changed}));
        Assert.Equal(BundleExpiryPath.PolicyChangeRequired,BundleRunLifecycle.ClassifyExpiry(f with {Policy=BundlePolicyRelation.Changed,ExpiresAt=Now.AddDays(1)}));
        Assert.Equal(BundleExpiryPath.TerminalNoResume,BundleRunLifecycle.ClassifyExpiry(f with {RunPhase=BundleRunPhase.Terminal}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {Policy=BundlePolicyRelation.Unverified}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {EvidenceComplete=false}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {RunPhase=BundleRunPhase.Unknown}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {Approval=BundleApprovalDisposition.Unknown}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {Approval=(BundleApprovalDisposition)999}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {Policy=(BundlePolicyRelation)999}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {RunPhase=(BundleRunPhase)999}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {ExpiresAt=default}));
        Assert.Equal(BundleExpiryPath.HoldForVerification,BundleRunLifecycle.ClassifyExpiry(f with {Approval=BundleApprovalDisposition.Pending}));
    }

    private static BundleRemainingItemFacts Pending()=>new("Pending","create",true,true,true,0,0,null,null,false,false,false,false);

    [Fact]
    public void Only_explicit_previous_scope_never_sent_pending_items_are_potential_successor_items()
    {
        var item=Pending();
        Assert.True(BundleRunLifecycle.IsPotentialSuccessorItem(item));
        Assert.True(BundleRunLifecycle.IsPotentialSuccessorItem(item with {Operation="update"}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {ExplicitlySelected=false}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {PreviouslySelected=false}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {EvidenceComplete=false}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {Sequence=1}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {LeaseEpoch=1}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {LeaseUntil=Now}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {EffectId=Guid.NewGuid()}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {HasTargetEffect=true}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {HasWriteAttempt=true}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {HasUnresolvedOwner=true}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {HasPriorTransfer=true}));
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(item with {Operation="merge"}));
    }

    [Theory]
    [InlineData("Applied")]
    [InlineData("Sending")]
    [InlineData("Unknown")]
    [InlineData("Held")]
    [InlineData("Blocked")]
    [InlineData("Unchanged")]
    [InlineData("Duplicate")]
    [InlineData("Rejected")]
    [InlineData("Transferred")]
    [InlineData("RetryWait")]
    [InlineData("Unsupported")]
    public void No_non_pending_item_is_a_successor_write_candidate(string state)=>
        Assert.False(BundleRunLifecycle.IsPotentialSuccessorItem(Pending() with {State=state}));
}
