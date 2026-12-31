
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Sources.Contracts;
using Xunit;

namespace Coaequo.UnitTests.Mapping;

public sealed class TransformationContractTests
{
    private static readonly SourceField[] Schema = [new("col", "Text", 0), new("second", "Text", 1)];
    private static SourceRecordRef Row(string raw, string? other = null) => new(1, "fixture",
        new Dictionary<string, SourceValue>
        {
            ["col"] = SourceValue.FromCell(raw),
            ["second"] = other is null ? SourceValue.Missing : SourceValue.FromCell(other)
        });

    [Fact]
    public void Rule_does_not_strip_leading_zero_from_employee()
    {
        var field = new FieldMapping("employeeNumber", "Text", true, [new("copy", Source: "col"), new("trim")]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal("0012", TransformExecutor.Transform(field, Row(" 0012 ")).Value);
    }

    [Fact]
    public void Date_has_pinned_format_and_refuses_ambiguous_autodetection()
    {
        var field = new FieldMapping("hireDate", "Date", false, [new("copy", Source: "col"), new("parseDate", Format: "dd/MM/yyyy")]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal("2026-08-04", TransformExecutor.Transform(field, Row("04/08/2026")).Value);
        Assert.Equal("invalid_date", TransformExecutor.Transform(field, Row("31/02/2026")).Problem);
        Assert.NotNull(TransformationValidator.Validate(field with { Pipeline = [new("copy", Source: "col"), new("parseDate")] }, Schema));
    }

    [Fact]
    public void Number_has_pinned_culture_and_explicit_version_integer()
    {
        var field = new FieldMapping("sourceVersion", "Integer", true, [new("copy", Source: "col"), new("parseNumber", Culture: "en-US", Mode: "integer")]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal(42L, TransformExecutor.Transform(field, Row("42")).Value);
        Assert.Equal("invalid_number", TransformExecutor.Transform(field, Row("42.5")).Problem);
    }

    [Fact]
    public void Unknown_code_is_held_and_not_guessed()
    {
        var field = new FieldMapping("status", "Text", true,
            [new("copy", Source: "col"), new("mapValue", Table: new Dictionary<string, string> { ["1"] = "Active" })]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal("unmapped_value", TransformExecutor.Transform(field, Row("9")).Problem);
    }

    [Fact]
    public void Missing_default_does_not_turn_null_or_empty_into_a_clear()
    {
        var field = new FieldMapping("optional", "Text", false,
            [new("copy", Source: "second"), new("defaultIfMissing", Value: "x")]);
        Assert.Equal("x", TransformExecutor.Transform(field, Row("ignored")).Value);
        Assert.Equal(SourceValueKind.Null, TransformExecutor.Transform(field, Row("ignored", @"\N")).Presence);
        Assert.Equal(SourceValueKind.Empty, TransformExecutor.Transform(field, Row("ignored", "")).Presence);
    }

    [Fact]
    public void References_only_resolve_through_verified_link()
    {
        var field = new FieldMapping("ref", "Text", true, [new("copy", Source: "col"), new("lookupReference", Entity: "learner")]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal("blocked_reference", TransformExecutor.Transform(field, Row("legacy001")).Problem);
        Assert.Equal("id004", TransformExecutor.Transform(field, Row("legacy001"), (_, id) => id == "legacy001" ? "id004" : null).Value);
    }

    [Fact]
    public void Typed_pipeline_composes_allowlisted_operations_only()
    {
        var field = new FieldMapping("example", "Text", true, [new("concat", Sources: ["col","second"], Separator: "."),
            new("normalizeEmail"), new("split", Separator: "@", Index: 0), new("normalizeCase", Mode: "upper")]);
        Assert.Null(TransformationValidator.Validate(field, Schema));
        Assert.Equal("A.B", TransformExecutor.Transform(field, Row("a", "b@example.invalid")).Value);
        Assert.Equal("unsupported_operation", TransformationValidator.Validate(field with { Pipeline = [new("sql", Value: "expression")] }, Schema));
        Assert.Equal("field_type_mismatch", TransformationValidator.Validate(field with { Pipeline = [new("constant", Value: "9")], DataType = "Integer" }, Schema));
    }
}
