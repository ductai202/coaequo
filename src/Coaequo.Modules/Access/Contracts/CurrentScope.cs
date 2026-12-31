using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Coaequo.Modules.Access.Contracts;

public sealed record CurrentScope(
    Guid ActorId, Guid? TenantId, string DisplayName, string TenantName,
    IReadOnlyList<string> Roles, bool Platform, string CsrfToken)
{
    public bool HasRole(string role) => Roles.Contains(role, StringComparer.Ordinal);

    public bool MatchesCsrf(string? token)
    {
        if (token is null || token.Length != CsrfToken.Length || token.Length == 0)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(CsrfToken),
            Encoding.UTF8.GetBytes(token));
    }
}

public sealed class ScopeException(string code, int statusCode) : Exception(code)
{
    public string Code => Message;
    public int StatusCode { get; } = statusCode;
}

public static class ScopeAuthorization
{
    public static CurrentScope RequireCurrent(this HttpContext context) =>
        context.Items[typeof(CurrentScope)] as CurrentScope
        ?? throw new ScopeException("not_signed_in", 401);

    public static CurrentScope RequireTenant(this HttpContext context, params string[] anyRole)
    {
        var scope = context.RequireCurrent();
        DemandTenant(scope, anyRole);
        return scope;
    }

    public static void DemandTenant(CurrentScope scope, params string[] anyRole)
    {
        if (scope.Platform || scope.TenantId is null || scope.TenantId == Guid.Empty
            || anyRole.Length > 0 && !anyRole.Any(scope.HasRole))
        {
            throw new ScopeException("scope_denied", 403);
        }
    }

    public static CurrentScope RequirePlatform(this HttpContext context)
    {
        var scope = context.RequireCurrent();
        if (!scope.Platform || scope.TenantId is not null || !scope.HasRole("PlatformAdmin"))
        {
            throw new ScopeException("platform_scope_denied", 403);
        }

        return scope;
    }
}
