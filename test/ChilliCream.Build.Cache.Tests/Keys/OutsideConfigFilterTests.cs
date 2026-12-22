using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Keys;

public class OutsideConfigFilterTests
{
    [Fact]
    public void Apply_Should_RemoveProbes_When_FilesOutsideTheCheckoutDoNotExist()
    {
        using var outer = new TestDirectory();
        var inside = Snapshots.Item("GlobalAnalyzerConfigFiles", outer.Combine("wt", "src", ".globalconfig"));

        var items = Apply(
            outer,
            Snapshots.Item("_AllDirectoriesAbove", outer.Path),
            Snapshots.Item("PotentialEditorConfigFiles", outer.Combine(".editorconfig")),
            Snapshots.Item("GlobalAnalyzerConfigFiles", outer.Combine(".globalconfig")),
            inside);

        Assert.Equal([inside], items);
    }

    [Fact]
    public void Apply_Should_KeepGlobalConfig_When_ItExistsOutsideTheCheckout()
    {
        using var outer = new TestDirectory();
        outer.Write("wt/.editorconfig", "root = true\n");
        var config = outer.Write(".globalconfig", "is_global = true\n");
        ItemSnapshot[] expected = [Snapshots.Item("GlobalAnalyzerConfigFiles", config), Snapshots.Item("EditorConfigFiles", config)];

        Assert.Equal(expected, Apply(outer, expected));
    }

    [Theory]
    [InlineData("root = true\n", false)]
    [InlineData("[*.cs]\n", true)]
    [InlineData(null, true)]
    public void Apply_Should_KeepOuterEditorConfig_When_TheCheckoutIsNotARoot(string? checkoutConfig, bool kept)
    {
        using var outer = new TestDirectory();
        if (checkoutConfig is not null)
        {
            outer.Write("wt/.editorconfig", checkoutConfig);
        }

        var config = outer.Write(".editorconfig", "[*.cs]\n");
        ItemSnapshot[] configs = [Snapshots.Item("PotentialEditorConfigFiles", config), Snapshots.Item("EditorConfigFiles", config)];

        Assert.Equal(kept ? configs : [], Apply(outer, configs));
    }

    [Theory]
    [InlineData("Compile")]
    [InlineData("AdditionalFiles")]
    public void Apply_Should_KeepOuterEditorConfig_When_ItCoversASourceOutsideTheCheckout(string itemType)
    {
        using var outer = new TestDirectory();
        outer.Write("wt/.editorconfig", "root = true\n");
        var source = Snapshots.Item(itemType, outer.Combine("shared", "A.cs"));
        var config = Snapshots.Item("EditorConfigFiles", outer.Write(".editorconfig", "[*.cs]\n"));

        Assert.Equal([source, config], Apply(outer, source, config));
    }

    [Fact]
    public void Apply_Should_KeepOuterEditorConfig_When_ItCoversThePackagesFolder()
    {
        using var outer = new TestDirectory();
        outer.Write("wt/.editorconfig", "root = true\n");
        var config = Snapshots.Item("EditorConfigFiles", outer.Write(".editorconfig", "[*.cs]\n"));
        var project = Snapshots.Project(outer.Combine("wt", "src", "Lib.csproj"), [("NuGetPackageRoot", outer.Combine(".packages"))], [config]);

        Assert.Equal([config], new OutsideConfigFilter(outer.Combine("wt")).Apply(project).Items);
    }

    [Theory]
    [InlineData("root = true", true)]
    [InlineData("# comment\n ROOT=True ; comment\n[*]\n", true)]
    [InlineData("root: true\n", true)]
    [InlineData("root = false\n", false)]
    [InlineData("root = true\nroot = false\n", false)]
    [InlineData("[*]\nroot = true\n", false)]
    [InlineData("# root = true\n", false)]
    [InlineData("", false)]
    public void IsEditorConfigRoot_Should_ReadThePreamble(string content, bool expected)
    {
        using var directory = new TestDirectory();

        Assert.Equal(expected, OutsideConfigFilter.IsEditorConfigRoot(directory.Write(".editorconfig", content)));
    }

    [Fact]
    public void RemoveNuGetConfigPaths_Should_KeepEverythingElse()
    {
        const string sources = "\"sources\":{\"https://api.nuget.org/v3/index.json\":{}}";
        var one = OutsideConfigFilter.RemoveNuGetConfigPaths("{\"project\":{\"restore\":{\"configFilePaths\":[\"/a/nuget.config\"]," + sources + "}}}");
        var two = OutsideConfigFilter.RemoveNuGetConfigPaths("{\"project\":{\"restore\":{\"configFilePaths\":[\"/a/nuget.config\",\"/b/nuget.config\"]," + sources + "}}}");

        Assert.Equal(one, two);
        Assert.Equal("{\"project\":{\"restore\":{" + sources + "}}}", one);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"project\":{}}")]
    public void RemoveNuGetConfigPaths_Should_ReturnContent_When_ThereIsNoList(string content)
        => Assert.Equal(content, OutsideConfigFilter.RemoveNuGetConfigPaths(content));

    private static IReadOnlyList<ItemSnapshot> Apply(TestDirectory outer, params ItemSnapshot[] items)
        => new OutsideConfigFilter(outer.Combine("wt")).Apply(Snapshots.Project(outer.Combine("wt", "src", "Lib.csproj"), items: items)).Items;
}
