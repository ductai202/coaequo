using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Audit.Infrastructure;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Execution.Infrastructure;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Review.Infrastructure;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;

namespace Coaequo.Modules.Execution.Application;

/// <summary>S02 014 validation stage. No approval, effect, target mutation, work signal or link writer.</summary>
public sealed class BundlePlanService(Store store,ISnapshotReader snapshots,IBundleTargetReader target,
    IEntityLinkReader links,ConflictCaseService conflicts):IBundleValidationReader
{
    private static readonly string[] ReadRoles=["Engineer","Steward","Auditor","Approver","Operator"];

    public async Task<BundlePlanDetail> CreateAsync(CurrentScope scope,BundleCreate input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        if(input is null || input.TargetConnectionId==Guid.Empty || input.PolicyRevisionId==Guid.Empty || input.PolicyRevision<=0 ||
           input.PolicyDigest is not {Length:64} || input.Members is null || input.Members.Length==0 ||
           input.Members.Any(m=>m is null || m.SnapshotId==Guid.Empty || (m.MappingId.HasValue!=m.MappingVersion.HasValue) ||
             m.MappingId==Guid.Empty || m.MappingVersion is <=0) || input.Members.Select(m=>m.SnapshotId).Distinct().Count()!=input.Members.Length)
            throw new ScopeException("bundle_request_invalid",400);
        var tenant=scope.TenantId!.Value;
        string alias;
        await using(var preview=await MutationScopeAsync(scope,ct))
        {
            await CheckCapAsync(preview,input.Members.Select(m=>m.SnapshotId).ToArray(),ct);
            alias=await BundleRepository.AliasAsync(preview,input.TargetConnectionId,ct);
        }
        var cap=await target.GetCapabilityAsync(tenant,alias,ct);
        await using var tx=await MutationScopeAsync(scope,ct);
        if(alias!=await BundleRepository.AliasAsync(tx,input.TargetConnectionId,ct))
            throw new ScopeException("bundle_scope_changed",409);
        var policy=await PolicyAsync(tx,new(input.PolicyRevisionId,input.PolicyRevision,input.PolicyDigest),ct);
        await CheckCapAsync(tx,input.Members.Select(m=>m.SnapshotId).ToArray(),ct);
        var id=Guid.CreateVersion7();
        var members=new List<BundleMember>(input.Members.Length);
        foreach(var m in input.Members)
            members.Add((await MaterialAsync(tx,id,m,policy.Pin,null,ct)).Member);
        if(members.Select(m=>m.DatasetId).Distinct().Count()!=members.Count || !members.Any(m=>m.InputRole=="write_input"))
            throw new ScopeException("bundle_input_invalid",409);
        var ordered=BundleHash.OrderMembers(members);
        var header=new BundleHeader(id,scope.ActorId,DateTime.UtcNow,input.TargetConnectionId,alias,cap.NamespaceId,
            cap.Learner.IdentityContractRevision,cap.Learner.AtomicPreconditions,cap.Learner.SupportsIdempotency,cap.Learner.IdempotencyRetentionSeconds,
            cap.Typed.IdentityContractRevision,cap.Typed.AtomicPreconditions,cap.Typed.AtomicParentPreconditions,cap.Typed.SupportsIdempotency,
            cap.Typed.IdempotencyRetentionSeconds,cap.Typed.WritableEntityKinds.Order(StringComparer.Ordinal).ToArray(),
            policy.Id,policy.Revision,policy.ContentHash,ordered.Length,BundleHash.ManifestHash(ordered),"Draft",1,null,null,null,0,0,0,0,0,0,0);
        await BundleRepository.InsertAsync(tx,header,ordered,ct);
        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"bundle.created",id,null,ct);
        var result=await DetailAsync(tx,await BundleRepository.GetAsync(tx,id,false,ct),scope,ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<BundlePlanDetail> ValidateAsync(CurrentScope scope,Guid id,long expectedVersion,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        if(expectedVersion<=0 || expectedVersion==long.MaxValue)throw new ScopeException("bundle_request_invalid",400);
        BundleHeader h; MemberMaterial[] materials; BusinessPolicyRevision policy;
        HashSet<(Guid SnapshotId,long RowNumber)>? transferredRows;
        var token=Guid.CreateVersion7();
        await using(var claim=await MutationScopeAsync(scope,ct))
        {
            h=await BundleRepository.GetAsync(claim,id,true,ct);
            if(h.Version!=expectedVersion || h.State is not("Draft" or "Validating"))
                throw new ScopeException("bundle_plan_changed",409);
            policy=await PolicyAsync(claim,h.Policy,ct);
            materials=await CurrentMaterialsAsync(claim,h,policy.Pin,ct);
            transferredRows=await BundleRepository.TransferredRowsAsync(claim,h,ct);
            var changed=await claim.Connection.ExecuteAsync(BundleRepository.Sql(claim,"""
                UPDATE execution.migration_plan SET state='Validating',version=version+1,validation_token=@token,
                    validation_actor_id=@actor,updated_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@id AND plan_shape=2 AND version=@expected
                 AND (state='Draft' OR (state='Validating' AND updated_at<clock_timestamp()-interval '2 minutes'))
                """,new{tenant=claim.TenantId,id,expected=expectedVersion,token,actor=scope.ActorId},ct));
            if(changed!=1)throw new ScopeException("bundle_plan_changed",409);
            h=await BundleRepository.GetAsync(claim,id,false,ct);
            await claim.CommitAsync(ct);
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var bounded=deadline.Token;
        try
        {
            var capability=await target.GetCapabilityAsync(scope.TenantId!.Value,h.Alias,bounded);
            if(!h.Matches(capability))throw new ScopeException("bundle_scope_changed",409);
            // Complete bounded pages; no sample/truncated source or evidence query is represented as verified.
            await ReadCompleteRowsAsync(scope,materials,bounded);
            var engine=new BundleValidationEngine(target,links,conflicts);
            var items=await engine.BuildAsync(scope,h,policy,materials,bounded,transferredRows:transferredRows);
            // Re-read capabilities immediately before the final local locks. Not a remote fence.
            if(!h.Matches(await target.GetCapabilityAsync(scope.TenantId.Value,h.Alias,bounded)))
                throw new ScopeException("bundle_scope_changed",409);
            await using var seal=await MutationScopeAsync(scope,bounded);
            await PolicyAsync(seal,h.Policy,bounded);
            var latestMaterials=await CurrentMaterialsAsync(seal,h,h.Policy,bounded);
            if(latestMaterials.Length!=materials.Length)throw new ScopeException("bundle_scope_changed",409);
            foreach(var i in items.Where(i=>i.Resolution is not null).OrderBy(i=>i.Resolution!.CaseId))
                if(!await conflicts.RevalidateResolutionInScopeAsync(seal,i.Resolution!,h.NamespaceId,i.ResolutionRows!,bounded))
                    throw new ScopeException("bundle_scope_changed",409);
            // Validation reads identity ownership/pins, does not reserve any owner or create effects.
            foreach(var i in items.Where(i=>i.State is "Pending" or "Unchanged"))
                if(await OwnerDriftAsync(seal,h,i,bounded))throw new ScopeException("bundle_scope_changed",409);
            var current=await BundleRepository.GetAsync(seal,id,true,bounded);
            if(current.Version!=h.Version || current.State!="Validating" || current.ValidationToken!=token ||
               current.ValidationActorId!=scope.ActorId)throw new ScopeException("bundle_plan_changed",409);
            var members=latestMaterials.Select(x=>x.Member).ToArray();
            var manifest=BundleHash.Plan(seal.TenantId,current,members,items);
            await BundleRepository.WriteValidationAsync(seal,current,members,items,manifest,bounded);
            await AuditWriter.AppendAsync(seal,seal.TenantId,scope.ActorId,"bundle.validated",id,null,bounded);
            var result=await DetailAsync(seal,await BundleRepository.GetAsync(seal,id,false,bounded),scope,bounded);
            await seal.CommitAsync(bounded);
            return result;
        }
        catch
        {
            // The logical seal writes all rows/digest in one transaction; a failed attempt has none to delete.
            // Reset only this token, even after grant/policy revoke; this is not a new admission.
            try
            {
                await using var reset=await store.OpenAsync(scope.TenantId!.Value,CancellationToken.None);
                await reset.Connection.ExecuteAsync(BundleRepository.Sql(reset,"""
                    UPDATE execution.migration_plan SET state='Draft',version=version+1,validation_token=NULL,validation_actor_id=NULL,
                        updated_at=clock_timestamp()
                    WHERE tenant_id=@tenant AND id=@id AND plan_shape=2 AND state='Validating' AND validation_token=@token
                    """,new{tenant=reset.TenantId,id,token},CancellationToken.None));
                await reset.CommitAsync(CancellationToken.None);
            }
            catch(Npgsql.NpgsqlException){ /* expired token can be reclaimed through the bounded CAS; no writes admitted */ }
            throw;
        }
    }
    public async Task<IReadOnlyList<BundlePlanSummary>> ListAsync(CurrentScope scope,Guid? cursor,CancellationToken ct)
    {
        await using var tx=await ReadScopeAsync(scope,ct);
        var rows=await BundleRepository.ListAsync(tx,cursor,ct);
        var list=new List<BundlePlanSummary>(rows.Length);
        foreach(var row in rows)
            list.Add(row.View(await FreshAsync(tx,row,ct),await CanEngineerAsync(tx,scope,ct)));
        return list;
    }
    public async Task<BundlePlanDetail> GetAsync(CurrentScope scope,Guid id,CancellationToken ct)
    {
        BundlePlanDetail detail;
        await using(var tx=await ReadScopeAsync(scope,ct))
            detail=await DetailAsync(tx,await BundleRepository.GetAsync(tx,id,false,ct),scope,ct);
        if(detail.State=="Validated")
        {
            var pin=await VerifyAsync(scope,id,ct);
            if(pin is null || pin.Version!=detail.Version || pin.ContentHash!=detail.ContentHash)
                detail=detail with{IsStale=true,AllowedActions=[]};
        }
        return detail;
    }
    /// <summary>Trusted bounded semantic recomputation. No case creation, receipts, effect, or target mutation.
    /// A valid observation is not a reservation or a durable dispatch proof.</summary>
    public Task<BundleValidationPin?> VerifyAsync(CurrentScope scope,Guid id,CancellationToken ct)=>
        VerifyCoreAsync(scope,id,allowReviewStates:false,ct);
    public Task<BundleValidationPin?> VerifyForApprovalAsync(CurrentScope scope,Guid id,CancellationToken ct)=>
        VerifyCoreAsync(scope,id,allowReviewStates:true,ct);
    private async Task<BundleValidationPin?> VerifyCoreAsync(CurrentScope scope,Guid id,bool allowReviewStates,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var bounded=deadline.Token;
        bool AllowedState(string state)=>allowReviewStates?state is "Validated" or "AwaitingApproval" or "Approved":state=="Validated";
        try
        {
            BundleHeader h; BusinessPolicyRevision policy; MemberMaterial[] materials;
            HashSet<(Guid SnapshotId,long RowNumber)>? transferredRows;
            await using(var initial=await VerificationScopeAsync(scope,bounded))
            {
                h=await BundleRepository.GetAsync(initial,id,false,bounded);
                if(!AllowedState(h.State) || h.ContentHash is not {Length:64} ||
                   h.Alias!=await BundleRepository.AliasAsync(initial,h.TargetConnectionId,bounded))return null;
                policy=await PolicyAsync(initial,h.Policy,bounded);
                materials=await CurrentMaterialsAsync(initial,h,policy.Pin,bounded);
                transferredRows=await BundleRepository.TransferredRowsAsync(initial,h,bounded);
            }
            var tenant=scope.TenantId!.Value;
            if(!h.Matches(await target.GetCapabilityAsync(tenant,h.Alias,bounded)))return null;
            await ReadCompleteRowsAsync(scope,materials,bounded);
            var engine=new BundleValidationEngine(target,links,conflicts);
            var items=await engine.BuildAsync(scope,h,policy,materials,bounded,openCases:false,transferredRows:transferredRows);
            if(!h.Matches(await target.GetCapabilityAsync(tenant,h.Alias,bounded)))return null;
            await using var final=await VerificationScopeAsync(scope,bounded);
            await PolicyAsync(final,h.Policy,bounded);
            var current=await BundleRepository.GetAsync(final,id,false,bounded);
            if(!AllowedState(current.State) || current.Version!=h.Version || current.ContentHash!=h.ContentHash ||
               current.ManifestHash!=h.ManifestHash || current.Policy!=h.Policy ||
               current.Alias!=await BundleRepository.AliasAsync(final,current.TargetConnectionId,bounded))return null;
            var latest=await CurrentMaterialsAsync(final,current,current.Policy,bounded);
            if(!BundleHash.OrderMembers(latest.Select(x=>x.Member)).SequenceEqual(
                BundleHash.OrderMembers(materials.Select(x=>x.Member))))return null;
            // Every observed case generation is re-read under the same local scope locks.
            foreach(var item in items.Where(x=>x.CaseRows is not null).OrderBy(x=>x.CaseId))
            {
                var observation=await conflicts.ObserveForBundleInScopeAsync(final,current.TargetConnectionId,current.NamespaceId,item.CaseRows!,bounded);
                if(observation?.CaseId!=item.CaseId || observation?.CaseVersion!=item.CaseVersion ||
                   (item.Resolution is not null && observation?.Resolution!=item.Resolution))return null;
            }
            foreach(var item in items.Where(x=>x.State is "Pending" or "Unchanged"))
                if(await OwnerDriftAsync(final,current,item,bounded))return null;
            var manifest=BundleHash.Plan(tenant,current,latest.Select(x=>x.Member),items);
            if(!await BundleRepository.VerifyPersistedAsync(final,current,latest.Select(x=>x.Member).ToArray(),items,manifest,bounded))return null;
            return new(tenant,current.NamespaceId,current.Id,current.Version,current.PolicyRevisionId,current.PolicyRevision,
                current.PolicyDigest,current.ManifestHash,current.ContentHash!,BundleHash.Contract);
        }
        catch(ScopeException e) when(e.StatusCode is 400 or 404 or 409 or 429){return null;}
        catch(BundleCapException){return null;}
        catch(TargetUnavailableException){return null;}
        catch(Npgsql.NpgsqlException){return null;}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return null;}
    }
    private async Task ReadCompleteRowsAsync(CurrentScope scope,MemberMaterial[] materials,CancellationToken ct)
    {
        for(var n=0;n<materials.Length;n++)
        {
            var m=materials[n];
            if(!TypedSourceRowIntegrity.TryCreate(m.Snapshot,out var integrity))
                throw new ScopeException("bundle_scope_changed",409);
            var rows=new List<SourceRecordRef>();long after=0;
            for(;;)
            {
                IReadOnlyList<SourceRecordRef> page;
                try{page=await snapshots.ReadPageAsync(new(scope.TenantId!.Value,m.Member.SnapshotId,after),100,ct);}
                catch(Exception e) when(e is InvalidDataException or System.Text.Json.JsonException)
                {throw new ScopeException("bundle_scope_changed",409);}
                if(page.Count==0)break;
                foreach(var row in page)
                {
                    if(!integrity.IsConsistent(row) || row.RowNumber<=after)throw new ScopeException("bundle_scope_changed",409);
                    rows.Add(row);after=row.RowNumber;
                }
                if(rows.Count>m.Member.Accepted)throw new ScopeException("bundle_scope_changed",409);
            }
            if(rows.Count!=m.Member.Accepted)throw new ScopeException("bundle_scope_changed",409);
            materials[n]=m with{Rows=rows.ToArray()};
        }
    }
    public async Task<(BundlePlanDetail Plan,bool Created)> CreateSuccessorAsync(CurrentScope scope,Guid predecessorId,
        BundleSuccessorRequest input,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var reason=input?.Reason?.Trim();
        if(input is null || input.ExpectedPlanVersion<=0 || input.RequestFingerprint is not {Length:64} ||
           !input.RequestFingerprint.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
           input.SelectedItemIds is null || input.SelectedItemIds.Length==0 || input.SelectedItemIds.Length>BundleCapException.MaxRows ||
           input.SelectedItemIds.Any(x=>x==Guid.Empty) || input.SelectedItemIds.Distinct().Count()!=input.SelectedItemIds.Length ||
           input.PolicyRevisionId==Guid.Empty || input.PolicyRevision<=0 || input.PolicyDigest is not {Length:64} ||
           input.Mappings is null || input.Mappings.Length==0 ||
           input.Mappings.Any(m=>m is null || m.SnapshotId==Guid.Empty || m.MappingId==Guid.Empty || m.MappingVersion<=0) ||
           input.Mappings.Select(m=>m.SnapshotId).Distinct().Count()!=input.Mappings.Length ||
           string.IsNullOrEmpty(reason) || reason.Length>256 || reason.Any(char.IsControl))
            throw new ScopeException("successor_request_invalid",400);

        var tenant=scope.TenantId!.Value;
        var requestDigest=BundleRequestIdentity.Successor(tenant,scope.ActorId,predecessorId,input,reason);
        await using(var replayTx=await MutationScopeAsync(scope,ct))
        {
            var replay=await TryReplaySuccessorAsync(replayTx,scope,predecessorId,input,reason,requestDigest,ct);
            if(replay is not null)
            {
                await replayTx.CommitAsync(ct);
                return (replay,false);
            }
        }
        string alias;
        await using(var preview=await ReadScopeAsync(scope,ct))
        {
            var pred=await BundleRepository.GetAsync(preview,predecessorId,false,ct);
            alias=await BundleRepository.AliasAsync(preview,pred.TargetConnectionId,ct);
        }
        var cap=await target.GetCapabilityAsync(tenant,alias,ct);
        await using var tx=await MutationScopeAsync(scope,ct);

        // Recheck while holding the normal transaction admission lock after the target lookup.
        var concurrentReplay=await TryReplaySuccessorAsync(tx,scope,predecessorId,input,reason,requestDigest,ct);
        if(concurrentReplay is not null)
        {
            await tx.CommitAsync(ct);
            return (concurrentReplay,false);
        }

        var policy=await PolicyAsync(tx,new(input.PolicyRevisionId,input.PolicyRevision,input.PolicyDigest),ct);
        var predecessor=await BundleRepository.GetAsync(tx,predecessorId,true,ct);
        if(predecessor.State is not ("Validated" or "AwaitingApproval" or "Approved") ||
           predecessor.Version!=input.ExpectedPlanVersion ||
           predecessor.PolicyRevisionId==policy.Id || policy.Revision<=predecessor.PolicyRevision ||
           alias!=await BundleRepository.AliasAsync(tx,predecessor.TargetConnectionId,ct) ||
           !predecessor.Matches(cap))
            throw new ScopeException("successor_predecessor_invalid",409);

        var predMembers=await BundleRepository.MembersAsync(tx,predecessorId,ct);
        var mappingBySnapshot=input.Mappings.ToDictionary(m=>m.SnapshotId);
        var writeMembers=predMembers.Where(m=>m.InputRole=="write_input").ToArray();
        if(mappingBySnapshot.Count!=writeMembers.Length || writeMembers.Any(m=>!mappingBySnapshot.ContainsKey(m.SnapshotId)))
            throw new ScopeException("successor_mappings_invalid",409);

        var sortedIds=input.SelectedItemIds.OrderBy(x=>x).ToArray();
        var lockedItems=(await tx.Connection.QueryAsync<TransferCandidate>(BundleRepository.Sql(tx,"""
            SELECT i.id AS Id,i.state AS State,i.effect_id AS EffectId,i.sequence AS Sequence,
              i.input_member_id AS MemberId,i.source_snapshot_id AS SnapshotId,i.source_row AS SourceRow,i.entity AS Entity
            FROM execution.migration_item i
            WHERE i.tenant_id=@tenant AND i.plan_id=@predecessorId AND i.plan_shape=2 AND i.id=ANY(@ids)
            ORDER BY i.id FOR UPDATE
            """,new{tenant,predecessorId,ids=sortedIds},ct))).ToArray();
        if(lockedItems.Length!=sortedIds.Length ||
           lockedItems.Any(i=>i.State!="Pending" || i.EffectId is not null || i.Sequence!=0))
            throw new ScopeException("successor_selection_invalid",409);

        var hasPriorEffectOrTransfer=await tx.Connection.ExecuteScalarAsync<bool>(BundleRepository.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM execution.bundle_item_transfer WHERE tenant_id=@tenant AND predecessor_item_id=ANY(@ids))
                OR EXISTS(SELECT 1 FROM execution.target_effect WHERE tenant_id=@tenant AND item_id=ANY(@ids))
            """,new{tenant,ids=sortedIds},ct));
        if(hasPriorEffectOrTransfer)throw new ScopeException("successor_selection_invalid",409);

        var successorId=Guid.CreateVersion7();
        var successorMembers=new List<BundleMember>(predMembers.Length);
        foreach(var pm in predMembers)
        {
            var memberInput=pm.InputRole=="write_input"
                ?new BundleMemberInput(pm.SnapshotId,mappingBySnapshot[pm.SnapshotId].MappingId,mappingBySnapshot[pm.SnapshotId].MappingVersion)
                :new BundleMemberInput(pm.SnapshotId);
            var material=await MaterialAsync(tx,successorId,memberInput,policy.Pin,null,ct);
            if(material.Member.SnapshotHash!=pm.SnapshotHash || material.Member.SnapshotRevision!=pm.SnapshotRevision ||
               material.Member.SchemaDigest!=pm.SchemaDigest)
                throw new ScopeException("successor_source_changed",409);
            successorMembers.Add(material.Member);
        }

        var ordered=BundleHash.OrderMembers(successorMembers);
        var successorHeader=new BundleHeader(successorId,scope.ActorId,DateTime.UtcNow,predecessor.TargetConnectionId,alias,cap.NamespaceId,
            cap.Learner.IdentityContractRevision,cap.Learner.AtomicPreconditions,cap.Learner.SupportsIdempotency,cap.Learner.IdempotencyRetentionSeconds,
            cap.Typed.IdentityContractRevision,cap.Typed.AtomicPreconditions,cap.Typed.AtomicParentPreconditions,cap.Typed.SupportsIdempotency,
            cap.Typed.IdempotencyRetentionSeconds,cap.Typed.WritableEntityKinds.Order(StringComparer.Ordinal).ToArray(),
            policy.Id,policy.Revision,policy.ContentHash,ordered.Length,BundleHash.ManifestHash(ordered),"Draft",1,null,null,null,0,0,0,0,0,0,0,
            null,predecessorId);
        var transferId=Guid.CreateVersion7();
        try
        {
            await BundleRepository.InsertAsync(tx,successorHeader,ordered,ct);
            await tx.Connection.ExecuteAsync(BundleRepository.Sql(tx,"""
                INSERT INTO execution.bundle_plan_transfer(tenant_id,id,predecessor_plan_id,successor_plan_id,plan_shape,
                  request_fingerprint,reason,requested_by,old_policy_revision_id,old_policy_revision,old_policy_digest,
                  new_policy_revision_id,new_policy_revision,new_policy_digest,selected_count,request_payload_digest)
                VALUES(@tenant,@transferId,@predecessorId,@successorId,2,@fp,@reason,@actor,
                  @oldPolicyId,@oldPolicyRev,@oldPolicyDigest,@newPolicyId,@newPolicyRev,@newPolicyDigest,@selectedCount,@requestDigest)
                """,new{tenant,transferId,predecessorId,successorId,fp=input.RequestFingerprint,reason,actor=scope.ActorId,
                    oldPolicyId=predecessor.PolicyRevisionId,oldPolicyRev=predecessor.PolicyRevision,oldPolicyDigest=predecessor.PolicyDigest,
                    newPolicyId=policy.Id,newPolicyRev=policy.Revision,newPolicyDigest=policy.ContentHash,selectedCount=(long)lockedItems.Length,requestDigest},ct));
            foreach(var item in lockedItems)
            {
                await tx.Connection.ExecuteAsync(BundleRepository.Sql(tx,"""
                    INSERT INTO execution.bundle_item_transfer(tenant_id,transfer_id,predecessor_plan_id,predecessor_item_id,
                      successor_plan_id,plan_shape,member_id,source_snapshot_id,source_row,entity)
                    VALUES(@tenant,@transferId,@predecessorId,@itemId,@successorId,2,@memberId,@snapshotId,@row,@entity)
                    """,new{tenant,transferId,predecessorId,itemId=item.Id,successorId,memberId=item.MemberId,snapshotId=item.SnapshotId,row=item.SourceRow,entity=item.Entity},ct));
            }
            var marked=await tx.Connection.ExecuteAsync(BundleRepository.Sql(tx,"""
                UPDATE execution.migration_item SET state='Transferred'
                WHERE tenant_id=@tenant AND plan_id=@predecessorId AND plan_shape=2 AND state='Pending' AND id=ANY(@ids)
                """,new{tenant,predecessorId,ids=sortedIds},ct));
            if(marked!=lockedItems.Length)throw new ScopeException("successor_selection_invalid",409);
        }
        catch(Npgsql.PostgresException ex) when(ex.SqlState is Npgsql.PostgresErrorCodes.UniqueViolation or Npgsql.PostgresErrorCodes.CheckViolation)
        {
            throw new ScopeException("successor_transfer_conflict",409);
        }

        await AuditWriter.AppendAsync(tx,tenant,scope.ActorId,"bundle.successor_created",successorId,reason,ct);
        var detail=await DetailAsync(tx,await BundleRepository.GetAsync(tx,successorId,false,ct),scope,ct);
        await tx.CommitAsync(ct);
        return (detail,true);
    }

    private static async Task<BundlePlanDetail?> TryReplaySuccessorAsync(ScopedTransaction tx,CurrentScope scope,Guid predecessorId,
        BundleSuccessorRequest input,string reason,string requestDigest,CancellationToken ct)
    {
        var tenant=tx.TenantId;
        var existing=await tx.Connection.QuerySingleOrDefaultAsync<ExistingTransfer>(BundleRepository.Sql(tx,"""
            SELECT id AS Id,successor_plan_id AS SuccessorPlanId,new_policy_revision_id AS NewPolicyRevisionId,
              new_policy_revision AS NewPolicyRevision,new_policy_digest AS NewPolicyDigest,reason AS Reason,request_payload_digest AS RequestDigest
            FROM execution.bundle_plan_transfer
            WHERE tenant_id=@tenant AND predecessor_plan_id=@predecessorId AND request_fingerprint=@fp
            """,new{tenant,predecessorId,fp=input.RequestFingerprint},ct));
        if(existing is not null)
        {
            var storedItems=(await tx.Connection.QueryAsync<Guid>(BundleRepository.Sql(tx,"""
                SELECT predecessor_item_id FROM execution.bundle_item_transfer
                WHERE tenant_id=@tenant AND transfer_id=@transferId
                """,new{tenant,transferId=existing.Id},ct))).ToHashSet();
            if(existing.RequestDigest!=requestDigest || existing.NewPolicyRevisionId!=input.PolicyRevisionId || existing.NewPolicyRevision!=input.PolicyRevision ||
               existing.NewPolicyDigest!=input.PolicyDigest || existing.Reason!=reason ||
               !storedItems.SetEquals(input.SelectedItemIds))
                throw new ScopeException("successor_fingerprint_conflict",409);
            var replay=await DetailAsync(tx,await BundleRepository.GetAsync(tx,existing.SuccessorPlanId,false,ct),scope,ct);
            return replay;
        }

        return null;
    }

    private sealed record ExistingTransfer(Guid Id,Guid SuccessorPlanId,Guid NewPolicyRevisionId,long NewPolicyRevision,string NewPolicyDigest,string Reason,string? RequestDigest);
    private sealed record TransferCandidate(Guid Id,string State,Guid? EffectId,long Sequence,Guid MemberId,Guid SnapshotId,long SourceRow,string Entity);

    public async Task<IReadOnlyList<BundleItemView>> ItemsAsync(CurrentScope scope,Guid id,string? kind,string? state,Guid? cursor,CancellationToken ct)
    {
        if(kind is not(null or "learner" or "course" or "enrollment") ||
           state is not(null or "Pending" or "Held" or "Blocked" or "Unchanged" or "Duplicate" or "Transferred"))
            throw new ScopeException("bundle_request_invalid",400);
        await using var tx=await ReadScopeAsync(scope,ct);
        await BundleRepository.GetAsync(tx,id,false,ct);
        return await BundleRepository.ItemsAsync(tx,id,kind,state,cursor,ct);
    }
    public async Task<IReadOnlyList<BundleDependencyView>> DependenciesAsync(CurrentScope scope,Guid id,Guid? cursor,CancellationToken ct)
    {
        await using var tx=await ReadScopeAsync(scope,ct);
        await BundleRepository.GetAsync(tx,id,false,ct);
        return await BundleRepository.DependenciesAsync(tx,id,cursor,ct);
    }
    private static async Task<BundlePlanDetail> DetailAsync(ScopedTransaction tx,BundleHeader h,CurrentScope scope,CancellationToken ct)
    {
        var s=h.View(await FreshAsync(tx,h,ct),await CanEngineerAsync(tx,scope,ct));
        var members=await BundleRepository.MembersAsync(tx,h.Id,ct);
        var impact=h.State is "Validated" or "AwaitingApproval" or "Approved" or "Rejected"?await BundleRepository.ImpactAsync(tx,h.Id,ct):[];
        return new(s.Id,s.PlanShape,s.State,s.Version,s.CreatedBy,s.CreatedAt,s.TargetConnectionId,s.NamespaceId,s.LearnerContract,s.TypedContract,
            s.AtomicParentPreconditions,s.PolicyRevisionId,s.PolicyRevision,s.PolicyDigest,s.ContentHash,s.DigestContract,s.Total,s.Eligible,s.Held,
            s.Blocked,s.Unchanged,s.Duplicate,s.Rejected,s.IsStale,s.AllowedActions,BundleHash.OrderMembers(members).Select(m=>m.View).ToArray(),impact,
            s.ManifestHash,s.ApprovalId,s.ParentPlanId);
    }
    private static async Task<bool> FreshAsync(ScopedTransaction tx,BundleHeader h,CancellationToken ct)=>
        await BusinessPolicyRepository.CurrentAsync(tx,ct) is {IsVerified:true} p && p.Pin==h.Policy &&
        await BundleRepository.InputsCurrentAsync(tx,h.Id,ct);
    private static async Task<bool> CanEngineerAsync(ScopedTransaction tx,CurrentScope scope,CancellationToken ct)=>
        scope.HasRole("Engineer")&&await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,["Engineer"],ct);
    private async Task<ScopedTransaction> ReadScopeAsync(CurrentScope scope,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,ReadRoles);
        var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        try
        {
            if(!await BusinessPolicyRepository.HasCurrentAnyRoleAsync(tx,scope.ActorId,ReadRoles.Where(scope.HasRole).ToArray(),ct))
                throw new ScopeException("scope_denied",403);
            return tx;
        }
        catch{await tx.DisposeAsync();throw;}
    }
    private async Task<ScopedTransaction> MutationScopeAsync(CurrentScope scope,CancellationToken ct)
    {
        ScopeAuthorization.DemandTenant(scope,"Engineer");
        var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        try
        {
            if(!await ConflictRepository.LockActorAsync(tx,scope.ActorId,"Engineer",ct))throw new ScopeException("scope_denied",403);
            await SourcesService.LockAdmissionAsync(tx,ct);
            return tx;
        }
        catch{await tx.DisposeAsync();throw;}
    }
    private async Task<ScopedTransaction> VerificationScopeAsync(CurrentScope scope,CancellationToken ct)
    {
        var tx=await store.OpenAsync(scope.TenantId!.Value,ct);
        try
        {
            if(!await ConflictCaseService.LockBundleReaderAsync(tx,scope,ct))throw new ScopeException("scope_denied",403);
            await SourcesService.LockAdmissionAsync(tx,ct);
            return tx;
        }
        catch{await tx.DisposeAsync();throw;}
    }
    private static async Task<BusinessPolicyRevision> PolicyAsync(ScopedTransaction tx,PolicyRevisionRef expected,CancellationToken ct)
    {
        var current=await BusinessPolicyRepository.CurrentAsync(tx,ct);
        if(current is not {IsVerified:true} || current.Pin!=expected)throw new ScopeException("bundle_scope_changed",409);
        return current;
    }
    private static async Task CheckCapAsync(ScopedTransaction tx,Guid[] snapshots,CancellationToken ct)
    {
        var counts=await BundleRepository.CountInputsAsync(tx,snapshots,ct);
        if(counts.MemberCount!=snapshots.Length)throw new ScopeException("bundle_input_invalid",409);
        if(counts.MemberCount>BundleCapException.MaxMembers||counts.RowCount>BundleCapException.MaxRows||counts.ByteCount>BundleCapException.MaxBytes)
            throw new BundleCapException(counts.MemberCount,counts.RowCount,counts.ByteCount);
    }
    private static async Task<MemberMaterial[]> CurrentMaterialsAsync(ScopedTransaction tx,BundleHeader h,PolicyRevisionRef policy,CancellationToken ct)
    {
        var pinned=await BundleRepository.MembersAsync(tx,h.Id,ct);
        if(pinned.Length!=h.MemberCount||BundleHash.ManifestHash(pinned)!=h.ManifestHash)
            throw new ScopeException("bundle_scope_changed",409);
        await CheckCapAsync(tx,pinned.Select(p=>p.SnapshotId).ToArray(),ct);
        var list=new List<MemberMaterial>();
        foreach(var p in pinned)
        {
            var current=await MaterialAsync(tx,h.Id,new(p.SnapshotId,p.MappingId,p.MappingVersion),policy,p,ct);
            if(current.Member!=p)throw new ScopeException("bundle_scope_changed",409);
            list.Add(current);
        }
        return list.ToArray();
    }
    private static async Task<MemberMaterial> MaterialAsync(ScopedTransaction tx,Guid plan,BundleMemberInput input,
        PolicyRevisionRef policy,BundleMember? expected,CancellationToken ct)
    {
        var snapshot=await SnapshotReader.FindSealedAsync(tx,input.SnapshotId,ct);
        if(snapshot is not {IsTyped:true,SourceConnectionId:not null,SchemaDigest:{Length:64},ParserVersion:1,ProjectionRevision:"typed-csv-v1"} ||
           snapshot.EntityKind is not("learner" or "course" or "enrollment") ||
           !TypedSourceRowIntegrity.TryCreate(snapshot,out _) ||
           !await SnapshotReader.IsCurrentSealedAsync(tx,snapshot.Id,snapshot.Sha256,ct))
            throw new ScopeException(expected is null?"bundle_input_invalid":"bundle_scope_changed",409);
        string role=snapshot.SourceSystem switch
        {"LegacyTms"=>"write_input","LegacyLms"=>"source_evidence","TargetExport"=>"target_evidence",_=>throw new ScopeException("bundle_input_invalid",409)};
        TypedMappingVersion? mapping=null;
        if(role=="write_input")
        {
            if(input.MappingId is not { } id||input.MappingVersion is not { } version)
                throw new ScopeException("bundle_input_invalid",409);
            mapping=await TypedMappingService.FindPublishedInScopeAsync(tx,id,version,ct);
            if(mapping is null||mapping.Policy!=policy||mapping.SnapshotId!=snapshot.Id||mapping.SnapshotHash!=snapshot.Sha256||
               mapping.SnapshotRevision!=snapshot.Version||mapping.SchemaVersion!=snapshot.SchemaVersion||mapping.SchemaDigest!=snapshot.SchemaDigest||
               mapping.ParserVersion!=snapshot.ParserVersion||mapping.ProjectionRevision!=snapshot.ProjectionRevision||
               mapping.SourceConnectionId!=snapshot.SourceConnectionId||mapping.SourceSystem!=snapshot.SourceSystem||mapping.EntityKind!=snapshot.EntityKind)
                throw new ScopeException(expected is null?"bundle_input_invalid":"bundle_scope_changed",409);
        }
        else if(input.MappingId.HasValue||input.MappingVersion.HasValue)throw new ScopeException("bundle_input_invalid",409);
        var member=new BundleMember(BundleHash.MemberId(plan,snapshot.Id),snapshot.Id,snapshot.SourceConnectionId.Value,snapshot.DatasetId,
            snapshot.SourceSystem!,snapshot.EntityKind!,role,snapshot.Sha256,snapshot.Version,snapshot.SchemaVersion,snapshot.SchemaDigest,
            snapshot.ParserVersion,snapshot.ProjectionRevision,mapping?.Id,mapping?.Version,mapping?.Hash,snapshot.AcceptedRows,snapshot.RejectedRows,
            await BundleRepository.ContentBytesAsync(tx,snapshot.Id,ct));
        return new(member,snapshot,mapping,[]);
    }
    private static Task<bool> OwnerDriftAsync(ScopedTransaction tx,BundleHeader h,LogicalBundleItem i,CancellationToken ct)=>
        tx.Connection.ExecuteScalarAsync<bool>(BundleRepository.Sql(tx,"""
            SELECT EXISTS(SELECT 1 FROM execution.target_identity_owner o WHERE o.tenant_id=@tenant AND o.namespace_id=@ns
                AND o.entity=@entity AND o.identity=@identity AND o.active_effect_id IS NOT NULL)
            OR EXISTS(SELECT 1 FROM execution.source_identity_pin p WHERE p.tenant_id=@tenant AND p.namespace_id=@ns
                AND p.entity=@entity AND p.source_connection_id=@source AND p.source_external_id=@external AND p.identity<>@identity)
            OR EXISTS(SELECT 1 FROM execution.entity_link l WHERE l.tenant_id=@tenant AND l.namespace_id=@ns AND l.entity=@entity
                AND ((l.source_connection_id=@source AND l.source_external_id=@external AND l.identity<>@identity)
                OR (l.identity=@identity AND (l.source_connection_id<>@source OR l.source_external_id<>@external OR @operation='create'))))
            """,new{tenant=tx.TenantId,ns=h.NamespaceId,entity=i.Member.EntityKind,identity=i.Row.NaturalIdentity,
                source=i.Member.SourceConnectionId,external=i.Row.ExternalId,operation=i.Operation},ct));
}
