using System.Globalization;

namespace Coaequo.Modules.Execution.Domain;

// Immutable logical evidence fields: provenance/readback digests are supplied by a future verified reader.
// This value and its serialization do not establish currentness, authority, or target existence.
internal sealed record ExistingLinkPin(Guid TenantId,Guid NamespaceId,string ParentKind,string ParentIdentity,
    Guid SourceConnectionId,string SourceExternalId,Guid ParentPlanId,Guid ParentItemId,string TargetId,long TargetVersion,
    string ProvenanceDigest,string ReadbackDigest);

// Explicit new serialization only. V1 keeps its original record and exact byte layout.
// No callers in validation, persistence, approval or execution until the version is pinned end-to-end.
internal static class BundleHashV2
{
    internal const string Contract="coaequo-bundle-logical-v2";
    internal const string IntentContract="coaequo-logical-intent-v2";

    private sealed record ParentEdge(Guid Id,Guid ChildItemId,string ParentKind,string ParentIdentity,Guid? ParentItemId,
        string ReferenceType,string State,string? ReasonCode,ExistingLinkPin? ExistingLink);

    private static ArgumentException Invalid()=>new("Invalid v2 logical parent reference.");

    internal static byte[]? Intent(Guid tenant,BundleHeader header,LogicalBundleItem item,IReadOnlyDictionary<Guid,ExistingLinkPin> pins)
        =>SerializeIntent(item,Edges(tenant,header,item,pins));

    private static byte[]? SerializeIntent(LogicalBundleItem item,ParentEdge[] parents)
    {
        if(item.State is not ("Pending" or "Unchanged"))return null;
        var observed=item.Observation;
        return BundleHash.Bytes(new
        {
            contract=IntentContract,entityKind=item.Member.EntityKind,identity=item.Row.NaturalIdentity,
            operation=item.Operation,expectedVersion=item.ExpectedVersion,sourceVersion=item.Row.SourceVersion,
            fields=item.Fields,targetObservation=observed is null?null:new{observed.TargetId,observed.TargetVersion,observed.PayloadDigest},
            parents,progress=item.Progress,resolution=item.Resolution
        });
    }

    private static ParentEdge[] Edges(Guid tenant,BundleHeader header,LogicalBundleItem item,IReadOnlyDictionary<Guid,ExistingLinkPin> pins)
    {
        if(tenant==Guid.Empty || header.Id==Guid.Empty || header.NamespaceId==Guid.Empty ||
           item.Id==Guid.Empty || item.Dependencies.Count>2 ||
           item.Dependencies.Select(e=>e.Id).Distinct().Count()!=item.Dependencies.Count ||
           item.Dependencies.Select(e=>e.ParentKind).Distinct(StringComparer.Ordinal).Count()!=item.Dependencies.Count ||
           item.Member.EntityKind!="enrollment" && item.Dependencies.Count!=0 ||
           item.Member.EntityKind=="enrollment" && item.State is ("Pending" or "Unchanged") &&
           (item.Dependencies.Count!=2 || !header.AtomicParentPreconditions))
            throw Invalid();

        var edges=item.Dependencies.OrderBy(e=>e.ParentKind,StringComparer.Ordinal).Select(e=>
        {
            if(e.Id==Guid.Empty || e.ChildItemId!=item.Id || !ValidIdentity(e.ParentKind,e.ParentIdentity))throw Invalid();
            var hasPin=pins.TryGetValue(e.Id,out var pin);
            switch(e.ReferenceType)
            {
                case "ExistingLink":
                    if(!hasPin || pin is null || e.ParentItemId is not null || e.State!="VerifiedReference" || e.ReasonCode is not null ||
                       pin.TenantId!=tenant || pin.NamespaceId!=header.NamespaceId || pin.ParentKind!=e.ParentKind ||
                       pin.ParentIdentity!=e.ParentIdentity || pin.SourceConnectionId==Guid.Empty || !ValidToken(pin.SourceExternalId) ||
                       pin.ParentPlanId==Guid.Empty || pin.ParentPlanId==header.Id || pin.ParentItemId==Guid.Empty || pin.ParentItemId==item.Id ||
                       !ValidTargetId(pin.TargetId) || pin.TargetVersion<=0 || !ValidDigest(pin.ProvenanceDigest) || !ValidDigest(pin.ReadbackDigest))
                        throw Invalid();
                    break;
                case "PlannedItem":
                    if(hasPin || e.ParentItemId is not { } parent || parent==Guid.Empty || parent==item.Id ||
                       !(e.State=="WaitingForParent" && e.ReasonCode is null || e.State=="Blocked" && !string.IsNullOrEmpty(e.ReasonCode)))
                        throw Invalid();
                    break;
                case "Unresolved":
                    if(hasPin || e.ParentItemId is not null || e.State!="Blocked" || string.IsNullOrEmpty(e.ReasonCode))
                        throw Invalid();
                    break;
                default:throw Invalid();
            }
            if(item.State is ("Pending" or "Unchanged") && e.State=="Blocked")throw Invalid();
            return new ParentEdge(e.Id,e.ChildItemId,e.ParentKind,e.ParentIdentity,e.ParentItemId,e.ReferenceType,e.State,e.ReasonCode,pin);
        }).ToArray();
        if(pins.Count!=edges.Count(e=>e.ExistingLink is not null))throw Invalid();
        return edges;
    }

