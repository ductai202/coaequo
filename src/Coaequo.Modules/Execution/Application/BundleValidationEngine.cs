using System.Text.Json;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Application;

internal sealed class BundleValidationEngine(IBundleTargetReader target,IEntityLinkReader links,ConflictCaseService conflicts)
{
    private sealed record Located(BundleMember Member,SourceRecordRef Row);
    internal async Task<LogicalBundleItem[]> BuildAsync(CurrentScope scope,BundleHeader h,BusinessPolicyRevision policy,MemberMaterial[] materials,CancellationToken ct,
        bool openCases=true,HashSet<(Guid SnapshotId,long RowNumber)>? transferredRows=null)
    {
        var tenant=scope.TenantId!.Value;
        var items=materials.Where(m=>m.Member.InputRole=="write_input").SelectMany(m=>m.Rows
            .Where(r=>transferredRows is null || transferredRows.Contains((m.Member.SnapshotId,r.RowNumber)))
            .Select(r=>new LogicalBundleItem(m.Member,r,BundleHash.ItemId(h.Id,m.Member.Id,r.RowNumber)))).ToArray();
        var all=materials.SelectMany(m=>m.Rows.Select(r=>new Located(m.Member,r))).ToArray();
        foreach(var i in items)
            if(i.Row.IdentityProblem is not null || i.Row.NaturalIdentity is null || i.Row.ExternalId is null)
                i.Hold(i.Row.IdentityProblem??"natural_identity_invalid");

        // Exact duplicates only collapse within the same declared immutable source member and external identity.
        foreach(var group in items.Where(i=>i.State=="Candidate").GroupBy(i=>(i.Member.Id,i.Row.ExternalId,i.Row.NaturalIdentity,i.Row.Hash)))
        {
            var ordered=group.OrderBy(i=>i.Row.RowNumber).ToArray();
            foreach(var duplicate in ordered.Skip(1))
            {
                duplicate.Hold("duplicate_exact","Duplicate");duplicate.DuplicateOf=ordered[0].Id;
            }
        }
        // Discover scoped external-ID remaps across every valid projected declared row, including
        // rows already held (or exact duplicates). Every involved typed natural identity is held.
        var remapped=all.Where(r=>r.Row.IdentityProblem is null && r.Row.ExternalId is not null && r.Row.NaturalIdentity is not null)
            .GroupBy(r=>(r.Member.SourceConnectionId,r.Member.EntityKind,r.Row.ExternalId))
            .Where(g=>g.Select(r=>r.Row.NaturalIdentity).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .SelectMany(g=>g.Select(r=>(r.Member.EntityKind,r.Row.NaturalIdentity))).ToHashSet();
        foreach(var i in items.Where(i=>i.State!="Duplicate" && remapped.Contains((i.Member.EntityKind,i.Row.NaturalIdentity))))
            i.Hold("source_identity_maps_to_multiple_targets");
        foreach(var group in items.Where(i=>i.State=="Candidate").GroupBy(i=>(i.Member.EntityKind,i.Row.NaturalIdentity)).Where(g=>g.Count()>1))
        {
            var rows=group.Select(i=>new Located(i.Member,i.Row)).ToArray();
            foreach(var i in group) i.Hold("duplicate_content_conflict");
            await OpenCaseAsync(scope,h,group.ToArray(),rows,ct,openCases);
        }
        // Compare source evidence within the declared immutable bundle. A matching external ID alone is not identity.
        foreach(var i in items.Where(i=>i.State=="Candidate"))
        {
            var matching=all.Where(r=>r.Member.InputRole=="source_evidence" && r.Member.EntityKind==i.Member.EntityKind &&
                r.Row.NaturalIdentity==i.Row.NaturalIdentity).ToArray();
            foreach(var r in matching)i.Evidence.Add(new(r.Member,r.Row,"source_comparison"));
            var comparisonField=i.Member.EntityKind switch{"learner"=>"legal_name","course"=>"title","enrollment"=>"enrollment_status",_=>""};
            if(matching.Any(r=>Cell(r.Row,comparisonField) is { } v && Cell(i.Row,comparisonField) is { } own &&
                !StringComparer.OrdinalIgnoreCase.Equals(own,v)))
            {
                i.Hold(i.Member.EntityKind=="learner"?"learner_name_conflict":i.Member.EntityKind=="enrollment"?
                    "mandatory_progress_disagrees_or_unproven":"authority_versions_incomparable_or_not_newer");
                await OpenCaseAsync(scope,h,[i],[new(i.Member,i.Row),..matching],ct,openCases);
            }
        }
        // Export may describe a different canonical identity with the same visible name/login mailbox.
        // It is historical evidence, never an automatically trusted link or an authority to proceed.
        foreach(var i in items.Where(i=>i.State=="Candidate"&&i.Member.EntityKind=="learner").ToArray())
        {
            var similarExport=all.Where(r=>r.Member.InputRole=="target_evidence"&&r.Member.EntityKind=="learner"
                && r.Row.NaturalIdentity is not null && r.Row.NaturalIdentity!=i.Row.NaturalIdentity
                && (EqualCell(i.Row,r.Row,"legal_name")||EqualCell(i.Row,r.Row,"usr_mail"))).ToArray();
            if(similarExport.Length==0)continue;
            i.Hold("target_export_identity_conflict");
            foreach(var e in similarExport)i.Evidence.Add(new(e.Member,e.Row,"target_export_similarity"));
            await OpenCaseAsync(scope,h,[i],[new(i.Member,i.Row),..similarExport],ct,openCases);
        }
        // Enrollment alternate revision changes the canonical key itself. Looking only at equal
        // enrollment hashes would miss the known wrong-parent evidence for the same learner/code/session.
        foreach(var i in items.Where(i=>i.State=="Candidate"&&i.Member.EntityKind=="enrollment").ToArray())
        {
            var alternate=all.Where(r=>r.Member.InputRole=="target_evidence"&&r.Member.EntityKind=="enrollment"
                && r.Row.NaturalIdentity is not null && r.Row.NaturalIdentity!=i.Row.NaturalIdentity
                && EqualCell(i.Row,r.Row,"emp_no")&&EqualCell(i.Row,r.Row,"course_code")&&EqualCell(i.Row,r.Row,"session_start_date")).ToArray();
            if(alternate.Length==0)continue;
            i.Hold("target_export_parent_mismatch");
            foreach(var r in alternate)i.Evidence.Add(new(r.Member,r.Row,"target_export_parent_mismatch"));
        }
        // Distinct learner identities sharing a name or mailbox require evidence and scoped review. Never infer a merged link.
        foreach(var i in items.Where(i=>i.State=="Candidate" && i.Member.EntityKind=="learner").ToArray())
        {
            var similar=all.Where(r=>r.Member.EntityKind=="learner" && r.Member.InputRole!="target_evidence" &&
                r.Row.NaturalIdentity is not null && r.Row.NaturalIdentity!=i.Row.NaturalIdentity &&
                (EqualCell(i.Row,r.Row,"usr_mail")||EqualCell(i.Row,r.Row,"legal_name")))
                .GroupBy(r=>(r.Member.Id,r.Row.NaturalIdentity,r.Row.Hash)).Select(g=>g.OrderBy(x=>x.Row.RowNumber).First()).ToArray();
            if(similar.Length==0)continue;
            var caseRows=new[]{new Located(i.Member,i.Row)}.Concat(similar).ToArray();
            // Only complete, distinctly keyed, verified similarity group can be disposition evidence.
            i.Hold("similarity_requires_review");
            var opened=await OpenCaseAsync(scope,h,[i],caseRows,ct,openCases);
            if(opened is { } pin && caseRows.Select(x=>x.Row.NaturalIdentity).Distinct(StringComparer.Ordinal).Count()==caseRows.Length)
            {i.Resolution=pin;i.ResolutionRows=caseRows.Select(r=>new ConflictRecordKey(r.Member.SnapshotId,r.Row.RowNumber)).ToArray();i.State="Candidate";i.Reason=null;}
        }

        // Evaluate parents first; enrollment proof/graph follows. No owner reservation, target writer or scheduler is used.
        foreach(var i in items.Where(i=>i.State=="Candidate" && i.Member.EntityKind!="enrollment"))
            await MatchAndOwnAsync(scope,h,policy,materials,i,null,ct,openCases);
        var lms=materials.Where(m=>m.Member.InputRole=="source_evidence"&&m.Member.EntityKind=="enrollment").ToArray();
        foreach(var i in items.Where(i=>i.Member.EntityKind=="enrollment" && i.State!="Duplicate"))
        {
            var parentKeys=EntityIdentityProjector.EnrollmentParents(i.Row);
            if(parentKeys is null){if(i.State=="Candidate")i.Hold("natural_identity_invalid");continue;}
            var (learner,course)=parentKeys.Value;
            Dependency Edge(string kind,string identity)
            {
                var candidates=items.Where(p=>p.Member.EntityKind==kind && p.Row.NaturalIdentity==identity && p.State!="Duplicate").ToArray();
                var parent=candidates.Length==1?candidates[0]:null;
                var reason=parent is null?(candidates.Length==0?"parent_missing":"parent_ambiguous"):
                    parent.State=="Pending"?null:parent.State=="Unchanged"?"parent_link_proof_required":"parent_held";
                // No external parent reference fabricated from export or historical link. Such proof remains held
                // until authoritative exact current link and target receipt are available.
                return new(BundleHash.EdgeId(i.Id,kind),i.Id,kind,identity,parent?.Id,parent is null?"Unresolved":"PlannedItem",
                    reason is null?"WaitingForParent":"Blocked",reason);
            }
            i.Dependencies.Add(Edge("learner",learner)); i.Dependencies.Add(Edge("course",course));
            var blocked=i.Dependencies.FirstOrDefault(x=>x.State=="Blocked");
            if(blocked is not null){if(i.State=="Candidate")i.Hold(blocked.ReasonCode!,"Blocked");continue;}
            if(i.State!="Candidate")continue;
            var source=new IdentitySourceScope(tenant,h.NamespaceId,EntityKind.Enrollment,i.Member.SourceConnectionId,i.Member.SourceSystem);
            var pins=lms.Select(m=>new LmsEvidenceMemberPin(tenant,h.NamespaceId,m.Member.Id,m.Member.SourceConnectionId,m.Member.DatasetId,
                m.Member.SnapshotId,m.Member.SnapshotHash,m.Member.SchemaVersion,m.Member.SnapshotRevision,m.Member.SchemaDigest,m.Member.ParserVersion,
                m.Member.ProjectionRevision)).ToArray();
            var query=new TargetIdentityScope(tenant,h.NamespaceId,EntityKind.Enrollment,i.Row.NaturalIdentity!);
            var reads=lms.Select(m=>
            {
                var matched=m.Rows.Where(r=>r.NaturalIdentity==query.NaturalIdentity).ToArray();
                var ids=matched.Select(r=>r.ExternalId).Where(x=>x is not null).ToHashSet(StringComparer.Ordinal);
                // Include reused source external IDs (including another selected member with same scoped connection).
                var scopedIds=lms.Where(x=>x.Member.SourceConnectionId==m.Member.SourceConnectionId)
                    .SelectMany(x=>x.Rows).Where(r=>r.NaturalIdentity==query.NaturalIdentity&&r.ExternalId is not null)
                    .Select(r=>r.ExternalId).ToHashSet(StringComparer.Ordinal);
                ids.UnionWith(scopedIds);
                var observations=m.Rows.Where(r=>r.NaturalIdentity==query.NaturalIdentity || (r.ExternalId is not null&&ids.Contains(r.ExternalId))).ToArray();
                foreach(var r in observations)i.Evidence.Add(new(m.Member,r,"mandatory_progress"));
                return new ScopedLmsEvidenceRead(m.Member.Id,query,m.Snapshot,LmsEvidenceReadState.CurrentSealedComplete,observations);
            }).ToArray();
            var progress=SyntheticProgressEvidenceValidator.Evaluate(new(source,i.Row,learner,course,h.Policy,policy,pins,reads));
            if(progress.Evidence is null || progress.Proof is null){i.Hold(progress.Reason);continue;}
            i.Progress=progress.Proof;
            await MatchAndOwnAsync(scope,h,policy,materials,i,progress.Evidence,ct,openCases);
            if(i.State=="Unchanged")i.Hold("existing_enrollment_relationship_proof_required");
        }
        foreach(var i in items)
        {
            if(i.State=="Candidate")i.Hold("validation_unproven");
            BundleHash.FinishIntent(i);
        }
        return items;
    }

    private async Task<ConflictResolutionPin?> OpenCaseAsync(CurrentScope scope,BundleHeader h,LogicalBundleItem[] items,Located[] rows,CancellationToken ct,bool openCases)
    {
        var exact=rows.Select(r=>new ConflictRecordKey(r.Member.SnapshotId,r.Row.RowNumber)).Distinct().ToArray();
        if(exact.Length is <2 or >20) return null;
        foreach(var i in items)i.CaseRows=exact;
        if(openCases)await conflicts.OpenFromSealedRowsAsync(scope,h.TargetConnectionId,exact,ct);
        var observed=await conflicts.ObserveForBundleAsync(scope,h.TargetConnectionId,h.NamespaceId,exact,ct);
        if(observed is null)return null;
        foreach(var i in items)
        {
            i.CaseId=observed.CaseId;i.CaseVersion=observed.CaseVersion;i.CaseRows=exact;
            foreach(var r in rows)i.Evidence.Add(new(r.Member,r.Row,"conflict"));
        }
        return observed.Resolution;
    }

    private async Task MatchAndOwnAsync(CurrentScope scope,BundleHeader h,BusinessPolicyRevision policy,MemberMaterial[] materials,
        LogicalBundleItem i,EnrollmentProgressEvidence? progress,CancellationToken ct,bool openCases)
    {
        var kind=i.Member.EntityKind;
        var typedKind=kind switch{"learner"=>EntityKind.Learner,"course"=>EntityKind.Course,_=>EntityKind.Enrollment};
        if((kind=="learner"&&(!h.LearnerAtomic||!h.LearnerKeyed)) ||
           (kind!="learner"&&(!h.TypedAtomic||!h.TypedKeyed||!h.TypedKinds.Contains(kind))) ||
           (kind=="enrollment"&&!h.AtomicParentPreconditions))
        {i.Hold("target_capability_unsupported");return;}
        var source=new IdentitySourceScope(scope.TenantId!.Value,h.NamespaceId,typedKind,i.Member.SourceConnectionId,i.Member.SourceSystem);
        var targetScope=new TargetIdentityScope(source.TenantId,h.NamespaceId,typedKind,i.Row.NaturalIdentity!);
        var key=new EntityLinkQuery(h.NamespaceId,typedKind,i.Member.SourceConnectionId,i.Row.ExternalId!,i.Row.NaturalIdentity!);
        var link=await links.FindAsync(scope,key,ct);
        BundleTargetLookup lookup;
        try{lookup=await target.LookupAsync(source.TenantId,h.Alias,h.NamespaceId,kind,i.Row.NaturalIdentity!,ct);}
        catch(TargetUnavailableException) when(openCases){i.Hold("target_readback_unproven");return;}
        if(!openCases && lookup.Proof=="inconclusive")throw new TargetUnavailableException("target_readback_unproven");
        if(lookup.CanonicalNamespaceId!=h.NamespaceId||lookup.EntityKind!=kind||lookup.Identity!=i.Row.NaturalIdentity)
        {i.Hold("target_readback_scope_mismatch");return;}
        if(lookup.Proof=="duplicate"){i.Hold("multiple_canonical_targets");return;}
        var readback=new IdentityTargetReadback(targetScope,lookup.Proof switch
            {"found"=>TargetReadbackState.Present,"absentAtRead"=>TargetReadbackState.Absent,_=>TargetReadbackState.Unavailable},
            lookup.Proof is "found" or "absentAtRead",lookup.Records.Select(r=>new TargetIdentityCandidate(targetScope,r.TargetId,r.TargetVersion,
              TargetText(r,"legalName"),TargetText(r,"loginEmail"))).ToArray());
        var owner=new IdentityOwnerEvidence(targetScope,link.HoldReason=="target_identity_owner_unresolved"?IdentityOwnerState.Unresolved:
            link.HoldReason is null?IdentityOwnerState.Clear:IdentityOwnerState.NotVerified);
        var match=IdentityMatcher.Match(new(source,i.Row,h.Policy,IdentityLinkEvidence.FromLookup(source,key,link),readback,owner));
        if(!match.IsCandidate){i.Hold(link.HoldReason??match.Reason);return;}
        var record=lookup.Records.SingleOrDefault();
        // TargetExport is historical evidence, never proof of a current ID/version. Any selected mismatch holds.
        var exports=materials.Where(m=>m.Member.InputRole=="target_evidence"&&m.Member.EntityKind==kind)
            .SelectMany(m=>m.Rows.Where(r=>r.NaturalIdentity==i.Row.NaturalIdentity).Select(r=>new Located(m.Member,r))).ToArray();
        foreach(var r in exports)i.Evidence.Add(new(r.Member,r.Row,"target_export"));
        if(exports.Length>1 || exports.Any(r=>record is null || r.Row.ExternalId!=record.TargetId)){i.Hold("target_export_mismatch");return;}
        var map=materials.Single(m=>m.Member.Id==i.Member.Id).Mapping!;
        var authority=i.Row.SourceVersion is >0?new AuthorityRevision(new(source.TenantId,source.SourceSystem,
            source.SourceConnectionId,source.EntityKind,i.Row.ExternalId!,"typed-csv-v1"),i.Row.SourceVersion,true):null;
        var creating=match.Disposition==IdentityDisposition.CreateCandidate;
        var anyChange=false;
        foreach(var field in map.Fields)
        {
            var proposed=TransformExecutor.Transform(field,i.Row);
            FieldTargetEvidence? targetField=null;
            if(record is not null)
            {
                var present=record.Fields.TryGetProperty(field.TargetField,out var value);
                // Target CAS and raw numeric sourceVersion do not prove authority lineage in this checkpoint.
                targetField=new(targetScope,record.TargetId,record.TargetVersion,field.TargetField,
                    !present?SourceValueKind.Missing:value.ValueKind==JsonValueKind.Null?SourceValueKind.Null:SourceValueKind.Value,
                    present?Scalar(value):null,null);
                if(exports.Length==1)
                {
                    // Same reviewed typed transform on the observed export accounts for exact status
                    // codes and normalizations; a raw export version is never the target CAS revision.
                    var exported=TransformExecutor.Transform(field,exports[0].Row);
                    if(!exported.Succeeded || exported.Presence!=targetField.Presence || !Equals(exported.Value,targetField.Value))
                    {i.Hold("target_export_mismatch");return;}
                }
            }
            var result=FieldOwnershipEvaluator.Evaluate(new(match,i.Row,proposed,targetField,authority,progress));
            if(result.IsHeld){i.Hold(proposed.Problem??result.Reason);return;}
            if(result.Disposition==FieldDisposition.UseSource){anyChange=true;i.Fields[field.TargetField]=result.CandidateValue;}
            else if(result.Disposition==FieldDisposition.Unchanged && proposed.Succeeded && proposed.Value is not null)
                i.Fields[field.TargetField]=proposed.Value;
            else if(field.Required){i.Hold("required_field_unproven");return;}
        }
        if(i.Row.SourceVersion is not >0){i.Hold("source_version_unproven");return;}
        i.Fields["sourceVersion"]=i.Row.SourceVersion.Value;
        i.Observation=record;i.ExpectedVersion=record?.TargetVersion;
        if(creating&&!anyChange){i.Hold("logical_intent_unproven");return;}
        i.State=creating||anyChange?"Pending":"Unchanged";
        i.Operation=creating?"create":anyChange?"update":"unchanged";
        i.Reason=null;
    }
    private static object? Scalar(JsonElement v)=>v.ValueKind switch
    {JsonValueKind.String=>v.GetString(),JsonValueKind.Number when v.TryGetInt64(out var n)=>n,JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null};
    private static string? TargetText(TargetRecord r,string field)=>r.Fields.TryGetProperty(field,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static string? Cell(SourceRecordRef r,string field)=>r.Field(field) is {Kind:SourceValueKind.Value,Text:{ } text}&&!string.IsNullOrWhiteSpace(text)?text.Trim():null;
    private static bool EqualCell(SourceRecordRef a,SourceRecordRef b,string field)=>Cell(a,field) is { } x&&Cell(b,field) is { } y&&
        StringComparer.OrdinalIgnoreCase.Equals(x,y);
}
