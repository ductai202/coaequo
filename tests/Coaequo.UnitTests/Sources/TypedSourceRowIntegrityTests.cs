using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Xunit;

namespace Coaequo.UnitTests.Sources;

public sealed class TypedSourceRowIntegrityTests
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static readonly string[] LearnerHeaders=["tms_id","emp_no","legal_name","st_cd","source_version"];

    [Fact]
    public void Canonical_row_rehashes_in_ordinal_key_order_and_rejects_inconsistent_pins()
    {
        var snapshot=Snapshot(LearnerHeaders,"LegacyTms","learner");
        var row=LearnerRow();
        Assert.True(TypedSourceRowIntegrity.TryCreate(snapshot,out var integrity));
        Assert.NotNull(integrity);
        // Stored JSONB/object enumeration order need not be intake order.
        Assert.True(integrity.IsConsistent(row));
        Assert.False(integrity.IsConsistent(row with {Hash=new string('a',64)}));
        Assert.False(integrity.IsConsistent(row with {NaturalIdentity="000099"}));
        Assert.False(integrity.IsConsistent(row with {ExternalId="OTHER"}));
        Assert.False(integrity.IsConsistent(row with {SourceVersion=99}));
        Assert.False(integrity.IsConsistent(row with {IdentityProblem="natural_identity_invalid"}));
        Assert.False(TypedSourceRowIntegrity.TryCreate(snapshot with {SchemaDigest=new string('a',64)},out _));
        Assert.False(TypedSourceRowIntegrity.TryCreate(Snapshot(["tms_id","legal_name","source_version"],"LegacyTms","learner"),out _));
    }

    [Fact]
    public void Missing_schema_key_and_malformed_presence_are_rejected_but_genuine_unresolved_data_remains_accounted()
    {
        Assert.True(TypedSourceRowIntegrity.TryCreate(Snapshot(LearnerHeaders,"LegacyTms","learner"),out var integrity));
        Assert.NotNull(integrity);
        var row=LearnerRow();
        var fields=Copy(row);
        fields.Remove("emp_no");
        Assert.False(integrity.IsConsistent(Rehash(row,fields)));
        fields=Copy(row);
        fields["legal_name"]=new(SourceValueKind.Value,null);
        Assert.False(integrity.IsConsistent(Rehash(row,fields)));
        fields=Copy(row);
        fields["legal_name"]=SourceValue.Missing; // Missing can only be trailing in a positional CSV.
        Assert.False(integrity.IsConsistent(Rehash(row,fields)));
        fields=Copy(row);
        fields["source_version"]=SourceValue.Missing;
        Assert.True(integrity.IsConsistent(Rehash(row with {SourceVersion=null},fields)));
        Assert.False(integrity.IsConsistent(Rehash(row,fields)));
        fields=Copy(row);
        fields["emp_no"]=SourceValue.FromCell("");
        var unresolved=Rehash(row with {NaturalIdentity=null,IdentityProblem="natural_identity_invalid"},fields);
        Assert.True(integrity.IsConsistent(unresolved)); // Genuine invalid identity is a later hold, not a corrupt snapshot.
        Assert.False(integrity.IsConsistent(Rehash(row,fields)));
    }

    [Fact]
    public void Normal_ambiguous_enrollment_date_keeps_the_importer_projection_problem()
    {
        string[] headers=["lms_id","emp_no","course_code","course_revision","session_start_date","enrollment_status","source_version"];
        Assert.True(TypedSourceRowIntegrity.TryCreate(Snapshot(headers,"LegacyLms","enrollment"),out var integrity));
        Assert.NotNull(integrity);
        var fields=new Dictionary<string,SourceValue>(StringComparer.Ordinal)
        {
            ["lms_id"]=SourceValue.FromCell("LMS-001"),["emp_no"]=SourceValue.FromCell("0001"),
            ["course_code"]=SourceValue.FromCell("000042"),["course_revision"]=SourceValue.FromCell("02"),
            ["session_start_date"]=SourceValue.FromCell("03/04/2024"),["enrollment_status"]=SourceValue.FromCell("Completed"),
            ["source_version"]=SourceValue.FromCell("4")
        };
        var row=new SourceRecordRef(2,Hash(fields),fields)
        {ExternalId="LMS-001",SourceVersion=4,NaturalIdentity=null,IdentityProblem="session_date_ambiguous"};
        Assert.True(integrity.IsConsistent(row));
        Assert.False(integrity.IsConsistent(row with {IdentityProblem=null,NaturalIdentity=new string('A',64)}));
    }

    [Fact]
    public void Stored_typed_payload_requires_the_importer_cell_shape()
    {
        var row=LearnerRow();
        var valid=JsonSerializer.Serialize(row.Fields,Json);
        Assert.NotNull(TypedSourceRowIntegrity.ParseStoredPayload(valid));
        Assert.Null(TypedSourceRowIntegrity.ParseStoredPayload("""{"emp_no":{"kind":4}}"""));
        Assert.Null(TypedSourceRowIntegrity.ParseStoredPayload("""{"emp_no":{"kind":4,"text":"0001","extra":"x"}}"""));
        Assert.Null(TypedSourceRowIntegrity.ParseStoredPayload("""{"emp_no":{"kind":4,"text":null}}"""));
        Assert.Null(TypedSourceRowIntegrity.ParseStoredPayload("""{"emp_no":null}"""));
        Assert.Null(TypedSourceRowIntegrity.ParseStoredPayload("""{"emp_no":{"kind":99,"text":"0001"}}"""));
    }

    private static SealedSnapshot Snapshot(string[] names,string system,string entity)=>new(Guid.NewGuid(),Guid.NewGuid(),
        new string('b',64),1,2,names.Select((name,ordinal)=>new SourceField(name,"Text",ordinal)).ToArray(),1,0)
    {
        SourceConnectionId=Guid.NewGuid(),SourceSystem=system,EntityKind=entity,
        ParserVersion=1,ProjectionRevision="typed-csv-v1",
        SchemaDigest=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(names,Json)))
    };
    private static SourceRecordRef LearnerRow()
    {
        var fields=new Dictionary<string,SourceValue>(StringComparer.Ordinal)
        {
            ["source_version"]=SourceValue.FromCell("3"),["legal_name"]=SourceValue.FromCell("Synthetic Á"),
            ["tms_id"]=SourceValue.FromCell("ROW-001"),["emp_no"]=SourceValue.FromCell("0001"),
            ["st_cd"]=SourceValue.FromCell("1")
        };
        return new(2,Hash(fields),fields){ExternalId="ROW-001",NaturalIdentity="0001",SourceVersion=3};
    }
    private static Dictionary<string,SourceValue> Copy(SourceRecordRef row)=>new(row.Fields,StringComparer.Ordinal);
    private static SourceRecordRef Rehash(SourceRecordRef row,Dictionary<string,SourceValue> fields)=>row with {Fields=fields,Hash=Hash(fields)};
    private static string Hash(IReadOnlyDictionary<string,SourceValue> fields)=>Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(fields.OrderBy(x=>x.Key,StringComparer.Ordinal)
            .ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal),Json)));
}
