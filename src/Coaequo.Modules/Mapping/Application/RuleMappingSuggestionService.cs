
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Application;

public sealed record LearnerField(string Name, string DataType, bool Required, IReadOnlyList<string> Aliases);

public sealed class RuleMappingSuggestionService : IMappingSuggestionService
{
    public const int PolicyVersion = 3;
    public static IReadOnlyList<LearnerField> LearnerFields { get; } = Array.AsReadOnly(new LearnerField[]
    {
        new("employeeNumber", "Text", true, ["emp_no", "employee_id", "employee_no"]),
        new("legalName", "Text", true, ["legal_name", "full_name"]),
        new("status", "Text", true, ["st_cd", "status_code"]),
        new("hireDate", "Date", false, ["hire_date", "date_hired"]),
        new("sourceVersion", "Integer", true, ["source_version", "source_revision"])
    });

    public MappingCandidate Suggest(IReadOnlyList<SourceField> schema, string targetField)
    {
        var target = LearnerFields.SingleOrDefault(f => f.Name == targetField);
        if (target is null)
            return Unresolved("target_field_not_supported");

        var exact = schema.Where(f => Normalize(f.Name) == Normalize(target.Name)).ToArray();
        var isExact = exact.Length > 0;
        var matches = isExact ? exact
            : schema.Where(f => target.Aliases.Select(Normalize).Contains(Normalize(f.Name), StringComparer.Ordinal)).ToArray();
        if (matches.Length != 1)
            return Unresolved(matches.Length == 0 ? "field_not_found" : "multiple_name_matches");

        var source = matches[0];
        var rawCopy = new PipelineStep("copy", Source: source.Name);
        PipelineStep[]? pipeline = targetField switch
        {
            "employeeNumber" when source.Kind is "Text" or "Integer" => [rawCopy, new("trim")],
            "legalName" when source.Kind == "Text" => [rawCopy, new("trim")],
            "status" when Normalize(source.Name) is "stcd" or "statuscode" =>
                [rawCopy, new("trim"), new("mapValue", Table: new Dictionary<string,string>(StringComparer.Ordinal)
                    { ["1"] = "Active", ["2"] = "Inactive", ["3"] = "On leave" })],
            "status" when source.Kind == "Text" =>
                [rawCopy, new("trim"), new("mapValue", Table: new Dictionary<string,string>(StringComparer.Ordinal)
                    { ["Active"] = "Active", ["Inactive"] = "Inactive", ["On leave"] = "On leave" })],
            "hireDate" when source.Kind == "IsoDate" => [rawCopy, new("trim"), new("parseDate", Format: "yyyy-MM-dd")],
            "sourceVersion" when source.Kind == "Integer" =>
                [rawCopy, new("trim"), new("parseNumber", Culture: "", Mode: "integer")],
            _ => null
        };
        return pipeline is null
            ? Unresolved("type_or_format_requires_review")
            : new(source.Name, isExact ? "Exact" : "Alias",
                isExact ? "matching_name_and_type" : "versioned_alias_rule", pipeline);
    }

    private static MappingCandidate Unresolved(string evidence) => new(null, "Unresolved", evidence, []);
    private static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
