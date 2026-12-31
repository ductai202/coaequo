using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Execution.Infrastructure;

internal sealed partial class ExecutionDispatcher
{
    private async Task RecoverExpiredAsync(Guid tenant,Candidate candidate,CancellationToken ct)
    {
        await using (var tx=await store.OpenAsync(tenant,ct))
        {
            var owner=await LockOwnerAsync(tx,candidate.NamespaceId,candidate.Identity,ct);
            if (owner is not { } effect) return;
            await PlanQueries.GetAsync(tx,candidate.PlanId,ct,true);
            var updated=await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE execution.migration_item SET state='Unknown',reason='dispatcher_lease_expired',lease_epoch=lease_epoch+1,retry_not_before=clock_timestamp()+interval '1 second'
                WHERE tenant_id=@tenant AND id=@itemId AND effect_id=@effect AND state='Sending' AND lease_until<=clock_timestamp()
                """,new {tenant,candidate.ItemId,effect},ct));
            if (updated!=1) return;
            await FinishEffectAsync(tx,effect,"Unknown","dispatcher_lease_expired",ct);
            await AuditWriter.AppendAsync(tx,tenant,Guid.Empty,"dispatch.unknown",candidate.ItemId,"dispatcher_lease_expired",ct);
            await FinishPlanIfIdleAsync(tx,candidate.PlanId,ct);
            await PlanControlService.UpdateDiscoveryAsync(tx,ct);
            await tx.CommitAsync(ct);
        }
        await TryResolveAsync(tenant,candidate,ct);
    }

    private async Task TryResolveAsync(Guid tenant,Candidate candidate,CancellationToken ct)
    {
        var recorded=await new UncertainEffectProbe(store,reader)
            .ReadAndRecordAsync(tenant,candidate.PlanId,candidate.ItemId,Guid.Empty,ct);
        if (!recorded.ExactEffectRecorded) return;
        await using var tx=await store.OpenAsync(tenant,ct);
        await FinishPlanIfIdleAsync(tx,candidate.PlanId,ct);
        await PlanControlService.UpdateDiscoveryAsync(tx,ct);
        await tx.CommitAsync(ct);
    }

    internal async Task<int> ProbeUncertainAsync(Guid tenant,Guid planId,CancellationToken ct)
    {
        IReadOnlyList<Candidate> unknown;
        await using (var read=await store.OpenAsync(tenant,ct))
        {
            unknown=(await read.Connection.QueryAsync<Candidate>(PlanQueries.Sql(read,"""
                SELECT p.id AS PlanId,i.id AS ItemId,p.target_namespace AS Alias,p.namespace_id AS NamespaceId,i.identity
                FROM execution.migration_plan p JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id
                WHERE p.tenant_id=@tenant AND p.id=@planId AND i.state='Unknown' ORDER BY i.source_row LIMIT 100
                """,new {tenant,planId},ct))).AsList();
        }

        foreach(var candidate in unknown) await TryResolveAsync(tenant,candidate,ct);
        return unknown.Count;
    }

}
