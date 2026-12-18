using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Storage;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Outputs;

public class OutputSnapshotTests
{
    [Fact]
    public void Create_Should_HashAndStoreOutputs_When_StoreIsGiven()
    {
        using var repo = new TestDirectory();
        using var storeRoot = new TestDirectory();
        var store = new CacheStore(new StoreLayout(storeRoot.Path, repo.Path));
        var dll = repo.Write("src/Lib/bin/Lib.dll", "dll");
        var host = repo.Write("src/Lib/bin/apphost", "host");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(host, File.GetUnixFileMode(host) | UnixFileMode.UserExecute);
        }

        var (outputs, addedBytes) = OutputSnapshot.Create([dll, host], Index(repo), FileHashCache.CreateEmpty(), store);

        Assert.Equal(
            [
                new OutputFile("src/Lib/bin/Lib.dll", ContentHash.OfText("dll"), 3, false, File.GetLastWriteTimeUtc(dll).Ticks),
                new OutputFile("src/Lib/bin/apphost", ContentHash.OfText("host"), 4, !OperatingSystem.IsWindows(), File.GetLastWriteTimeUtc(host).Ticks)
            ],
            outputs);
        Assert.Equal(7, addedBytes);
        Assert.True(store.HasBlob(ContentHash.OfText("dll")));
        Assert.True(store.HasBlob(ContentHash.OfText("host")));
    }

    [Fact]
    public void Create_Should_OnlyHash_When_StoreIsNull()
    {
        using var repo = new TestDirectory();
        var dll = repo.Write("src/Lib/bin/Lib.dll", "dll");

        var (outputs, addedBytes) = OutputSnapshot.Create([dll], Index(repo), FileHashCache.CreateEmpty(), store: null);

        Assert.Equal(ContentHash.OfText("dll"), Assert.Single(outputs).Hash);
        Assert.Equal(0, addedBytes);
    }

    [Fact]
    public void Create_Should_SkipFile_When_ItWasDeletedAfterListing()
    {
        using var repo = new TestDirectory();
        var dll = repo.Write("src/Lib/bin/Lib.dll", "dll");
        var deleted = repo.Combine("src", "Lib", "bin", "Temp.dll");

        var (outputs, _) = OutputSnapshot.Create([dll, deleted], Index(repo), FileHashCache.CreateEmpty(), store: null);

        Assert.Equal("src/Lib/bin/Lib.dll", Assert.Single(outputs).Path);
    }

    private static GitFileIndex Index(TestDirectory repo) => new(repo.Path, []);
}
