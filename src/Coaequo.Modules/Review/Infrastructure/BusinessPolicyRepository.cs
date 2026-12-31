using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Domain;
using Dapper;

namespace Coaequo.Modules.Review.Infrastructure;

internal static class BusinessPolicyRepository
{
    internal static async Task<BusinessPolicyRevision?> CurrentAsync(ScopedTransaction tx,CancellationToken ct) =>
        await tx.Connection.QuerySingleOrDefaultAsync<BusinessPolicyRevision>(new CommandDefinition("""
            SELECT r.tenant_id AS TenantId,r.id,r.revision,r.policy_contract AS PolicyContract,
              r.record_threshold AS RecordThreshold,r.content_hash AS ContentHash,r.activated_by AS ActivatedBy,
              r.activation_reason AS ActivationReason,r.activated_at AS ActivatedAt
            FROM review.business_policy_current c JOIN review.business_policy_revision r
              ON r.tenant_id=c.tenant_id AND r.revision=c.revision AND r.id=c.revision_id
            WHERE c.tenant_id=@tenant
            """,new {tenant=tx.TenantId},tx.Transaction,cancellationToken:ct));

    internal static Task<long?> ActivateSyntheticAsync(ScopedTransaction tx,Guid actor,long expected,Guid id,
        int threshold,string reason,CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT review.activate_synthetic_policy(@tenant,@actor,@expected,@id,@threshold,@reason)
            """,new {tenant=tx.TenantId,actor,expected,id,threshold,reason},tx.Transaction,cancellationToken:ct));

    internal static Task<bool> HasCurrentAnyRoleAsync(ScopedTransaction tx,Guid actor,string[] roles,CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM unnest(@roles::text[]) AS r(role)
                WHERE access.actor_has_role(@tenant,@actor,r.role))
            """,new {tenant=tx.TenantId,actor,roles},tx.Transaction,cancellationToken:ct));
}
