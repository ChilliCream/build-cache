namespace ChilliCream.Build.Cache.Keys;

public class KeyExplainerTests
{
    private static readonly KeyComponents s_baseline = new(
        "src/Lib/Lib.csproj",
        "msbuild 18.11",
        new Dictionary<string, string> { ["CI"] = "true" },
        "properties-1",
        "items-1",
        new Dictionary<string, string> { ["src/Lib/A.cs"] = "a1", ["src/Lib/B.cs"] = "b1" },
        new Dictionary<string, string> { ["src/Core/Core.csproj"] = "core-1" },
        null);

    [Fact]
    public void Explain_Should_ReturnNothing_When_ComponentsAreEqual()
    {
        Assert.Empty(KeyExplainer.Explain(s_baseline, s_baseline with { }));
    }

    [Fact]
    public void Explain_Should_ListFileChanges_When_FilesWereChangedAddedAndRemoved()
    {
        var current = s_baseline with
        {
            Files = new Dictionary<string, string> { ["src/Lib/A.cs"] = "a2", ["src/Lib/C.cs"] = "c1" }
        };

        Assert.Equal(
            ["file changed: src/Lib/A.cs", "file added: src/Lib/C.cs", "file removed: src/Lib/B.cs"],
            KeyExplainer.Explain(s_baseline, current));
    }

    [Fact]
    public void Explain_Should_ListPropertyValues_When_BothSidesRecordedProperties()
    {
        var previous = s_baseline with { Properties = new Dictionary<string, string> { ["Optimize"] = "false", ["Old"] = "x" } };
        var current = s_baseline with
        {
            PropertiesHash = "properties-2",
            Properties = new Dictionary<string, string> { ["Optimize"] = "true", ["New"] = "y" }
        };

        Assert.Equal(
            ["property added: New=y", "property changed: Optimize 'false' -> 'true'", "property removed: Old"],
            KeyExplainer.Explain(previous, current));
    }

    [Fact]
    public void Explain_Should_SuggestExplainMode_When_PropertiesWereNotRecorded()
    {
        var current = s_baseline with { PropertiesHash = "properties-2" };

        var line = Assert.Single(KeyExplainer.Explain(s_baseline, current));
        Assert.Contains("ChilliCreamBuildCacheExplain=true", line);
    }

    [Fact]
    public void Explain_Should_OrderFundamentalChangesFirst_When_SeveralComponentsChanged()
    {
        var current = s_baseline with
        {
            Toolchain = "msbuild 18.12",
            Environment = new Dictionary<string, string>(),
            ItemsHash = "items-2",
            Dependencies = new Dictionary<string, string> { ["src/Core/Core.csproj"] = "core-2" }
        };

        Assert.Equal(
            [
                "toolchain changed (msbuild 18.11 -> msbuild 18.12)",
                "environment variable removed: CI",
                "evaluated items changed",
                "dependency changed: src/Core/Core.csproj"
            ],
            KeyExplainer.Explain(s_baseline, current));
    }

    [Fact]
    public void Summarize_Should_CountTheRest_When_MoreDifferencesThanLimit()
    {
        Assert.Equal("a; b; and 2 more", KeyExplainer.Summarize(["a", "b", "c", "d"], limit: 2));
        Assert.Equal("a; b", KeyExplainer.Summarize(["a", "b"], limit: 2));
        Assert.Equal("no recorded component changed", KeyExplainer.Summarize([], limit: 2));
    }
}
