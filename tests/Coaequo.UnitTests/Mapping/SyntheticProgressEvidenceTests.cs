using System.Security.Cryptography;
using System.Text.Json;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Domain;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.UnitTests.Mapping;

public sealed class SyntheticProgressEvidenceTests
{
    [Fact]
    public void Affirmative_fixed_curriculum_produces_scoped_progress_and_exact_proof_not_a_write()
    {
        var request = Request();
        var decision = SyntheticProgressEvidenceValidator.Evaluate(request);
        Assert.Equal("mandatory_progress_complete",decision.Reason);
        var evidence = Assert.IsType<EnrollmentProgressEvidence>(decision.Evidence);
        Assert.True(evidence.Verified);
        Assert.Equal(EnrollmentProgressState.MandatoryCompleted,evidence.State);
        Assert.Equal("LegacyLms",evidence.SourceSystem);
        Assert.Equal(request.Members[0].SourceConnectionId,evidence.SourceConnectionId);
        Assert.Equal(Query(request),evidence.Scope);
        var proof = Assert.IsType<SyntheticProgressProof>(decision.Proof);
        Assert.Equal("synthetic-mandatory-v1",proof.Contract);
        Assert.Equal("000004",proof.LearnerIdentity);
        Assert.Equal(request.CourseIdentity,proof.CourseIdentity);
        Assert.Equal("000042",proof.CourseCode);
        Assert.Equal("02",proof.CourseRevision);
        Assert.Equal("2024-04-03",proof.SessionStartDate);
        Assert.Equal(request.Policy,proof.Policy);
        Assert.Equal(request.EnrollmentRow.Hash,proof.EnrollmentSourceRowHash);
        Assert.Equal(request.Members[0],proof.EvidenceMember);
        Assert.Equal(request.Reads[0].MatchingRows[0].Hash,proof.EvidenceRowHash);
        Assert.Equal(4L,proof.EvidenceSourceVersion);
        Assert.Equal(new[] { new SyntheticModuleEvidence("Intro","Completed",4),new SyntheticModuleEvidence("Assessment","Completed",3) },
            proof.RequiredModules);
        Assert.Equal(proof.Digest,evidence.EvidenceDigest);
        Assert.Matches("^[0-9a-f]{64}$",proof.Digest);
        var matched = new IdentityMatchDecision(IdentityDisposition.CreateCandidate,"fixture",request.EnrollmentSource,
            request.EnrollmentRow.ExternalId,request.EnrollmentRow.RowNumber,request.EnrollmentRow.Hash,
            request.EnrollmentRow.NaturalIdentity,request.Policy,null);
        var domain = new AuthorityVersionDomain(request.EnrollmentSource.TenantId,"LegacyTms",
            request.EnrollmentSource.SourceConnectionId,EntityKind.Enrollment,request.EnrollmentRow.ExternalId!,"synthetic-file-v1");
        var ownership = FieldOwnershipEvaluator.Evaluate(new(matched,request.EnrollmentRow,
            new("enrollmentStatus",SourceValueKind.Value,"Completed",null),null,new(domain,4,true),evidence));
        Assert.Equal(FieldDisposition.UseSource,ownership.Disposition); // still only a candidate, never an approval/dispatch
    }

    [Fact]
    public void Equal_completed_status_alone_and_partial_or_invalid_mandatory_module_states_never_suffice()
    {
        var request = Request();
        foreach (var (key,value) in new (string,string?)[]
        {
            ("progress_contract",null), ("progress_contract","unsupported"),
            ("intro_state","InProgress"), ("assessment_state","InProgress"), ("assessment_state","Unknown"),
            ("intro_version","0"), ("intro_version","-1"), ("assessment_version",null), ("assessment_version","unknown"),
            ("enrollment_status","InProgress"), ("source_version","0")
        })
            AssertHeld(WithRows(request,ChangedRow(request.Reads[0].MatchingRows[0],key,value)));
        AssertHeld(request with { EnrollmentRow = ChangedRow(request.EnrollmentRow,"enrollment_status","InProgress","LegacyTms") });
    }

