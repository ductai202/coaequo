using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Execution.Domain;

internal sealed record BundleHeader(Guid Id,Guid CreatedBy,DateTime CreatedAt,Guid TargetConnectionId,string Alias,Guid NamespaceId,
 string LearnerContract,bool LearnerAtomic,bool LearnerKeyed,int LearnerRetention,string TypedContract,bool TypedAtomic,
 bool AtomicParentPreconditions,bool TypedKeyed,int TypedRetention,Array TypedKindsRaw,
 Guid PolicyRevisionId,long PolicyRevision,string PolicyDigest,int MemberCount,string ManifestHash,string State,long Version,
 Guid? ValidationToken,Guid? ValidationActorId,string? ContentHash,long Total,long Eligible,long Held,long Blocked,long Unchanged,long Duplicate,long Rejected,
 Guid? ApprovalId=null,Guid? ParentPlanId=null)
{
    internal string[] TypedKinds=>TypedKindsRaw is string[] values && values.Length<=2 && values.All(x=>x is "course" or "enrollment") &&
        values.Distinct(StringComparer.Ordinal).Count()==values.Length?values:throw new ScopeException("bundle_scope_changed",409);
    internal PolicyRevisionRef Policy=>new(PolicyRevisionId,PolicyRevision,PolicyDigest);
    internal bool Matches(BundleTargetCapability cap)=>cap.NamespaceId==NamespaceId && cap.Learner.IdentityContractRevision==LearnerContract
        && cap.Learner.AtomicPreconditions==LearnerAtomic && cap.Learner.SupportsIdempotency==LearnerKeyed
        && cap.Learner.IdempotencyRetentionSeconds==LearnerRetention && cap.Typed.IdentityContractRevision==TypedContract
        && cap.Typed.AtomicPreconditions==TypedAtomic && cap.Typed.AtomicParentPreconditions==AtomicParentPreconditions
        && cap.Typed.SupportsIdempotency==TypedKeyed && cap.Typed.IdempotencyRetentionSeconds==TypedRetention
        && cap.Typed.WritableEntityKinds.Order(StringComparer.Ordinal).SequenceEqual(TypedKinds.Order(StringComparer.Ordinal));
    internal BundlePlanSummary View(bool fresh,bool engineer)=>new(Id,2,State,Version,CreatedBy,CreatedAt,TargetConnectionId,NamespaceId,
       LearnerContract,TypedContract,AtomicParentPreconditions,PolicyRevisionId,PolicyRevision,PolicyDigest,ContentHash,BundleHash.Contract,
       Total,Eligible,Held,Blocked,Unchanged,Duplicate,Rejected,!fresh,
       fresh&&engineer&&State=="Draft"?["validate"]:
       fresh&&engineer&&State=="Validated"&&Eligible>0&&ApprovalId is null?["approval-requests"]:[],
       ManifestHash,ApprovalId,ParentPlanId);
}
internal sealed record BundleMember(Guid Id,Guid SnapshotId,Guid SourceConnectionId,Guid DatasetId,string SourceSystem,string EntityKind,
 string InputRole,string SnapshotHash,long SnapshotRevision,int SchemaVersion,string SchemaDigest,int ParserVersion,string ProjectionRevision,
 Guid? MappingId,long? MappingVersion,string? MappingHash,long Accepted,long Rejected,long ContentBytes)
{
    internal BundleMemberView View=>new(Id,SnapshotId,SourceConnectionId,DatasetId,SourceSystem,EntityKind,InputRole,SnapshotHash,SnapshotRevision,
       SchemaVersion,SchemaDigest,ParserVersion,ProjectionRevision,MappingId,MappingVersion,MappingHash,Accepted,Rejected);
}
internal sealed record MemberMaterial(BundleMember Member,SealedSnapshot Snapshot,TypedMappingVersion? Mapping,SourceRecordRef[] Rows);
internal sealed record EvidenceRef(BundleMember Member,SourceRecordRef Row,string Purpose);
internal sealed record Dependency(Guid Id,Guid ChildItemId,string ParentKind,string ParentIdentity,Guid? ParentItemId,string ReferenceType,
 string State,string? ReasonCode);
