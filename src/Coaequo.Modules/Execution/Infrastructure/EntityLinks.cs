using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Execution.Infrastructure;

internal static class EntityLinks
{
    internal static Task<bool> HasConflictAsync(ScopedTransaction tx,Guid itemId,CancellationToken ct) =>
        tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT EXISTS(
              SELECT 1 FROM execution.migration_item i
              JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id AND p.plan_shape=1
              JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
              JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
              JOIN execution.entity_link l ON l.tenant_id=p.tenant_id AND l.namespace_id=p.namespace_id AND l.entity=i.entity
              WHERE i.tenant_id=@tenant AND i.id=@itemId AND i.source_external_id IS NOT NULL AND
               ((l.source_connection_id=d.connection_id AND l.source_external_id=i.source_external_id AND l.identity<>i.identity)
                 OR (l.identity=i.identity AND
                      (l.source_connection_id<>d.connection_id OR l.source_external_id<>i.source_external_id)))
            )
            """,new {tenant=tx.TenantId,itemId},ct));

    internal static async Task<bool> ReserveSourceIdentityAsync(ScopedTransaction tx,Guid itemId,CancellationToken ct)
    {
        var args=new {tenant=tx.TenantId,itemId};
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.source_identity_pin(tenant_id,namespace_id,source_connection_id,source_external_id,identity,first_item_id)
            SELECT i.tenant_id,p.namespace_id,d.connection_id,i.source_external_id,i.identity,i.id
            FROM execution.migration_item i
            JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id AND p.plan_shape=1
            JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
            JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
            WHERE i.tenant_id=@tenant AND i.id=@itemId AND i.source_external_id IS NOT NULL AND i.identity IS NOT NULL
            ON CONFLICT DO NOTHING
            """,args,ct));
        return await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM execution.migration_item i
                JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id AND p.plan_shape=1
                JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
                JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
                JOIN execution.source_identity_pin l ON l.tenant_id=i.tenant_id AND l.namespace_id=p.namespace_id
                    AND l.entity=i.entity AND l.source_connection_id=d.connection_id AND l.source_external_id=i.source_external_id
                    AND l.identity=i.identity
                WHERE i.tenant_id=@tenant AND i.id=@itemId)
            """,args,ct));
    }

    internal static Task<int> RecordAsync(ScopedTransaction tx,Guid itemId,CancellationToken ct) =>
        tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.entity_link(tenant_id,namespace_id,source_connection_id,source_external_id,identity,target_id,target_version,item_id)
            SELECT i.tenant_id,p.namespace_id,d.connection_id,i.source_external_id,i.identity,i.target_id,i.target_version,i.id
            FROM execution.migration_item i
            JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id AND p.plan_shape=1
            JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
            JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
            WHERE i.tenant_id=@tenant AND i.id=@itemId AND i.source_external_id IS NOT NULL AND i.state='Applied'
            ON CONFLICT(tenant_id,namespace_id,entity,source_connection_id,source_external_id) DO UPDATE
              SET target_id=EXCLUDED.target_id,target_version=EXCLUDED.target_version,item_id=EXCLUDED.item_id
            WHERE execution.entity_link.identity=EXCLUDED.identity AND execution.entity_link.target_version<=EXCLUDED.target_version
            """,new {tenant=tx.TenantId,itemId},ct));
}
