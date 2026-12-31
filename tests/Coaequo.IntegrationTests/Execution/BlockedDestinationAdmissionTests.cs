
namespace Coaequo.IntegrationTests.Execution;

public sealed class BlockedDestinationAdmissionTests(ExecutionArbitrationFixture fixture)
    : IClassFixture<ExecutionArbitrationFixture>
{
    [Fact]
    public async Task Oldest_unavailable_destination_does_not_block_healthy_destination_in_same_tenant()
    {
        var ct=TestContext.Current.CancellationToken;
        var blocked=await fixture.SeedPlanAsync("primary","BLOCKED-HEAD-01","Fixture blocked",ct);
        var healthy=await fixture.SeedPlanAsync("secondary","HEALTHY-NEXT-01","Fixture healthy",ct);
        fixture.DisableTargetBinding("primary");
        Assert.True(await fixture.Dispatcher().ProcessOneAsync(fixture.Tenant,ct));
        Assert.Equal("Pending",(await fixture.LoadAsync(blocked,ct)).State);
        Assert.Equal("Applied",(await fixture.LoadAsync(healthy,ct)).State);
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("primary","BLOCKED-HEAD-01",ct));
        Assert.Equal((1L,1L,1L),await fixture.StatsAsync("secondary","HEALTHY-NEXT-01",ct));
    }
}
