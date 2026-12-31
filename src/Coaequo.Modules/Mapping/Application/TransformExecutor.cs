
using System.Globalization;
using System.Net.Mail;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Contracts;

namespace Coaequo.Modules.Mapping.Application;

public static class TransformExecutor
{
    public static IReadOnlyList<TransformOutcome> Transform(MappingVersion version, SourceRecordRef row,
        Func<string, string, string?>? verifiedReference = null) =>
        version.Fields.Select(x => Transform(x, row, verifiedReference)).ToArray();

    public static TransformOutcome Transform(FieldMapping field, SourceRecordRef row,
        Func<string, string, string?>? verifiedReference = null)
    {
        var state = SourceValueKind.Missing;
        object? value = null;
        foreach (var step in field.Pipeline)
        {
            switch (step.Op)
            {
                case "copy":
                    // The application validates and then freezes the pipeline before execution.
                    var input = row.Field(step.Source!);
                    state = input.Kind;
                    value = state == SourceValueKind.Value ? input.Text : null;
                    break;
                case "constant":
                    SetText(step.Value!);
                    break;
                case "defaultIfMissing":
                    if (state == SourceValueKind.Missing)
                        SetText(step.Value!);
                    break;
                case "concat":
                    var inputs = step.Sources!.Select(row.Field).ToArray();
                    var unavailable = inputs.FirstOrDefault(x => x.Kind != SourceValueKind.Value);
                    if (unavailable is not null)
                        return Fail(unavailable.Kind, "concat_value_unavailable");
                    SetText(string.Join(step.Separator, inputs.Select(x => x.Text)));
                    if (((string)value!).Length > TransformationValidator.MaxOutputCharacters)
                        return Fail(state, "mapping_value_too_large");
                    break;
                case "trim":
                case "normalizeCase":
                case "normalizeEmail":
                case "parseDate":
                case "parseNumber":
                case "mapValue":
                case "split":
                case "lookupReference":
                    if (state != SourceValueKind.Value)
                        break;
                    if (value is not string text)
                        return Fail(state, "field_type_mismatch");
                    string? issue = Apply(step, text);
                    if (issue is not null)
                        return Fail(state, issue);
                    break;
                default:
                    return Fail(state, "unsupported_operation");
            }
        }
        if (state != SourceValueKind.Value && field.Required)
            return Fail(state, "required_value_unavailable");
        if (value is string result && result.Length > TransformationValidator.MaxOutputCharacters)
            return Fail(state, "mapping_value_too_large");
        return new(field.TargetField, state, value, null);

        TransformOutcome Fail(SourceValueKind presence, string code) => new(field.TargetField, presence, null, code);
        void SetText(string text)
        {
            state = text.Length == 0 ? SourceValueKind.Empty : SourceValueKind.Value;
            value = state == SourceValueKind.Value ? text : null;
        }

        string? Apply(PipelineStep step, string text)
        {
            switch (step.Op)
            {
                case "trim":
                    SetText(text.Trim());
                    break;
                case "normalizeCase":
                    SetText(step.Mode == "upper" ? text.ToUpperInvariant() : text.ToLowerInvariant());
                    break;
                case "normalizeEmail":
                    var trimmed = text.Trim();
                    if (!MailAddress.TryCreate(trimmed, out var email) || email.Address != trimmed)
                        return "invalid_email";
                    SetText(email.Address.ToLowerInvariant());
                    break;
                case "parseDate":
                    if (!DateOnly.TryParseExact(text, step.Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                        return "invalid_date";
                    value = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
                case "parseNumber":
                    var culture = CultureInfo.GetCultureInfo(step.Culture!);
                    if (step.Mode == "integer")
                    {
                        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, culture, out var integer))
                            return "invalid_number";
                        value = integer;
                    }
                    else
                    {
                        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, culture, out var number))
                            return "invalid_number";
                        value = number;
                    }
                    break;
                case "mapValue":
                    string? mapped = step.Table!.FirstOrDefault(x => string.Equals(x.Key, text, StringComparison.Ordinal)).Value;
                    if (mapped is null)
                        return "unmapped_value";
                    SetText(mapped);
                    break;
                case "split":
                    var pieces = text.Split(step.Separator!, StringSplitOptions.None);
                    if (step.Index!.Value >= pieces.Length)
                        return "split_member_unavailable";
                    SetText(pieces[step.Index.Value]);
                    break;
                case "lookupReference":
                    var reference = verifiedReference?.Invoke(step.Entity!, text);
                    if (string.IsNullOrEmpty(reference))
                        return "blocked_reference";
                    SetText(reference);
                    break;
            }
            return null;
        }
    }
}

