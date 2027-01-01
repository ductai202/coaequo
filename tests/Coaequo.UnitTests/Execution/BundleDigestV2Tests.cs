using System.Text;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Execution;

public sealed class BundleDigestV2Tests
{
    private static Guid Id(int n)=>Guid.Parse($"10000000-0000-0000-0000-{n:x12}");
    private static (BundleHeader Header,BundleMember[] Members,LogicalBundleItem Course,LogicalBundleItem Child,ExistingLinkPin Pin) Fixture()
    {
        BundleMember Member(int a,int b,int c,int d,string kind,int map)=>new(Id(a),Id(b),Id(c),Id(d),"LegacyTms",kind,"write_input",
            new string('a',64),3,1,new string('b',64),1,"typed-csv-v1",Id(map),5,new string('c',64),1,0,100);
        var course=Member(13,14,15,16,"course",17);
        var enrollment=Member(18,19,20,21,"enrollment",22);
        BundleMember[] members=[course,enrollment];
        var header=new BundleHeader(Id(2),Id(4),DateTime.UnixEpoch,Id(3),"primary",Id(5),"sim-learner-v1",true,true,86400,
            "sim-typed-v2",true,true,true,86400,new[]{"course","enrollment"},Id(6),1,new string('d',64),2,BundleHash.ManifestHash(members),
            "Validating",2,Guid.Empty,Id(4),null,0,0,0,0,0,0,0);
        LogicalBundleItem Item(BundleMember member,int n,string external,string identity)=>new(member,
            new SourceRecordRef(2,new string('e',64),new Dictionary<string,SourceValue>()){ExternalId=external,NaturalIdentity=identity,SourceVersion=4},
            Id(n)){State="Pending",Operation="create"};
        var c=Item(course,24,"C4",new string('A',64));
        c.Fields["courseCode"]="C01";c.Fields["courseRevision"]="02";c.Fields["sourceVersion"]=4L;c.Fields["title"]="Synthetic";
        var child=Item(enrollment,25,"E4",new string('B',64));
        child.Fields["enrollmentStatus"]="Active";child.Fields["sessionStartDate"]="2026-12-31";child.Fields["sourceVersion"]=4L;
        child.Dependencies.Add(new(Id(26),Id(25),"learner","000004",null,"ExistingLink","VerifiedReference",null));
        child.Dependencies.Add(new(Id(27),Id(25),"course",new string('A',64),Id(24),"PlannedItem","WaitingForParent",null));
        var pin=new ExistingLinkPin(Id(1),Id(5),"learner","000004",Id(9),"L4",Id(30),Id(23),"42",5,new string('f',64),new string('a',64));
        return (header,members,c,child,pin);
    }

    private static Dictionary<Guid,ExistingLinkPin> Pins(ExistingLinkPin pin)=>new(){[Id(26)]=pin};

    [Fact]
    public void Mixed_reference_graph_matches_independent_v2_golden_and_preserves_v1_state()
    {
        var (h,m,c,child,pin)=Fixture();
        const string expected="""{"contract":"coaequo-logical-intent-v2","entityKind":"enrollment","identity":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","operation":"create","expectedVersion":null,"sourceVersion":4,"fields":{"enrollmentStatus":"Active","sessionStartDate":"2026-12-31","sourceVersion":4},"targetObservation":null,"parents":[{"id":"10000000-0000-0000-0000-00000000001b","childItemId":"10000000-0000-0000-0000-000000000019","parentKind":"course","parentIdentity":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","parentItemId":"10000000-0000-0000-0000-000000000018","referenceType":"PlannedItem","state":"WaitingForParent","reasonCode":null,"existingLink":null},{"id":"10000000-0000-0000-0000-00000000001a","childItemId":"10000000-0000-0000-0000-000000000019","parentKind":"learner","parentIdentity":"000004","parentItemId":null,"referenceType":"ExistingLink","state":"VerifiedReference","reasonCode":null,"existingLink":{"tenantId":"10000000-0000-0000-0000-000000000001","namespaceId":"10000000-0000-0000-0000-000000000005","parentKind":"learner","parentIdentity":"000004","sourceConnectionId":"10000000-0000-0000-0000-000000000009","sourceExternalId":"L4","parentPlanId":"10000000-0000-0000-0000-00000000001e","parentItemId":"10000000-0000-0000-0000-000000000017","targetId":"42","targetVersion":5,"provenanceDigest":"ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff","readbackDigest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}],"progress":null,"resolution":null}""";
        var bytes=BundleHashV2.Intent(Id(1),h,child,Pins(pin));
        Assert.NotNull(bytes);
        Assert.Equal(expected,Encoding.UTF8.GetString(bytes!));
        Assert.Equal("8b49c4bc9b7f3e7d62e8abe921ed31465992223332c06e82ba0ac94a61134519",BundleHash.Digest(bytes!));
        var hash=BundleHash.Digest(BundleHashV2.Plan(Id(1),h,m,[c,child],Pins(pin)));
        Assert.Equal("76e01d048c067f10c116e5316c81a0e3249c528c86a28ee041583b8487bed496",hash);
        child.Dependencies.Reverse();Array.Reverse(m);
        Assert.Equal(hash,BundleHash.Digest(BundleHashV2.Plan(Id(1),h,m,[child,c],Pins(pin))));
        Assert.Null(child.LogicalBytes);Assert.Null(child.LogicalDigest);
    }

