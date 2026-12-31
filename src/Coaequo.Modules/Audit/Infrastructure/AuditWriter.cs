using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Audit.Infrastructure;

public static class AuditWriter
{
    // Events deliberately carry restricted metadata, not the underlying learner values.
    public static async Task AppendAsync(
        ScopedTransaction tx, Guid tenantId, Guid actorId, string action,
        Guid subjectId, string? reason, CancellationToken ct)
    {
        if (tx.TenantId != tenantId || action.Length is < 1 or > 80 || reason?.Length > 256)
        {
            throw new ArgumentException("Audit scope or reason is invalid.");
        }

        await tx.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
            VALUES (@tenantId,@id,@actorId,@action,@subjectId,@reason)
            """, new { tenantId, id = Guid.CreateVersion7(), actorId, action, subjectId, reason },
            tx.Transaction, cancellationToken: ct));
    }

    public static async Task<IReadOnlyList<AuditEntry>> ReadAsync(
        Store store, Guid tenantId, Guid? after, int limit, CancellationToken ct)
    {
        await using var tx = await store.OpenAsync(tenantId, ct);
        return (await tx.Connection.QueryAsync<AuditEntry>(new CommandDefinition("""
            SELECT id,actor_id AS ActorId,action,subject_id AS SubjectId,reason,happened_at AS HappenedAt
            FROM audit.audit_event WHERE tenant_id=@tenantId AND (@after::uuid IS NULL OR id < @after)
            ORDER BY id DESC LIMIT @limit
            """, new { tenantId, after, limit = Math.Clamp(limit, 1, 100) },
            tx.Transaction, cancellationToken: ct))).AsList();
    }
}

public sealed record AuditEntry(
    Guid Id, Guid ActorId, string Action, Guid SubjectId, string? Reason, DateTime HappenedAt);