    [Fact]
    public void Missing_duplicate_or_incomplete_query_reads_never_prove_unique_evidence()
    {
        var request = Request();
        AssertHeld(request with { Members = [], Reads = [] });
        AssertHeld(request with { Reads = [] });
        AssertHeld(WithRows(request));
        var row = request.Reads[0].MatchingRows[0];
        AssertHeld(WithRows(request,row,row with { RowNumber = 3 }));
        AssertHeld(request with { Reads = [request.Reads[0] with { State=LmsEvidenceReadState.Stale }] });
        AssertHeld(request with { Reads = [request.Reads[0] with { State=LmsEvidenceReadState.Unavailable }] });
        var other = AnotherMember(request);
        var withEmpty = request with { Members=[request.Members[0],other.Pin], Reads=[request.Reads[0],other.Read] };
        Assert.NotNull(SyntheticProgressEvidenceValidator.Evaluate(withEmpty).Evidence);
        AssertHeld(withEmpty with { Reads=[request.Reads[0],other.Read with { MatchingRows=[row] }] });
        AssertHeld(withEmpty with { Reads=[request.Reads[0]] });
        AssertHeld(withEmpty with { Members=[request.Members[0],request.Members[0]] });
    }

    [Fact]
    public void Other_revision_or_wrong_parent_or_foreign_scope_never_uses_fixed_curriculum()
    {
        var request = Request();
        var wrongRevision = ChangedRow(request.Reads[0].MatchingRows[0],"course_revision","01");
        AssertHeld(WithRows(request,wrongRevision));
        AssertHeld(Request(revision:"01")); // even matching, complete rev01 is not the fixed curriculum
        AssertHeld(request with { LearnerIdentity = "000005" });
        AssertHeld(request with { CourseIdentity = new string('A',64) });
        AssertHeld(request with { Reads = [request.Reads[0] with { Query=Query(request) with { TenantId=Guid.NewGuid() } }] });
        AssertHeld(request with { Reads = [request.Reads[0] with { Query=Query(request) with { NamespaceId=Guid.NewGuid() } }] });
        AssertHeld(request with { Reads = [request.Reads[0] with { Query=Query(request) with { NaturalIdentity=new string('A',64) } }] });
        AssertHeld(request with { Members = [request.Members[0] with { TenantId=Guid.NewGuid() }] });
        AssertHeld(request with { Members = [request.Members[0] with { NamespaceId=Guid.NewGuid() }] });
        AssertHeld(WithSnapshot(request,request.Reads[0].Snapshot with { SourceSystem="TargetExport" }));
        AssertHeld(WithSnapshot(request,request.Reads[0].Snapshot with { EntityKind="course" }));
    }

    [Fact]
    public void Stale_or_mismatched_snapshot_and_row_provenance_and_policy_fail_closed()
    {
        var request = Request();
        var current = request.Reads[0].Snapshot;
        foreach (var changed in new[]
        {
            current with { Id=Guid.NewGuid() }, current with { DatasetId=Guid.NewGuid() },
            current with { Version=current.Version+1 }, current with { SchemaVersion=current.SchemaVersion+1 },
            current with { Sha256=new string('1',64) }, current with { SchemaDigest=new string('2',64) },
            current with { ParserVersion=99 }, current with { ProjectionRevision="unknown" },
            current with { SourceConnectionId=Guid.NewGuid() }
        })
            AssertHeld(WithSnapshot(request,changed));
        var row = request.Reads[0].MatchingRows[0];
        AssertHeld(WithRows(request,row with { Hash=new string('3',64) }));
        AssertHeld(WithRows(request,row with { SourceVersion=99 }));
        AssertHeld(WithRows(request,row with { ExternalId="old-link" }));
        AssertHeld(WithRows(request,row with { IdentityProblem="unresolved" }));
        AssertHeld(WithRows(request,row with { Fields=ChangedRow(row,"intro_version","9").Fields }));
        AssertHeld(request with { Policy=request.Policy with { Revision=request.Policy.Revision+1 } });
        AssertHeld(request with { CurrentPolicy=request.CurrentPolicy with { TenantId=Guid.NewGuid() } });
        AssertHeld(request with { CurrentPolicy=request.CurrentPolicy with { ContentHash=new string('a',64) } });
    }

