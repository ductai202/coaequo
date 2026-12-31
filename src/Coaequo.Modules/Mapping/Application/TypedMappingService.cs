using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Infrastructure;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using static Coaequo.Modules.Sources.Application.SourcesService;

namespace Coaequo.Modules.Mapping.Application;

/// <summary>V2 synthetic TMS field publication. A published map is not a plan or permission to dispatch.</summary>
public sealed class TypedMappingService(Store store,ISnapshotReader snapshots):ITypedPublishedMappingReader
{
    private static readonly JsonSerializerOptions Json=ImportJobHandler.Json;
    private static readonly string[] ReadRoles=["Engineer","Steward","Approver","Operator","Auditor","TenantAdmin"];
    private const string DefinitionColumns="""
       id,name,snapshot_id AS SnapshotId,snapshot_hash AS SnapshotHash,snapshot_revision AS SnapshotRevision,
       schema_version AS SchemaVersion,schema_digest AS SchemaDigest,parser_version AS ParserVersion,
       projection_revision AS ProjectionRevision,source_connection_id AS SourceConnectionId,source_system AS SourceSystem,
       entity_kind AS EntityKind,business_policy_revision_id AS PolicyId,business_policy_revision AS PolicyRevision,
       business_policy_digest AS PolicyDigest,state AS Status,revision
       """;
    private sealed record Definition(Guid Id,string Name,Guid SnapshotId,string SnapshotHash,long SnapshotRevision,
        int SchemaVersion,string SchemaDigest,int ParserVersion,string ProjectionRevision,Guid SourceConnectionId,
        string SourceSystem,string EntityKind,Guid PolicyId,long PolicyRevision,string PolicyDigest,string Status,long Revision)
    {
        internal PolicyRevisionRef Policy=>new(PolicyId,PolicyRevision,PolicyDigest);
        internal TypedMappingListItem ToList()=>new(Id,Name,SnapshotId,EntityKind,Revision,Status=="Published"?Revision:null,Status,Policy);
        internal TypedMappingVersion ToVersion(long version,string hash,IReadOnlyList<FieldMapping> fields)=>
            new(Id,version,SnapshotId,SnapshotHash,SnapshotRevision,SchemaVersion,SchemaDigest,ParserVersion,ProjectionRevision,
                SourceConnectionId,SourceSystem,EntityKind,Policy,hash,fields);
    }
    private sealed record DecisionRow(string TargetField,string Decision,string Reason,string? Pipeline);
    private sealed record VersionRow(string Hash,string Fields);

    public async Task<PolicyRevisionRef> GetPolicyAsync(CurrentScope scope,CancellationToken ct)
    {
        await using var tx=await ReadScopeAsync(scope,ct);
        return await CurrentPolicyAsync(tx,ct)??throw Problem("business_policy_required",404);
    }

    public async Task<IReadOnlyList<TypedMappingListItem>> ListAsync(CurrentScope scope,Guid? after,int limit,CancellationToken ct)
    {
        await using var tx=await ReadScopeAsync(scope,ct);
        var rows=await tx.Connection.QueryAsync<Definition>(Cmd(tx,$"""
            SELECT {DefinitionColumns} FROM mapping.mapping_definition WHERE tenant_id=@tenant AND mapping_shape=2
             AND (@after::uuid IS NULL OR id>@after) ORDER BY id LIMIT @limit
            """,new {tenant=tx.TenantId,after,limit=Math.Clamp(limit,1,100)},ct));
        return rows.Select(x=>x.ToList()).ToArray();
    }

