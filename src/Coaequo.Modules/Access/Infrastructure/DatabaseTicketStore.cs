using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;

namespace Coaequo.Modules.Access.Infrastructure;

public sealed class DatabaseTicketStore(Store store) : ITicketStore
{
    public const string Scheme = "coaequo-session";

    public async Task<bool> CanSignInAsync(string issuer, string subject, bool platform, CancellationToken ct) =>
        await FindScopeAsync(issuer, subject, platform, ct) is not null;

    public async Task<bool> HasCurrentTenantRoleAsync(Guid tenantId, Guid actorId, string role, CancellationToken ct)
    {
        await using var sql = await store.Identity.OpenConnectionAsync(ct);
        return await sql.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM access.membership m
              JOIN access.account a ON a.id=m.actor_id AND a.status='Active'
              JOIN access.tenant t ON t.id=m.tenant_id AND t.status='Active'
              WHERE m.tenant_id=@tenantId AND m.actor_id=@actorId AND m.enabled AND @role=ANY(m.roles))
            """, new { tenantId, actorId, role }, cancellationToken: ct));
    }

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var issuer = ticket.Principal.FindFirstValue("iss");
        var subject = ticket.Principal.FindFirstValue("sub");
        var platform = ticket.Properties.Items.TryGetValue("scope",out var mode) && mode == "platform";
        if (issuer is null || subject is null)
        {
            throw new ScopeException("identity_missing", 403);
        }

        var selected = await FindScopeAsync(issuer, subject, platform, CancellationToken.None)
            ?? throw new ScopeException("scope_denied", 403);
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var csrf = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        DateTimeOffset? authenticatedAt=null;
        if(long.TryParse(ticket.Principal.FindFirstValue("auth_time"),NumberStyles.None,CultureInfo.InvariantCulture,out var seconds)
            && seconds>0 && seconds<=DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds())
        {
            authenticatedAt=DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        await using var sql = await store.Identity.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            INSERT INTO access.session(session_hash,actor_id,tenant_id,platform,csrf_token,authenticated_at,expires_at)
            VALUES (@hash,@actor,@tenant,@platform,@csrf,@authenticatedAt,clock_timestamp()+interval '4 hours')
            """, new { hash = Hash(key), actor = selected.ActorId, tenant = selected.TenantId, platform, csrf, authenticatedAt });
        return key;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket) => Task.CompletedTask;

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        await using var sql = await store.Identity.OpenConnectionAsync();
        var session = await sql.QuerySingleOrDefaultAsync<CurrentTicket>("""
            SELECT s.actor_id AS ActorId,s.tenant_id AS TenantId,a.display_name AS DisplayName,
                   COALESCE(t.name,'') AS TenantName,
                   array_to_json(CASE WHEN s.platform THEN ARRAY['PlatformAdmin'] ELSE m.roles END)::text AS RolesJson,
                   s.platform,s.csrf_token AS CsrfToken,s.created_at AS CreatedAt,s.expires_at AS ExpiresAt,s.authenticated_at AS AuthenticatedAt
            FROM access.session s
            JOIN access.account a ON a.id=s.actor_id AND a.status='Active'
            LEFT JOIN access.membership m ON m.actor_id=s.actor_id AND m.tenant_id=s.tenant_id AND m.enabled
            LEFT JOIN access.tenant t ON t.id=s.tenant_id AND t.status='Active'
            LEFT JOIN platform.platform_grant p ON p.actor_id=s.actor_id AND p.enabled
            WHERE s.session_hash=@hash AND s.expires_at>clock_timestamp()
              AND ((s.platform AND p.actor_id IS NOT NULL) OR (NOT s.platform AND m.actor_id IS NOT NULL AND t.id IS NOT NULL))
            """, new { hash = Hash(key) });
        if (session is null)
        {
            return null;
        }

        List<Claim> claims =
        [
            new("actor_id", session.ActorId.ToString("D")),
            new(ClaimTypes.Name, session.DisplayName),
            new("csrf", session.CsrfToken),
            new("platform", session.Platform ? "true" : "false")

        ];
        if (session.AuthenticatedAt is { } verifiedAuth)
        {
            claims.Add(new Claim("auth_time",new DateTimeOffset(verifiedAuth).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        }
        if (session.TenantId is { } tenantId)
        {
            claims.Add(new Claim("tenant_id", tenantId.ToString("D")));
            claims.Add(new Claim("tenant_name", session.TenantName));
        }
        claims.AddRange((JsonSerializer.Deserialize<string[]>(session.RolesJson)??[]).Select(role => new Claim(ClaimTypes.Role, role)));
        return new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)),
            new AuthenticationProperties
            {
                IssuedUtc = session.CreatedAt,
                ExpiresUtc = session.ExpiresAt,
                AllowRefresh = false
            }, Scheme);
    }

    public async Task RemoveAsync(string key)
    {
        await using var sql = await store.Identity.OpenConnectionAsync();
        await sql.ExecuteAsync("DELETE FROM access.session WHERE session_hash=@hash", new { hash = Hash(key) });
    }

    private async Task<SignInScope?> FindScopeAsync(string issuer, string subject, bool platform, CancellationToken ct)
    {
        await using var sql = await store.Identity.OpenConnectionAsync(ct);
        if (platform)
        {
            return await sql.QuerySingleOrDefaultAsync<SignInScope>(new CommandDefinition("""
                SELECT a.id AS ActorId,NULL::uuid AS TenantId FROM access.account a
                JOIN platform.platform_grant p ON p.actor_id=a.id AND p.enabled
                WHERE a.issuer=@issuer AND a.subject=@subject AND a.status='Active'
                """, new { issuer, subject }, cancellationToken: ct));
        }

        var candidates = (await sql.QueryAsync<SignInScope>(new CommandDefinition("""
            SELECT a.id AS ActorId,m.tenant_id AS TenantId FROM access.account a
            JOIN access.membership m ON m.actor_id=a.id AND m.enabled
            JOIN access.tenant t ON t.id=m.tenant_id AND t.status='Active'
            WHERE a.issuer=@issuer AND a.subject=@subject AND a.status='Active'
            ORDER BY m.tenant_id LIMIT 2
            """, new { issuer, subject }, cancellationToken: ct))).AsList();
        // S01 accounts are provisioned for one tenant scope. Ambiguity never selects another tenant.
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static byte[] Hash(string opaqueKey) => SHA256.HashData(Encoding.ASCII.GetBytes(opaqueKey));
    private sealed record SignInScope(Guid ActorId, Guid? TenantId);
    private sealed class CurrentTicket
    {
        public Guid ActorId { get; set; }
        public Guid? TenantId { get; set; }
        public string DisplayName { get; set; } = "";
        public string TenantName { get; set; } = "";
        public string RolesJson { get; set; } = "[]";
        public bool Platform { get; set; }
        public string CsrfToken { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? AuthenticatedAt { get; set; }
    }
}