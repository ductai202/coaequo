using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Execution.Application;

public sealed partial class PlanService
{
    public async Task<PlanView> CreateChildAsync(CurrentScope scope,Guid parentId,long expectedVersion,
        IReadOnlyList<Guid>? itemIds,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        if (itemIds is null || itemIds.Count is <1 or >100 || itemIds.Distinct().Count()!=itemIds.Count)
            throw new ScopeException("choose_bounded_child_items",400);
        var tenant=scope.TenantId!.Value;
        var id=Guid.CreateVersion7();
        await using var tx=await store.OpenAsync(tenant,ct);
        var parent=await PlanQueries.GetAsync(tx,parentId,ct,true);
        if (parent.Version!=expectedVersion || parent.State is not ("NeedsReconciliation" or "Cancelled" or "Completed"))
            throw new ScopeException("child_parent_scope_changed",409);
        var ids=itemIds.ToArray();
        var selected=(await tx.Connection.QueryAsync<ChildItem>(PlanQueries.Sql(tx,"""
            SELECT i.id,i.source_row AS SourceRow FROM execution.migration_item i
            WHERE i.tenant_id=@tenant AND i.plan_id=@parentId AND i.id=ANY(@ids)
              AND (i.state IN ('Held','Rejected') OR (@cancelled AND i.state='Pending') OR
                   (i.state='Applied' AND EXISTS(SELECT 1 FROM reconciliation.mismatch m
                      JOIN reconciliation.reconciliation_run r ON r.tenant_id=m.tenant_id AND r.id=m.run_id
                      JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id AND e.state='Applied'
                      WHERE m.tenant_id=i.tenant_id AND m.item_id=i.id AND r.plan_id=i.plan_id
                        AND r.state='Finished' AND m.state IN ('Changed','Missing')
                        AND r.id=(SELECT r2.id FROM reconciliation.reconciliation_run r2
                           WHERE r2.tenant_id=i.tenant_id AND r2.plan_id=i.plan_id AND r2.state='Finished' ORDER BY r2.id DESC LIMIT 1))))
              AND NOT EXISTS(SELECT 1 FROM execution.target_identity_owner o
                  WHERE o.tenant_id=i.tenant_id AND o.namespace_id=@namespaceId AND o.identity=i.identity
                    AND o.entity='learner' AND o.active_effect_id IS NOT NULL)
            """,new {tenant,parentId,ids,parent.NamespaceId,cancelled=parent.State=="Cancelled"},ct))).AsList();
        if (selected.Count!=ids.Length) throw new ScopeException("child_contains_uncertain_or_ineligible_items",409);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.migration_plan(tenant_id,id,created_by,parent_plan_id,snapshot_id,mapping_id,mapping_version,
                target_connection_id,target_namespace,namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,
                snapshot_hash,mapping_hash,policy_version)
            SELECT tenant_id,@id,@actor,id,snapshot_id,mapping_id,mapping_version,target_connection_id,target_namespace,
                namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,snapshot_hash,mapping_hash,policy_version
            FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@parentId;
            INSERT INTO execution.child_candidate(tenant_id,plan_id,source_row,parent_item_id)
            SELECT @tenant,@id,q.row,q.parent_item FROM unnest(@rows::bigint[],@ids::uuid[]) AS q(row,parent_item);
            """,new {tenant,id,parentId,actor=scope.ActorId,rows=selected.Select(x=>x.SourceRow).ToArray(),
                ids=selected.Select(x=>x.Id).ToArray()},ct));
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"plan.child_drafted",id,reason,ct);
        var child=await PlanQueries.GetAsync(tx,id,ct);
        await tx.CommitAsync(ct);
        return child.ToView(scope);
    }

    private sealed record ChildItem(Guid Id,long SourceRow);

    private async Task<HashSet<long>?> ChildRowsAsync(Guid tenant,PlanRow plan,CancellationToken ct)
    {
        if (plan.ParentPlanId is null) return null;
        await using var tx=await store.OpenAsync(tenant,ct);
        var rows=(await tx.Connection.QueryAsync<long>(PlanQueries.Sql(tx,"""
            SELECT source_row FROM execution.child_candidate WHERE tenant_id=@tenant AND plan_id=@id LIMIT 101
            """,new {tenant,id=plan.Id},ct))).ToHashSet();
        if (rows.Count is <1 or >100) throw new ScopeException("child_selection_invalid",409);
        return rows;
    }
}
