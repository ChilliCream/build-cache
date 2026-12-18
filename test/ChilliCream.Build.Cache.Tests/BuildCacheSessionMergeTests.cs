using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache;

public class BuildCacheSessionMergeTests
{
    [Fact]
    public void Merge_Should_ReturnFreshEntry_When_NoEntryExists()
    {
        var fresh = Entry(Result("Build", "fresh"));

        Assert.Same(fresh, BuildCacheSession.Merge(null, fresh));
    }

    [Fact]
    public void Merge_Should_KeepOlderResults_When_FreshEntryLacksTheirTargets()
    {
        var existing = Entry(Result("Build", "old"), Result("GetTargetPath", "old"));
        var fresh = Entry(Result("Build", "fresh"), Result("GetNativeManifest", "fresh"));

        var merged = BuildCacheSession.Merge(existing, fresh);

        Assert.Equal(["Build", "GetNativeManifest", "GetTargetPath"], merged.Targets);
        Assert.Equal(
            ["fresh", "fresh", "old"],
            merged.TargetResults.Select(result => result.Items[0].Spec));
        Assert.Same(fresh.Outputs, merged.Outputs);
    }

    private static StoredTargetResult Result(string name, string spec)
        => new(name, true, [new StoredItem(spec, new Dictionary<string, string>())]);

    private static CacheEntry Entry(params StoredTargetResult[] results)
        => new(
            CacheEntry.CurrentSchema,
            "key",
            "node",
            "src/Lib/Lib.csproj",
            results.Select(result => result.Name).ToArray(),
            DateTime.UtcNow,
            [new OutputFile("bin/Lib.dll", "h", 1, false)],
            results);
}
