using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Review.Application;
using Dapper;
using Microsoft.Extensions.Configuration;

namespace Coaequo.Modules.Execution.Infrastructure;

internal sealed partial class ExecutionDispatcher
{
    private async Task<Candidate?> FindReplayAsync(Guid tenant,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(tenant,ct);
        return await tx.Connection.QueryFirstOrDefaultAsync<Candidate>(PlanQueries.Sql(tx,"""
            SELECT p.id AS PlanId,i.id AS ItemId,p.target_namespace AS Alias,p.namespace_id AS NamespaceId,i.identity
            FROM execution.migration_plan p
            JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id
            JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
            WHERE p.tenant_id=@tenant AND p.state='Running' AND p.target_atomic AND p.target_keyed
               AND i.state='Unknown' AND i.sequence<3 AND i.retry_not_before<=clock_timestamp()
               AND i.reason IN ('transport_outcome_unknown','dispatcher_lease_expired','target_response_unverified')
               AND e.created_at+make_interval(secs=>p.target_retention_seconds - 10)>clock_timestamp()
            ORDER BY i.retry_not_before,i.source_row LIMIT 1
            """,new {tenant},ct));
    }

    private async Task<Claim?> TryClaimReplayAsync(Guid tenant,Candidate candidate,CancellationToken ct)
    {
        // A read-only proof can finish recovery without making any second network mutation.
        await TryResolveAsync(tenant,candidate,ct);
        TargetCapability cap;
        try { cap=await reader.GetCapabilityAsync(tenant,candidate.Alias,ct); }
        catch(Exception ex) when (ex is TargetUnavailableException or ScopeException) { return null; }

        await using var tx=await store.OpenAsync(tenant,ct);
        var owner=await LockOwnerAsync(tx,candidate.NamespaceId,candidate.Identity,ct);
        if (owner is not { } effect) return null;
        var plan=await PlanQueries.GetAsync(tx,candidate.PlanId,ct,true);
        if (!PlanService.Matches(plan,cap) || !cap.SupportsIdempotency || !cap.AtomicPreconditions ||
           plan.State!="Running" || plan.StartedBy is not { } operatorId)
            return null;
        if (!await ApprovalService.IsCurrentAsync(tx,plan,operatorId,ct) || !await ApprovalService.IsItemCoveredAsync(tx,plan.ApprovalId,candidate.ItemId,ct) || !await InputsCurrentAsync(tx,plan,ct))
        {
            await ParkPlanAsync(tx,plan.Id,"replay_requires_current_approval_and_inputs",ct);
            await tx.CommitAsync(ct);
            return null;
        }

        var item=await tx.Connection.QuerySingleOrDefaultAsync<ReplayItem>(PlanQueries.Sql(tx,"""
           SELECT i.payload,i.payload_digest AS Digest,i.operation,i.expected_version AS ExpectedVersion,
                  i.sequence,i.lease_epoch AS Epoch,e.effect_key AS EffectKey
           FROM execution.migration_item i JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
           WHERE i.tenant_id=@tenant AND i.id=@itemId AND i.identity=@identity AND i.effect_id=@effect AND i.state='Unknown'
             AND i.sequence<3 AND i.retry_not_before<=clock_timestamp() AND e.state='Unknown'
             AND i.payload_digest=e.payload_digest AND i.operation=e.operation
             AND i.expected_version IS NOT DISTINCT FROM e.expected_version
             AND e.created_at+make_interval(secs=>@retention - 10)>clock_timestamp()
           FOR UPDATE OF i SKIP LOCKED
           """,new {tenant,candidate.ItemId,candidate.Identity,effect,retention=cap.IdempotencyRetentionSeconds},ct));
        if (item is null || item.Digest!=ExecutionSafety.Digest(item.Payload)) return null;

        var lease=Math.Clamp(config.GetValue("Coaequo:Execution:LeaseSeconds",30),5,120);
        var slot=await tx.Connection.ExecuteScalarAsync<int?>(PlanQueries.Sql(tx,
            "SELECT execution.acquire_slot(@ns,@effect,@lease)",new {ns=plan.NamespaceId,effect,lease},ct));
        if (slot is null) return null;
        var epoch=item.Epoch+1;
        var sequence=item.Sequence+1;
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
             UPDATE execution.migration_item SET sequence=@sequence,lease_epoch=@epoch,state='Sending',
                 lease_until=clock_timestamp()+make_interval(secs=>@lease),retry_not_before=NULL
              WHERE tenant_id=@tenant AND id=@itemId;
             UPDATE execution.target_effect SET state='Sending' WHERE tenant_id=@tenant AND id=@effect;
             INSERT INTO execution.write_attempt(tenant_id,effect_id,number,lease_epoch,state,evidence,approval_id)
               VALUES (@tenant,@effect,@sequence,@epoch,'Sending','same_key_payload_strict_cas_replay',@approval);
             """,new {tenant,candidate.ItemId,effect,sequence,epoch,lease,approval=plan.ApprovalId},ct));
        await AuditWriter.AppendAsync(tx,tenant,operatorId,"dispatch.exact_replay_intent",candidate.ItemId,"same_key_payload_strict_cas_replay",ct);
        await tx.CommitAsync(ct);
        return new Claim(plan.Id,candidate.ItemId,effect,epoch,operatorId,plan.ApprovalId!.Value,new DispatchCommand(
            tenant,plan.TargetNamespace,plan.NamespaceId,candidate.Identity,item.Payload,item.Digest,item.ExpectedVersion,item.Operation,item.EffectKey));
    }

    private sealed record ReplayItem(byte[] Payload,string Digest,string Operation,long? ExpectedVersion,long Sequence,long Epoch,string EffectKey);
}
