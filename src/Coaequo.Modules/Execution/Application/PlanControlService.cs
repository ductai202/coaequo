using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Application;
using Dapper;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.Modules.Mapping.Application;
using Microsoft.Extensions.Configuration;

namespace Coaequo.Modules.Execution.Application;

public sealed record RunItemView(Guid Id,long SourceRow,string State,string? Reason,string? TargetId,long? TargetVersion)
{
    public string[] AllowedActions { get; init; } = [];
}
public sealed record RunCounts(long Pending,long Sending,long Applied,long Unknown,long Rejected,long Held,long Duplicate,long Unchanged);
public sealed record RunView(PlanView Plan,RunCounts Counts,IReadOnlyList<RunItemView> Items,long? NextCursor);

public sealed class PlanControlService(Store store,ITargetOutcomeReader target,DurableWorkSignal signals,IConfiguration config)
{
    public async Task<PlanView> ChangeAsync(CurrentScope scope,Guid id,string action,long expectedVersion,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Operator");
        var tenant=scope.TenantId!.Value;
        var admission=action is "start" or "resume";
        PlanRow? prior=null;
        TargetCapability? capability=null;
        if (admission)
        {
            if (!config.GetValue<bool>("Coaequo:Execution:DispatchEnabled"))
                throw new ScopeException("dispatch_disabled",409);
            await using (var read=await store.OpenAsync(tenant,ct))
            {
                prior=await PlanQueries.GetAsync(read,id,ct);
            }
            capability=await target.GetCapabilityAsync(tenant,prior.TargetNamespace,ct);
        }

        await using var tx=await store.OpenAsync(tenant,ct);
        if (admission)
        {
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,
                "SELECT pg_advisory_xact_lock(hashtextextended(@tenant::text,525))",new {tenant},ct));
        }
        var plan=await PlanQueries.GetAsync(tx,id,ct,true);
        if (plan.Version!=expectedVersion) throw new ScopeException("plan_version_changed",409);

        var next=(action,plan.State) switch
        {
            ("start","Approved") => "Scheduled",
            ("pause","Scheduled" or "Running") => "Paused",
            ("resume","Paused" or "Parked") => "Scheduled",
            ("cancel","Approved" or "Scheduled" or "Running" or "Paused" or "Parked") => "Cancelled",
            _=>throw new ScopeException("control_not_available_in_state",409)
        };
        if (admission)
        {
            if (prior?.Version!=plan.Version || capability is null || !PlanService.Matches(plan,capability) ||
                !await ApprovalService.IsCurrentAsync(tx,plan,scope.ActorId,ct) || !await ApprovalService.CanResumeRemainingAsync(tx,plan,ct) ||
                !await SnapshotReader.IsCurrentSealedAsync(tx,plan.SnapshotId,plan.SnapshotHash,ct) ||
                !await MappingReviewService.IsCurrentPublishedAsync(tx,plan.MappingId,plan.MappingVersion,plan.MappingHash,ct))
                throw new ScopeException("current_approval_and_target_contract_required",409);
            var cap=Math.Clamp(config.GetValue("Coaequo:Execution:ActivePlansPerTenant",4),1,20);
            var count=await tx.Connection.ExecuteScalarAsync<long>(PlanQueries.Sql(tx,"""
                SELECT count(*) FROM execution.migration_plan
                WHERE tenant_id=@tenant AND id<>@id AND state IN ('Scheduled','Running')
                """,new {tenant,id},ct));
            if (count>=cap) throw new ScopeException("tenant_admission_full",429);
        }
        var changed=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan
            SET state=@next,version=version+1,started_by=CASE WHEN @admission THEN @actor ELSE started_by END,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@id AND access.actor_has_role(@tenant,@actor,'Operator')
            """,new {tenant,id,next,admission,actor=scope.ActorId},ct));
        if (changed!=1) throw new ScopeException("operator_role_revoked",403);
        await UpdateDiscoveryAsync(tx,ct);
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"plan."+action,id,reason,ct);
        var after=await PlanQueries.GetAsync(tx,id,ct);
        var view=await PlanQueries.ViewAsync(tx,after,scope,ct);
        if (admission) await signals.PublishAndCommitAsync(tx,"execute",ct);
        else await tx.CommitAsync(ct);
        return view;
    }

    public async Task<RunView> GetRunAsync(CurrentScope scope,Guid id,long after,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Operator","Engineer","Approver","Auditor");
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        var plan=await PlanQueries.GetAsync(tx,id,ct);
        var args=new {tenant=tx.TenantId,id,after};
        var counts=await tx.Connection.QuerySingleAsync<RunCounts>(PlanQueries.Sql(tx,"""
            SELECT count(*) FILTER(WHERE state='Pending') AS Pending,count(*) FILTER(WHERE state='Sending') AS Sending,
                   count(*) FILTER(WHERE state='Applied') AS Applied,count(*) FILTER(WHERE state='Unknown') AS Unknown,
                   count(*) FILTER(WHERE state='Rejected') AS Rejected,count(*) FILTER(WHERE state='Held') AS Held,
                   count(*) FILTER(WHERE state='Duplicate') AS Duplicate,count(*) FILTER(WHERE state='Unchanged') AS Unchanged
            FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id
            """,args,ct));
        var rows=(await tx.Connection.QueryAsync<RunItemView>(PlanQueries.Sql(tx,"""
            SELECT id,source_row AS SourceRow,state,reason,target_id AS TargetId,target_version AS TargetVersion
            FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id AND source_row>@after
            ORDER BY source_row LIMIT 101
            """,args,ct))).AsList();
        var mayDraft=scope.HasRole("Engineer") && plan.State is "NeedsReconciliation" or "Cancelled" or "Completed";
        var childIds=mayDraft ? (await tx.Connection.QueryAsync<Guid>(PlanQueries.Sql(tx,"""
            SELECT i.id FROM execution.migration_item i WHERE i.tenant_id=@tenant AND i.plan_id=@id
             AND i.id=ANY(@ids) AND (i.state IN ('Held','Rejected') OR (@cancelled AND i.state='Pending') OR
                   (i.state='Applied' AND EXISTS(SELECT 1 FROM reconciliation.mismatch m
                      JOIN reconciliation.reconciliation_run r ON r.tenant_id=m.tenant_id AND r.id=m.run_id
                      JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id AND e.state='Applied'
                      WHERE m.tenant_id=i.tenant_id AND m.item_id=i.id AND r.plan_id=i.plan_id
                        AND r.state='Finished' AND m.state IN ('Changed','Missing')
                        AND r.id=(SELECT r2.id FROM reconciliation.reconciliation_run r2
                           WHERE r2.tenant_id=i.tenant_id AND r2.plan_id=i.plan_id AND r2.state='Finished' ORDER BY r2.id DESC LIMIT 1))))
             AND NOT EXISTS(SELECT 1 FROM execution.target_identity_owner o
                   WHERE o.tenant_id=i.tenant_id AND o.namespace_id=@ns AND o.identity=i.identity
                     AND o.entity='learner' AND o.active_effect_id IS NOT NULL)
            """,new {tenant=tx.TenantId,id,ids=rows.Select(i=>i.Id).ToArray(),cancelled=plan.State=="Cancelled",ns=plan.NamespaceId},ct))).ToHashSet() : [];
        return new(await PlanQueries.ViewAsync(tx,plan,scope,ct),counts,
            rows.Take(100).Select(row=>childIds.Contains(row.Id)?row with {AllowedActions=["child-plans"]}:row).ToArray(),
            rows.Count>100?rows[99].SourceRow:null);
    }

    internal static Task<int> UpdateDiscoveryAsync(ScopedTransaction tx,CancellationToken ct) =>
        tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.work_discovery(tenant_id,kind,oldest_ready)
            SELECT @tenant,'execute',MIN(ready) FROM (
              SELECT updated_at AS ready FROM execution.migration_plan WHERE tenant_id=@tenant AND state IN ('Scheduled','Running')
              UNION ALL
              SELECT lease_until FROM execution.migration_item WHERE tenant_id=@tenant AND state='Sending'
            ) q HAVING count(*)>0
            ON CONFLICT(tenant_id,kind) DO UPDATE SET oldest_ready=EXCLUDED.oldest_ready;
            DELETE FROM execution.work_discovery WHERE tenant_id=@tenant AND kind='execute'
              AND NOT EXISTS (SELECT 1 FROM execution.migration_plan WHERE tenant_id=@tenant AND state IN ('Scheduled','Running'))
              AND NOT EXISTS (SELECT 1 FROM execution.migration_item WHERE tenant_id=@tenant AND state='Sending');
            """,new {tenant=tx.TenantId},ct));
}
