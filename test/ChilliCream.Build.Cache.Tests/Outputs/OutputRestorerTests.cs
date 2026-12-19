using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Storage;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Outputs;

public class OutputRestorerTests
{
    private const string Obj = "src/Lib/obj/Debug/net10.0/";
    private const string Bin = "src/Lib/bin/Debug/net10.0/";

    private static readonly DateTime s_stored = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime s_package = new(2019, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Restore_Should_WriteContentAndPermission_When_WorkTreeIsEmpty()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Obj + "Lib.dll", "dll", false, s_stored), (Obj + "apphost", "host", true, s_stored));

        var result = setup.Restore();

        Assert.Equal("dll", File.ReadAllText(repo.Combine((Obj + "Lib.dll").Split('/'))));
        Assert.Equal("host", File.ReadAllText(repo.Combine((Obj + "apphost").Split('/'))));
        Assert.Equal(7, result.WrittenBytes);
        Assert.Equal(2, result.WrittenFiles);
        Assert.Equal(0, result.DeletedFiles);
        Assert.True(IsExecutable(repo.Combine((Obj + "apphost").Split('/'))) || OperatingSystem.IsWindows());
        Assert.False(IsExecutable(repo.Combine((Obj + "Lib.dll").Split('/'))));
    }

    [Fact]
    public void Restore_Should_GiveFilesTheirStoredTimes_When_NoInputIsNewer()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(
            repo,
            storeRoot,
            (Obj + "Lib.dll", "dll", false, s_stored),
            (Bin + "Lib.dll", "dll", false, s_stored),
            (Bin + "Package.dll", "package", false, s_package));

        var result = setup.Restore(floor: s_stored.AddMinutes(-1));

        Assert.False(result.Restamped);
        Assert.Equal(s_stored, File.GetLastWriteTimeUtc(repo.Combine((Obj + "Lib.dll").Split('/'))));
        Assert.Equal(s_stored, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Lib.dll").Split('/'))));
        Assert.Equal(s_package, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Package.dll").Split('/'))));
        Assert.Equal(s_stored.Ticks, result.Products.TargetTicks);
        Assert.Equal(
            [new ProductOutput("Lib.dll", ContentHash.OfText("dll"), new SourceTime(s_stored.Ticks, s_stored.Ticks))],
            result.Products.Outputs);
    }

    [Fact]
    public void Restore_Should_GiveOwnOutputsOneNewTimeAndKeepPackageTime_When_InputIsNewer()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(
            repo,
            storeRoot,
            (Obj + "Lib.dll", "dll", false, s_stored),
            (Obj + "Lib.AssemblyInfo.cs", "info", false, s_stored.AddMinutes(-5)),
            (Bin + "Lib.dll", "dll", false, s_stored),
            (Bin + "Package.dll", "package", false, s_package));
        var unchanged = repo.Write(Obj + "Lib.AssemblyInfo.cs", "info");
        File.SetLastWriteTimeUtc(unchanged, s_stored.AddMinutes(-5));
        var touched = s_stored.AddDays(1);

        var result = setup.Restore(floor: touched);

        var restamped = File.GetLastWriteTimeUtc(repo.Combine((Obj + "Lib.dll").Split('/')));
        Assert.True(result.Restamped);
        Assert.True(restamped >= touched);
        Assert.Equal(restamped, File.GetLastWriteTimeUtc(unchanged));
        Assert.Equal(restamped, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Lib.dll").Split('/'))));
        Assert.Equal(s_package, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Package.dll").Split('/'))));
    }

    [Fact]
    public void Restore_Should_GiveCopyTheTimeOfTheReferencedProjectsOutput_When_DependencyTimesAreKnown()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Bin + "Core.dll", "core", false, s_stored), (Bin + "Core.xml", "doc", false, s_stored));
        var unchanged = repo.Write(Bin + "Core.xml", "doc");
        File.SetLastWriteTimeUtc(unchanged, s_stored);
        var source = s_stored.AddHours(3);

        var result = setup.Restore(resolveSourceTime: (name, _, stored) => name.StartsWith("Core.", StringComparison.Ordinal) && stored == s_stored.Ticks ? source.Ticks : 0);

        Assert.Equal(source, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Core.dll").Split('/'))));
        Assert.Equal(source, File.GetLastWriteTimeUtc(unchanged));
        Assert.Equal(1, result.WrittenFiles);
        Assert.Equal(1, result.RetimedFiles);
    }

    [Fact]
    public void Restore_Should_ChangeNothing_When_ContentMatchesAndNoInputIsNewer()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Obj + "Lib.dll", "dll", false, s_stored), (Bin + "Package.dll", "package", false, s_package));
        var dll = repo.Write(Obj + "Lib.dll", "dll");
        var package = repo.Write(Bin + "Package.dll", "package");
        var onDisk = s_stored.AddDays(2);
        File.SetLastWriteTimeUtc(dll, onDisk);
        File.SetLastWriteTimeUtc(package, onDisk);

        var result = setup.Restore(floor: onDisk.AddMinutes(-1));

        Assert.Equal(0, result.WrittenFiles + result.RetimedFiles);
        Assert.Equal(onDisk, File.GetLastWriteTimeUtc(dll));
        Assert.Equal(onDisk, File.GetLastWriteTimeUtc(package));
    }

    [Fact]
    public void Restore_Should_ReplaceOutputFolderFileWithoutWritingThroughIt_When_ItIsAHardLink()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        using var elsewhere = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Bin + "Package.dll", "new content", false, s_package));
        var shared = elsewhere.Write("Package.dll", "old content");
        var linked = repo.Combine((Bin + "Package.dll").Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(linked)!);
        Assert.Equal(HardLinkResult.Created, HardLink.TryCreate(shared, linked));
        var sharedTime = File.GetLastWriteTimeUtc(shared);

        setup.Restore();

        Assert.Equal("new content", File.ReadAllText(linked));
        Assert.Equal("old content", File.ReadAllText(shared));
        Assert.Equal(sharedTime, File.GetLastWriteTimeUtc(shared));
    }

    [Fact]
    public void Restore_Should_LinkOutputFolderAssembliesAndCopyTheRest_When_Restoring()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(
            repo,
            storeRoot,
            (Obj + "Lib.dll", "dll", false, s_stored),
            (Bin + "Lib.dll", "dll", false, s_stored),
            (Bin + "Lib.deps.json", "deps", false, s_stored),
            (Bin + "Package.dll", "package", false, s_package),
            (Bin + "Package.xml", "doc", false, s_package));

        var result = setup.Restore();

        Assert.Equal(5, result.WrittenFiles);
        Assert.Equal(3, result.LinkedFiles);
        Assert.Equal("dll".Length + "deps".Length, result.WrittenBytes);
        Assert.True(File.Exists(setup.Store.Layout.GetLinkPath(ContentHash.OfText("package"), s_package.Ticks, executable: false)));
        Assert.Equal(s_package, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Package.dll").Split('/'))));

        // The intermediate assembly is a private copy: the compiler rewrites it in place.
        File.AppendAllText(repo.Combine((Obj + "Lib.dll").Split('/')), "!");
        Assert.Equal("dll", File.ReadAllText(repo.Combine((Bin + "Lib.dll").Split('/'))));
    }

    [Fact]
    public void Restore_Should_CopyEverything_When_LinksAreNotAllowed()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Bin + "Package.dll", "package", false, s_package));

        var result = setup.Restore(allowLinks: false);

        Assert.Equal(0, result.LinkedFiles);
        Assert.Equal("package".Length, result.WrittenBytes);
        Assert.Equal(s_package, File.GetLastWriteTimeUtc(repo.Combine((Bin + "Package.dll").Split('/'))));
    }

    [Fact]
    public void Restore_Should_DeleteUnlistedFiles_When_TheyDoNotMatchKeptPatterns()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var setup = Setup.Create(repo, storeRoot, (Obj + "Lib.dll", "dll", false, s_stored));
        var leftover = repo.Write(Obj + "Old.dll", "old");
        var kept = repo.Write(Obj + "Lib.assets.cache", "cache");
        var outside = repo.Write("src/Lib/Program.cs", "class P {}");

        var result = setup.Restore(keptPatterns: [new PathPattern("*.assets.cache")]);

        Assert.Equal(1, result.DeletedFiles);
        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(outside));
    }

    private static bool IsExecutable(string path)
        => !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    private sealed record Setup(TestDirectory Repo, CacheStore Store, CacheEntry Entry)
    {
        public static Setup Create(
            TestDirectory repo,
            TestDirectory storeRoot,
            params (string Path, string Content, bool Executable, DateTime Modified)[] outputs)
        {
            var store = new CacheStore(new StoreLayout(storeRoot.Path, repo.Path), cloneFiles: false);
            using var staging = new TestDirectory();
            var files = new List<OutputFile>();
            foreach (var (path, content, executable, modified) in outputs)
            {
                var source = staging.Write(Guid.NewGuid().ToString("N"), content);
                var (hash, size, _) = store.AddBlob(source, ContentHash.OfFile(source));
                files.Add(new OutputFile(path, hash, size, executable, modified.Ticks));
            }

            var entry = new CacheEntry(CacheEntry.CurrentSchema, "key", "node", "src/Lib/Lib.csproj", ["Build"], DateTime.UtcNow, files, []);
            return new Setup(repo, store, entry);
        }

        public RestoreResult Restore(
            DateTime? floor = null,
            Func<string, string, long, long>? resolveSourceTime = null,
            IReadOnlyList<PathPattern>? keptPatterns = null,
            bool allowLinks = true)
            => OutputRestorer.Restore(
                new RestoreRequest(
                    Entry,
                    Repo.Path,
                    Repo.Combine(Bin.TrimEnd('/').Split('/')),
                    Repo.Combine(Obj.TrimEnd('/').Split('/')),
                    keptPatterns ?? [],
                    "Lib",
                    Bin + "Lib.dll",
                    null,
                    (floor ?? DateTime.MinValue).Ticks,
                    resolveSourceTime ?? (static (_, _, _) => 0),
                    allowLinks),
                Store,
                FileHashCache.CreateEmpty());
    }
}