    [Fact]
    public void Every_independent_reference_fact_is_bound_into_intent_and_plan_digest()
    {
        var (h,m,c,child,p)=Fixture();
        string Intent(ExistingLinkPin pin)=>BundleHash.Digest(BundleHashV2.Intent(Id(1),h,child,Pins(pin))!);
        string Plan(ExistingLinkPin pin)=>BundleHash.Digest(BundleHashV2.Plan(Id(1),h,m,[c,child],Pins(pin)));
        foreach(var changed in new[]{p with{SourceConnectionId=Id(91)},p with{SourceExternalId="L5"},p with{ParentPlanId=Id(92)},
            p with{ParentItemId=Id(93)},p with{TargetId="43"},p with{TargetVersion=6},p with{ProvenanceDigest=new string('b',64)},p with{ReadbackDigest=new string('c',64)}})
        {
            Assert.NotEqual(Intent(p),Intent(changed));Assert.NotEqual(Plan(p),Plan(changed));
        }
    }

    [Fact]
    public void Malformed_mismatched_missing_extra_and_ambiguous_references_do_not_serialize()
    {
        var (h,m,c,child,p)=Fixture();
        foreach(var invalid in new[]{p with{TenantId=Id(99)},p with{NamespaceId=Id(99)},p with{ParentKind="course"},p with{ParentIdentity="000005"},
            p with{SourceConnectionId=Guid.Empty},p with{SourceExternalId="bad/ID"},p with{ParentPlanId=Guid.Empty},p with{ParentItemId=Id(25)},
            p with{ParentItemId=Id(24)},p with{TargetId="042"},p with{TargetVersion=0},p with{ProvenanceDigest="bad"},p with{ReadbackDigest=new string('X',64)}})
            Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h,m,[c,child],Pins(invalid)));
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h,m,[c,child],new Dictionary<Guid,ExistingLinkPin>()));
        var extra=Pins(p);extra.Add(Id(99),p);
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h,m,[c,child],extra));
        child.Dependencies.Add(child.Dependencies[0] with{Id=Id(98)});
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h,m,[c,child],Pins(p)));
    }

    [Fact]
    public void Duplicate_snapshot_is_rejected_even_if_manifest_hash_matches()
    {
        var (h,m,c,child,p)=Fixture();
        var duplicate=m[0] with{Id=Id(99)};
        BundleMember[] duplicated=[..m,duplicate];
        var dupHeader=h with{MemberCount=3,ManifestHash=BundleHash.ManifestHash(duplicated)};
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),dupHeader,duplicated,[c,child],Pins(p)));
    }

    [Fact]
    public void Empty_header_scope_is_rejected_even_without_items()
    {
        var (h,m,_,_,_)=Fixture();
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Guid.Empty,h,m,[],new Dictionary<Guid,ExistingLinkPin>()));
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h with{Id=Guid.Empty},m,[],new Dictionary<Guid,ExistingLinkPin>()));
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h with{NamespaceId=Guid.Empty},m,[],new Dictionary<Guid,ExistingLinkPin>()));
    }

    [Fact]
    public void Eligible_enrollment_with_unsupported_parent_capability_is_not_serialized()
    {
        var (h,m,c,child,p)=Fixture();
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Plan(Id(1),h with{AtomicParentPreconditions=false},m,[c,child],Pins(p)));
        Assert.Throws<ArgumentException>(()=>BundleHashV2.Intent(Id(1),h with{AtomicParentPreconditions=false},child,Pins(p)));
    }
}
