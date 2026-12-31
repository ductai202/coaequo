
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Sources.Contracts;
using Xunit;

namespace Coaequo.UnitTests.Mapping;

public sealed class RuleMappingTests
{
    private readonly RuleMappingSuggestionService _service = new();

    [Fact]
    public void Exact_name_wins_over_alias_and_preserves_text_identity()
    {
        var suggestion = _service.Suggest([new("employeeNumber","Text",0),new("emp_no","Text",1)],"employeeNumber");
        Assert.Equal("Exact", suggestion.Kind);
        Assert.Equal("employeeNumber", suggestion.SourceField);
    }

    [Fact]
    public void Two_aliases_or_incompatible_format_remain_unresolved()
    {
        Assert.Equal("Unresolved", _service.Suggest([new("emp_no","Text",0),new("employee_id","Text",1)],"employeeNumber").Kind);
        Assert.Equal("Unresolved", _service.Suggest([new("hire_date","AmbiguousDate",0)],"hireDate").Kind);
    }

    [Fact]
    public void Known_legacy_alias_uses_deterministic_versioned_policy()
    {
        var suggestion = _service.Suggest([new("st_cd","Integer",0)],"status");
        Assert.Equal("Alias", suggestion.Kind);
        Assert.Equal("mapValue", suggestion.Pipeline.Last().Op);
        var policy = suggestion.Pipeline.Last().Table!;
        Assert.Equal("Active", policy["1"]);
        Assert.Equal("Inactive", policy["2"]);
        Assert.Equal("On leave", policy["3"]);
        Assert.DoesNotContain("9", policy.Keys);
    }
}
