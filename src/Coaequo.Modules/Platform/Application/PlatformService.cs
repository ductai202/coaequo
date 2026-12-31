using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Platform.Application;

public sealed class PlatformService(Store store)
{
    public async Task<IReadOnlyList<PlatformEntry>> ListAsync(
        string kind,Guid? cursor,CancellationToken ct)
    {
        var statement = kind switch
        {
            "tenants" => """
                SELECT id,name,status,version FROM platform.tenant_directory
                WHERE (@cursor::uuid IS NULL OR id>@cursor) ORDER BY id LIMIT 101
                """,
            "accounts" => """
                SELECT id,display_name AS Name,status,version FROM platform.account_directory
                WHERE (@cursor::uuid IS NULL OR id>@cursor) ORDER BY id LIMIT 101
                """,
            _ => throw new ScopeException("platform_view_missing",404)
        };
        await using var sql = await store.Platform.OpenConnectionAsync(ct);
        return (await sql.QueryAsync<PlatformEntry>(new CommandDefinition(
            statement,new { cursor },cancellationToken:ct))).AsList();
    }

    public async Task<IReadOnlyList<PlatformAuditEntry>> AuditAsync(Guid? cursor,CancellationToken ct)
    {
        await using var sql = await store.Platform.OpenConnectionAsync(ct);
        return (await sql.QueryAsync<PlatformAuditEntry>(new CommandDefinition("""
            SELECT id,actor_id AS ActorId,tenant_id AS TenantId,subject_id AS SubjectId,action,reason,happened_at AS HappenedAt
            FROM platform.lifecycle_audit WHERE (@cursor::uuid IS NULL OR id<@cursor)
            ORDER BY id DESC LIMIT 101
            """,new { cursor },cancellationToken:ct))).AsList();
    }

    public async Task<IReadOnlyList<PlatformJob>> JobsAsync(Guid? cursor,CancellationToken ct)
    {
        await using var sql=await store.Platform.OpenConnectionAsync(ct);
        return (await sql.QueryAsync<PlatformJob>(new CommandDefinition("""
            SELECT id,tenant_id AS TenantId,status,version,created_at AS CreatedAt,updated_at AS UpdatedAt
            FROM platform.job_status WHERE (@cursor::uuid IS NULL OR id>@cursor) ORDER BY id LIMIT 101
            """,new {cursor},cancellationToken:ct))).AsList();
    }

    public async Task<long> ParkAsync(Guid id,Guid actor,long expectedVersion,string reason,CancellationToken ct)
    {
        await using var sql=await store.Platform.OpenConnectionAsync(ct);
        var version=await sql.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT platform.park_job(@id,@actor,@expectedVersion,@reason,@auditId)
            """,new {id,actor,expectedVersion,reason,auditId=Guid.CreateVersion7()},cancellationToken:ct));
        return version??throw new ScopeException("platform_job_changed_or_not_parkable",409);
    }

    public async Task<long> ChangeStatusAsync(string kind,Guid id,Guid actor,long expectedVersion,
        string status,string reason,CancellationToken ct)
    {
        if (kind is not ("tenant" or "account") || status is not ("Active" or "Suspended"))
        {
            throw new ScopeException("invalid_status",400);
        }
        await using var sql = await store.Platform.OpenConnectionAsync(ct);
        var version = await sql.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT platform.change_status(@kind,@id,@actor,@expectedVersion,@status,@reason,@auditId)
            """,new { kind,id,actor,expectedVersion,status,reason,auditId=Guid.CreateVersion7() },cancellationToken:ct));
        return version ?? throw new ScopeException("platform_subject_changed_or_denied",409);
    }
}

public sealed record PlatformEntry(Guid Id, string Name, string Status, long Version);
public sealed record PlatformAuditEntry(
    Guid Id,Guid ActorId,Guid? TenantId,Guid SubjectId,string Action,string Reason,DateTime HappenedAt);

public sealed record PlatformJob(Guid Id,Guid TenantId,string Status,long Version,DateTime CreatedAt,DateTime UpdatedAt)
{
    public string[] AllowedActions => Status is "Scheduled" or "Running" or "Paused" ? ["park"] : [];
}