    internal static byte[] Plan(Guid tenant,BundleHeader header,IEnumerable<BundleMember> members,IEnumerable<LogicalBundleItem> items,
        IReadOnlyDictionary<Guid,ExistingLinkPin> pins)
    {
        var h=header;
        var orderedMembers=BundleHash.OrderMembers(members);
        var orderedItems=items.OrderBy(i=>i.Member.Id).ThenBy(i=>i.Row.RowNumber).ToArray();
        if(tenant==Guid.Empty || h.Id==Guid.Empty || h.NamespaceId==Guid.Empty ||
           orderedItems.Select(i=>i.Id).Distinct().Count()!=orderedItems.Length ||
           orderedItems.Select(i=>(i.Member.Id,i.Row.RowNumber)).Distinct().Count()!=orderedItems.Length ||
           orderedItems.SelectMany(i=>i.Dependencies).Select(e=>e.Id).Distinct().Count()!=orderedItems.Sum(i=>i.Dependencies.Count) ||
           orderedMembers.Select(m=>m.Id).Distinct().Count()!=orderedMembers.Length ||
           orderedMembers.Select(m=>m.SnapshotId).Distinct().Count()!=orderedMembers.Length ||
           h.MemberCount!=orderedMembers.Length || h.ManifestHash!=BundleHash.ManifestHash(orderedMembers))
            throw Invalid();

        var byId=orderedItems.ToDictionary(i=>i.Id);
        var memberById=orderedMembers.ToDictionary(m=>m.Id);
        var graphs=new Dictionary<Guid,ParentEdge[]>();
        foreach(var item in orderedItems)
        {
            if(!memberById.TryGetValue(item.Member.Id,out var member) || member!=item.Member)throw Invalid();
            var itemPins=item.Dependencies.Where(e=>pins.ContainsKey(e.Id)).ToDictionary(e=>e.Id,e=>pins[e.Id]);
            var edges=Edges(tenant,h,item,itemPins);
            foreach(var e in edges)
            {
                if(e.ExistingLink is { } link && byId.ContainsKey(link.ParentItemId))throw Invalid();
                if(e.ReferenceType=="PlannedItem" &&
                   (!byId.TryGetValue(e.ParentItemId!.Value,out var parent) || parent.Member.EntityKind!=e.ParentKind ||
                    parent.Row.NaturalIdentity!=e.ParentIdentity || e.State=="WaitingForParent" && parent.State!="Pending"))
                    throw Invalid();
            }
            graphs.Add(item.Id,edges);
        }
        if(graphs.Values.Sum(e=>e.Count(p=>p.ExistingLink is not null))!=pins.Count)throw Invalid();

        return BundleHash.Bytes(new
        {
            contract=Contract,tenant,planId=h.Id,namespaceId=h.NamespaceId,h.TargetConnectionId,h.Alias,
            learner=new{h.LearnerContract,h.LearnerAtomic,h.LearnerKeyed,h.LearnerRetention},
            typed=new{h.TypedContract,h.TypedAtomic,h.AtomicParentPreconditions,h.TypedKeyed,h.TypedRetention,
                kinds=h.TypedKinds.Order(StringComparer.Ordinal).ToArray()},policy=h.Policy,manifestHash=h.ManifestHash,
            members=orderedMembers,
            items=orderedItems.Select(i=>
            {
                var parents=graphs[i.Id];
                var bytes=SerializeIntent(i,parents);
                var logicalDigest=bytes is null?null:BundleHash.Digest(bytes);
                return new
                {
                    i.Id,memberId=i.Member.Id,sourceRow=i.Row.RowNumber,sourceHash=i.Row.Hash,sourceExternalId=i.Row.ExternalId,
                    entityKind=i.Member.EntityKind,identity=i.Row.NaturalIdentity,i.Row.SourceVersion,i.State,i.Operation,i.Reason,i.ExpectedVersion,i.DuplicateOf,
                    LogicalDigest=logicalDigest,i.CaseId,i.CaseVersion,i.Resolution,progressDigest=i.Progress?.Digest,
                    parents,evidence=i.Evidence.OrderBy(e=>e.Member.Id).ThenBy(e=>e.Row.RowNumber).ThenBy(e=>e.Purpose,StringComparer.Ordinal)
                        .Select(e=>new{memberId=e.Member.Id,e.Member.SnapshotId,row=e.Row.RowNumber,hash=e.Row.Hash,e.Purpose}).ToArray()
                };
            }).ToArray()
        });
    }

    private static bool ValidIdentity(string kind,string? value)=>kind switch
    {
        "learner"=>ValidToken(value) && value==value!.ToUpperInvariant(),
        "course"=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F'),
        _=>false
    };
    private static bool ValidToken(string? value)=>value is {Length:>=1 and <=128} && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static bool ValidTargetId(string? value)=>long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
        n>0 && n.ToString(CultureInfo.InvariantCulture)==value;
    private static bool ValidDigest(string? value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
