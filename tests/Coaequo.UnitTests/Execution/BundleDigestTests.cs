using System.Text;
using Coaequo.Modules.Execution.Domain;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Execution;

public sealed class BundleDigestTests
{
    private static Guid Id(int n)=>Guid.Parse($"10000000-0000-0000-0000-{n:x12}");
    [Fact]
    public void Canonical_logical_intent_and_plan_match_independent_golden_utf8_hashes()
    {
        // Golden vectors generated from hand-written fixed JSON in independent PowerShell SHA256,
        // not BundleHash's serializer. Exact property order/nulls/leading zeros are part of the versioned contract.
        var member=new BundleMember(Id(7),Id(8),Id(9),Id(10),"LegacyTms","learner","write_input",new string('a',64),3,1,
            new string('b',64),1,"typed-csv-v1",Id(11),5,new string('c',64),1,0,100);
        var manifestHash=BundleHash.ManifestHash([member]);
        Assert.Equal("102f16b4939c4390cc7135db4e2a6c47fefdd5c5714e3884cd693d1f7b00e3ba",manifestHash);
        var header=new BundleHeader(Id(2),Id(4),DateTime.UnixEpoch,Id(3),"primary",Id(5),"sim-learner-v1",true,true,86400,
            "sim-typed-v2",true,true,true,86400,new[]{"course","enrollment"},Id(6),1,new string('d',64),1,manifestHash,
            "Validating",2,Guid.Empty,Id(4),null,0,0,0,0,0,0,0);
        var row=new SourceRecordRef(2,new string('e',64),new Dictionary<string,SourceValue>())
        {ExternalId="L4",NaturalIdentity="000004",SourceVersion=4};
        var item=new LogicalBundleItem(member,row,Id(12)){State="Pending",Operation="create"};
        item.Fields["status"]="Active";item.Fields["legalName"]="Synthetic";item.Fields["employeeNumber"]="000004";item.Fields["sourceVersion"]=4L;
        BundleHash.FinishIntent(item);
        Assert.Equal("876a147b1286875d3e283d0a64b1b87bad442a1a3a02fe29fff4b67192ea4298",item.LogicalDigest);
        const string logical="""{"contract":"coaequo-logical-intent-v1","entityKind":"learner","identity":"000004","operation":"create","expectedVersion":null,"sourceVersion":4,"fields":{"employeeNumber":"000004","legalName":"Synthetic","sourceVersion":4,"status":"Active"},"targetObservation":null,"parents":[],"progress":null,"resolution":null}""";
        Assert.Equal(logical,Encoding.UTF8.GetString(item.LogicalBytes!));
        var hash=BundleHash.Digest(BundleHash.Plan(Id(1),header,[member],[item]));
        Assert.Equal("ac690f9df9234f28ba44b23ad4280e07b1de8601e73ad3c5579e124905a1fe3b",hash);
        Assert.NotEqual(hash,BundleHash.Digest(BundleHash.Plan(Id(1),header with{PolicyRevision=2},[member],[item])));
        Assert.NotEqual(hash,BundleHash.Digest(BundleHash.Plan(Id(1),header with{AtomicParentPreconditions=false},[member],[item])));
        Assert.NotEqual(hash,BundleHash.Digest(BundleHash.Plan(Id(1),header,[member with{MappingHash=new string('f',64)}],[item])));
        item.ExpectedVersion=7;BundleHash.FinishIntent(item);
        Assert.NotEqual(hash,BundleHash.Digest(BundleHash.Plan(Id(1),header,[member],[item])));
        var other=member with{Id=Guid.NewGuid(),SnapshotId=Guid.NewGuid(),SourceConnectionId=Guid.NewGuid(),DatasetId=Guid.NewGuid()};
        var otherItem=new LogicalBundleItem(other,row,Guid.NewGuid());otherItem.Hold("missing_parent","Blocked");
        var h2=header with{MemberCount=2,ManifestHash=BundleHash.ManifestHash([member,other])};
        Assert.Equal(BundleHash.Digest(BundleHash.Plan(Id(1),h2,[member,other],[item,otherItem])),
            BundleHash.Digest(BundleHash.Plan(Id(1),h2,[other,member],[otherItem,item])));
    }

