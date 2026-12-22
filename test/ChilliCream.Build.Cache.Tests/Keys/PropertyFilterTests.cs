namespace ChilliCream.Build.Cache.Keys;

public class PropertyFilterTests
{
    private static readonly Dictionary<string, string> s_environment = new()
    {
        ["PWD"] = "/home/user/repo",
        ["Foo"] = "from-environment"
    };

    [Theory]
    [InlineData("SolutionDir")]
    [InlineData("CurrentSolutionConfigurationContents")]
    [InlineData("IsGraphBuild")]
    [InlineData("NuGetInteractive")]
    [InlineData("MSBuildStartupDirectory")]
    [InlineData("solutiondir")]
    [InlineData("UseSharedCompilation")]
    [InlineData("UseRazorBuildServer")]
    [InlineData("SharedCompilationId")]
    public void Includes_Should_ReturnFalse_When_PropertyIsBuiltInIgnored(string name)
    {
        var filter = new PropertyFilter([], s_environment);

        Assert.False(filter.Includes(name, "any"));
    }

    [Fact]
    public void Includes_Should_ReturnFalse_When_PropertyIsPluginSetting()
    {
        var filter = new PropertyFilter([], s_environment);

        Assert.False(filter.Includes("ChilliCreamBuildCacheMode", "Verify"));
    }

    [Fact]
    public void Includes_Should_ReturnFalse_When_PropertyIsAdditionallyIgnoredIgnoringCase()
    {
        var filter = new PropertyFilter(["BuildTimestamp"], s_environment);

        Assert.False(filter.Includes("buildtimestamp", "2026"));
    }

    [Fact]
    public void Includes_Should_ReturnFalse_When_PropertyCameFromEnvironment()
    {
        var filter = new PropertyFilter([], s_environment);

        Assert.False(filter.Includes("PWD", "/home/user/repo"));
        Assert.False(filter.Includes("FOO", "from-environment"));
    }

    [Fact]
    public void Includes_Should_ReturnTrue_When_ProjectOverridesEnvironmentValue()
    {
        var filter = new PropertyFilter([], s_environment);

        Assert.True(filter.Includes("Foo", "set-by-project"));
    }

    [Fact]
    public void Includes_Should_ReturnTrue_When_PropertyIsOrdinary()
    {
        var filter = new PropertyFilter([], s_environment);

        Assert.True(filter.Includes("TargetFramework", "net10.0"));
        Assert.True(filter.Includes("Configuration", "Debug"));
    }
}
