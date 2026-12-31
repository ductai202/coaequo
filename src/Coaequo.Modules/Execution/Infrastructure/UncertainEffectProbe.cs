using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Application;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Infrastructure.Persistence;
using Dapper;

namespace Coaequo.Modules.Execution.Infrastructure;

// This path can read the target and update local proof only. It has no write adapter.
internal sealed class UncertainEffectProbe(Store store,ITargetOutcomeReader reader)
{
    internal async Task<OutcomeObservation> ReadAndRecordAsync(Guid tenant,Guid planId,Guid itemId,Guid actor,CancellationToken ct)
    {
        PlanRow plan;
        UncertainEffect? effect;
        await using (var tx=await store.OpenAsync(tenant,ct))
        {
            plan=await PlanQueries.GetAsync(tx,planId,ct);
            await RequireOperatorIfManualAsync(tx,actor,ct);
            effect=await tx.Connection.QuerySingleOrDefaultAsync<UncertainEffect>(PlanQueries.Sql(tx,"""
                SELECT e.id,e.identity,e.effect_key AS EffectKey,e.payload_digest AS Digest,e.operation,e.expected_version AS ExpectedVersion
                FROM execution.target_effect e
                JOIN execution.migration_item i ON i.tenant_id=e.tenant_id AND i.effect_id=e.id
                WHERE e.tenant_id=@tenant AND i.plan_id=@planId AND i.id=@itemId AND i.state='Unknown' AND e.state='Unknown'
                """,new {tenant,planId,itemId},ct));
        }
        if (effect is null) return new(false,null,"effect_unproven");
        TargetCapability cap;
        TargetLookup lookup;
        try
        {
            cap=await reader.GetCapabilityAsync(tenant,plan.TargetNamespace,ct);
            lookup=await reader.LookupAsync(tenant,plan.TargetNamespace,plan.NamespaceId,effect.Identity,ct);
        }
        catch (Exception ex) when (ex is TargetUnavailableException or ScopeException)
        {
            return new(false,null,"target_observation_unavailable");
        }
        if (!PlanService.Matches(plan,cap)) return new(false,lookup,"target_contract_changed");
        if (lookup.Proof=="duplicate" || lookup.Records.Count>1) return new(false,lookup,"duplicate_target_effect_observed_unresolved");
        if (lookup.Proof!="found" || lookup.Records.Count!=1) return new(false,lookup,"absence_does_not_prove_no_effect");
        var record=lookup.Records[0];
        var exact=record.PayloadDigest==effect.Digest && record.Operation==effect.Operation &&
            record.ExpectedVersion==effect.ExpectedVersion && !string.IsNullOrWhiteSpace(record.TargetId);
        var keyMatches=cap.SupportsIdempotency && record.EffectKey==effect.EffectKey;
        // Strict simulator CAS at commit monotonically consumes this exact precondition.
        // An observed match only is not a non-idempotent fence.
        var positive=ExecutionSafety.CanReleaseObserved(new EffectProof(exact && (keyMatches ||
            lookup.ProvesNoPendingCommit && lookup.FencesOldDispatchers),
            cap.AtomicPreconditions,keyMatches && record.TargetVersion>(effect.ExpectedVersion??0),
            lookup.ProvesNoPendingCommit,lookup.FencesOldDispatchers));
        if (!positive) return new(false,lookup,exact?"matching_effect_observed_but_unfenced":"different_or_unverifiable_effect_observed");

        await using var change=await store.OpenAsync(tenant,ct);
        var owner=await change.Connection.QuerySingleOrDefaultAsync<Guid?>(PlanQueries.Sql(change,"""
            SELECT active_effect_id FROM execution.target_identity_owner
            WHERE tenant_id=@tenant AND namespace_id=@ns AND entity='learner' AND identity=@identity FOR UPDATE
            """,new {tenant,ns=plan.NamespaceId,effect.Identity},ct));
        if (owner!=effect.Id) return new(false,lookup,"effect_owner_changed");
        await PlanQueries.GetAsync(change,planId,ct,true);
        await RequireOperatorIfManualAsync(change,actor,ct);
        var changed=await change.Connection.ExecuteAsync(PlanQueries.Sql(change,"""
            UPDATE execution.migration_item SET state='Applied',reason='authoritative_exact_effect_readback',
                   target_id=@targetId,target_version=@targetVersion,retry_not_before=NULL
            WHERE tenant_id=@tenant AND id=@itemId AND state='Unknown' AND effect_id=@effectId
            """,new {tenant,itemId,effectId=effect.Id,record.TargetId,record.TargetVersion},ct));
        if (changed!=1) return new(false,lookup,"effect_observation_changed");
        // Readback proves the generation's exact effect, not which physical retry
        // caused it. Unknown attempts share that approval; a refused retry stays refused.
        await change.Connection.ExecuteAsync(PlanQueries.Sql(change,"""
            UPDATE execution.target_effect SET state='Applied',evidence='authoritative_exact_effect_readback'
             WHERE tenant_id=@tenant AND id=@effectId AND state='Unknown';
            UPDATE execution.write_attempt SET state='Applied',evidence='authoritative_exact_effect_readback'
             WHERE tenant_id=@tenant AND effect_id=@effectId
               AND number=(SELECT max(number) FROM execution.write_attempt WHERE tenant_id=@tenant AND effect_id=@effectId AND state='Unknown');
            UPDATE execution.target_identity_owner SET active_effect_id=NULL,version=version+1
             WHERE tenant_id=@tenant AND namespace_id=@ns AND entity='learner' AND identity=@identity AND active_effect_id=@effectId;
            SELECT execution.release_slot(@effectId);
            """,new {tenant,effectId=effect.Id,ns=plan.NamespaceId,effect.Identity},ct));
        await EntityLinks.RecordAsync(change,itemId,ct);
        await AuditWriter.AppendAsync(change,tenant,actor,"dispatch.reconciled",itemId,"authoritative_exact_effect_readback",ct);
        await change.CommitAsync(ct);
        return new(true,lookup,"authoritative_exact_effect_readback");
    }

    private static async Task RequireOperatorIfManualAsync(ScopedTransaction tx,Guid actor,CancellationToken ct)
    {
        if (actor==Guid.Empty) return; // Scoped worker proof, not an API-supplied actor.
        if (!await tx.Connection.ExecuteScalarAsync<bool>(PlanQueries.Sql(tx,
            "SELECT access.actor_has_role(@tenant,@actor,'Operator')",new {tenant=tx.TenantId,actor},ct)))
        {
            throw new ScopeException("operator_role_revoked",403);
        }
    }

    private sealed record UncertainEffect(Guid Id,string Identity,string EffectKey,string Digest,string Operation,long? ExpectedVersion);
}

internal sealed record OutcomeObservation(bool ExactEffectRecorded,TargetLookup? Lookup,string Evidence);
