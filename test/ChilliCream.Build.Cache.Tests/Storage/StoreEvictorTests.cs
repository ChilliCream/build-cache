using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Storage;

public class StoreEvictorTests
{
    private static readonly DateTime s_now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Evict_Should_RemoveNothing_When_StoreIsBelowLimit()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        AddEntry(store, directory, "key-1", s_now.AddDays(-30), new string('a', 100));

        var result = StoreEvictor.Evict(store, maxBytes: 100, s_now);

        Assert.Equal(new EvictionResult(0, 0, 0, 100), result);
        Assert.NotNull(store.TryLoadEntry("key-1"));
    }

    [Fact]
    public void Evict_Should_RemoveLeastRecentlyUsedEntriesFirst_When_StoreIsOverLimit()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var oldest = AddEntry(store, directory, "key-1", s_now.AddDays(-3), new string('a', 100));
        AddEntry(store, directory, "key-2", s_now.AddDays(-2), new string('b', 100));
        AddEntry(store, directory, "key-3", s_now.AddDays(-1), new string('c', 100));

        var result = StoreEvictor.Evict(store, maxBytes: 250, s_now);

        Assert.Equal(new EvictionResult(1, 1, 100, 200), result);
        Assert.Null(store.TryLoadEntry("key-1"));
        Assert.False(store.HasBlob(oldest[0]));
        Assert.NotNull(store.TryLoadEntry("key-2"));
        Assert.NotNull(store.TryLoadEntry("key-3"));
    }

    [Fact]
    public void Evict_Should_KeepBlob_When_RemainingEntryStillReferencesIt()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var shared = new string('s', 100);
        AddEntry(store, directory, "key-1", s_now.AddDays(-2), shared, new string('a', 100));
        AddEntry(store, directory, "key-2", s_now.AddDays(-1), shared);

        var result = StoreEvictor.Evict(store, maxBytes: 150, s_now);

        Assert.Equal(1, result.RemovedEntries);
        Assert.True(store.HasBlob(ContentHash.OfText(shared)));
        Assert.False(store.HasBlob(ContentHash.OfText(new string('a', 100))));
    }

    [Fact]
    public void Evict_Should_RemoveOldOrphanBlobsOnly_When_StoreIsOverLimit()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var oldOrphan = AddBlob(store, directory, new string('o', 100), s_now.AddHours(-2));
        var newOrphan = AddBlob(store, directory, new string('n', 100), s_now.AddMinutes(-5));
        AddEntry(store, directory, "key-1", s_now, new string('a', 100));

        var result = StoreEvictor.Evict(store, maxBytes: 290, s_now);

        Assert.False(store.HasBlob(oldOrphan));
        Assert.True(store.HasBlob(newOrphan));
        Assert.Equal(new EvictionResult(0, 1, 100, 200), result);
        Assert.NotNull(store.TryLoadEntry("key-1"));
    }

    [Fact]
    public void Evict_Should_RemoveUnreadableEntriesFirst_When_StoreIsOverLimit()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        AddEntry(store, directory, "key-1", s_now.AddDays(-1), new string('a', 100));
        AddEntry(store, directory, "key-2", s_now.AddDays(-2), new string('b', 100));
        var corrupt = store.Layout.GetEntryPath("key-3");
        File.WriteAllText(corrupt, "{ not json");
        File.SetLastWriteTimeUtc(corrupt, s_now);

        StoreEvictor.Evict(store, maxBytes: 199, s_now);

        Assert.False(File.Exists(corrupt));
    }

    [Fact]
    public void Evict_Should_RemoveLinkFilesBeforeEntries_When_StoreIsOverLimit()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var hashes = AddEntry(store, directory, "key-1", s_now.AddDays(-1), new string('a', 100));
        var linkTime = s_now.AddDays(-30).Ticks;
        store.Materialize(hashes[0], 100, directory.Combine("repo", "bin", "a.dll"), executable: false, linkTime, allowLink: true);

        // The link file was made just now; an hour and a half later it is old enough to go.
        var result = StoreEvictor.Evict(store, maxBytes: 150, DateTime.UtcNow.AddMinutes(90));

        Assert.Equal(0, result.RemovedEntries);
        Assert.Equal(100, result.SizeBytes);
        Assert.False(File.Exists(store.Layout.GetLinkPath(hashes[0], linkTime, executable: false)));
        Assert.Equal(new string('a', 100), File.ReadAllText(directory.Combine("repo", "bin", "a.dll")));
        Assert.NotNull(store.TryLoadEntry("key-1"));
    }

    private static CacheStore CreateStore(TestDirectory directory)
        => new(new StoreLayout(directory.Combine("store"), directory.Combine("repo")), cloneFiles: false);

    private static string AddBlob(CacheStore store, TestDirectory directory, string content, DateTime modifiedUtc)
    {
        var source = directory.Write($"work/{Guid.NewGuid():N}", content);
        var (hash, _, _) = store.AddBlob(source, ContentHash.OfFile(source));
        File.SetLastWriteTimeUtc(store.Layout.GetBlobPath(hash), modifiedUtc);
        return hash;
    }

    private static string[] AddEntry(CacheStore store, TestDirectory directory, string key, DateTime lastUsedUtc, params string[] contents)
    {
        var hashes = contents.Select(content => AddBlob(store, directory, content, lastUsedUtc)).ToArray();
        store.SaveEntry(new CacheEntry(
            CacheEntry.CurrentSchema,
            key,
            "node",
            "src/Lib/Lib.csproj",
            ["Build"],
            lastUsedUtc,
            hashes.Select((hash, i) => new OutputFile($"bin/{i}.dll", hash, 100, false)).ToArray(),
            []));
        File.SetLastWriteTimeUtc(store.Layout.GetEntryPath(key), lastUsedUtc);
        return hashes;
    }
}
