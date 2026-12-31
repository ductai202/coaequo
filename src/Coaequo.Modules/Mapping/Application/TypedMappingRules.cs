using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Application;

/// <summary>Fixed synthetic TMS-owned field contract. A mapping describes transformation, not authority to write.</summary>
internal static class TypedMappingRules
{
    private static readonly JsonSerializerOptions Json=ImportJobHandler.Json;
    internal sealed record Spec(string Field,string Source,string DataType,PipelineStep[] Pipeline,string Manifest)
    {
        internal FieldMapping Mapping=>new(Field,DataType,true,Pipeline);
        internal MappingCandidate Suggest(IReadOnlyList<SourceField> schema)=>schema.Any(x=>x.Name==Source)
            ? new(Source,"Exact","synthetic_tms_authority_rule",Pipeline)
            : new(null,"Unresolved","field_not_found",[]);
    }

    internal static IReadOnlyList<Spec> Fields(string kind)=>kind switch
    {
        "learner"=>[
            new("employeeNumber","emp_no","Text",[new("copy",Source:"emp_no"),new("trim"),new("normalizeCase",Mode:"upper")],"employeeNumber|Text|copy(emp_no)|trim|upper"),
            new("legalName","legal_name","Text",[new("copy",Source:"legal_name"),new("trim")],"legalName|Text|copy(legal_name)|trim"),
            new("status","st_cd","Text",[new("copy",Source:"st_cd"),new("trim"),new("mapValue",Table:new Dictionary<string,string>(StringComparer.Ordinal){["1"]="Active",["2"]="Inactive",["3"]="On leave"})],"status|Text|copy(st_cd)|trim|mapValue(1=Active;2=Inactive;3=On leave)")
        ],
        "course"=>[
            new("courseCode","course_code","Text",[new("copy",Source:"course_code"),new("trim"),new("normalizeCase",Mode:"upper")],"courseCode|Text|copy(course_code)|trim|upper"),
            new("courseRevision","course_revision","Text",[new("copy",Source:"course_revision"),new("trim"),new("normalizeCase",Mode:"upper")],"courseRevision|Text|copy(course_revision)|trim|upper"),
            new("title","title","Text",[new("copy",Source:"title"),new("trim")],"title|Text|copy(title)|trim")
        ],
        "enrollment"=>[
            new("sessionStartDate","session_start_date","Date",[new("copy",Source:"session_start_date"),new("parseDate",Format:"yyyy-MM-dd")],"sessionStartDate|Date|copy(session_start_date)|parseDate(yyyy-MM-dd)"),
            new("enrollmentStatus","enrollment_status","Text",[new("copy",Source:"enrollment_status"),new("trim"),new("mapValue",Table:new Dictionary<string,string>(StringComparer.Ordinal){["Completed"]="Completed",["Enrolled"]="Enrolled",["InProgress"]="InProgress"})],"enrollmentStatus|Text|copy(enrollment_status)|trim|mapValue(Completed=Completed;Enrolled=Enrolled;InProgress=InProgress)")
        ],
        _=>[]
    };

    internal static bool Valid(Spec spec,IReadOnlyList<PipelineStep> pipeline,IReadOnlyList<SourceField> schema)
    {
        if(TransformationValidator.Validate(new(spec.Field,spec.DataType,true,pipeline),schema) is not null) return false;
        return JsonSerializer.Serialize(Canonical(pipeline),Json)==JsonSerializer.Serialize(Canonical(spec.Pipeline),Json);
    }

    internal static PipelineStep[] Canonical(IReadOnlyList<PipelineStep> pipeline)=>pipeline.Select(p=>p.Table is null?p:p with
    {
        Table=p.Table.OrderBy(x=>x.Key,StringComparer.Ordinal).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.Ordinal)
    }).ToArray();

    internal static string Digest(Guid tenant,TypedMappingVersion v)
    {
        static string Num(long n)=>n.ToString(CultureInfo.InvariantCulture);
        var manifest=string.Join('\n',Fields(v.EntityKind).Select(x=>x.Manifest));
        var text=string.Join('\n',new[]{"coaequo-typed-mapping-v2",tenant.ToString("D"),v.Id.ToString("D"),Num(v.Version),
            v.SnapshotId.ToString("D"),v.SnapshotHash,Num(v.SnapshotRevision),Num(v.SchemaVersion),v.SchemaDigest,
            Num(v.ParserVersion),v.ProjectionRevision,v.SourceConnectionId.ToString("D"),v.SourceSystem,v.EntityKind,
            v.Policy.RevisionId.ToString("D"),Num(v.Policy.Revision),v.Policy.Digest,"sealed-positive-source-version-v1",manifest})+"\n";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    internal static bool Verify(TypedMappingVersion v,Guid tenant,SealedSnapshot snapshot)
    {
        var expected=Fields(v.EntityKind);
        return v.SourceSystem=="LegacyTms" && v.Fields.Count==expected.Count && expected.Count>0
            && v.SnapshotId==snapshot.Id && v.SnapshotHash==snapshot.Sha256 && v.SnapshotRevision==snapshot.Version
            && v.SchemaVersion==snapshot.SchemaVersion && v.SchemaDigest==snapshot.SchemaDigest
            && v.ParserVersion==snapshot.ParserVersion && v.ProjectionRevision==snapshot.ProjectionRevision
            && v.SourceConnectionId==snapshot.SourceConnectionId && v.SourceSystem==snapshot.SourceSystem
            && v.EntityKind==snapshot.EntityKind
            && v.Fields.Select((field,index)=>field.TargetField==expected[index].Field
                && field.DataType==expected[index].DataType && field.Required && Valid(expected[index],field.Pipeline,snapshot.Fields)).All(x=>x)
            && v.Hash==Digest(tenant,v);
    }
}
