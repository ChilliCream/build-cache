using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

public class RestorePlannerTests
{
    private const long Stored = 1_000;
    private const long Now = 9_000;

    [Fact]
    public void FindOwnOutputs_Should_ReturnIntermediateFilesTheirCopiesAndGeneratedFiles_When_Classifying()
    {
        (OutputFile, bool)[] outputs =
        [
            (File("src/Lib/obj/Debug/net10.0/Lib.dll", "lib"), true),
            (File("src/Lib/bin/Debug/net10.0/Lib.dll", "lib"), false),
            (File("src/Lib/bin/Debug/net10.0/Lib.deps.json", "deps"), false),
            (File("src/Lib/bin/Debug/net10.0/Lib.Extensions.dll", "package"), false),
            (File("src/Lib/bin/Debug/net10.0/Core.dll", "core"), false)
        ];

        var own = RestorePlanner.FindOwnOutputs(outputs, "Lib");

        Assert.Equal(
            ["src/Lib/bin/Debug/net10.0/Lib.deps.json", "src/Lib/bin/Debug/net10.0/Lib.dll", "src/Lib/obj/Debug/net10.0/Lib.dll"],
            own.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Create_Should_GiveOwnOutputsTheirStoredTimes_When_NoInputIsNewer()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/Lib/obj/Debug/net10.0/Lib.dll", "lib", Stored, intermediate: true, onDisk: 0),
            Candidate("src/Lib/obj/Debug/net10.0/Lib.AssemblyInfo.cs", "info", Stored - 100, intermediate: true, onDisk: 5_000, matches: true),
            Candidate("src/Lib/bin/Debug/net10.0/Lib.dll", "lib", Stored, onDisk: 0)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: Stored - 1));

