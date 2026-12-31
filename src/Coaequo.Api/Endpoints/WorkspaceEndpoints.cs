using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;
using System.Text.Json;

namespace Coaequo.Api.Endpoints;

internal static class WorkspaceEndpoints
{
    internal static RouteGroupBuilder MapWorkspace(this RouteGroupBuilder api)
    {
        api.MapGet("/workspace/overview", async (HttpContext context, Store store, CancellationToken ct) =>
        {
            var scope = context.RequireTenant();
            await using var tx = await store.OpenAsync(scope.TenantId!.Value,ct);
            var counts = await tx.Connection.QuerySingleAsync<Overview>(new CommandDefinition("""
                SELECT (SELECT count(*) FROM access.membership WHERE tenant_id=@TenantId AND enabled) AS Members,
                       (SELECT count(*) FROM audit.audit_event WHERE tenant_id=@TenantId) AS AuditEvents
                """, new { scope.TenantId },tx.Transaction,cancellationToken:ct));
            return Results.Ok(new { name = scope.TenantName, counts.Members, counts.AuditEvents });
        });
        api.MapGet("/members", async (HttpContext context, Store store, Guid? cursor, CancellationToken ct) =>
        {
            var scope = context.RequireTenant("TenantAdmin", "Auditor");
            await using var tx = await store.OpenAsync(scope.TenantId!.Value,ct);
            var rows = (await tx.Connection.QueryAsync<MemberRow>(new CommandDefinition("""
                SELECT actor_id AS Id,display_name AS DisplayName,array_to_json(roles)::text AS RolesJson,enabled,version FROM access.membership
                WHERE tenant_id=@TenantId AND (@cursor::uuid IS NULL OR actor_id>@cursor)
                ORDER BY actor_id LIMIT 101
                """, new { scope.TenantId,cursor },tx.Transaction,cancellationToken:ct))).AsList();
            return Page(rows.Select(x=>x.ToView(scope)).ToArray(),x=>x.Id);
        });
        api.MapPost("/members/{id:guid}/role-changes", async (
            Guid id, RoleChange input, HttpContext context, Store store, CancellationToken ct) =>
        {
            var scope = context.RequireTenant("TenantAdmin");
            if (id == scope.ActorId || input.Roles is null || input.Roles.Length > 4 ||
                input.Roles.Any(role => role is not ("Engineer" or "Approver" or "Operator" or "Auditor")))
            {
                throw new ScopeException("role_change_denied",403);
            }
            var reason = CheckReason(input.Reason);
            await using var tx = await store.OpenAsync(scope.TenantId!.Value,ct);
            var row = await tx.Connection.QuerySingleOrDefaultAsync<MemberRow>(new CommandDefinition("""
                UPDATE access.membership SET roles=@roles,enabled=@Enabled,version=version+1
                WHERE tenant_id=@TenantId AND actor_id=@id AND version=@ExpectedVersion
                  AND NOT ('TenantAdmin'=ANY(roles))
                  AND EXISTS (SELECT 1 FROM access.membership admin WHERE admin.tenant_id=@TenantId
                              AND admin.actor_id=@ActorId AND admin.enabled AND 'TenantAdmin'=ANY(admin.roles))
                RETURNING actor_id AS Id,display_name AS DisplayName,array_to_json(roles)::text AS RolesJson,enabled,version
                """,new { scope.TenantId,scope.ActorId,id,roles=input.Roles.Distinct(StringComparer.Ordinal).ToArray(),
                    input.Enabled,input.ExpectedVersion },tx.Transaction,cancellationToken:ct))
                ?? throw new ScopeException("member_missing_or_changed",409);
            await AuditWriter.AppendAsync(tx,scope.TenantId.Value,scope.ActorId,"member.roles_changed",id,reason,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(row.ToView(scope));
        });
        api.MapGet("/audit", async (HttpContext context, Store store, Guid? cursor, CancellationToken ct) =>
        {
            var scope = context.RequireTenant("Auditor","Operator","Engineer","Approver","TenantAdmin");
            var rows = await AuditWriter.ReadAsync(store,scope.TenantId!.Value,cursor,100,ct);
            return Results.Ok(new { items = rows, nextCursor = rows.Count == 100 ? (Guid?)rows[^1].Id : null });
        });
        return api;
    }

    internal static IResult Page<T>(IReadOnlyList<T> rows, Func<T, Guid> id) => Results.Ok(new
    {
        items = rows.Take(100),
        nextCursor = rows.Count > 100 ? (Guid?)id(rows[99]) : null
    });

    internal static string CheckReason(string? reason)
    {
        var checkedReason = reason?.Trim();
        if (string.IsNullOrEmpty(checkedReason) || checkedReason.Length > 256 || checkedReason.Any(char.IsControl))
        {
            throw new ScopeException("reason_required",400);
        }
        return checkedReason;
    }

    internal sealed record RoleChange(string[] Roles, bool Enabled, long ExpectedVersion, string Reason);
    internal sealed record MemberView(Guid Id,string DisplayName,string[] Roles,bool Enabled,long Version,
        string[] AllowedActions,string[] AssignableRoles);
    internal sealed record MemberRow(Guid Id,string DisplayName,string RolesJson,bool Enabled,long Version)
    {
        internal MemberView ToView(CurrentScope scope)
        {
            var roles=JsonSerializer.Deserialize<string[]>(RolesJson)??[];
            var editable=scope.HasRole("TenantAdmin") && scope.ActorId!=Id && !roles.Contains("TenantAdmin",StringComparer.Ordinal);
            return new(Id,DisplayName,roles,Enabled,Version,editable?["role-changes"]:[],
                editable?["Engineer","Approver","Operator","Auditor"]:[]);
        }
    }
    internal sealed record Overview(long Members, long AuditEvents);
}
