using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;
using Dapper;

namespace Coaequo.Modules.Review.Application;

/// <summary>Human disposition is review evidence only. No target writer, link writer, plan or approval dependency.</summary>
public sealed class ConflictCaseService(Store store,ITargetOutcomeReader target):IConflictCaseReader,IConflictResolutionReader
{
    private static readonly string[] ReadRoles=["Steward","Engineer","Auditor"];
    private static readonly string[] OpenRoles=["Engineer","Steward"];
    public async Task<IReadOnlyList<ConflictSummary>> ListAsync(CurrentScope scope,string? kind,string? state,Guid? cursor,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        if(kind is not(null or "learner" or "course" or "enrollment") || state is not(null or "Open" or "Held" or "Resolved") || cursor==Guid.Empty)
            throw new ScopeException("conflict_filter_invalid",400);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        await DemandCurrentAsync(tx,scope,ReadRoles,ct);
        var policy=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        var rows=await ConflictRepository.ListAsync(tx,kind,state,cursor,ct);
        // Queue is navigation only; detail is the decision authority.
        return rows.Select(h=>Summary(h,policy,false,true)).ToArray();
    }

    public async Task<ConflictCaseDetail> GetAsync(CurrentScope scope,Guid id,CancellationToken ct)=>
        (await ReadDetailAsync(scope,id,ct)).Detail;