    public async Task<TypedMappingView> GetAsync(CurrentScope scope,Guid id,long? requestedVersion,CancellationToken ct)
    {
        await using var tx=await ReadScopeAsync(scope,ct);
        var def=await GetDefinitionAsync(tx,id,false,ct)??throw Problem("typed_mapping_not_found",404);
        if(requestedVersion is not null && requestedVersion!=def.Revision) throw Problem("mapping_revision_conflict",409);
        var snapshot=await RequireSnapshotAsync(tx,def.SnapshotId,false,ct);
        var canMutate=scope.HasRole("Engineer") && await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,["Engineer"],ct)
            && def.Status=="Draft" && def.Policy==await CurrentPolicyAsync(tx,ct)
            && await SnapshotReader.IsCurrentSealedAsync(tx,snapshot.Id,snapshot.Sha256,ct);
        return await ViewAsync(tx,def,snapshot,canMutate,ct);
    }

    public async Task<TypedMappingView> CreateAsync(CurrentScope scope,CreateTypedMapping input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var name=CleanLabel(input.Name);
        await using var tx=await MutationScopeAsync(scope,ct);
        var policy=await RequirePolicyAsync(tx,input.ExpectedPolicy,ct);
        var snapshot=await RequireSnapshotAsync(tx,input.SnapshotId,true,ct);
        var id=Guid.CreateVersion7();
        var def=await tx.Connection.QuerySingleAsync<Definition>(Cmd(tx,$"""
            INSERT INTO mapping.mapping_definition(tenant_id,id,name,snapshot_id,state,created_by,mapping_shape,entity_kind,
              source_connection_id,source_system,snapshot_hash,snapshot_revision,schema_version,schema_digest,parser_version,
              projection_revision,business_policy_revision_id,business_policy_revision,business_policy_digest)
            VALUES(@tenant,@id,@name,@snapshotId,'Draft',@actor,2,@entityKind,@connection,@sourceSystem,
              @sha256,@version,@schemaVersion,@schemaDigest,@parserVersion,@projectionRevision,@policyId,@policyRev,@policyDigest)
            RETURNING {DefinitionColumns}
            """,new {tenant=tx.TenantId,id,name,snapshotId=snapshot.Id,actor=scope.ActorId,snapshot.EntityKind,
                connection=snapshot.SourceConnectionId,snapshot.SourceSystem,snapshot.Sha256,snapshot.Version,snapshot.SchemaVersion,
                snapshot.SchemaDigest,snapshot.ParserVersion,snapshot.ProjectionRevision,policyId=policy.RevisionId,
                policyRev=policy.Revision,policyDigest=policy.Digest},ct));
        await AuditWriter.AppendAsync(tx,tx.TenantId,scope.ActorId,"typed_mapping.created",id,null,ct);
        var view=await ViewAsync(tx,def,snapshot,true,ct);
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<TypedMappingView> DecideAsync(CurrentScope scope,Guid id,MappingDecision input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var reason=Reason(input.Reason);
        if(input.Decision is not ("Accept" or "Change" or "Reject" or "Defer")) throw Problem("mapping_decision_invalid",400);
        await using var tx=await MutationScopeAsync(scope,ct);
        var (def,snapshot)=await DraftAsync(tx,id,input.ExpectedVersion,ct);
        var spec=TypedMappingRules.Fields(def.EntityKind).SingleOrDefault(f=>f.Field==input.TargetField)
            ?? throw Problem("mapping_target_field_invalid",400);
        IReadOnlyList<PipelineStep>? pipeline=input.Decision switch
        {
            "Accept" when input.Pipeline is null && spec.Suggest(snapshot.Fields).Kind=="Exact"=>spec.Pipeline,
            "Change" when input.Pipeline is not null=>input.Pipeline,
            "Reject" or "Defer" when input.Pipeline is null=>null,
            _=>throw Problem("typed_mapping_pipeline_invalid",400)
        };
        if(pipeline is not null && !TypedMappingRules.Valid(spec,pipeline,snapshot.Fields))
            throw Problem("typed_mapping_pipeline_invalid",400);
        var revision=checked(def.Revision+1);
        await tx.Connection.ExecuteAsync(Cmd(tx,"""
            INSERT INTO mapping.mapping_decision(tenant_id,mapping_id,revision,target_field,decision,reason,pipeline,actor_id,mapping_shape,entity_kind)
            VALUES(@tenant,@id,@revision,@field,@decision,@reason,CAST(@pipeline AS jsonb),@actor,2,@entity)
            """,new {tenant=tx.TenantId,id,revision,field=spec.Field,input.Decision,reason,actor=scope.ActorId,
                pipeline=pipeline is null?null:JsonSerializer.Serialize(TypedMappingRules.Canonical(spec.Pipeline),Json),entity=def.EntityKind},ct));
        if(await tx.Connection.ExecuteAsync(Cmd(tx,"""
            UPDATE mapping.mapping_definition SET revision=@revision WHERE tenant_id=@tenant AND id=@id AND mapping_shape=2
                AND state='Draft' AND revision=@expected
            """,new {tenant=tx.TenantId,id,revision,expected=def.Revision},ct))!=1)
            throw Problem("mapping_revision_conflict",409);
        await AuditWriter.AppendAsync(tx,tx.TenantId,scope.ActorId,"typed_mapping.field_decided",id,input.Decision,ct);
        var view=await ViewAsync(tx,def with {Revision=revision},snapshot,true,ct);
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<TypedMappingView> PublishAsync(CurrentScope scope,Guid id,PublishTypedMapping input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var reason=Reason(input.Reason);
        await using var tx=await MutationScopeAsync(scope,ct);
        var (def,snapshot)=await DraftAsync(tx,id,input.ExpectedVersion,ct);
        if(def.Policy!=input.ExpectedPolicy) throw Problem("policy_revision_changed",409);
        var decisions=await DecisionsAsync(tx,def,ct);
        var fields=new List<FieldMapping>();
        foreach(var spec in TypedMappingRules.Fields(def.EntityKind))
        {
            var choice=decisions.SingleOrDefault(x=>x.TargetField==spec.Field);
            if(choice?.Pipeline is null) throw Problem("required_mapping_unresolved",409);
            var pipeline=JsonSerializer.Deserialize<PipelineStep[]>(choice.Pipeline,Json);
            if(pipeline is null || !TypedMappingRules.Valid(spec,pipeline,snapshot.Fields))
                throw Problem("typed_mapping_pipeline_invalid",409);
            fields.Add(new(spec.Field,spec.DataType,true,TypedMappingRules.Canonical(spec.Pipeline)));
        }
        var version=checked(def.Revision+1);
        var stamp=def.ToVersion(version,"",fields);
        var hash=TypedMappingRules.Digest(tx.TenantId,stamp);
        var inserted=await tx.Connection.ExecuteAsync(Cmd(tx,"""
            INSERT INTO mapping.mapping_version(tenant_id,mapping_id,version,content_hash,snapshot_id,snapshot_hash,schema_version,
               fields,actor_id,reason,mapping_shape,entity_kind,source_connection_id,source_system,snapshot_revision,schema_digest,
               parser_version,projection_revision,business_policy_revision_id,business_policy_revision,business_policy_digest)
            SELECT d.tenant_id,d.id,@version,@hash,d.snapshot_id,d.snapshot_hash,d.schema_version,CAST(@fields AS jsonb),
               @actor,@reason,2,d.entity_kind,d.source_connection_id,d.source_system,d.snapshot_revision,d.schema_digest,
               d.parser_version,d.projection_revision,d.business_policy_revision_id,d.business_policy_revision,d.business_policy_digest
            FROM mapping.mapping_definition d WHERE d.tenant_id=@tenant AND d.id=@id AND d.mapping_shape=2 AND d.revision=@expected
            """,new {tenant=tx.TenantId,id,version,hash,fields=JsonSerializer.Serialize(fields,Json),actor=scope.ActorId,
                reason,expected=def.Revision},ct));
        if(inserted!=1 || await tx.Connection.ExecuteAsync(Cmd(tx,"""
            UPDATE mapping.mapping_definition SET state='Published',revision=@version
            WHERE tenant_id=@tenant AND id=@id AND mapping_shape=2 AND state='Draft' AND revision=@expected
            """,new {tenant=tx.TenantId,id,version,expected=def.Revision},ct))!=1)
            throw Problem("mapping_revision_conflict",409);
        await AuditWriter.AppendAsync(tx,tx.TenantId,scope.ActorId,"typed_mapping.published",id,"immutable_typed_mapping",ct);
        var view=await ViewAsync(tx,def with {Revision=version,Status="Published"},snapshot,false,ct);
        await tx.CommitAsync(ct);
        return view;
    }

    public async Task<MappingFieldPreview> PreviewAsync(CurrentScope scope,Guid id,long revision,string field,CancellationToken ct)
    {
        var view=await GetAsync(scope,id,revision,ct);
        var picked=view.Fields.SingleOrDefault(x=>x.TargetField==field)??throw Problem("mapping_target_field_invalid",404);
        var pipeline=picked.Decision is null?picked.Suggestion.Pipeline:picked.Pipeline;
        if(pipeline is null || pipeline.Count==0) return new(field,0,0,0,[]);
        var rows=await snapshots.ReadPageAsync(new(scope.TenantId!.Value,view.SnapshotId),25,ct);
        var outcomes=rows.Select(x=>TransformExecutor.Transform(new FieldMapping(field,picked.DataType,picked.Required,pipeline),x)).ToArray();
        var problems=outcomes.Where(x=>!x.Succeeded).GroupBy(x=>x.Problem!,StringComparer.Ordinal)
            .Select(g=>new RejectionCount(g.Key,g.LongCount())).OrderBy(x=>x.Code,StringComparer.Ordinal).ToArray();
        return new(field,outcomes.Length,outcomes.Count(x=>x.Succeeded),outcomes.Count(x=>!x.Succeeded),problems);
    }

    public async Task<TypedMappingVersion?> FindPublishedAsync(Guid tenantId,Guid mappingId,long version,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(tenantId,ct);
        return await FindPublishedInScopeAsync(tx,mappingId,version,ct);
    }

    internal static async Task<TypedMappingVersion?> FindPublishedInScopeAsync(ScopedTransaction tx,Guid mappingId,long version,
        CancellationToken ct,bool requireCurrent=true)
    {
        var def=await GetDefinitionAsync(tx,mappingId,false,ct);
        if(def is null || def.Status!="Published" || def.Revision!=version) return null;
        var snapshot=await SnapshotReader.FindSealedAsync(tx,def.SnapshotId,ct);
        if(snapshot is null) return null;
        if(requireCurrent && (def.Policy!=await CurrentPolicyAsync(tx,ct) ||
            !await SnapshotReader.IsCurrentSealedAsync(tx,snapshot.Id,snapshot.Sha256,ct))) return null;
        var row=await VersionAsync(tx,def,ct);
        if(row is null) return null;
        var fields=JsonSerializer.Deserialize<FieldMapping[]>(row.Fields,Json);
        if(fields is null) return null;
        var result=def.ToVersion(version,row.Hash,fields);
        return TypedMappingRules.Verify(result,tx.TenantId,snapshot)?result:null;
    }

    private async Task<ScopedTransaction> ReadScopeAsync(CurrentScope scope,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        try
        {
            if(!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,ReadRoles,ct))
                throw Problem("typed_mapping_scope_revoked",403);
            return tx;
        }
        catch {await tx.DisposeAsync();throw;}
    }

    private async Task<ScopedTransaction> MutationScopeAsync(CurrentScope scope,CancellationToken ct)
    {
        var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        try
        {
            if(!await tx.Connection.ExecuteScalarAsync<bool>(Cmd(tx,"SELECT review.lock_conflict_actor(@tenant,@actor,'Engineer')",
                new {tenant=tx.TenantId,actor=scope.ActorId},ct)))
                throw Problem("engineer_role_revoked",403);
            await LockAdmissionAsync(tx,ct);
            return tx;
        }
        catch {await tx.DisposeAsync();throw;}
    }

    private static async Task<PolicyRevisionRef?> CurrentPolicyAsync(ScopedTransaction tx,CancellationToken ct)
    {
        var row=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        if(row is null) return null;
        if(!row.IsVerified) throw Problem("policy_integrity_unverified",409);
        return row.Pin;
    }
    private static async Task<PolicyRevisionRef> RequirePolicyAsync(ScopedTransaction tx,PolicyRevisionRef? expected,CancellationToken ct)
    {
        var current=await CurrentPolicyAsync(tx,ct)??throw Problem("business_policy_required",409);
        if(current!=expected) throw Problem("policy_revision_changed",409);
        return current;
    }

    private static async Task<SealedSnapshot> RequireSnapshotAsync(ScopedTransaction tx,Guid id,bool current,CancellationToken ct)
    {
        var s=await SnapshotReader.FindSealedAsync(tx,id,ct)??throw Problem("typed_snapshot_required",404);
        if(!s.IsTyped || s.SourceConnectionId is null || s.SchemaDigest is not {Length:64} ||
            s.ParserVersion!=1 || s.ProjectionRevision!="typed-csv-v1" || s.AcceptedRows<1 ||
            TypedMappingRules.Fields(s.EntityKind??"").Count==0) throw Problem("typed_snapshot_required",409);
        if(s.SourceSystem!="LegacyTms") throw Problem("typed_source_evidence_only",409);
        if(current && !await SnapshotReader.IsCurrentSealedAsync(tx,s.Id,s.Sha256,ct)) throw Problem("snapshot_scope_changed",409);
        return s;
    }

    private static async Task<(Definition Def,SealedSnapshot Snapshot)> DraftAsync(ScopedTransaction tx,Guid id,long expected,CancellationToken ct)
    {
        var def=await GetDefinitionAsync(tx,id,true,ct)??throw Problem("typed_mapping_not_found",404);
        if(def.Status!="Draft" || def.Revision!=expected || expected==long.MaxValue) throw Problem("mapping_revision_conflict",409);
        await RequirePolicyAsync(tx,def.Policy,ct);
        var snapshot=await RequireSnapshotAsync(tx,def.SnapshotId,true,ct);
        if(def.SnapshotHash!=snapshot.Sha256 || def.SnapshotRevision!=snapshot.Version || def.SchemaDigest!=snapshot.SchemaDigest ||
           def.SchemaVersion!=snapshot.SchemaVersion || def.ParserVersion!=snapshot.ParserVersion ||
           def.ProjectionRevision!=snapshot.ProjectionRevision || def.SourceConnectionId!=snapshot.SourceConnectionId ||
           def.SourceSystem!=snapshot.SourceSystem || def.EntityKind!=snapshot.EntityKind)
            throw Problem("snapshot_scope_changed",409);
        return (def,snapshot);
    }
    private static Task<Definition?> GetDefinitionAsync(ScopedTransaction tx,Guid id,bool locked,CancellationToken ct)=>
        tx.Connection.QuerySingleOrDefaultAsync<Definition>(Cmd(tx,$"""
            SELECT {DefinitionColumns} FROM mapping.mapping_definition WHERE tenant_id=@tenant AND id=@id AND mapping_shape=2
            {(locked?"FOR UPDATE":"")}
            """,new {tenant=tx.TenantId,id},ct));
    private static async Task<IReadOnlyList<DecisionRow>> DecisionsAsync(ScopedTransaction tx,Definition def,CancellationToken ct)=>
        (await tx.Connection.QueryAsync<DecisionRow>(Cmd(tx,"""
            SELECT DISTINCT ON(target_field) target_field AS TargetField,decision,reason,pipeline::text
            FROM mapping.mapping_decision WHERE tenant_id=@tenant AND mapping_id=@id AND mapping_shape=2 AND revision<=@revision
            ORDER BY target_field,revision DESC
            """,new {tenant=tx.TenantId,def.Id,def.Revision},ct))).AsList();
    private static Task<VersionRow?> VersionAsync(ScopedTransaction tx,Definition def,CancellationToken ct)=>
        tx.Connection.QuerySingleOrDefaultAsync<VersionRow>(Cmd(tx,"""
            SELECT v.content_hash AS Hash,v.fields::text FROM mapping.mapping_version v
            JOIN mapping.mapping_definition d ON d.tenant_id=v.tenant_id AND d.id=v.mapping_id
            WHERE v.tenant_id=@tenant AND v.mapping_id=@id AND v.version=@revision AND v.mapping_shape=2
              AND d.mapping_shape=2 AND d.state='Published' AND d.revision=v.version
              AND ROW(v.snapshot_id,v.snapshot_hash,v.snapshot_revision,v.schema_version,v.schema_digest,v.parser_version,
                v.projection_revision,v.source_connection_id,v.source_system,v.entity_kind,v.business_policy_revision_id,
                v.business_policy_revision,v.business_policy_digest) IS NOT DISTINCT FROM
                ROW(d.snapshot_id,d.snapshot_hash,d.snapshot_revision,d.schema_version,d.schema_digest,d.parser_version,
                d.projection_revision,d.source_connection_id,d.source_system,d.entity_kind,d.business_policy_revision_id,
                d.business_policy_revision,d.business_policy_digest)
            """,new {tenant=tx.TenantId,def.Id,def.Revision},ct));
    private static async Task<TypedMappingView> ViewAsync(ScopedTransaction tx,Definition def,SealedSnapshot snapshot,bool canMutate,CancellationToken ct)
    {
        var decisions=await DecisionsAsync(tx,def,ct);
        var fields=TypedMappingRules.Fields(def.EntityKind).Select(spec=>
        {
            var decision=decisions.SingleOrDefault(d=>d.TargetField==spec.Field);
            var pipeline=decision?.Pipeline is null?null:JsonSerializer.Deserialize<PipelineStep[]>(decision.Pipeline,Json);
            return new FieldMappingView(spec.Field,spec.DataType,true,spec.Suggest(snapshot.Fields),decision?.Decision,pipeline,
                decision?.Reason,pipeline is not null?"Checked":decision is null?"Required":"Review");
        }).ToArray();
        string[] actions=!canMutate || def.Status!="Draft"?[]:fields.All(f=>f.Pipeline is not null)?["decisions","publish"]:["decisions"];
        var published=def.Status=="Published"?await FindPublishedInScopeAsync(tx,def.Id,def.Revision,ct,false):null;
        if(def.Status=="Published" && published is null) throw Problem("typed_mapping_integrity_unverified",409);
        return new(def.Id,def.Name,def.SnapshotId,def.SnapshotHash,def.SnapshotRevision,def.SchemaVersion,def.SchemaDigest,
            def.ParserVersion,def.SourceConnectionId,def.SourceSystem,def.EntityKind,def.ProjectionRevision,def.Policy,
            def.Revision,published?.Version,def.Status,published?.Hash,snapshot.Fields,fields,actions);
    }

    private static string Reason(string? value)=>value?.Trim() is {Length:>=1 and <=256} text?text:
        throw Problem("mapping_reason_invalid",400);
    private static SourceProblemException Problem(string code,int status)=>new(code,status);
}