        Assert.False(plan.Restamped);
        Assert.Equal([Stored, Stored - 100, Stored], plan.Steps.Select(step => step.TargetTicks));
        Assert.Equal([true, false, true], plan.Steps.Select(step => step.WriteContent));
        Assert.True(plan.Steps[1].Retime);
    }

    [Fact]
    public void Create_Should_GiveOwnOutputsOneNewTime_When_InputIsNewerThanStoredOutputs()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/Lib/obj/Debug/net10.0/Lib.dll", "lib", Stored, intermediate: true, onDisk: 0),
            Candidate("src/Lib/obj/Debug/net10.0/Lib.AssemblyInfo.cs", "info", Stored - 100, intermediate: true, onDisk: 500, matches: true),
            Candidate("src/Lib/bin/Debug/net10.0/Lib.dll", "lib", Stored, onDisk: 0)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: Stored + 1));

        Assert.True(plan.Restamped);
        Assert.All(plan.Steps, step => Assert.Equal(Now, step.TargetTicks));
    }

    [Fact]
    public void Create_Should_KeepReferenceAssemblyTime_When_ItsContentIsUnchanged()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/Lib/obj/Debug/net10.0/Lib.dll", "lib", Stored, intermediate: true, onDisk: 0),
            Candidate("src/Lib/obj/Debug/net10.0/ref/Lib.dll", "ref", Stored, intermediate: true, onDisk: 700, matches: true)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: Stored + 1) with { ReferenceAssemblyPath = "src/Lib/obj/Debug/net10.0/ref/Lib.dll" });

        Assert.Equal(Now, plan.Steps[0].TargetTicks);
        Assert.Equal(0, plan.Steps[1].TargetTicks);
        Assert.False(plan.Steps[1].Retime);
    }

    [Fact]
    public void Create_Should_ChangeNothing_When_NothingIsWrittenAndNoInputIsNewer()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/Lib/obj/Debug/net10.0/Lib.dll", "lib", Stored, intermediate: true, onDisk: 5_000, matches: true),
            Candidate("src/Lib/bin/Debug/net10.0/Lib.dll", "lib", Stored, onDisk: 5_000, matches: true),
            Candidate("src/Lib/bin/Debug/net10.0/Package.dll", "package", 200, onDisk: 4_000, matches: true)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: 4_999));

        Assert.False(plan.Restamped);
        Assert.All(plan.Steps, step => Assert.False(step.WriteContent || step.Retime));
    }

    [Fact]
    public void Create_Should_RestampUnchangedOwnOutputs_When_InputIsNewerThanTheyAreOnDisk()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/Lib/obj/Debug/net10.0/Lib.dll", "lib", Stored, intermediate: true, onDisk: 5_000, matches: true),
            Candidate("src/Lib/bin/Debug/net10.0/Package.dll", "package", 200, onDisk: 200, matches: true)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: 5_001));

        Assert.True(plan.Restamped);
        Assert.True(plan.Steps[0].Retime);
        Assert.Equal(Now, plan.Steps[0].TargetTicks);
        Assert.False(plan.Steps[1].Retime);
    }

    [Fact]
    public void Create_Should_GiveCopyTheTimeOfTheReferencedProjectsOutput_When_ItsHashIsKnown()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/App/bin/Debug/net10.0/Lib.dll", "lib", Stored, onDisk: 0),
            Candidate("src/App/bin/Debug/net10.0/Lib.xml", "doc", Stored, onDisk: Stored, matches: true)
        ];
        var times = Times(floor: 0) with { ResolveSourceTime = (_, hash, _) => hash is "lib" or "doc" ? 7_000 : 0 };

        var plan = RestorePlanner.Create(files, times);

        Assert.Equal([7_000, 7_000], plan.Steps.Select(step => step.TargetTicks));
        Assert.True(plan.Steps[1].Retime);
    }

    [Fact]
    public void Create_Should_GiveCopyTheTimeOfItsSource_When_SourceIsResolvedByNameContentAndStoredTime()
    {
        RestoreCandidate[] files = [Candidate("src/App/bin/Debug/net10.0/appsettings.json", "settings", Stored, onDisk: Stored, matches: true)];
        var times = Times(floor: 0) with { ResolveSourceTime = (name, hash, stored) => name == "appsettings.json" && hash == "settings" && stored == Stored ? 6_000 : 0 };

        var plan = RestorePlanner.Create(files, times);

        Assert.Equal(6_000, plan.Steps[0].TargetTicks);
        Assert.True(plan.Steps[0].Retime);
    }

    [Fact]
    public void Create_Should_GivePackageCopyItsStoredTime_When_ItIsWritten()
    {
        RestoreCandidate[] files =
        [
            Candidate("src/App/bin/Debug/net10.0/Package.dll", "package", 200, onDisk: 0),
            Candidate("src/App/bin/Debug/net10.0/Other.dll", "other", 300, onDisk: 4_000, matches: true)
        ];

        var plan = RestorePlanner.Create(files, Times(floor: 8_000));

        Assert.Equal(200, plan.Steps[0].TargetTicks);
        Assert.False(plan.Steps[1].WriteContent || plan.Steps[1].Retime);
    }

    [Theory]
    [InlineData("src/App/bin/Debug/net10.0/Package.dll", false, true)]
    [InlineData("src/App/bin/Debug/net10.0/Package.pdb", false, true)]
    [InlineData("src/App/bin/Debug/net10.0/runtimes/linux-x64/native/libe_sqlite3.so", false, true)]
    [InlineData("src/App/bin/Debug/net10.0/Package.xml", false, true)]
    [InlineData("src/App/bin/Debug/net10.0/data.xml", false, false)]
    [InlineData("src/App/bin/Debug/net10.0/App.deps.json", false, false)]
    [InlineData("src/App/bin/Debug/net10.0/appsettings.json", false, false)]
    [InlineData("src/App/obj/Debug/net10.0/App.dll", true, false)]
    public void IsLinkable_Should_AllowOnlyOutputFolderAssembliesAndTheirCompanions_When_Asked(string path, bool isIntermediate, bool expected)
    {
        var allPaths = new HashSet<string>(StringComparer.Ordinal) { path, "src/App/bin/Debug/net10.0/Package.dll" };

        Assert.Equal(expected, RestorePlanner.IsLinkable(path, isIntermediate, allPaths));
    }

    [Fact]
    public void ResolveSourceTime_Should_ReturnCurrentTimeOfCandidateWithTheStoredTime_When_SeveralFilesShareNameAndContent()
    {
        SourceTime[] candidates = [new(100, 100), new(200, 900), new(300, 300)];

        Assert.Equal(900, RestorePlanner.ResolveSourceTime(candidates, storedTicks: 200));
    }

    [Fact]
    public void ResolveSourceTime_Should_ReturnTheOnlyCandidateTime_When_NoCandidateHasTheStoredTime()
    {
        SourceTime[] candidates = [new(100, 700), new(150, 700)];

        Assert.Equal(700, RestorePlanner.ResolveSourceTime(candidates, storedTicks: 200));
    }

    [Fact]
    public void ResolveSourceTime_Should_ReturnZero_When_CandidatesAreAmbiguous()
    {
        SourceTime[] differentTimes = [new(100, 700), new(150, 800)];
        SourceTime[] sameStoredTime = [new(200, 700), new(200, 800)];

        Assert.Equal(0, RestorePlanner.ResolveSourceTime(differentTimes, storedTicks: 200));
        Assert.Equal(0, RestorePlanner.ResolveSourceTime(sameStoredTime, storedTicks: 200));
        Assert.Equal(0, RestorePlanner.ResolveSourceTime([], storedTicks: 200));
    }

    private static OutputFile File(string path, string hash, long ticks = Stored) => new(path, hash, 1, false, ticks);

    private static RestoreCandidate Candidate(string path, string hash, long stored, bool intermediate = false, long onDisk = 0, bool matches = false)
        => new(File(path, hash, stored), "/repo/" + path, intermediate, matches, onDisk);

    private static RestoreTimes Times(long floor)
        => new("Lib", null, floor, Now, static (_, _, _) => 0);
}
