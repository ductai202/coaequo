
using Coaequo.Modules.Sources.Infrastructure;
using Xunit;

namespace Coaequo.UnitTests.Sources;

public sealed class ProfileClassifierTests
{
    [Theory]
    [InlineData("0012", "Integer")]
    [InlineData("2026-08-04", "IsoDate")]
    [InlineData("04/08/2026", "AmbiguousDate")]
    [InlineData("04/04/2026", "SlashDate")]
    [InlineData("31/02/2026", "Text")]
    [InlineData("31/12/2026", "SlashDate")]
    [InlineData("12/31/2026", "SlashDate")]
    [InlineData("12,54", "Decimal")]
    [InlineData("example@example.invalid", "Email")]
    [InlineData("G1", "Text")]
    public void Classifies_formats_without_guessing_transformations(string value, string expected) =>
        Assert.Equal(expected, ProfileClassifier.Classify(value));
}
