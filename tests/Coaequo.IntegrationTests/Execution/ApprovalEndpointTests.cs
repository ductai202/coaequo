using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Coaequo.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Coaequo.IntegrationTests.Execution;

// Fixture authentication is test-only. Actual production session/role behavior is also
// checked by the small Compose scenario using three distinct real Dex logins.
public sealed class ApprovalEndpointTests(ExecutionArbitrationFixture fixture) : IClassFixture<ExecutionArbitrationFixture>
{
    [Fact]
    public async Task Validated_plan_request_and_independent_approval_work_through_api_without_dispatch()
    {
        var ct=TestContext.Current.CancellationToken;
        const string identity="APPROVAL-HTTP-001";
        var plan=await fixture.CreateValidatedApiFixtureAsync(identity,ct);
        using var root=new WebApplicationFactory<ApiMarker>();
        using var factory=root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_,config)=>config.AddInMemoryCollection(fixture.AppSettings()));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new Actors(fixture.Tenant,fixture.Requester,fixture.Reviewer));
                services.AddAuthentication(o=>o.DefaultAuthenticateScheme=FixtureAuthentication.Scheme)
                    .AddScheme<AuthenticationSchemeOptions,FixtureAuthentication>(FixtureAuthentication.Scheme,_=>{});
            });
        });
        using var engineer=factory.CreateClient();
        engineer.DefaultRequestHeaders.Add("X-Approval-Fixture-Actor","requester");
        engineer.DefaultRequestHeaders.Add("X-CSRF-Token",FixtureAuthentication.Token);
        using var reviewer=factory.CreateClient();
        reviewer.DefaultRequestHeaders.Add("X-Approval-Fixture-Actor","reviewer");
        reviewer.DefaultRequestHeaders.Add("X-CSRF-Token",FixtureAuthentication.Token);

        var plans=await engineer.GetFromJsonAsync<JsonElement>("/api/v1/plans",ct);
        Assert.Contains(plans.GetProperty("items").EnumerateArray(),row=>row.GetProperty("id").GetGuid()==plan.Plan);

        using var request=await engineer.PostAsJsonAsync($"/api/v1/plans/{plan.Plan}/approval-requests",
            new {expectedVersion=1,reason="Review the pinned synthetic learner"},ct);
        Assert.Equal(HttpStatusCode.OK,request.StatusCode);
        var pending=await request.Content.ReadFromJsonAsync<JsonElement>(ct);
        var approvalId=pending.GetProperty("id").GetGuid();
        var hash=pending.GetProperty("contentHash").GetString();
        Assert.Equal("Pending",pending.GetProperty("state").GetString());

        var route=$"/api/v1/approvals/{approvalId}/decision";
        var decision=new {expectedVersion=1,decision="approve",reason="Checked exact approved scope"};
        using var self=await engineer.PostAsJsonAsync(route,decision,ct);
        Assert.Equal(HttpStatusCode.Forbidden,self.StatusCode);
        var rejected=await self.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("independent_approver_required",rejected.GetProperty("code").GetString());

        var queue=await reviewer.GetFromJsonAsync<JsonElement>("/api/v1/approvals",ct);
        Assert.Contains(queue.GetProperty("items").EnumerateArray(),row=>row.GetProperty("id").GetGuid()==approvalId);
        using var response=await reviewer.PostAsJsonAsync(route,decision,ct);
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var approved=await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("Approved",approved.GetProperty("state").GetString());
        Assert.Equal(hash,approved.GetProperty("contentHash").GetString());
        Assert.Equal(fixture.Reviewer,approved.GetProperty("reviewerId").GetGuid());

        using var repeat=await reviewer.PostAsJsonAsync(route,decision,ct);
        Assert.Equal(HttpStatusCode.Conflict,repeat.StatusCode);
        var approvedPlan=await engineer.GetFromJsonAsync<JsonElement>($"/api/v1/plans/{plan.Plan}",ct);
        Assert.Equal("Approved",approvedPlan.GetProperty("state").GetString());
        Assert.Equal((0L,0L,0L),await fixture.StatsAsync("secondary",identity,ct));
    }

    public sealed record Actors(Guid Tenant,Guid Requester,Guid Reviewer,Guid Operator=default);

    public sealed class FixtureAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logs,UrlEncoder encoder,Actors actors)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options,logs,encoder)
    {
        public new const string Scheme="test-approval-http";
        public const string Token="synthetic-csrf-approval-fixture";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var label=Request.Headers["X-Approval-Fixture-Actor"].ToString();
            if (label is not ("requester" or "reviewer" or "operator")) return Task.FromResult(AuthenticateResult.NoResult());
            var id=label=="requester"?actors.Requester:label=="reviewer"?actors.Reviewer:actors.Operator;
            List<Claim> claims=
            [
                new("actor_id",id.ToString("D")),
                new("tenant_id",actors.Tenant.ToString("D")),
                new(ClaimTypes.Name,label),
                new(ClaimTypes.Role,label=="operator"?"Operator":"Approver"),
                new("csrf",Token)
            ];
            if (label=="requester") claims.Add(new Claim(ClaimTypes.Role,"Engineer"));
            var principal=new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal,Scheme)));
        }
    }
}
