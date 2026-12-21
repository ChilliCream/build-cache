using ChilliCream.Build.Cache.Storage;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache;

public class WorkTreePathsTests
{
    private const string WindowsOnly = "Windows path forms.";
    private const string Root = @"C:\w\main";

    [Fact]
    public void Normalize_Should_ReplaceRoot_When_ValueUsesBackslashes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal(@"{worktree}\src\Lib\obj\", WorkTreePaths.Normalize(@"C:\w\main\src\Lib\obj\", Root));
    }

    [Fact]
    public void Normalize_Should_ReplaceRoot_When_CasingDiffers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal(@"{worktree}\src", WorkTreePaths.Normalize(@"c:\W\MAIN\src", Root));
    }

    [Fact]
    public void Normalize_Should_ReplaceRoot_When_JsonEscaped()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal(
            @"""{worktree}\\src\\Lib\\Lib.csproj""",
            WorkTreePaths.Normalize(@"""C:\\w\\main\\src\\Lib\\Lib.csproj""", Root));
    }

    [Fact]
    public void Normalize_Should_ReplaceRoot_When_ValueUsesForwardSlashes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal("{worktree}/src", WorkTreePaths.Normalize("C:/w/main/src", Root));
        Assert.Equal("{worktree}/artifacts", WorkTreePaths.Normalize(@"C:\w\main/artifacts", Root));
    }

    [Fact]
    public void Normalize_Should_ReturnMarker_When_ValueEqualsRootInOtherCase()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal("{worktree}", WorkTreePaths.Normalize(@"c:\w\Main", Root));
    }

    [Fact]
    public void Normalize_Should_ProduceSameValue_When_OnlyWorktreeRootDiffers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);

        Assert.Equal(
            WorkTreePaths.Normalize(@"C:\w\main\src\Lib\bin\Debug\net10.0\Lib.dll", @"C:\w\main"),
            WorkTreePaths.Normalize(@"C:\w\wt1\src\Lib\bin\Debug\net10.0\Lib.dll", @"C:\w\wt1"));
    }

    [Fact]
    public void Normalize_Should_KeepSiblingPath_When_ItOnlySharesRootPrefix()
    {
        var root = OperatingSystem.IsWindows() ? Root : "/w/main";
        var sibling = OperatingSystem.IsWindows() ? @"C:\w\main-other\x" : "/w/main-other/x";

        Assert.Equal(sibling, WorkTreePaths.Normalize(sibling, root));
    }

    [Fact]
    public void Rebase_Should_RelocateBackslashItemSpecs_When_EntryCameFromOtherWorktree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);
        using var storeRoot = new TestDirectory();
        var store = new CacheStore(new StoreLayout(storeRoot.Path, storeRoot.Path));
        var metadata = new Dictionary<string, string> { ["OriginalItemSpec"] = @"c:\W\Main\src\Lib\Lib.csproj" };
        var entry = new CacheEntry(
            CacheEntry.CurrentSchema,
            "key",
            "node",
            "src/Lib/Lib.csproj",
            ["Build"],
            DateTime.UtcNow,
            [],
            [new StoredTargetResult("Build", true, [new StoredItem(@"c:\W\Main\src\Lib\bin\Debug\net10.0\Lib.dll", metadata)])])
        {
            WorkTreeRoot = Root
        };

        var rebased = WorkTreePaths.Rebase(entry, @"C:\W\WT1", store, resultsOnly: true);

        var item = Assert.Single(Assert.Single(rebased.TargetResults).Items);
        Assert.Equal(@"C:\W\WT1\src\Lib\bin\Debug\net10.0\Lib.dll", item.Spec);
        Assert.Equal(@"C:\W\WT1\src\Lib\Lib.csproj", item.Metadata["OriginalItemSpec"]);
    }
}
