using Coaequo.Modules.Execution.Domain;

namespace Coaequo.UnitTests.Execution;

public sealed class ExecutionSafetyTests
{
    [Theory]
    [InlineData("  001234  ","001234")]
    [InlineData("  edu-001  ","EDU-001")]
    [InlineData("drift/alias",null)]
    [InlineData("Ä001",null)]
    [InlineData("",null)]
    public void Target_identity_matches_only_the_validated_simulator_contract(string raw,string? expected) =>
        Assert.Equal(expected, ExecutionSafety.CanonicalIdentity(raw));

    [Fact]
    public void Approval_requires_independent_current_review_and_exact_unexpired_scope()
    {
        var t = new DateTimeOffset(2026,12,30,0,0,0,TimeSpan.Zero);
        var proof = new ApprovalCheck(Guid.NewGuid(),Guid.NewGuid(),"expected","expected",t.AddMinutes(1),t,true,true);
        Assert.True(ExecutionSafety.ApprovalCurrent(proof));
        Assert.False(ExecutionSafety.ApprovalCurrent(proof with { Reviewer=proof.Requester }));
        Assert.False(ExecutionSafety.ApprovalCurrent(proof with { RequiredHash="drifted" }));
        Assert.False(ExecutionSafety.ApprovalCurrent(proof with { ReviewerCurrent=false }));
        Assert.False(ExecutionSafety.ApprovalCurrent(proof with { TargetContractCurrent=false }));
        Assert.False(ExecutionSafety.ApprovalCurrent(proof with { ExpiresAt=t }));
    }

    [Fact]
    public void Observed_match_alone_does_not_release_an_unfenced_effect()
    {
        Assert.False(ExecutionSafety.CanReleaseObserved(new(true,false,false,false,false)));
        Assert.False(ExecutionSafety.CanReleaseObserved(new(true,true,false,false,false)));
        Assert.False(ExecutionSafety.CanReleaseObserved(new(false,true,true,false,false)));
        Assert.True(ExecutionSafety.CanReleaseObserved(new(true,true,true,false,false)));
        Assert.True(ExecutionSafety.CanReleaseObserved(new(true,false,false,true,true)));
    }
}