    [Fact]
    public void Legacy_v1_nonempty_graph_exact_hash_is_frozen_before_new_existing_link_contract()
    {
        // Independently specified JSON vectors and SHA256 (PowerShell); preserve v1 even after adding v2.
        BundleMember MakeMember(int a,int b,int c,int d,string kind,int map)=>new(Id(a),Id(b),Id(c),Id(d),"LegacyTms",kind,"write_input",
            new string('a',64),3,1,new string('b',64),1,"typed-csv-v1",Id(map),5,new string('c',64),1,0,100);
        var learner=MakeMember(7,8,9,10,"learner",11);
        var course=MakeMember(13,14,15,16,"course",17);
        var enrollment=MakeMember(18,19,20,21,"enrollment",22);
        BundleMember[] members=[learner,course,enrollment];
        var manifest=BundleHash.ManifestHash(members);
        Assert.Equal("278a4f83e1f6f7ce6abb483cba6c195ea42fb99411fddc1cb556e6dc08b92aec",manifest);
        var header=new BundleHeader(Id(2),Id(4),DateTime.UnixEpoch,Id(3),"primary",Id(5),"sim-learner-v1",true,true,86400,
            "sim-typed-v2",true,true,true,86400,new[]{"course","enrollment"},Id(6),1,new string('d',64),3,manifest,
            "Validating",2,Guid.Empty,Id(4),null,0,0,0,0,0,0,0);
        LogicalBundleItem Item(BundleMember member,int itemId,string external,string identity)=>new(member,
            new SourceRecordRef(2,new string('e',64),new Dictionary<string,SourceValue>()){ExternalId=external,NaturalIdentity=identity,SourceVersion=4},
            Id(itemId)){State="Pending",Operation="create"};
        var learnerItem=Item(learner,23,"L4","000004");
        learnerItem.Fields["status"]="Active";learnerItem.Fields["legalName"]="Synthetic";
        learnerItem.Fields["employeeNumber"]="000004";learnerItem.Fields["sourceVersion"]=4L;
        var courseItem=Item(course,24,"C4",new string('A',64));
        courseItem.Fields["courseCode"]="C01";courseItem.Fields["courseRevision"]="02";courseItem.Fields["sourceVersion"]=4L;courseItem.Fields["title"]="Synthetic";
        var child=Item(enrollment,25,"E4",new string('B',64));
        child.Fields["enrollmentStatus"]="Active";child.Fields["sessionStartDate"]="2026-12-31";child.Fields["sourceVersion"]=4L;
        child.Dependencies.Add(new(Id(26),Id(25),"learner","000004",Id(23),"PlannedItem","WaitingForParent",null));
        child.Dependencies.Add(new(Id(27),Id(25),"course",new string('A',64),Id(24),"PlannedItem","WaitingForParent",null));
        foreach(var item in new[]{learnerItem,courseItem,child})BundleHash.FinishIntent(item);
        Assert.Equal("876a147b1286875d3e283d0a64b1b87bad442a1a3a02fe29fff4b67192ea4298",learnerItem.LogicalDigest);
        Assert.Equal("e563f011dc1ed0fa8f62d261130acdb99af4d25b1ec2425eac21cd1dbb17a1e1",courseItem.LogicalDigest);
        Assert.Equal("4a0c9176f3d7f7d5b713a8ac5bae8f5971499be79f4b524ecde0f4ca41b36740",child.LogicalDigest);
        const string expected="""{"contract":"coaequo-logical-intent-v1","entityKind":"enrollment","identity":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB","operation":"create","expectedVersion":null,"sourceVersion":4,"fields":{"enrollmentStatus":"Active","sessionStartDate":"2026-12-31","sourceVersion":4},"targetObservation":null,"parents":[{"id":"10000000-0000-0000-0000-00000000001b","childItemId":"10000000-0000-0000-0000-000000000019","parentKind":"course","parentIdentity":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","parentItemId":"10000000-0000-0000-0000-000000000018","referenceType":"PlannedItem","state":"WaitingForParent","reasonCode":null},{"id":"10000000-0000-0000-0000-00000000001a","childItemId":"10000000-0000-0000-0000-000000000019","parentKind":"learner","parentIdentity":"000004","parentItemId":"10000000-0000-0000-0000-000000000017","referenceType":"PlannedItem","state":"WaitingForParent","reasonCode":null}],"progress":null,"resolution":null}""";
        Assert.Equal(expected,Encoding.UTF8.GetString(child.LogicalBytes!));
        var hash=BundleHash.Digest(BundleHash.Plan(Id(1),header,members,[learnerItem,courseItem,child]));
        Assert.Equal("3b1c9566bb38dfa99e906c02f4ab207bef49656630b4d3713afab3e25e9fa5ad",hash);
        child.Dependencies.Reverse();
        BundleHash.FinishIntent(child);
        Assert.Equal(expected,Encoding.UTF8.GetString(child.LogicalBytes!));
        Assert.Equal(hash,BundleHash.Digest(BundleHash.Plan(Id(1),header,[enrollment,course,learner],[child,courseItem,learnerItem])));
    }
}
