using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;

namespace Coaequo.UnitTests.Review;

public sealed class BundleRequestIdentityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly Guid Plan = Guid.NewGuid();
    private static readonly Guid Item1 = Guid.NewGuid();
    private static readonly Guid Item2 = Guid.NewGuid();
    private static readonly BundleSuccessorMappingInput Mapping1 = new(Guid.NewGuid(), Guid.NewGuid(), 4);
    private static readonly BundleSuccessorMappingInput Mapping2 = new(Guid.NewGuid(), Guid.NewGuid(), 3);
    private static readonly string Digest = new('a', 64);
    private static readonly BundleSuccessorRequest Successor = new(5, Digest, [Item1, Item2], Guid.NewGuid(), 2, Digest, [Mapping1, Mapping2], "Synthetic review");
    private static readonly BundleApprovalRenewInput Renewal = new(5, 2, Digest, "Synthetic review");

    [Fact]
    public void Successor_identity_is_stable_under_ordering_and_changes_for_distinct_request_content()
    {
        string Hash(BundleSuccessorRequest input, Guid? actor = null) =>
            BundleRequestIdentity.Successor(Tenant, actor ?? Actor, Plan, input, input.Reason.Trim());
        var baseline = Hash(Successor);
        Assert.Equal(baseline, Hash(Successor with { SelectedItemIds = [Item2, Item1], Mappings = [Mapping2, Mapping1], Reason = " Synthetic review " }));
        Assert.NotEqual(baseline, Hash(Successor with { ExpectedPlanVersion = 6 }));
        Assert.NotEqual(baseline, Hash(Successor with { Mappings = [Mapping1 with { MappingVersion = 5 }, Mapping2] }));
        Assert.NotEqual(baseline, Hash(Successor with { Mappings = [Mapping1 with { MappingId = Guid.NewGuid() }, Mapping2] }));
        Assert.NotEqual(baseline, Hash(Successor with { SelectedItemIds = [Item1] }));
        Assert.NotEqual(baseline, Hash(Successor with { Reason = "Different reason" }));
        Assert.NotEqual(baseline, Hash(Successor, Guid.NewGuid()));
        Assert.Equal(64, baseline.Length);
    }

    [Fact]
    public void Renewal_identity_changes_for_versions_reason_scope_and_actor()
    {
        string Hash(BundleApprovalRenewInput input, Guid? actor = null) =>
            BundleRequestIdentity.Renewal(Tenant, actor ?? Actor, Plan, input, input.Reason.Trim());
        var baseline = Hash(Renewal);
        Assert.Equal(baseline, Hash(Renewal with { Reason = " Synthetic review " }));
        Assert.NotEqual(baseline, Hash(Renewal with { ExpectedPlanVersion = 6 }));
        Assert.NotEqual(baseline, Hash(Renewal with { ExpectedApprovalVersion = 3 }));
        Assert.NotEqual(baseline, Hash(Renewal with { ContentHash = new string('b', 64) }));
        Assert.NotEqual(baseline, Hash(Renewal with { Reason = "Different reason" }));
        Assert.NotEqual(baseline, Hash(Renewal, Guid.NewGuid()));
        Assert.Equal(64, baseline.Length);
    }
}