internal sealed class LogicalBundleItem(BundleMember member,SourceRecordRef row,Guid id)
{
    internal BundleMember Member {get;}=member;
    internal SourceRecordRef Row {get;}=row;
    internal Guid Id {get;}=id;
    internal string State {get;set;}="Candidate";
    internal string Operation {get;set;}="none";
    internal string? Reason {get;set;}
    internal Guid? DuplicateOf {get;set;}
    internal long? ExpectedVersion {get;set;}
    internal TargetRecord? Observation {get;set;}
    internal Guid? CaseId {get;set;}
    internal long? CaseVersion {get;set;}
    internal ConflictRecordKey[]? CaseRows {get;set;}
    internal ConflictResolutionPin? Resolution {get;set;}
    internal ConflictRecordKey[]? ResolutionRows {get;set;}
    internal SyntheticProgressProof? Progress {get;set;}
    internal SortedDictionary<string,object?> Fields {get;}=new(StringComparer.Ordinal);
    internal List<Dependency> Dependencies {get;}=[];
    internal List<EvidenceRef> Evidence {get;}=[];
    internal byte[]? LogicalBytes {get;set;}
    internal string? LogicalDigest {get;set;}
    internal void Hold(string reason,string state="Held")
    {
        State=state;Reason=reason;Operation="none";Fields.Clear();ExpectedVersion=null;Observation=null;
    }
}
internal static class BundleHash
{
    internal const string Contract="coaequo-bundle-logical-v1";
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal static byte[] Bytes<T>(T value)=>JsonSerializer.SerializeToUtf8Bytes(value,Json);
    internal static string Digest(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static Guid StableId(string domain,params string[] parts)
    {
        var pre=new StringBuilder(domain).Append('\n');
        foreach(var part in parts) pre.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part);
        var hash=SHA256.HashData(Encoding.UTF8.GetBytes(pre.ToString()));
        hash[6]=(byte)((hash[6]&15)|128);hash[8]=(byte)((hash[8]&63)|128);
        return Guid.ParseExact(Convert.ToHexString(hash.AsSpan(0,16)),"N");
    }
    internal static Guid MemberId(Guid plan,Guid snapshot)=>StableId("coaequo-bundle-member-v1",plan.ToString("D"),snapshot.ToString("D"));
    internal static Guid ItemId(Guid plan,Guid member,long row)=>StableId("coaequo-bundle-item-v1",plan.ToString("D"),member.ToString("D"),row.ToString(CultureInfo.InvariantCulture));
    internal static Guid EdgeId(Guid child,string kind)=>StableId("coaequo-bundle-dependency-v1",child.ToString("D"),kind);
    internal static BundleMember[] OrderMembers(IEnumerable<BundleMember> members)=>members.OrderBy(x=>x.SourceSystem,StringComparer.Ordinal)
        .ThenBy(x=>x.EntityKind,StringComparer.Ordinal).ThenBy(x=>x.SourceConnectionId).ThenBy(x=>x.SnapshotId).ToArray();
    internal static string ManifestHash(IEnumerable<BundleMember> members)=>Digest(Bytes(new{contract="coaequo-bundle-members-v1",members=OrderMembers(members)}));
    internal static void FinishIntent(LogicalBundleItem item)
    {
        if(item.State is not("Pending" or "Unchanged")) return;
        var observed=item.Observation;
        item.LogicalBytes=Bytes(new
        {
            contract="coaequo-logical-intent-v1",entityKind=item.Member.EntityKind,identity=item.Row.NaturalIdentity,
            operation=item.Operation,expectedVersion=item.ExpectedVersion,sourceVersion=item.Row.SourceVersion,
            fields=item.Fields,targetObservation=observed is null?null:new{observed.TargetId,observed.TargetVersion,observed.PayloadDigest},
            parents=item.Dependencies.OrderBy(d=>d.ParentKind,StringComparer.Ordinal).ToArray(),progress=item.Progress,resolution=item.Resolution
        });
        item.LogicalDigest=Digest(item.LogicalBytes);
    }
    internal static byte[] Plan(Guid tenant,BundleHeader h,IEnumerable<BundleMember> members,IEnumerable<LogicalBundleItem> items)=>Bytes(new
    {
        contract=Contract,tenant,planId=h.Id,namespaceId=h.NamespaceId,h.TargetConnectionId,h.Alias,
        learner=new{h.LearnerContract,h.LearnerAtomic,h.LearnerKeyed,h.LearnerRetention},
        typed=new{h.TypedContract,h.TypedAtomic,h.AtomicParentPreconditions,h.TypedKeyed,h.TypedRetention,
            kinds=h.TypedKinds.Order(StringComparer.Ordinal).ToArray()},policy=h.Policy,manifestHash=h.ManifestHash,
        members=OrderMembers(members),
        items=items.OrderBy(i=>i.Member.Id).ThenBy(i=>i.Row.RowNumber).Select(i=>new
        {
            i.Id,memberId=i.Member.Id,sourceRow=i.Row.RowNumber,sourceHash=i.Row.Hash,sourceExternalId=i.Row.ExternalId,
            entityKind=i.Member.EntityKind,identity=i.Row.NaturalIdentity,i.Row.SourceVersion,i.State,i.Operation,i.Reason,i.ExpectedVersion,i.DuplicateOf,
            i.LogicalDigest,i.CaseId,i.CaseVersion,i.Resolution,progressDigest=i.Progress?.Digest,
            parents=i.Dependencies.OrderBy(d=>d.ParentKind,StringComparer.Ordinal).ToArray(),
            evidence=i.Evidence.OrderBy(e=>e.Member.Id).ThenBy(e=>e.Row.RowNumber).ThenBy(e=>e.Purpose,StringComparer.Ordinal)
                .Select(e=>new{memberId=e.Member.Id,e.Member.SnapshotId,row=e.Row.RowNumber,hash=e.Row.Hash,e.Purpose}).ToArray()
        }).ToArray()
    });
}
