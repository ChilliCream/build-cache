using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

public class OutputComparerTests
{
    [Fact]
    public void Compare_Should_ReturnNoDifferences_When_OutputsAndResultsMatch()
    {
        var entry = Entry([Output("bin/Lib.dll", "h1")], [Result("Build", "bin/Lib.dll")]);

        var differences = OutputComparer.Compare(entry, entry.Outputs, entry.TargetResults, []);

        Assert.Empty(differences);
    }

    [Fact]
    public void Compare_Should_ReportEachDifference_When_OutputsDiffer()
    {
        var entry = Entry([Output("bin/a.dll", "h1"), Output("bin/b.dll", "h2"), Output("bin/host", "h3"), Output("bin/gone.dll", "h4")], []);
        IReadOnlyList<OutputFile> fresh = [Output("bin/a.dll", "h1"), Output("bin/b.dll", "other"), Output("bin/host", "h3", executable: true), Output("bin/new.dll", "h5")];

        var differences = OutputComparer.Compare(entry, fresh, [], []);

        Assert.Equal(
            [
                "output content differs: bin/b.dll",
                "output permission differs: bin/host",
                "output not in entry: bin/new.dll",
                "entry output not produced: bin/gone.dll"
            ],
            differences);
    }

    [Fact]
    public void Compare_Should_SkipOutputs_When_TheyMatchIgnoredPatterns()
    {
        var entry = Entry([Output("obj/Lib.AssemblyReference.cache", "h1")], []);
        IReadOnlyList<OutputFile> fresh = [Output("obj/Lib.AssemblyReference.cache", "h2")];

        var differences = OutputComparer.Compare(entry, fresh, [], [new PathPattern("*.AssemblyReference.cache")]);

        Assert.Empty(differences);
    }

    [Fact]
    public void Compare_Should_CompareOnlySharedTargets_When_ResultsCoverDifferentTargets()
    {
        var entry = Entry([], [Result("Build", "bin/Lib.dll"), Result("GetTargetPath", "bin/Lib.dll")]);

        var differences = OutputComparer.Compare(entry, [], [Result("Build", "bin/Other.dll"), Result("GetNativeManifest")], []);

        Assert.Equal(["target result differs: Build"], differences);
    }

    private static OutputFile Output(string path, string hash, bool executable = false) => new(path, hash, 1, executable);

    private static StoredTargetResult Result(string name, params string[] specs)
        => new(name, true, specs.Select(spec => new StoredItem(spec, new Dictionary<string, string>())).ToArray());

    private static CacheEntry Entry(IReadOnlyList<OutputFile> outputs, IReadOnlyList<StoredTargetResult> results)
        => new(CacheEntry.CurrentSchema, "key", "node", "src/Lib/Lib.csproj", ["Build"], DateTime.UtcNow, outputs, results);
}
