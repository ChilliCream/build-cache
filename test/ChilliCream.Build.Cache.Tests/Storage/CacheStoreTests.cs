using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Storage;

public class CacheStoreTests
{
    private static readonly DateTime s_time = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Materialize_Should_PreferPrivateCopies_When_VolumeSupportsClones()
    {
        using var directory = new TestDirectory();
        var layout = new StoreLayout(directory.Combine("store"), directory.Path);
        var store = new CacheStore(layout);
        var (hash, size) = AddBlob(store, directory, new string('A', 8192));
        var blob = layout.GetBlobPath(hash);
        var supported = new FileClone().TryCreate(blob, directory.Combine("probe"));
        if (Environment.GetEnvironmentVariable("REQUIRE_FILE_CLONES") == "true")
        {
            Assert.True(supported, "The test volume must support native clones.");
        }

        var original = directory.Write("prior", "unchanged");
        var output = directory.Combine("a.dll");
        Assert.Equal(HardLinkResult.Created, HardLink.TryCreate(original, output));
        var intermediate = directory.Combine("obj", "a.dll");
        var linked = store.Materialize(hash, size, output, true, s_time.Ticks, allowLink: true);
        Assert.False(store.Materialize(hash, size, intermediate, false, s_time.Ticks, allowLink: false));

        Assert.Equal(!supported, linked);
        Assert.Equal(supported ? 0 : size, store.LinkSourceBytes);
        Assert.Equal("unchanged", File.ReadAllText(original));
        Assert.Equal(s_time, File.GetLastWriteTimeUtc(output));
        Assert.Equal(hash, ContentHash.OfFile(output));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(output).HasFlag(UnixFileMode.UserExecute));
            Assert.False(File.GetUnixFileMode(intermediate).HasFlag(UnixFileMode.UserExecute));
        }

        File.WriteAllText(output, "changed");
        Assert.Equal(hash, ContentHash.OfFile(intermediate));
        File.WriteAllText(intermediate, "changed too");
        Assert.Equal(hash, ContentHash.OfFile(blob));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.restore", SearchOption.AllDirectories));
    }

    [Fact]
    public void Materialize_Should_ReuseOneLocalSource_When_ProjectsRestoreConcurrently()
    {
        using var directory = new TestDirectory();
        var layout = new StoreLayout(directory.Combine("store"), directory.Path, directory.Combine("local"));
        var store = new CacheStore(layout, cloneFiles: false);
        var (hash, size) = AddBlob(store, directory, "content");
        var outputs = Enumerable.Range(0, 16).Select(i => directory.Combine($"project-{i}", "a.dll")).ToArray();

        Parallel.ForEach(outputs, path =>
            Assert.True(store.Materialize(hash, size, path, false, s_time.Ticks, allowLink: true)));

        Assert.Equal(size, store.LinkSourceBytes);
        Assert.Equal(size * outputs.Length, store.LinkedBytes);
        Assert.Empty(Directory.EnumerateFiles(directory.Combine("local", "v1", "tmp")));
        Assert.False(Directory.Exists(layout.StoreLinksDirectory));
        var local = Assert.Single(Directory.EnumerateFiles(directory.Combine("local", "v1", "links"), "*", SearchOption.AllDirectories));
        var result = StoreEvictor.Evict(store, size, DateTime.UtcNow);
        Assert.Equal(size, result.SizeBytes);
        File.AppendAllText(local, "!");
        Assert.All(outputs, path => Assert.Equal("content!", File.ReadAllText(path)));
        Assert.Equal("content", File.ReadAllText(layout.GetBlobPath(hash)));
    }

    [Fact]
    public void Materialize_Should_Copy_When_LocalDirectoryCannotBeCreated()
    {
        using var directory = new TestDirectory();
        var blocked = directory.Write("blocked", "file");
        var store = new CacheStore(new StoreLayout(directory.Combine("store"), directory.Path, blocked), cloneFiles: false);
        var (hash, size) = AddBlob(store, directory, "content");
        var output = directory.Combine("bin", "a.dll");

        Assert.False(store.Materialize(hash, size, output, false, s_time.Ticks, allowLink: true));
        Assert.Equal("content", File.ReadAllText(output));
        Assert.Equal(s_time, File.GetLastWriteTimeUtc(output));
        Assert.Equal(0, store.LinkedBytes);
    }

    [Fact]
    public void AddBlob_Should_StoreContentOnce_When_SameContentIsAddedTwice()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var first = directory.Write("work/a.dll", "content");
        var second = directory.Write("work/b.dll", "content");

        var (firstHash, firstSize, firstAdded) = store.AddBlob(first, ContentHash.OfFile(first));
        var (secondHash, _, secondAdded) = store.AddBlob(second, ContentHash.OfFile(second));

        Assert.Equal(firstHash, secondHash);
        Assert.Equal(7, firstSize);
        Assert.Equal(7, firstAdded);
        Assert.Equal(0, secondAdded);
        Assert.Single(Directory.EnumerateFiles(store.Layout.BlobsDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void AddBlob_Should_MakeBlobReadOnly_When_Stored()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var source = directory.Write("work/a.dll", "content");

        var (hash, _, _) = store.AddBlob(source, ContentHash.OfFile(source));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                File.GetUnixFileMode(store.Layout.GetBlobPath(hash)));
        }
    }

    [Fact]
    public void AddBlob_Should_NameBlobAfterCopiedContent_When_KnownHashIsStale()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var source = directory.Write("work/a.dll", "old");
        var staleHash = ContentHash.OfFile(source);
        File.WriteAllText(source, "new");

        var (hash, _, _) = store.AddBlob(source, staleHash);

        Assert.Equal(ContentHash.OfText("new"), hash);
        Assert.False(store.HasBlob(staleHash));
    }

    [Fact]
    public void AddBlob_Should_StoreOneIntactBlob_When_ManyWritersRace()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var sources = Enumerable.Range(0, 16).Select(i => directory.Write($"work/{i}.dll", "same content")).ToArray();
        var hash = ContentHash.OfFile(sources[0]);

        var results = new (string Hash, long Size, long AddedBytes)[sources.Length];
        Parallel.For(0, sources.Length, i => results[i] = store.AddBlob(sources[i], hash));

        Assert.All(results, result => Assert.Equal(hash, result.Hash));
        Assert.Equal("same content", File.ReadAllText(store.Layout.GetBlobPath(hash)));
        Assert.Single(Directory.EnumerateFiles(store.Layout.BlobsDirectory, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(store.Layout.TempDirectory));
    }

    [Fact]
    public void TryLoadEntry_Should_ReturnSavedEntry_When_ItExists()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var entry = CreateEntry("key-1");

        store.SaveEntry(entry);
        var loaded = store.TryLoadEntry("key-1");

        Assert.NotNull(loaded);
        Assert.Equal(entry.Label, loaded.Label);
        Assert.Equal(entry.Outputs, loaded.Outputs);
        var result = Assert.Single(loaded.TargetResults);
        var item = Assert.Single(result.Items);
        Assert.Equal("bin/Lib%3Bx.dll", item.Spec);
        Assert.Equal("a%3Bb", item.Metadata["Aliases"]);
    }

    [Fact]
    public void TryLoadEntry_Should_ReturnNull_When_EntryIsMissing()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);

        Assert.Null(store.TryLoadEntry("key-1"));
    }

    [Fact]
    public void TryLoadEntry_Should_ReturnNull_When_EntryIsCorrupt()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var path = store.Layout.GetEntryPath("key-1");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");

        Assert.Null(store.TryLoadEntry("key-1"));
    }

    [Fact]
    public void TryLoadEntry_Should_ReturnNull_When_SchemaDiffers()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        store.SaveEntry(CreateEntry("key-1") with { Schema = CacheEntry.CurrentSchema + 1 });

        Assert.Null(store.TryLoadEntry("key-1"));
    }

    [Fact]
    public void FindMissingBlob_Should_ReturnOutputPath_When_BlobIsMissing()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var source = directory.Write("work/a.dll", "content");
        var (hash, size, _) = store.AddBlob(source, ContentHash.OfFile(source));
        var entry = CreateEntry("key-1") with
        {
            Outputs = [new OutputFile("bin/a.dll", hash, size, false), new OutputFile("bin/b.dll", ContentHash.OfText("gone"), 4, false)]
        };

        Assert.Equal("bin/b.dll", store.FindMissingBlob(entry));
        Assert.Null(store.FindMissingBlob(entry with { Outputs = [entry.Outputs[0]] }));
    }

    [Fact]
    public void CopyBlobTo_Should_ReplaceDestinationAndSetPermission_When_FileExists()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var source = directory.Write("work/apphost", "new host");
        var (hash, _, _) = store.AddBlob(source, ContentHash.OfFile(source));
        var destination = directory.Write("repo/bin/apphost", "old host");

        store.CopyBlobTo(hash, destination, executable: true);

        Assert.Equal("new host", File.ReadAllText(destination));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(destination)!));
        if (!OperatingSystem.IsWindows())
        {
            Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(destination) & UnixFileMode.UserExecute);
            Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(destination) & UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void Materialize_Should_LinkDestinationToAWritableCopyOfTheBlob_When_LinkIsAllowed()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var (hash, size) = AddBlob(store, directory, "content");
        var destination = directory.Combine("repo", "bin", "a.dll");

        var linked = store.Materialize(hash, size, destination, executable: false, s_time.Ticks, allowLink: true);

        Assert.True(linked);
        Assert.Equal("content", File.ReadAllText(destination));
        Assert.Equal(s_time, File.GetLastWriteTimeUtc(destination));

        // The destination and the store's link file are one file; the blob is another.
        File.AppendAllText(destination, "!");
        Assert.Equal("content!", File.ReadAllText(store.Layout.GetLinkPath(hash, s_time.Ticks, executable: false)));
        Assert.Equal("content", File.ReadAllText(store.Layout.GetBlobPath(hash)));
    }

    [Fact]
    public void Materialize_Should_MakeTheLinkFileAgain_When_ItWasChangedThroughALinkedOutput()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var (hash, size) = AddBlob(store, directory, "content");
        var first = directory.Combine("repo", "a", "a.dll");
        var second = directory.Combine("repo", "b", "a.dll");
        store.Materialize(hash, size, first, executable: false, s_time.Ticks, allowLink: true);
        File.AppendAllText(first, "!");

        var linked = store.Materialize(hash, size, second, executable: false, s_time.Ticks, allowLink: true);

        Assert.True(linked);
        Assert.Equal("content", File.ReadAllText(second));
        Assert.Equal(s_time, File.GetLastWriteTimeUtc(second));
        Assert.Equal("content!", File.ReadAllText(first));
    }

    [Fact]
    public void Materialize_Should_UseSeparateLinkFiles_When_TimeOrPermissionDiffers()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var (hash, size) = AddBlob(store, directory, "content");
        var plain = directory.Combine("repo", "a", "tool");
        var executable = directory.Combine("repo", "b", "tool");
        var later = directory.Combine("repo", "c", "tool");

        store.Materialize(hash, size, plain, executable: false, s_time.Ticks, allowLink: true);
        store.Materialize(hash, size, executable, executable: true, s_time.Ticks, allowLink: true);
        store.Materialize(hash, size, later, executable: false, s_time.AddHours(1).Ticks, allowLink: true);

        Assert.Equal(s_time, File.GetLastWriteTimeUtc(plain));
        Assert.Equal(s_time.AddHours(1), File.GetLastWriteTimeUtc(later));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(plain) & UnixFileMode.UserExecute);
            Assert.NotEqual(UnixFileMode.None, File.GetUnixFileMode(executable) & UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Materialize_Should_LinkEveryDestination_When_ManyRestoresNeedTheSameNewLinkFile()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var (hash, size) = AddBlob(store, directory, new string('x', 32 * 1024 * 1024));
        var destinations = Enumerable.Range(0, 16).Select(i => directory.Combine("repo", i.ToString(System.Globalization.CultureInfo.InvariantCulture), "big.dll")).ToArray();

        var linked = new bool[destinations.Length];
        Parallel.For(0, destinations.Length, i => linked[i] = store.Materialize(hash, size, destinations[i], executable: false, s_time.Ticks, allowLink: true));

        Assert.All(linked, Assert.True);
        Assert.All(destinations, destination => Assert.Equal(size, new FileInfo(destination).Length));
        Assert.Empty(Directory.EnumerateFiles(store.Layout.TempDirectory));
    }

    [Fact]
    public void Materialize_Should_CopyTheBlob_When_LinkIsNotAllowed()
    {
        using var directory = new TestDirectory();
        var store = CreateStore(directory);
        var (hash, size) = AddBlob(store, directory, "content");
        var destination = directory.Combine("repo", "obj", "a.dll");

        var linked = store.Materialize(hash, size, destination, executable: false, s_time.Ticks, allowLink: false);

        Assert.False(linked);
        Assert.Equal("content", File.ReadAllText(destination));
        Assert.Equal(s_time, File.GetLastWriteTimeUtc(destination));
        Assert.False(Directory.Exists(store.Layout.LinksDirectory));
    }

    private static (string Hash, long Size) AddBlob(CacheStore store, TestDirectory directory, string content)
    {
        var source = directory.Write($"work/{Guid.NewGuid():N}", content);
        var (hash, size, _) = store.AddBlob(source, ContentHash.OfFile(source));
        return (hash, size);
    }

    private static CacheStore CreateStore(TestDirectory directory)
        => new(new StoreLayout(directory.Combine("store"), directory.Combine("repo")), cloneFiles: false);

    private static CacheEntry CreateEntry(string key)
        => new(
            CacheEntry.CurrentSchema,
            key,
            "node",
            "src/Lib/Lib.csproj",
            ["Build"],
            new DateTime(2026, 11, 11, 0, 0, 0, DateTimeKind.Utc),
            [new OutputFile("src/Lib/bin/Debug/Lib.dll", ContentHash.OfText("dll"), 3, false)],
            [new StoredTargetResult("Build", true, [new StoredItem("bin/Lib%3Bx.dll", new Dictionary<string, string> { ["Aliases"] = "a%3Bb" })])]);
}