    public async Task<ConflictResolutionPin?> GetCurrentResolutionAsync(CurrentScope scope,Guid id,CancellationToken ct)
    {
        var (h,view)=await ReadDetailAsync(scope,id,ct);
        if(view.IsStale || view.State!="Resolved") return null;
        var receipt=view.Decisions.FirstOrDefault(x=>x.CaseVersion==view.CaseVersion && x.Action=="KeepSeparate"
            && x.PolicyRevisionId==view.PolicyRevisionId && x.EvidenceDigest==view.EvidenceDigest);
        // Observed pin must be rechecked by future plan admission under its own lock/CAS.
        return receipt is null?null:new(scope.TenantId!.Value,h.NamespaceId,h.Id,h.GenerationId,h.CaseVersion,receipt);
    }
    private async Task<(ConflictHeader Header,ConflictCaseDetail Detail)> ReadDetailAsync(CurrentScope scope,Guid id,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        var proof=await TargetProofAsync(scope,id,ReadRoles,ct);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        await DemandCurrentAsync(tx,scope,ReadRoles,ct);
        var h=await RequireAsync(tx,id,false,ct,shared:true);
        return (h,await DetailAsync(tx,h,scope,proof.Matches(h),ct));
    }
    public async Task<ConflictCaseDetail> DecideAsync(CurrentScope scope,Guid id,ConflictDecisionInput input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Steward");
        if(input is null || input.ExpectedCaseVersion<=0 || input.ExpectedCaseVersion==long.MaxValue ||
            input.PolicyRevisionId==Guid.Empty || input.PolicyRevision<=0 ||
            !ConflictRules.ValidDigest(input.PolicyDigest) || !ConflictRules.ValidDigest(input.EvidenceDigest) ||
            input.Action is not("Hold" or "KeepSeparate" or "SelectVerifiedLink" or "MergeCandidate") ||
            (input.Action=="SelectVerifiedLink")!=input.SelectedEvidenceId.HasValue || input.SelectedEvidenceId==Guid.Empty)
            throw new ScopeException("invalid_decision",400);
        var reason=input.Reason?.Trim();
        if(string.IsNullOrWhiteSpace(reason) || reason.Length>256 || reason.Any(char.IsControl))
            throw new ScopeException("reason_required",400);

        var proof=await TargetProofAsync(scope,id,["Steward"],ct);
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        if(!await ConflictRepository.LockActorAsync(tx,scope.ActorId,"Steward",ct))
            throw new ScopeException("scope_denied",403);
        var h=await RequireAsync(tx,id,true,ct);
        if(h.CaseVersion!=input.ExpectedCaseVersion || h.State=="Resolved")
            throw new ScopeException("conflict_case_changed",409);
        var policy=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        if(!Current(h,policy) || input.PolicyRevisionId!=h.PolicyRevisionId ||
            input.PolicyRevision!=h.PolicyRevision || input.PolicyDigest!=h.PolicyDigest)
            throw new ScopeException("conflict_policy_changed",409);
        var refs=await ConflictRepository.EvidenceAsync(tx,h,ct);
        var classification=await VerifyClassificationAsync(tx,h,refs,ct);
        if(!proof.Matches(h) || classification is null || input.EvidenceDigest!=h.EvidenceDigest)
            throw new ScopeException("conflict_evidence_changed",409);
        // 012 disallows V2 links and the only current target adapter speaks V1 learner. Do not pretend
        // a target export (or a stored historic link) is verified current link evidence.
        if(input.Action=="SelectVerifiedLink") throw new ScopeException("verified_link_required",409);
        if(input.Action=="MergeCandidate" && !CanRecordMergeCandidate(h,refs,classification))
            throw new ScopeException("invalid_decision",400);
        if(input.Action=="KeepSeparate" && (!h.CanKeepSeparate || h.ReasonCode!="similarity_requires_review" ||
            refs.Select(x=>x.NaturalIdentity).Distinct(StringComparer.Ordinal).Count()!=refs.Length))
            throw new ScopeException("invalid_decision",400);
        await tx.Connection.ExecuteAsync(ConflictRepository.Sql(tx,"""
            INSERT INTO review.conflict_resolution(tenant_id,case_id,generation_id,id,actor_id,expected_case_version,case_version,action,reason)
            VALUES(@tenant,@id,@generation,@receipt,@actor,@expected,@next,@action,@reason)
            """,new {tenant=tx.TenantId,id,generation=h.GenerationId,receipt=Guid.CreateVersion7(),actor=scope.ActorId,
                expected=h.CaseVersion,next=h.CaseVersion+1,action=input.Action,reason},ct));
        // Database trigger advances exactly this case and appends audit in the same transaction as receipt.
        var after=await RequireAsync(tx,id,false,ct);
        var result=await DetailAsync(tx,after,scope,proof.Matches(after),ct);
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>Validation-only same-transaction recheck of an observed receipt and exact case rows.
    /// Caller already holds current actor/policy and source locks; never grants a target/link/approval authority.</summary>
    internal async Task<bool> RevalidateResolutionInScopeAsync(ScopedTransaction tx,ConflictResolutionPin pin,
        Guid expectedNamespace,IReadOnlyList<ConflictRecordKey> exactRows,CancellationToken ct)
    {
        if(tx.TenantId!=pin.TenantId || expectedNamespace!=pin.NamespaceId) return false;
        var h=await RequireAsync(tx,pin.CaseId,false,ct,shared:true);
        if(h.NamespaceId!=expectedNamespace || h.GenerationId!=pin.GenerationId || h.CaseVersion!=pin.CaseVersion
           || h.State!="Resolved" || h.ReasonCode!="similarity_requires_review") return false;
        var policy=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        if(!Current(h,policy)) return false;
        var refs=await ConflictRepository.EvidenceAsync(tx,h,ct);
        if(!refs.Select(r=>new ConflictRecordKey(r.SnapshotId,r.RowNumber)).ToHashSet().SetEquals(exactRows)
           || await VerifyClassificationAsync(tx,h,refs,ct) is null) return false;
        var current=(await ConflictRepository.DecisionsAsync(tx,h.Id,ct)).FirstOrDefault(r=>r.CaseVersion==h.CaseVersion);
        return current is not null && current==pin.Receipt && current.Action=="KeepSeparate" && current.PolicyRevisionId==h.PolicyRevisionId
            && current.EvidenceDigest==h.EvidenceDigest;
    }
    internal sealed record BundleConflictObservation(Guid CaseId,long CaseVersion,ConflictResolutionPin? Resolution);

    // Bundle verifier may inspect only this exactly recomputed case, not the general conflict queue.
    // The bundle reader performs scoped at-read target capability verification, never inside this transaction.
    internal async Task<BundleConflictObservation?> ObserveForBundleAsync(CurrentScope scope,Guid targetConnectionId,
        Guid expectedNamespace,IReadOnlyList<ConflictRecordKey> keys,CancellationToken ct)
    {
        await using var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        if(!await LockBundleReaderAsync(tx,scope,ct))throw new ScopeException("scope_denied",403);
        return await ObserveForBundleInScopeAsync(tx,targetConnectionId,expectedNamespace,keys,ct);
    }
    internal static async Task<bool> LockBundleReaderAsync(ScopedTransaction tx,CurrentScope scope,CancellationToken ct)
    {
        foreach(var role in new[]{"Engineer","Steward","Auditor","Approver","Operator"})
            if(scope.HasRole(role) && await tx.Connection.ExecuteScalarAsync<bool>(ConflictRepository.Sql(tx,
                "SELECT review.lock_bundle_reader(@tenant,@actor,@role)",new{tenant=tx.TenantId,actor=scope.ActorId,role},ct)))
                return true;
        return false;
    }
    internal async Task<BundleConflictObservation?> ObserveForBundleInScopeAsync(ScopedTransaction tx,Guid targetConnectionId,
        Guid expectedNamespace,IReadOnlyList<ConflictRecordKey> keys,CancellationToken ct)
    {
        if(keys.Count is <2 or >20 || keys.Distinct().Count()!=keys.Count)return null;
        var rows=new List<ConflictRecord>();
        foreach(var key in keys)
        {
            var row=await ConflictRepository.ReadRecordAsync(tx,key,ct);
            if(row is null)return null;
            rows.Add(row);
        }
        if(rows.Select(r=>r.EntityKind).Distinct().Count()!=1)return null;
        var classification=ConflictRules.Classify(rows.ToArray());
        if(classification is null)return null;
        var kind=rows[0].EntityKind;
        var keyHash=ConflictRules.Key(expectedNamespace,kind,classification.Reason,rows.ToArray());
        var id=await tx.Connection.ExecuteScalarAsync<Guid?>(ConflictRepository.Sql(tx,"""
            SELECT id FROM review.conflict_case WHERE tenant_id=@tenant AND namespace_id=@ns
              AND entity_kind=@kind AND conflict_key=@keyHash
            """,new{tenant=tx.TenantId,ns=expectedNamespace,kind,keyHash},ct));
        if(id is null)return null;
        var h=await RequireAsync(tx,id.Value,false,ct,shared:true);
        if(h.NamespaceId!=expectedNamespace || h.TargetConnectionId!=targetConnectionId ||
           !Current(h,await BusinessPolicyRepository.CurrentAsync(tx,ct)) ||
           h.EvidenceDigest!=ConflictRules.EvidenceDigest(rows))return null;
        var refs=await ConflictRepository.EvidenceAsync(tx,h,ct);
        if(!refs.Select(r=>new ConflictRecordKey(r.SnapshotId,r.RowNumber)).ToHashSet().SetEquals(keys) ||
           await VerifyClassificationAsync(tx,h,refs,ct) is null)return null;
        ConflictResolutionPin? pin=null;
        if(h.State=="Resolved" && h.ReasonCode=="similarity_requires_review")
        {
            var receipt=(await ConflictRepository.DecisionsAsync(tx,h.Id,ct)).FirstOrDefault(r=>r.CaseVersion==h.CaseVersion);
            if(receipt is not null && receipt.Action=="KeepSeparate" && receipt.PolicyRevisionId==h.PolicyRevisionId &&
               receipt.EvidenceDigest==h.EvidenceDigest)
                pin=new(tx.TenantId,h.NamespaceId,h.Id,h.GenerationId,h.CaseVersion,receipt);
        }
        return new(h.Id,h.CaseVersion,pin);
    }
    // Internal trusted synthetic source evaluation. No HTTP or generic evidence insertion endpoint.
    // It derives all source pins and conflict reasons from persisted sealed records; caller supplies only
    // two to twenty exact row locators plus existing target connection ID. No target writes occur.
    internal async Task<Guid?> OpenFromSealedRowsAsync(CurrentScope scope,Guid targetConnectionId,
        IReadOnlyList<ConflictRecordKey> keys,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,OpenRoles);
        if(targetConnectionId==Guid.Empty || keys.Count is <2 or >20 || keys.Distinct().Count()!=keys.Count ||
            keys.Any(x=>x.SnapshotId==Guid.Empty || x.RowNumber<=1))
            throw new ScopeException("conflict_evidence_invalid",400);
        var tenant=scope.TenantId!.Value;
        string alias;
        await using(var read=await store.OpenAsync(tenant,ct))
        {
            await DemandCurrentAsync(read,scope,OpenRoles,ct);
            alias=await TargetAliasAsync(read,targetConnectionId,ct);
        }
        var capability=await target.GetCapabilityAsync(tenant,alias,ct);
        if(capability.CanonicalNamespaceId==Guid.Empty || capability.IdentityContractRevision!="sim-learner-v1")
            throw new ScopeException("conflict_target_unverified",409);
        var ns=capability.CanonicalNamespaceId;
        await using var tx=await store.OpenAsync(tenant,ct);
        await DemandCurrentAsync(tx,scope,OpenRoles,ct);
        if(await TargetAliasAsync(tx,targetConnectionId,ct)!=alias) throw new ScopeException("conflict_target_unverified",409);
        var policy=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        if(policy is not {IsVerified:true}) throw new ScopeException("conflict_policy_changed",409);
        var rows=new List<ConflictRecord>(keys.Count);
        foreach(var key in keys)
            rows.Add(await ConflictRepository.ReadRecordAsync(tx,key,ct)??throw new ScopeException("conflict_evidence_invalid",409));
        var records=rows.ToArray();
        if(records.Select(x=>x.EntityKind).Distinct().Count()!=1)
            throw new ScopeException("conflict_evidence_invalid",409);
        var classification=ConflictRules.Classify(records);
        if(classification is null) return null;
        var kind=records[0].EntityKind;
        var conflictKey=ConflictRules.Key(ns,kind,classification.Reason,records);
        var digest=ConflictRules.EvidenceDigest(records);
        var id=Guid.CreateVersion7(); var generation=Guid.CreateVersion7();
        var inserted=await tx.Connection.ExecuteAsync(ConflictRepository.Sql(tx,"""
            INSERT INTO review.conflict_case(tenant_id,id,namespace_id,target_connection_id,entity_kind,conflict_key,
                reason_code,risk,state,version,current_generation_id)
            VALUES(@tenant,@id,@ns,@targetConnectionId,@kind,@conflictKey,@reason,@risk,'Open',1,@generation)
            ON CONFLICT(tenant_id,namespace_id,entity_kind,conflict_key) DO NOTHING
            """,new{tenant,id,ns,targetConnectionId,kind,conflictKey,reason=classification.Reason,risk=classification.Risk,generation},ct));
        var version=1L;
        if(inserted==0)
        {
            id=await tx.Connection.ExecuteScalarAsync<Guid>(ConflictRepository.Sql(tx,"""
                SELECT id FROM review.conflict_case WHERE tenant_id=@tenant AND namespace_id=@ns AND entity_kind=@kind AND conflict_key=@conflictKey
                """,new{tenant,ns,kind,conflictKey},ct));
            var prior=await RequireAsync(tx,id,true,ct);
            if(prior.EvidenceDigest==digest && Current(prior,policy))
            {
                await tx.CommitAsync(ct);
                return id;
            }
            version=checked(prior.CaseVersion+1);
        }
        await tx.Connection.ExecuteAsync(ConflictRepository.Sql(tx,"""
            INSERT INTO review.conflict_generation(tenant_id,case_id,id,opened_case_version,policy_revision_id,policy_revision,
                policy_digest,evidence_digest,can_keep_separate,evidence_count)
            VALUES(@tenant,@id,@generation,@version,@policyId,@policyRevision,@policyDigest,@digest,@canKeep,@evidenceCount)
            """,new{tenant,id,generation,version,policyId=policy.Id,policyRevision=policy.Revision,policyDigest=policy.ContentHash,
                digest,canKeep=classification.CanKeepSeparate,evidenceCount=records.Length},ct));
        foreach(var record in records)
            await tx.Connection.ExecuteAsync(ConflictRepository.Sql(tx,"""
                INSERT INTO review.conflict_evidence(tenant_id,case_id,generation_id,id,kind,entity_kind,source_system,
                    source_connection_id,snapshot_id,row_number,snapshot_hash,snapshot_revision,record_hash,source_version,natural_identity)
                VALUES(@tenant,@id,@generation,@evidenceId,@evidenceKind,@EntityKind,@SourceSystem,@SourceConnectionId,
                    @SnapshotId,@RowNumber,@SnapshotHash,@SnapshotRevision,@RecordHash,@SourceVersion,@NaturalIdentity)
                """,new{tenant,id,generation,evidenceId=Guid.CreateVersion7(),
                    evidenceKind=record.SourceSystem=="TargetExport"?"TargetExportRecord":"SourceRecord",
                    record.EntityKind,record.SourceSystem,record.SourceConnectionId,record.SnapshotId,record.RowNumber,
                    record.SnapshotHash,record.SnapshotRevision,record.RecordHash,record.SourceVersion,record.NaturalIdentity},ct));
        if(inserted==0)
            await tx.Connection.ExecuteAsync(ConflictRepository.Sql(tx,"""
                UPDATE review.conflict_case SET version=@version,current_generation_id=@generation,state='Open'
                WHERE tenant_id=@tenant AND id=@id
                """,new{tenant,id,version,generation},ct));
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,inserted==1?"conflict.opened":"conflict.reopened",id,null,ct);
        await tx.CommitAsync(ct);
        return id;
    }

    private static async Task DemandCurrentAsync(ScopedTransaction tx,CurrentScope scope,string[] roles,CancellationToken ct)
    {
        foreach(var role in roles)
            if(scope.HasRole(role) && await ConflictRepository.LockActorAsync(tx,scope.ActorId,role,ct)) return;
        throw new ScopeException("scope_denied",403);
    }
    private static async Task<string> TargetAliasAsync(ScopedTransaction tx,Guid targetId,CancellationToken ct)=>
        await tx.Connection.ExecuteScalarAsync<string?>(ConflictRepository.Sql(tx,"""
            SELECT target_namespace FROM sources.system_connection WHERE tenant_id=@tenant AND id=@targetId AND kind='LearnerSimulator'
            """,new {tenant=tx.TenantId,targetId},ct))??throw new ScopeException("conflict_target_unverified",409);
    private static async Task<ConflictHeader> RequireAsync(ScopedTransaction tx,Guid id,bool locked,CancellationToken ct,bool shared=false)
    {
        // Lock the case header before selecting its generation join. Waiting on a pointer update must
        // not reuse a pre-wait READ COMMITTED join snapshot.
        if(locked || shared)
        {
            var exists=await tx.Connection.ExecuteScalarAsync<Guid?>(ConflictRepository.Sql(tx,
                "SELECT id FROM review.conflict_case WHERE tenant_id=@tenant AND id=@id"+(locked?" FOR UPDATE":" FOR SHARE"),
                new{tenant=tx.TenantId,id},ct));
            if(exists is null) throw new ScopeException("conflict_case_not_found",404);
        }
        return await ConflictRepository.FindAsync(tx,id,false,ct)??throw new ScopeException("conflict_case_not_found",404);
    }
    private sealed record TargetProof(Guid NamespaceId,Guid TargetConnectionId,bool Verified)
    {
        internal bool Matches(ConflictHeader h)=>Verified && h.NamespaceId==NamespaceId && h.TargetConnectionId==TargetConnectionId;
    }
    private async Task<TargetProof> TargetProofAsync(CurrentScope scope,Guid id,string[] roles,CancellationToken ct)
    {
        ConflictHeader header; string alias;
        await using(var tx=await store.OpenAsync(scope.TenantId!.Value,ct))
        {
            await DemandCurrentAsync(tx,scope,roles,ct);
            header=await RequireAsync(tx,id,false,ct);
            try{alias=await TargetAliasAsync(tx,header.TargetConnectionId,ct);}
            catch(ScopeException e) when(e.Code=="conflict_target_unverified"){return new(header.NamespaceId,header.TargetConnectionId,false);}
        }
        // No external request under the policy/case/grant lock. This is only scoped at-read evidence.
        try
        {
            var cap=await target.GetCapabilityAsync(scope.TenantId!.Value,alias,ct);
            return new(header.NamespaceId,header.TargetConnectionId,cap.CanonicalNamespaceId==header.NamespaceId
                && cap.IdentityContractRevision=="sim-learner-v1");
        }
        catch(TargetUnavailableException){return new(header.NamespaceId,header.TargetConnectionId,false);}
        catch(ScopeException e) when(e.Code=="target_binding_missing"){return new(header.NamespaceId,header.TargetConnectionId,false);}
    }
    private static bool Current(ConflictHeader h,BusinessPolicyRevision? policy)=>policy is {IsVerified:true} &&
        policy.Id==h.PolicyRevisionId && policy.Revision==h.PolicyRevision && policy.ContentHash==h.PolicyDigest;
    private static async Task<ConflictClassification?> VerifyClassificationAsync(ScopedTransaction tx,ConflictHeader h,
        ConflictEvidenceRow[] refs,CancellationToken ct)
    {
        if(refs.Length is <2 or >20 || refs.Any(x=>x.EntityKind!=h.EntityKind) ||
            ConflictRules.EvidenceDigest(refs.Select(x=>x.Ref))!=h.EvidenceDigest) return null;
        var rows=new List<ConflictRecord>(refs.Length);
        foreach(var evidence in refs)
        {
            var source=await ConflictRepository.ReadRecordAsync(tx,new(evidence.SnapshotId,evidence.RowNumber),ct);
            if(source is null || (source with {Payload=null})!=evidence.Ref) return null;
            rows.Add(source);
        }
        var actual=rows.ToArray();
        var classification=ConflictRules.Classify(actual);
        if(classification is null || classification.Reason!=h.ReasonCode || classification.Risk!=h.Risk ||
            classification.CanKeepSeparate!=h.CanKeepSeparate ||
            ConflictRules.Key(h.NamespaceId,h.EntityKind,classification.Reason,actual)!=h.ConflictKey) return null;
        return classification;
    }
    // A candidate is an audit proposal over distinct current learner source identities. It is not a link or resolution.
    private static bool CanRecordMergeCandidate(ConflictHeader h,ConflictEvidenceRow[] refs,ConflictClassification? classification)=>
        classification is {CandidateSharedSignal:true} &&
        h.EntityKind=="learner" && h.ReasonCode=="similarity_requires_review" && h.CanKeepSeparate &&
        refs.Length is >=2 and <=20 && refs.All(x=>x.Kind=="SourceRecord" && x.SourceSystem is "LegacyTms" or "LegacyLms" &&
            !string.IsNullOrWhiteSpace(x.NaturalIdentity)) && refs.Select(x=>x.NaturalIdentity).Distinct(StringComparer.Ordinal).Count()==refs.Length;

    private static ConflictSummary Summary(ConflictHeader h,BusinessPolicyRevision? policy,bool steward,bool integral,bool canRecordMergeCandidate=false)
    {
        var stale=!Current(h,policy)||!integral;
        string[] actions=steward&&!stale && h.State is ("Open" or "Held")
            ? canRecordMergeCandidate?["Hold","KeepSeparate","MergeCandidate"]:h.CanKeepSeparate?["Hold","KeepSeparate"]:["Hold"]:[];
        return new(h.Id,h.EntityKind,h.ReasonCode,h.Risk,h.State,h.CaseVersion,h.EvidenceDigest,h.PolicyRevisionId,
            h.PolicyRevision,h.PolicyDigest,stale,actions);
    }
    private static async Task<ConflictCaseDetail> DetailAsync(ScopedTransaction tx,ConflictHeader h,CurrentScope scope,bool provenTarget,CancellationToken ct)
    {
        var policy=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        var refs=await ConflictRepository.EvidenceAsync(tx,h,ct);
        var receipts=await ConflictRepository.DecisionsAsync(tx,h.Id,ct);
        var steward=scope.HasRole("Steward") &&
            await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,["Steward"],ct);
        var classification=await VerifyClassificationAsync(tx,h,refs,ct);
        var s=Summary(h,policy,steward,classification is not null && provenTarget,CanRecordMergeCandidate(h,refs,classification));
        var identities=refs.Select(x=>x.NaturalIdentity).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        ConflictEvidence Mask(ConflictEvidenceRow x)=>classification is null?x.View:x.View with
        {IdentityDisplay=x.NaturalIdentity is {Length:>=4} value?"#"+(Array.IndexOf(identities,value)+1)+" / ****"+value[^2..]:null,FieldCode=classification.FieldCode};
        return new(s.Id,s.EntityKind,s.ReasonCode,s.Risk,s.State,s.CaseVersion,s.EvidenceDigest,s.PolicyRevisionId,
            s.PolicyRevision,s.PolicyDigest,s.IsStale,s.AllowedActions,refs.Take(20).Select(Mask).ToArray(),
            receipts.Take(100).ToArray(),receipts.Length>100);
    }
}
