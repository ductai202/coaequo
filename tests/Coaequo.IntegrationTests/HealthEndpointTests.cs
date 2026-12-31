using System.Net;
using Coaequo.Api;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Coaequo.IntegrationTests;

public sealed class HealthEndpointTests : IClassFixture<WebApplicationFactory<ApiMarker>>
{
    private readonly WebApplicationFactory<ApiMarker> factory;

    public HealthEndpointTests(WebApplicationFactory<ApiMarker> factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task Session_endpoint_never_suggests_authentication_for_an_anonymous_browser()
    {
        using var client=factory.CreateClient();
        using var response=await client.GetAsync("/api/v1/session",TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized,response.StatusCode);
        var body=await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("not_signed_in",body,StringComparison.Ordinal);
    }

    [Fact]
    public async Task Readiness_does_not_claim_available_without_postgres()
    {
        using var scopedFactory = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:App"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=1"
            })));
        using var client = scopedFactory.CreateClient();
        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }
}