    [Fact]
    public void Evidence_digest_is_order_independent_but_binds_versions_and_every_selected_member_and_policy()
    {
        var request = Request();
        var row = request.Reads[0].MatchingRows[0];
        var digest = SyntheticProgressEvidenceValidator.Evaluate(request).Proof!.Digest;
        var reordered = row with { Fields=row.Fields.Reverse().ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal) };
        Assert.Equal(digest,SyntheticProgressEvidenceValidator.Evaluate(WithRows(request,reordered)).Proof!.Digest);
        Assert.NotEqual(digest,SyntheticProgressEvidenceValidator.Evaluate(WithRows(request,ChangedRow(row,"assessment_version","5"))).Proof!.Digest);
        var policy = Policy(request.EnrollmentSource.TenantId,2);
        Assert.NotEqual(digest,SyntheticProgressEvidenceValidator.Evaluate(request with { Policy=policy.Pin,CurrentPolicy=policy }).Proof!.Digest);
        var other = AnotherMember(request);
        var two = request with { Members=[request.Members[0],other.Pin], Reads=[request.Reads[0],other.Read] };
        var twoDigest = SyntheticProgressEvidenceValidator.Evaluate(two).Proof!.Digest;
        Assert.NotEqual(digest,twoDigest);
        Assert.Equal(twoDigest,SyntheticProgressEvidenceValidator.Evaluate(two with
            { Members=two.Members.Reverse().ToArray(),Reads=two.Reads.Reverse().ToArray() }).Proof!.Digest);
    }

    private static SyntheticProgressEvidenceRequest Request(string revision="02")
    {
        var tenant=Guid.Parse("42424242-0000-4000-8000-000000000001");
        var ns=Guid.Parse("42424242-0000-4000-8000-000000000002");
        var tmsConnection=Guid.Parse("42424242-0000-4000-8000-000000000003");
        var lmsConnection=Guid.Parse("42424242-0000-4000-8000-000000000004");
        var memberId=Guid.Parse("42424242-0000-4000-8000-000000000005");
        var datasetId=Guid.Parse("42424242-0000-4000-8000-000000000006");
        var snapshotId=Guid.Parse("42424242-0000-4000-8000-000000000007");
        var policy=Policy(tenant,1);
        var tms=Row("LegacyTms",revision);
        var lms=Row("LegacyLms",revision);
        var scope=new IdentitySourceScope(tenant,ns,EntityKind.Enrollment,tmsConnection,"LegacyTms");
        var query=new TargetIdentityScope(tenant,ns,EntityKind.Enrollment,tms.NaturalIdentity!);
        var schema=lms.Fields.Keys.Select((name,ordinal)=>new SourceField(name,"Text",ordinal)).ToArray();
        var schemaDigest=Hash(schema.Select(x=>x.Name).ToArray());
        var pin=new LmsEvidenceMemberPin(tenant,ns,memberId,lmsConnection,datasetId,snapshotId,new string('b',64),
            1,2,schemaDigest,1,"typed-csv-v1");
        var snapshot=new SealedSnapshot(snapshotId,datasetId,pin.ContentHash,pin.SchemaVersion,pin.SnapshotVersion,schema,1,0)
        {
            SourceConnectionId=lmsConnection,SourceSystem="LegacyLms",EntityKind="enrollment",
            SchemaDigest=schemaDigest,ParserVersion=1,ProjectionRevision="typed-csv-v1"
        };
        var read=new ScopedLmsEvidenceRead(memberId,query,snapshot,LmsEvidenceReadState.CurrentSealedComplete,[lms]);
        var learner=EntityIdentityProjector.Project(new("LegacyTms",EntityKind.Learner),tms.Fields).NaturalIdentity!;
        var course=EntityIdentityProjector.Project(new("LegacyTms",EntityKind.Course),tms.Fields).NaturalIdentity!;
        return new(scope,tms,learner,course,policy.Pin,policy,[pin],[read]);
    }

    private static BusinessPolicyRevision Policy(Guid tenant,long revision) =>
        new(tenant,Guid.Parse("42424242-0000-4000-8000-000000000008"),revision,BusinessPolicyRevision.SyntheticContract,
            100,BusinessPolicyRevision.ComputeDigest(tenant,revision,100),Guid.Parse("42424242-0000-4000-8000-000000000009"),
            "synthetic unit fixture",new DateTime(2026,12,31,0,0,0,DateTimeKind.Utc));

    private static SourceRecordRef Row(string source,string revision)
    {
        var cells=new Dictionary<string,SourceValue>(StringComparer.Ordinal)
        {
            [source=="LegacyTms"?"tms_id":"lms_id"]=SourceValue.FromCell("SHARED-001"),
            ["emp_no"]=SourceValue.FromCell("000004"),["course_code"]=SourceValue.FromCell("000042"),
            ["course_revision"]=SourceValue.FromCell(revision),["session_start_date"]=SourceValue.FromCell("2024-04-03"),
            ["enrollment_status"]=SourceValue.FromCell("Completed"),["source_version"]=SourceValue.FromCell("4")
        };
        if(source=="LegacyLms")
        {
            cells["progress_contract"]=SourceValue.FromCell("synthetic-mandatory-v1");
            cells["intro_state"]=SourceValue.FromCell("Completed");cells["intro_version"]=SourceValue.FromCell("4");
            cells["assessment_state"]=SourceValue.FromCell("Completed");cells["assessment_version"]=SourceValue.FromCell("3");
        }
        return FromCells(source,cells);
    }

    private static SourceRecordRef ChangedRow(SourceRecordRef row,string field,string? value,string source="LegacyLms")
    {
        var cells=row.Fields.ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
        cells[field]=value is null?SourceValue.Missing:SourceValue.FromCell(value);
        return FromCells(source,cells);
    }

    private static SourceRecordRef FromCells(string source,IReadOnlyDictionary<string,SourceValue> cells)
    {
        var projection=EntityIdentityProjector.Project(new(source,EntityKind.Enrollment),cells);
        var sorted=cells.OrderBy(x=>x.Key,StringComparer.Ordinal).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal);
        return new(2,Hash(sorted),cells)
        {
            ExternalId=projection.ExternalId,NaturalIdentity=projection.NaturalIdentity,IdentityProblem=projection.IdentityProblem,
            SourceVersion=long.TryParse(cells["source_version"].Text,out var version)&&version>0?version:null
        };
    }

    private static string Hash<T>(T value)=>Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions(JsonSerializerDefaults.Web))));

    private static TargetIdentityScope Query(SyntheticProgressEvidenceRequest request)=>new(request.EnrollmentSource.TenantId,
        request.EnrollmentSource.NamespaceId,EntityKind.Enrollment,request.EnrollmentRow.NaturalIdentity!);

    private static SyntheticProgressEvidenceRequest WithRows(SyntheticProgressEvidenceRequest request,params SourceRecordRef[] rows) =>
        request with { Reads=[request.Reads[0] with { MatchingRows=rows }] };

    private static SyntheticProgressEvidenceRequest WithSnapshot(SyntheticProgressEvidenceRequest request,SealedSnapshot snapshot) =>
        request with { Reads=[request.Reads[0] with { Snapshot=snapshot }] };

    private static (LmsEvidenceMemberPin Pin,ScopedLmsEvidenceRead Read) AnotherMember(SyntheticProgressEvidenceRequest request)
    {
        var pin=request.Members[0] with { MemberId=Guid.NewGuid(),SourceConnectionId=Guid.NewGuid(),DatasetId=Guid.NewGuid(),
            SnapshotId=Guid.NewGuid(),ContentHash=new string('c',64) };
        var snapshot=request.Reads[0].Snapshot with { Id=pin.SnapshotId,DatasetId=pin.DatasetId,SourceConnectionId=pin.SourceConnectionId,
            Sha256=pin.ContentHash,AcceptedRows=0 };
        return (pin,new(pin.MemberId,Query(request),snapshot,LmsEvidenceReadState.CurrentSealedComplete,[]));
    }

    private static void AssertHeld(SyntheticProgressEvidenceRequest request)
    {
        var result=SyntheticProgressEvidenceValidator.Evaluate(request);
        Assert.Null(result.Evidence);
        Assert.Null(result.Proof);
        Assert.NotEqual("mandatory_progress_complete",result.Reason);
    }
}
