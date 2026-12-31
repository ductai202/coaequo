using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Sources.Contracts;
using Dapper;

namespace Coaequo.Modules.Execution.Infrastructure;

/// <summary>Read only. A bounded lookup of the existing execution link authority and unresolved reservations.</summary>
public sealed class EntityLinkRepository(Store store) : IEntityLinkReader
{
    private static readonly string[] ReadRoles=["Engineer","Steward","Approver","Operator","Auditor","TenantAdmin"];

    public async Task<EntityLinkLookup> FindAsync(CurrentScope scope,EntityLinkQuery query,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        var entity=query.EntityKind switch
        {
            EntityKind.Learner=>"learner",EntityKind.Course=>"course",EntityKind.Enrollment=>"enrollment",
            _=>throw new ScopeException("entity_link_scope_invalid",400)
        };
        if(query.NamespaceId==Guid.Empty || query.SourceConnectionId==Guid.Empty ||
           string.IsNullOrWhiteSpace(query.SourceExternalId) || query.SourceExternalId.Length>128 ||
           !Canonical(query.Identity,query.EntityKind))
            throw new ScopeException("entity_link_scope_invalid",400);
        var tenant=scope.TenantId!.Value;
        await using var tx=await store.OpenAsync(tenant,ct);
        var result=await tx.Connection.QuerySingleAsync<LinkRow>(new CommandDefinition("""
            WITH linked AS (
              SELECT l.*,(l.source_connection_id=@source AND l.source_external_id=@external) AS exact_source,
                 COALESCE(i.plan_shape=1 AND i.state='Applied' AND i.identity=l.identity
                  AND i.source_external_id=l.source_external_id AND i.target_id=l.target_id AND i.target_version=l.target_version
                  AND p.namespace_id=l.namespace_id AND d.connection_id=l.source_connection_id,false) AS verified_local
              FROM execution.entity_link l
              LEFT JOIN execution.migration_item i ON i.tenant_id=l.tenant_id AND i.id=l.item_id AND i.entity=l.entity
              LEFT JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id
              LEFT JOIN sources.snapshot s ON s.tenant_id=p.tenant_id AND s.id=p.snapshot_id
              LEFT JOIN sources.dataset d ON d.tenant_id=s.tenant_id AND d.id=s.dataset_id
              WHERE l.tenant_id=@tenant AND l.namespace_id=@ns AND l.entity=@entity
               AND ((l.source_connection_id=@source AND l.source_external_id=@external) OR l.identity=@identity)
            )
            SELECT EXISTS(SELECT 1 FROM unnest(@roles::text[]) r(role)
                 WHERE access.actor_has_role(@tenant,@actor,r.role)) AS Allowed,
              EXISTS(SELECT 1 FROM sources.system_connection c WHERE c.tenant_id=@tenant AND c.id=@source
                 AND c.kind='CsvSource' AND ((c.source_system IS NULL AND @entity='learner')
                  OR (c.source_system IN ('LegacyTms','LegacyLms') AND c.entity_kind=@entity))) AS SourceValid,
              EXISTS(SELECT 1 FROM execution.target_identity_owner o WHERE o.tenant_id=@tenant AND o.namespace_id=@ns
                 AND o.entity=@entity AND o.identity=@identity AND o.active_effect_id IS NOT NULL) AS OwnerUnresolved,
              EXISTS(SELECT 1 FROM execution.source_identity_pin k WHERE k.tenant_id=@tenant AND k.namespace_id=@ns
                 AND k.entity=@entity AND k.source_connection_id=@source AND k.source_external_id=@external
                 AND k.identity<>@identity) AS PinMismatch,
              EXISTS(SELECT 1 FROM linked l WHERE NOT l.exact_source OR l.identity<>@identity) AS LinkMismatch,
              COALESCE(l.verified_local,false) AS VerifiedLocal,l.item_id AS ItemId,l.identity AS Identity,
              l.target_id AS TargetId,l.target_version AS TargetVersion
            FROM (SELECT 1) AS singleton LEFT JOIN linked l ON l.exact_source
            """,new {tenant,ns=query.NamespaceId,entity,source=query.SourceConnectionId,external=query.SourceExternalId,
                identity=query.Identity,roles=ReadRoles,actor=scope.ActorId},tx.Transaction,cancellationToken:ct));
        if(!result.Allowed) throw new ScopeException("entity_link_scope_revoked",403);
        if(!result.SourceValid) return new(null,"source_provenance_unverified");
        if(result.PinMismatch) return new(null,"source_identity_pin_mismatch");
        if(result.LinkMismatch) return new(null,"entity_link_identity_conflict");
        if(result.OwnerUnresolved) return new(null,"target_identity_owner_unresolved");
        if(result.ItemId is not { } itemId) return new(null,null);
        if(!result.VerifiedLocal || result.Identity!=query.Identity || string.IsNullOrEmpty(result.TargetId)
           || result.TargetVersion is not >0)
            return new(null,"entity_link_history_unverified");
        return new(new EntityLinkRef(tenant,query.NamespaceId,query.EntityKind,query.SourceConnectionId,
            query.SourceExternalId,query.Identity,result.TargetId,result.TargetVersion.Value,itemId),null);
    }

    private static bool Canonical(string? value,EntityKind entity) =>
        value is {Length:>=1 and <=128} && value[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9')
        && (entity==EntityKind.Learner
            ? value.All(c=>c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-')
            : value.Length==64 && value.All(c=>c is (>= 'A' and <= 'F') or (>= '0' and <= '9')));

    private sealed record LinkRow(bool Allowed,bool SourceValid,bool OwnerUnresolved,bool PinMismatch,bool LinkMismatch,
        bool VerifiedLocal,Guid? ItemId,string? Identity,string? TargetId,long? TargetVersion);
}
