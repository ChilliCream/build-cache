using System.Security.Cryptography;
using System.Text;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Hashing;

public class FileHashCacheTests
{
    [Fact]
    public void GetHash_Should_ReturnSha256OfContent_When_FileExists()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");

        var hash = FileHashCache.CreateEmpty().GetHash(file);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("hello"))), hash);
    }

    [Fact]
    public void GetHash_Should_ReturnMissing_When_FileDoesNotExist()
    {
        using var directory = new TestDirectory();

        var hash = FileHashCache.CreateEmpty().GetHash(directory.Combine("absent.txt"), out var stamp);

        Assert.Equal(ContentHash.Missing, hash);
        Assert.Equal(FileStamp.Missing, stamp);
    }

    [Fact]
    public void GetHash_Should_NotReadFileAgain_When_FileIsUnchangedSinceRacyWindow()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");
        var cache = FileHashCache.CreateEmpty(() => File.GetLastWriteTimeUtc(file).AddMinutes(1));

        cache.GetHash(file);
        cache.GetHash(file);

        Assert.Equal(1, cache.RehashedFiles);
    }

    [Fact]
    public void GetHash_Should_ReadFileAgain_When_HashWasRecordedWithinRacyWindow()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");
        var cache = FileHashCache.CreateEmpty(() => File.GetLastWriteTimeUtc(file).AddSeconds(1));

        cache.GetHash(file);
        cache.GetHash(file);

        Assert.Equal(2, cache.RehashedFiles);
    }

    [Fact]
    public void GetHash_Should_ReturnNewHash_When_FileContentChanges()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");
        var cache = FileHashCache.CreateEmpty(() => DateTime.UtcNow.AddMinutes(1));
        var before = cache.GetHash(file);

        File.WriteAllText(file, "hello, world");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-30));
        var after = cache.GetHash(file);

        Assert.NotEqual(before, after);
        Assert.Equal(ContentHash.OfFile(file), after);
    }

    [Fact]
    public void Load_Should_ReuseSavedHashes_When_FilesAreUnchanged()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");
        var cachePath = directory.Combine("cache", "hashes.tsv");
        Func<DateTime> later = () => File.GetLastWriteTimeUtc(file).AddMinutes(1);
        var first = FileHashCache.CreateEmpty(later);
        var hash = first.GetHash(file);
        first.Save(cachePath);

        var loaded = FileHashCache.Load(cachePath, later);

        Assert.Equal(hash, loaded.GetHash(file));
        Assert.Equal(0, loaded.RehashedFiles);
    }

    [Fact]
    public void Save_Should_DropEntry_When_FileWasDeleted()
    {
        using var directory = new TestDirectory();
        var kept = directory.Write("kept.txt", "kept");
        var deleted = directory.Write("deleted.txt", "deleted");
        var cachePath = directory.Combine("hashes.tsv");
        var cache = FileHashCache.CreateEmpty();
        cache.GetHash(kept);
        cache.GetHash(deleted);
        File.Delete(deleted);

        cache.Save(cachePath);

        var lines = File.ReadAllLines(cachePath);
        Assert.Single(lines);
        Assert.EndsWith(kept, lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Load_Should_IgnoreMalformedLines_When_FileIsDamaged()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("a.txt", "hello");
        var cachePath = directory.Write("hashes.tsv", "garbage\nnot\ta\tvalid\tline\n");

        var cache = FileHashCache.Load(cachePath);

        Assert.Equal(ContentHash.OfFile(file), cache.GetHash(file));
        Assert.Equal(1, cache.RehashedFiles);
    }
}
