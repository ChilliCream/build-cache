using System.Text;
using ChilliCream.Build.Cache.Hashing;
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

    [Fact]
    public void Rebase_Should_RelocateForwardSlashAndJsonItemValues_When_EntryCameFromOtherWorktree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);
        using var storeRoot = new TestDirectory();
        var store = new CacheStore(new StoreLayout(storeRoot.Path, storeRoot.Path));
        var metadata = new Dictionary<string, string> { ["Json"] = @"""c:\\W\\Main\\src\\Lib\\wwwroot\\""" };
        var entry = CreateEntry([], [new StoredItem("c:/W/Main/src/Lib/obj/Lib.dll", metadata)]);

        var rebased = WorkTreePaths.Rebase(entry, @"C:\W\WT1", store, resultsOnly: true);

        var item = Assert.Single(Assert.Single(rebased.TargetResults).Items);
        Assert.Equal("C:/W/WT1/src/Lib/obj/Lib.dll", item.Spec);
        Assert.Equal(@"""C:\\W\\WT1\\src\\Lib\\wwwroot\\""", item.Metadata["Json"]);
    }

    [Fact]
    public void Rebase_Should_RelocateForwardSlashSectionHeaders_When_EditorConfigCameFromOtherWorktree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);
        using var directory = new TestDirectory();
        var store = new CacheStore(new StoreLayout(directory.Combine("store"), directory.Path));
        var editorConfig = AddOutput(
            store,
            directory,
            "src/Lib/obj/Debug/net10.0/Lib.GeneratedMSBuildEditorConfig.editorconfig",
            Encoding.UTF8.GetBytes("build_property.ProjectDir = C:\\w\\main\\src\\Lib\\\n\n[C:/w/main/src/Lib/A.cs]\nbuild_metadata.Compile.Kind = x\n"));

        var rebased = WorkTreePaths.Rebase(CreateEntry([editorConfig], []), @"C:\w\wt1", store);

        var text = Encoding.UTF8.GetString(Assert.Single(rebased.Outputs).LocalContent!);
        Assert.Contains(@"build_property.ProjectDir = C:\w\wt1\src\Lib\", text);
        Assert.Contains("[C:/w/wt1/src/Lib/A.cs]", text);
        Assert.DoesNotContain("main", text);
    }

    [Theory]
    [InlineData(@"{""ContentRoots"":[""C:\\w\\main\\src\\App\\wwwroot\\""]}")]
    [InlineData("#line 1 \"C:/w/main/src/App/Gen.cs\"")]
    [InlineData(@"c:\W\MAIN\src\App\Gen.cs")]
    public void FindLocalOutput_Should_ReportOutput_When_ItSpellsTheCheckoutDifferently(string content)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);
        using var directory = new TestDirectory();
        var store = new CacheStore(new StoreLayout(directory.Combine("store"), directory.Path));
        var output = AddOutput(store, directory, "src/App/bin/App.json", Encoding.UTF8.GetBytes(content));

        Assert.Equal("src/App/bin/App.json", WorkTreePaths.FindLocalOutput([output], Root, store, new()));
    }

    [Fact]
    public void FindLocalOutput_Should_ReportOutput_When_Utf16ContentSpellsTheCheckoutInOtherCase()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), WindowsOnly);
        using var directory = new TestDirectory();
        var store = new CacheStore(new StoreLayout(directory.Combine("store"), directory.Path));
        var output = AddOutput(store, directory, "src/App/bin/App.dll", Encoding.Unicode.GetBytes(@"x c:\W\Main\src\App\Gen.cs x"));

        Assert.Equal("src/App/bin/App.dll", WorkTreePaths.FindLocalOutput([output], Root, store, new()));
    }

    [Fact]
    public void CanShare_Should_RefuseRoot_When_UnixCheckoutPathContainsBackslash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix paths.");
        const string root = @"/w/ma\in";
        var project = Snapshots.Project(
            root + "/src/Lib/Lib.csproj",
            [("ChilliCreamBuildCacheShareWorktrees", "true"), ("PathMap", root + "=/_/repo"), ("Deterministic", "true")]);

        Assert.False(WorkTreePaths.CanShare(project, root));
    }

    private static CacheEntry CreateEntry(IReadOnlyList<OutputFile> outputs, IReadOnlyList<StoredItem> items)
        => new(
            CacheEntry.CurrentSchema,
            "key",
            "node",
            "src/Lib/Lib.csproj",
            ["Build"],
            DateTime.UtcNow,
            outputs,
            [new StoredTargetResult("Build", true, items)])
        {
            WorkTreeRoot = Root
        };

    private static OutputFile AddOutput(CacheStore store, TestDirectory directory, string path, byte[] content)
    {
        var source = directory.Combine(Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(source, content);
        var (hash, size, _) = store.AddBlob(source, ContentHash.OfFile(source));
        return new OutputFile(path, hash, size, false);
    }
}
