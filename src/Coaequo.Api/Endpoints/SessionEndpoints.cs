using System.Globalization;
using System.Security.Claims;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Access.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Coaequo.Api.Endpoints;

internal static class SessionEndpoints
{
    internal const string ExternalScheme = "dex";

    internal static void AddSessionAuthentication(this WebApplicationBuilder builder)
    {
        var local = builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Coaequo:Oidc:AllowHttp");
        builder.Services.AddSingleton<DatabaseTicketStore>();
        var authentication = builder.Services.AddAuthentication(DatabaseTicketStore.Scheme)
            .AddCookie(DatabaseTicketStore.Scheme, options =>
            {
                options.Cookie.Name = local ? "coaequo.session" : "__Host-coaequo.session";
                options.Cookie.Path = "/";
                options.Cookie.SecurePolicy = local ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.HttpOnly = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(4);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = 401;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddOptions<CookieAuthenticationOptions>(DatabaseTicketStore.Scheme)
            .Configure<DatabaseTicketStore>((options, tickets) => options.SessionStore = tickets);

        var authority = builder.Configuration["Coaequo:Oidc:Authority"];
        if (string.IsNullOrEmpty(authority))
        {
            return;
        }
        authentication.AddOpenIdConnect(ExternalScheme, options =>
        {
            options.Authority = authority;
            options.RequireHttpsMetadata = !local;
            options.ClientId = builder.Configuration["Coaequo:Oidc:ClientId"] ?? "coaequo";
            options.ClientSecret = builder.Configuration["Coaequo:Oidc:ClientSecret"];
            options.SignInScheme = DatabaseTicketStore.Scheme;
            options.MapInboundClaims = false;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.SaveTokens = false;
            options.GetClaimsFromUserInfoEndpoint = false;
            options.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;
            options.ClaimActions.Clear();
            options.Scope.Clear();
            options.Scope.Add("openid");
            if (local)
            {
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                if (builder.Configuration["Coaequo:Oidc:BackchannelAddress"] is { } backchannel)
                {
                    options.BackchannelHttpHandler = new DevelopmentDexBackchannel(new Uri(authority),new Uri(backchannel));
                }
            }
            options.Events.OnRedirectToIdentityProvider = context =>
            {
                if (context.Properties.Items.TryGetValue("scope",out var requested) && requested=="platform")
                {
                    context.ProtocolMessage.Prompt="login";
                    context.ProtocolMessage.SetParameter("max_age","0");
                }
                return Task.CompletedTask;
            };
            options.Events.OnTokenValidated = async context =>
            {
                var issuer = context.Principal?.FindFirstValue("iss");
                var subject = context.Principal?.FindFirstValue("sub");
                var platform = context.Properties?.Items.TryGetValue("scope",out var mode) == true && mode == "platform";
                if (issuer is null || subject is null || !await context.HttpContext.RequestServices
                    .GetRequiredService<DatabaseTicketStore>()
                    .CanSignInAsync(issuer, subject, platform, context.HttpContext.RequestAborted))
                {
                    context.Fail("identity_not_provisioned");
                }
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.Redirect("/signin?error=identity_unavailable");
                return Task.CompletedTask;
            };
        });
    }

    internal static RouteGroupBuilder MapSession(this RouteGroupBuilder api)
    {
        api.MapGet("/session/signin", async (HttpContext context, IAuthenticationSchemeProvider schemes,
            string? returnUrl, string? scope) =>
        {
            if (await schemes.GetSchemeAsync(ExternalScheme) is null)
            {
                return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?> { ["code"] = "oidc_unconfigured" });
            }

            var properties = new AuthenticationProperties
            {
                RedirectUri = LocalReturnUrl(returnUrl)
            };
            properties.Items["scope"] = scope == "platform" ? "platform" : "tenant";
            return Results.Challenge(properties, [ExternalScheme]);
        });
        api.MapGet("/session", (HttpContext context) =>
        {
            var scope = context.RequireCurrent();
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                scope.ActorId,scope.DisplayName,scope.TenantId,scope.TenantName,scope.Roles,scope.Platform,scope.CsrfToken,
                allowedActions = scope.HasRole("Engineer")
                    ? new[] { "connection-create", "dataset-import", "mapping-create", "plan-create" }
                    : Array.Empty<string>()
            });
        });
        api.MapPost("/session/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(DatabaseTicketStore.Scheme);
            return Results.NoContent();
        });
        return api;
    }

    internal static async Task AssignScopeAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/v1") && !path.Equals("/api/v1/session/signin"))
        {
            var principal = context.User;
            if (principal.Identity?.IsAuthenticated != true ||
                !Guid.TryParse(principal.FindFirstValue("actor_id"), out var actor))
            {
                throw new ScopeException("not_signed_in", 401);
            }
            var scope = new CurrentScope(actor,
                Guid.TryParse(principal.FindFirstValue("tenant_id"), out var tenantId) ? tenantId : null,
                principal.Identity.Name ?? "", principal.FindFirstValue("tenant_name") ?? "",
                principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray(),
                principal.FindFirstValue("platform") == "true", principal.FindFirstValue("csrf") ?? "");
            context.Items[typeof(CurrentScope)] = scope;
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)
                && !scope.MatchesCsrf(context.Request.Headers["X-CSRF-Token"].ToString()))
            {
                throw new ScopeException("csrf_required", 403);
            }
        }
        await next(context);
    }

    internal static void RequireRecentLogin(HttpContext context)
    {
        if (!long.TryParse(context.User.FindFirstValue("auth_time"), CultureInfo.InvariantCulture, out var seconds)
            || DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(seconds) > TimeSpan.FromMinutes(15))
        {
            throw new ScopeException("fresh_sign_in_required", 403);
        }
    }

    internal static string LocalReturnUrl(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal)
        && !value.Contains('\\') && !value.Any(char.IsControl) ? value : "/";

    private sealed class DevelopmentDexBackchannel(Uri issuer,Uri service) : DelegatingHandler(new HttpClientHandler
    {
        AllowAutoRedirect = false
    })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri && uri.Scheme == issuer.Scheme
                && uri.Host == issuer.Host && uri.Port == issuer.Port)
            {
                request.RequestUri = new UriBuilder(uri) { Host = service.Host, Port = service.Port, Scheme = service.Scheme }.Uri;
            }
            return base.SendAsync(request,cancellationToken);
        }
    }
}
