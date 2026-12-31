namespace Coaequo.ArchitectureTests;

public sealed class ScaffoldTests
{
    [Fact]
    public void Harness_discovers_tests() => Assert.True(Environment.Version.Major >= 10);
}
