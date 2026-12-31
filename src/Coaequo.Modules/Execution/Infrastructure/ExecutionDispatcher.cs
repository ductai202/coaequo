using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Application;
using Dapper;
using Coaequo.Modules.Sources.Infrastructure;
using Coaequo.Modules.Mapping.Application;
using Microsoft.Extensions.Configuration;

namespace Coaequo.Modules.Execution.Infrastructure;

internal sealed partial class ExecutionDispatcher(Store store,ITargetOutcomeReader reader,ITargetWriteAdapter writer,
    IConfiguration config,IDispatchCheckpoint checkpoint)
{
    internal async Task<bool> ProcessOneAsync(Guid tenant,CancellationToken ct)
    {
        if (!config.GetValue<bool>("Coaequo:Execution:DispatchEnabled")) return false;
        Candidate? expired;
        IReadOnlyList<Candidate> pending;
        await using (var read=await store.OpenAsync(tenant,ct))
        {
            expired=await read.Connection.QueryFirstOrDefaultAsync<Candidate>(PlanQueries.Sql(read,ExpiredCandidate,
                new {tenant},ct));
            pending=expired is null ? (await read.Connection.QueryAsync<Candidate>(PlanQueries.Sql(read,PendingCandidate,
                new {tenant},ct))).AsList() : [];
        }
        if (expired is not null)
        {
            await RecoverExpiredAsync(tenant,expired,ct);
            return true;
        }
        if (await FindReplayAsync(tenant,ct) is { } replay)
        {
            var replayClaim=await TryClaimReplayAsync(tenant,replay,ct);
            if (replayClaim is not null)
            {
                await SendClaimAsync(replayClaim,replay,ct);
                return true;
            }
        }
        if (pending.Count==0)
        {
            await FinalizeEmptyAsync(tenant,ct);
            return false;
        }

        foreach (var candidate in pending)
        {
            TargetCapability capability;
            try { capability=await reader.GetCapabilityAsync(tenant,candidate.Alias,ct); }
            catch (Exception ex) when (ex is TargetUnavailableException or ScopeException) { continue; }
            var claim=await ClaimAsync(tenant,candidate,capability,ct);
            if (claim is null) continue;
            await SendClaimAsync(claim,candidate,ct);
            return true;
        }
        return false;
    }

    private async Task SendClaimAsync(Claim claim,Candidate candidate,CancellationToken ct)
    {
        var tenant=claim.Command.TenantId;
        await checkpoint.AfterIntentAsync(claim.ItemId,ct);
        DispatchReceipt receipt;
        if (!await CheckBeforeSendAsync(claim,ct))
        {
            receipt=new("NotDispatched","last_gate_refused_before_network");
        }
        else
        {
            // The local final check does not remotely fence this dispatcher. The owner remains
            // held if this pause/network call outlives the lease. A new lease is not a resend.
            await checkpoint.AfterFinalGateAsync(claim.ItemId,ct);
            receipt=await writer.SendAsync(claim.Command,ct);
        }
        using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await StoreOutcomeAsync(claim,receipt,cleanup.Token);
        if (receipt.State=="Unknown") await TryResolveAsync(tenant,candidate,ct);
    }

    private async Task<Claim?> ClaimAsync(Guid tenant,Candidate selected,TargetCapability capability,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(tenant,ct);
        var owner=await LockOwnerAsync(tx,selected.NamespaceId,selected.Identity,ct);
        var plan=await PlanQueries.GetAsync(tx,selected.PlanId,ct,true);
        var item=await tx.Connection.QuerySingleOrDefaultAsync<DispatchItem>(PlanQueries.Sql(tx,"""
            SELECT id,identity,payload,payload_digest AS Digest,operation,expected_version AS ExpectedVersion,
                   lease_epoch AS Epoch,state
            FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@planId AND id=@itemId
            FOR UPDATE SKIP LOCKED
            """,new {tenant,selected.PlanId,selected.ItemId},ct));

        if (item is null || item.State!="Pending" || item.Identity!=selected.Identity || plan.NamespaceId!=selected.NamespaceId
            || plan.State is not ("Running" or "Scheduled"))
        {
            return null;
        }

        if (!PlanService.Matches(plan,capability) || plan.StartedBy is not { } operatorId ||
            !await ApprovalService.IsCurrentAsync(tx,plan,operatorId,ct) || !await ApprovalService.IsItemCoveredAsync(tx,plan.ApprovalId,item.Id,ct) || !await InputsCurrentAsync(tx,plan,ct))
        {
            await ParkPlanAsync(tx,plan.Id,"approval_or_target_contract_changed",ct);
            await tx.CommitAsync(ct);
            return null;
        }

        if (await EntityLinks.HasConflictAsync(tx,item.Id,ct))
        {
            await HoldAsync(tx,selected,"established_target_identity_conflict",ct);
            await FinishPlanIfIdleAsync(tx,selected.PlanId,ct);
            await tx.CommitAsync(ct);
            return null;
        }

        if (owner is not null)
        {
            await HoldAsync(tx,selected,"prior_target_effect_unresolved",ct);
            await FinishPlanIfIdleAsync(tx,selected.PlanId,ct);
            await tx.CommitAsync(ct);
            return null;
        }

        if (item.Payload is null || item.Digest is null || ExecutionSafety.Digest(item.Payload)!=item.Digest ||
            ExecutionSafety.CanonicalIdentity(item.Identity)!=item.Identity)
        {
            await HoldAsync(tx,selected,"approved_payload_or_identity_changed",ct);
            await ParkPlanAsync(tx,plan.Id,"approved_payload_or_identity_changed",ct);
            await tx.CommitAsync(ct);
            return null;
        }

        var lease=Math.Clamp(config.GetValue("Coaequo:Execution:LeaseSeconds",30),5,120);
        var effect=Guid.CreateVersion7();
        var slot=await tx.Connection.ExecuteScalarAsync<int?>(PlanQueries.Sql(tx,
            "SELECT execution.acquire_slot(@namespaceId,@effect,@lease)",
            new {namespaceId=plan.NamespaceId,effect,lease},ct));
        if (slot is null) return null;

        if (!await EntityLinks.ReserveSourceIdentityAsync(tx,item.Id,ct))
        {
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"SELECT execution.release_slot(@effect)",new {effect},ct));
            await HoldAsync(tx,selected,"source_identity_remap_or_missing_pin",ct);
            await FinishPlanIfIdleAsync(tx,selected.PlanId,ct);
            await tx.CommitAsync(ct);
            return null;
        }

        var key=ExecutionSafety.Digest("coaequo-effect-v1:"+tenant.ToString("D")+":"+plan.NamespaceId.ToString("D")
            +":"+effect.ToString("D")+":"+item.Digest);
        var epoch=item.Epoch+1;
        var args=new {tenant,effect,namespaceId=plan.NamespaceId,item.Identity,itemId=item.Id,key,item.Digest,item.Operation,
            item.ExpectedVersion,lease,epoch,planId=plan.Id,approval=plan.ApprovalId};
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.target_effect(tenant_id,id,namespace_id,identity,item_id,effect_key,payload_digest,operation,expected_version,state,approval_id)
            VALUES (@tenant,@effect,@namespaceId,@Identity,@itemId,@key,@Digest,@Operation,@ExpectedVersion,'Sending',@approval);
            UPDATE execution.target_identity_owner SET active_effect_id=@effect,version=version+1
             WHERE tenant_id=@tenant AND namespace_id=@namespaceId AND identity=@Identity AND entity='learner';
            UPDATE execution.migration_item SET state='Sending',lease_epoch=@epoch,
                 lease_until=clock_timestamp()+make_interval(secs=>@lease),effect_id=@effect,sequence=1
             WHERE tenant_id=@tenant AND id=@itemId;
            INSERT INTO execution.write_attempt(tenant_id,effect_id,number,lease_epoch,state,approval_id) VALUES (@tenant,@effect,1,@epoch,'Sending',@approval);
            UPDATE execution.migration_plan SET state='Running',version=version+1,updated_at=clock_timestamp()
             WHERE tenant_id=@tenant AND id=@planId AND state='Scheduled';
            """,args,ct));
        await AuditWriter.AppendAsync(tx,tenant,operatorId,"dispatch.intent_recorded",item.Id,null,ct);
        await tx.CommitAsync(ct);
        return new(plan.Id,item.Id,effect,epoch,operatorId,plan.ApprovalId!.Value,new DispatchCommand(
            tenant,plan.TargetNamespace,plan.NamespaceId,item.Identity,item.Payload,item.Digest,item.ExpectedVersion,item.Operation,key));
    }

    private async Task<bool> CheckBeforeSendAsync(Claim claim,CancellationToken ct)
    {
        if (!config.GetValue<bool>("Coaequo:Execution:DispatchEnabled")) return false;
        var tenant=claim.Command.TenantId;
        await using var tx=await store.OpenAsync(tenant,ct);
        var plan=await PlanQueries.GetAsync(tx,claim.PlanId,ct);
        if (plan.State!="Running" || plan.StartedBy!=claim.OperatorId || plan.ApprovalId!=claim.ApprovalId || !await ApprovalService.IsItemCoveredAsync(tx,plan.ApprovalId,claim.ItemId,ct) ||
            !await ApprovalService.IsCurrentAsync(tx,plan,claim.OperatorId,ct) || !await InputsCurrentAsync(tx,plan,ct)) return false;
        return await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM execution.migration_item i
              JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
              JOIN execution.target_identity_owner o ON o.tenant_id=i.tenant_id AND o.namespace_id=@namespace
                 AND o.entity='learner' AND o.identity=i.identity AND o.active_effect_id=i.effect_id
              WHERE i.tenant_id=@tenant AND i.id=@itemId AND i.state='Sending' AND i.effect_id=@effectId
                 AND i.lease_epoch=@epoch AND i.lease_until>clock_timestamp() AND i.payload_digest=@digest
                 AND EXISTS(SELECT 1 FROM execution.write_attempt a WHERE a.tenant_id=i.tenant_id AND a.effect_id=i.effect_id AND a.number=i.sequence AND a.lease_epoch=i.lease_epoch AND a.approval_id=@approval)
                 AND (i.sequence=1 OR e.created_at+make_interval(secs=>@retention-10)>clock_timestamp()))
            """,new {tenant,claim.ItemId,claim.EffectId,claim.Epoch,digest=claim.Command.Digest,approval=claim.ApprovalId,
                @namespace=claim.Command.NamespaceId,retention=plan.TargetRetentionSeconds},ct));
    }

    private async Task StoreOutcomeAsync(Claim claim,DispatchReceipt receipt,CancellationToken ct)
    {
        var tenant=claim.Command.TenantId;
        await using var tx=await store.OpenAsync(tenant,ct);
        if (await LockOwnerAsync(tx,claim.Command.NamespaceId,claim.Command.Identity,ct)!=claim.EffectId) return;
        await PlanQueries.GetAsync(tx,claim.PlanId,ct,true);
        var accepted=await tx.Connection.ExecuteScalarAsync<long?>(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_item
            SET state=CASE WHEN sequence>1 AND @receiptState IN ('NotDispatched','Rejected') THEN 'Unknown' ELSE @itemState END,
                reason=CASE WHEN sequence>1 AND @receiptState IN ('NotDispatched','Rejected') THEN 'replay_refused_prior_effect_unresolved' ELSE @evidence END,
                retry_not_before=CASE WHEN @itemState='Unknown' THEN clock_timestamp()+make_interval(secs=>greatest(1,sequence::int)) ELSE NULL END,
                target_id=COALESCE(@targetId,target_id),target_version=COALESCE(@targetVersion,target_version)
            WHERE tenant_id=@tenant AND id=@itemId AND effect_id=@effectId AND state='Sending'
              AND lease_epoch=@epoch AND lease_until>clock_timestamp()
            RETURNING sequence
            """,new {tenant,claim.ItemId,claim.EffectId,claim.Epoch,receiptState=receipt.State,
                itemState=receipt.State=="NotDispatched"?"Held":receipt.State,receipt.Evidence,receipt.TargetId,receipt.TargetVersion},ct));
        if (accepted is null) return;
        // A refusal proves only this retry was not applied. The earlier attempt may
        // still commit; preserve its owner and Unknown state, but record the retry separately.
        var unresolvedReplay=accepted>1 && receipt.State is ("NotDispatched" or "Rejected");
        if(unresolvedReplay)
        {
            await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
                UPDATE execution.target_effect SET state='Unknown',evidence='replay_refused_prior_effect_unresolved'
                 WHERE tenant_id=@tenant AND id=@effectId;
                UPDATE execution.write_attempt SET state=@state,evidence=@evidence
                 WHERE tenant_id=@tenant AND effect_id=@effectId AND number=@number;
                SELECT execution.release_slot(@effectId);
                """,new{tenant,claim.EffectId,state=receipt.State,receipt.Evidence,number=accepted},ct));
        }
        else await FinishEffectAsync(tx,claim.EffectId,receipt.State,receipt.Evidence,ct);
        if (receipt.State=="Applied") await EntityLinks.RecordAsync(tx,claim.ItemId,ct);
        if (receipt.State!="Unknown" && !unresolvedReplay)
        {
            await ReleaseOwnerAsync(tx,claim.Command.NamespaceId,claim.Command.Identity,claim.EffectId,ct);
        }
        await AuditWriter.AppendAsync(tx,tenant,claim.OperatorId,"dispatch."+receipt.State.ToLowerInvariant(),claim.ItemId,unresolvedReplay?"replay_refused_prior_effect_unresolved":receipt.Evidence,ct);
        await FinishPlanIfIdleAsync(tx,claim.PlanId,ct);
        await PlanControlService.UpdateDiscoveryAsync(tx,ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<bool> InputsCurrentAsync(ScopedTransaction tx,PlanRow plan,CancellationToken ct) =>
        await SnapshotReader.IsCurrentSealedAsync(tx,plan.SnapshotId,plan.SnapshotHash,ct)
        && await MappingReviewService.IsCurrentPublishedAsync(tx,plan.MappingId,plan.MappingVersion,plan.MappingHash,ct);

    private static async Task<Guid?> LockOwnerAsync(ScopedTransaction tx,Guid ns,string identity,CancellationToken ct)
    {
        var args=new{tenant=tx.TenantId,ns,identity};
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            INSERT INTO execution.target_identity_owner(tenant_id,namespace_id,identity)
            VALUES (@tenant,@ns,@identity) ON CONFLICT DO NOTHING
            """,args,ct));
        return await tx.Connection.QuerySingleAsync<Guid?>(PlanQueries.Sql(tx,"""
            SELECT active_effect_id FROM execution.target_identity_owner
            WHERE tenant_id=@tenant AND namespace_id=@ns AND entity='learner' AND identity=@identity FOR UPDATE
            """,args,ct));
    }

    private static Task<int> ReleaseOwnerAsync(ScopedTransaction tx,Guid ns,string identity,Guid effect,CancellationToken ct) =>
        tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.target_identity_owner SET active_effect_id=NULL,version=version+1
            WHERE tenant_id=@tenant AND namespace_id=@ns AND entity='learner' AND identity=@identity AND active_effect_id=@effect
            """,new {tenant=tx.TenantId,ns,identity,effect},ct));

    private static Task<int> FinishEffectAsync(ScopedTransaction tx,Guid effect,string state,string evidence,CancellationToken ct) =>
        tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.target_effect SET state=@state,evidence=@evidence WHERE tenant_id=@tenant AND id=@effect;
            UPDATE execution.write_attempt SET state=@state,evidence=@evidence WHERE tenant_id=@tenant AND effect_id=@effect AND number=(SELECT max(number) FROM execution.write_attempt WHERE tenant_id=@tenant AND effect_id=@effect);
            SELECT execution.release_slot(@effect);
            """,new {tenant=tx.TenantId,effect,state,evidence},ct));

    private static async Task HoldAsync(ScopedTransaction tx,Candidate selected,string evidence,CancellationToken ct)
    {
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_item SET state='Held',reason=@evidence WHERE tenant_id=@tenant AND id=@itemId AND state='Pending'
            """,new {tenant=tx.TenantId,selected.ItemId,evidence},ct));
        await AuditWriter.AppendAsync(tx,tx.TenantId,Guid.Empty,"dispatch.held",selected.ItemId,evidence,ct);
    }

    private static async Task ParkPlanAsync(ScopedTransaction tx,Guid planId,string evidence,CancellationToken ct)
    {
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan SET state='Parked',version=version+1,updated_at=clock_timestamp()
            WHERE tenant_id=@tenant AND id=@planId AND state IN ('Scheduled','Running')
            """,new {tenant=tx.TenantId,planId},ct));
        await AuditWriter.AppendAsync(tx,tx.TenantId,Guid.Empty,"plan.parked",planId,evidence,ct);
        await PlanControlService.UpdateDiscoveryAsync(tx,ct);
    }

    private static Task<int> FinishPlanIfIdleAsync(ScopedTransaction tx,Guid planId,CancellationToken ct) =>
        tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan p SET state='NeedsReconciliation',version=version+1,updated_at=clock_timestamp()
            WHERE p.tenant_id=@tenant AND p.id=@planId AND p.state IN ('Scheduled','Running')
              AND NOT EXISTS (SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=p.tenant_id AND i.plan_id=p.id
                AND i.state IN ('Pending','Sending'))
              AND (NOT p.target_atomic OR NOT p.target_keyed OR NOT EXISTS (
                SELECT 1 FROM execution.migration_item i JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
                WHERE i.tenant_id=p.tenant_id AND i.plan_id=p.id AND i.state='Unknown' AND i.sequence<3
                  AND i.reason IN ('transport_outcome_unknown','dispatcher_lease_expired','target_response_unverified')
                  AND e.created_at+make_interval(secs=>p.target_retention_seconds)>clock_timestamp()))
            """,new {tenant=tx.TenantId,planId},ct));

    private async Task FinalizeEmptyAsync(Guid tenant,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(tenant,ct);
        await tx.Connection.ExecuteAsync(PlanQueries.Sql(tx,"""
            UPDATE execution.migration_plan p SET state='NeedsReconciliation',version=version+1,updated_at=clock_timestamp()
            WHERE p.tenant_id=@tenant AND p.state IN ('Scheduled','Running')
              AND NOT EXISTS (SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=p.tenant_id AND i.plan_id=p.id
                AND i.state IN ('Pending','Sending'))
              AND (NOT p.target_atomic OR NOT p.target_keyed OR NOT EXISTS (
                SELECT 1 FROM execution.migration_item i JOIN execution.target_effect e ON e.tenant_id=i.tenant_id AND e.id=i.effect_id
                WHERE i.tenant_id=p.tenant_id AND i.plan_id=p.id AND i.state='Unknown' AND i.sequence<3
                  AND i.reason IN ('transport_outcome_unknown','dispatcher_lease_expired','target_response_unverified')
                  AND e.created_at+make_interval(secs=>p.target_retention_seconds)>clock_timestamp()))
            """,new {tenant},ct));
        await PlanControlService.UpdateDiscoveryAsync(tx,ct);
        await tx.CommitAsync(ct);
    }

    private const string PendingCandidate="""
       SELECT PlanId,ItemId,Alias,NamespaceId,identity FROM (
         SELECT DISTINCT ON(p.namespace_id) p.id AS PlanId,i.id AS ItemId,p.target_namespace AS Alias,
              p.namespace_id AS NamespaceId,i.identity,p.created_at,i.source_row
         FROM execution.migration_plan p
         JOIN LATERAL (
             SELECT id,identity,source_row FROM execution.migration_item
             WHERE tenant_id=p.tenant_id AND plan_id=p.id AND state='Pending'
             ORDER BY source_row LIMIT 1
         ) i ON true
         WHERE p.tenant_id=@tenant AND p.state IN ('Scheduled','Running')
         ORDER BY p.namespace_id,p.created_at,p.id,i.source_row
       ) bounded ORDER BY created_at,source_row LIMIT 16
       """;
    private const string ExpiredCandidate="""
       SELECT p.id AS PlanId,i.id AS ItemId,p.target_namespace AS Alias,p.namespace_id AS NamespaceId,i.identity
       FROM execution.migration_plan p JOIN execution.migration_item i ON i.tenant_id=p.tenant_id AND i.plan_id=p.id
       WHERE p.tenant_id=@tenant AND i.state='Sending' AND i.lease_until<=clock_timestamp()
       ORDER BY i.lease_until,i.id LIMIT 1
       """;

    private sealed record Candidate(Guid PlanId,Guid ItemId,string Alias,Guid NamespaceId,string Identity);
    private sealed record DispatchItem(Guid Id,string Identity,byte[]? Payload,string? Digest,string Operation,long? ExpectedVersion,long Epoch,string State);
    private sealed record Claim(Guid PlanId,Guid ItemId,Guid EffectId,long Epoch,Guid OperatorId,Guid ApprovalId,DispatchCommand Command);
}

internal interface IDispatchCheckpoint
{
    Task AfterIntentAsync(Guid itemId,CancellationToken ct);
    Task AfterFinalGateAsync(Guid itemId,CancellationToken ct);
}

internal sealed class NoDispatchCheckpoint : IDispatchCheckpoint
{
    public Task AfterIntentAsync(Guid itemId,CancellationToken ct)=>Task.CompletedTask;
    public Task AfterFinalGateAsync(Guid itemId,CancellationToken ct)=>Task.CompletedTask;
}
