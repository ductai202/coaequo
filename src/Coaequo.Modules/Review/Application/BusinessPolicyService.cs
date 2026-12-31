using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;

namespace Coaequo.Modules.Review.Application;

/// <summary>Scoped synthetic policy activation, separate from plan approval. No generic policy administration endpoint.</summary>
public sealed class BusinessPolicyService(Store store)
{
    private static readonly string[] ReadRoles=["Engineer","Steward","Approver","Operator","Auditor","TenantAdmin"];

    public async Task<BusinessPolicyRevision?> GetCurrentAsync(CurrentScope scope,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        if(!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,ReadRoles,ct))
            throw new ScopeException("policy_scope_revoked",403);
        return Verify(await BusinessPolicyRepository.CurrentAsync(tx,ct));
    }

    public async Task<BusinessPolicyRevision> ActivateSyntheticAsync(CurrentScope scope,long expectedRevision,
        int recordThreshold,string reason,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Steward");
        reason=reason?.Trim()??"";
        if(expectedRevision<0 || expectedRevision==long.MaxValue || recordThreshold is <1 or >100000 ||
           reason.Length is <1 or >256)
            throw new ScopeException("policy_activation_invalid",400);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        if(!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,["Steward"],ct))
            throw new ScopeException("steward_role_revoked",403);
        var id=Guid.CreateVersion7();
        var revision=await BusinessPolicyRepository.ActivateSyntheticAsync(tx,scope.ActorId,expectedRevision,id,recordThreshold,reason,ct);
        if(revision is null)
        {
            if(!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,["Steward"],ct))
                throw new ScopeException("steward_role_revoked",403);
            throw new ScopeException("policy_revision_changed",409);
        }
        var current=Verify(await BusinessPolicyRepository.CurrentAsync(tx,ct));
        if(current is null || current.Id!=id || current.Revision!=revision)
            throw new ScopeException("policy_activation_unverified",409);
        await tx.CommitAsync(ct);
        return current;
    }

    private static BusinessPolicyRevision? Verify(BusinessPolicyRevision? policy) =>
        policy is null || policy.IsVerified ? policy : throw new ScopeException("policy_integrity_unverified",409);
}