public static class TransformationValidator
{
    public const int MaxOutputCharacters = 4_096;
    public static readonly IReadOnlyList<string> SupportedOperations = Array.AsReadOnly(new[]
    {
        "copy", "trim", "normalizeCase", "normalizeEmail", "parseDate", "parseNumber", "mapValue",
        "concat", "split", "constant", "defaultIfMissing", "lookupReference"
    });
    private static readonly HashSet<string> Dates = new(StringComparer.Ordinal) { "yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy", "yyyyMMdd" };
    private static readonly HashSet<string> Cultures = new(StringComparer.Ordinal) { "", "en-US", "vi-VN", "fr-FR", "de-DE" };

    [Flags]
    private enum Arg { None = 0, Source = 1, Sources = 2, Value = 4, Format = 8, Culture = 16, Table = 32, Separator = 64, Index = 128, Entity = 256, Mode = 512 }

    public static string? Validate(FieldMapping field, IReadOnlyList<SourceField> schema)
    {
        if (field.Pipeline is not { Count: >= 1 and <= 12 })
            return "invalid_pipeline_length";
        string? type = null;
        foreach (var step in field.Pipeline)
        {
            if (step is null)
                return "invalid_pipeline_step";
            var args = (step.Source is null ? Arg.None : Arg.Source) |
                (step.Sources is null ? Arg.None : Arg.Sources) |
                (step.Value is null ? Arg.None : Arg.Value) |
                (step.Format is null ? Arg.None : Arg.Format) |
                (step.Culture is null ? Arg.None : Arg.Culture) |
                (step.Table is null ? Arg.None : Arg.Table) |
                (step.Separator is null ? Arg.None : Arg.Separator) |
                (step.Index is null ? Arg.None : Arg.Index) |
                (step.Entity is null ? Arg.None : Arg.Entity) |
                (step.Mode is null ? Arg.None : Arg.Mode);
            var expected = step.Op switch
            {
                "copy" => Arg.Source,
                "constant" or "defaultIfMissing" => Arg.Value,
                "trim" or "normalizeEmail" => Arg.None,
                "normalizeCase" => Arg.Mode,
                "parseDate" => Arg.Format,
                "parseNumber" => Arg.Culture | Arg.Mode,
                "mapValue" => Arg.Table,
                "concat" => Arg.Sources | Arg.Separator,
                "split" => Arg.Separator | Arg.Index,
                "lookupReference" => Arg.Entity,
                _ => (Arg)(-1)
            };
            if ((int)expected == -1)
                return "unsupported_operation";
            if (expected != args)
                return "invalid_operation_parameters";
            if (step.Op is "copy" or "constant" or "concat")
            {
                if (type is not null)
                    return "unexpected_input_operation";
            }
            else if (type != "Text")
                return "field_type_mismatch";

            if (step.Op == "copy" && !HasSource(step.Source))
                return "unknown_source_field";
            if (step.Op == "concat" && (step.Sources is not { Count: >= 2 and <= 8 } || !step.Sources.All(HasSource)))
                return "unknown_source_field";
            if (step.Value is { Length: > MaxOutputCharacters } || step.Value?.Contains('\0', StringComparison.Ordinal) == true)
                return "mapping_value_too_large";
            if (step.Separator is { Length: > 32 } || step.Op == "split" && (step.Separator is "" || step.Index is < 0 or > 100))
                return "invalid_operation_parameters";
            if (step.Op == "normalizeCase" && step.Mode is not ("upper" or "lower"))
                return "invalid_operation_parameters";
            if (step.Op == "parseDate" && !Dates.Contains(step.Format!))
                return "date_format_required";
            if (step.Op == "parseNumber" && (!Cultures.Contains(step.Culture!) || step.Mode is not ("integer" or "decimal")))
                return "number_culture_required";
            if (step.Op == "mapValue" && (step.Table is not { Count: >= 1 and <= 128 } ||
                step.Table.Any(pair => string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value) ||
                    pair.Key.Length > 128 || pair.Value.Length > 512)))
                return "invalid_value_table";
            if (step.Op == "lookupReference" && step.Entity is not ("learner" or "course" or "enrollment"))
                return "invalid_reference_entity";

            type = step.Op switch
            {
                "parseDate" => "Date",
                "parseNumber" => step.Mode == "integer" ? "Integer" : "Decimal",
                _ => "Text"
            };
        }
        return string.Equals(type, field.DataType, StringComparison.Ordinal) ? null : "field_type_mismatch";

        bool HasSource(string? name) => name is not null && schema.Any(x => string.Equals(x.Name, name, StringComparison.Ordinal));
    }
}
