using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Outputs;

public class OutputCollectorTests
{
    [Fact]
    public void Collect_Should_ReturnFilesBelowOutputFolders_When_ProjectBuilt()
    {
        using var repo = new TestDirectory();
        var project = Lib(repo);
        var dll = repo.Write("src/Lib/bin/Debug/net10.0/Lib.dll", "dll");
        var nested = repo.Write("src/Lib/obj/Debug/net10.0/ref/Lib.dll", "ref");
        repo.Write("src/Lib/obj/project.assets.json", "{}");
        repo.Write("src/Lib/bin/Release/net10.0/Lib.dll", "release");

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var success = Assert.IsType<OutputCollection.Success>(collection);
        Assert.Equal([dll, nested], success.Files);
    }

    [Fact]
    public void Collect_Should_IncludeListedFile_When_BuildWritesItElsewhereBelowObj()
    {
        using var repo = new TestDirectory();
        var project = Lib(repo);
        var extra = repo.Write("src/Lib/obj/Lib.extra.json", "{}");
        WriteFileList(repo, "src/Lib/obj/Lib.extra.json", "src/Lib/bin/Debug/net10.0/Lib.dll");

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var success = Assert.IsType<OutputCollection.Success>(collection);
        Assert.Contains(extra, success.Files);
    }

    [Fact]
    public void Collect_Should_ReportUncacheable_When_BuildWritesNewFileIntoSourceFolder()
    {
        using var repo = new TestDirectory();
        var project = Lib(repo);
        repo.Write("src/Lib/Generated/Api.g.cs", "class Api {}");
        WriteFileList(repo, "src/Lib/Generated/Api.g.cs");

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var uncacheable = Assert.IsType<OutputCollection.Uncacheable>(collection);
        Assert.Contains("outside its bin/ and obj/ folders", uncacheable.Reason);
    }

    [Fact]
    public void Collect_Should_ReportUncacheable_When_BuildWritesFileGitSees()
    {
        using var repo = new TestDirectory();
        var project = Lib(repo);
        repo.Write("src/Lib/A.cs", "class A {}");
        WriteFileList(repo, "src/Lib/A.cs");

        var collection = OutputCollector.Collect(project, Index(repo, "src/Lib/A.cs"), []);

        var uncacheable = Assert.IsType<OutputCollection.Uncacheable>(collection);
        Assert.Contains("src/Lib/A.cs", uncacheable.Reason);
    }

    [Fact]
    public void Collect_Should_ReportUncacheable_When_BuildWritesOutsideRepository()
    {
        using var repo = new TestDirectory();
        using var outside = new TestDirectory();
        var project = Lib(repo);
        var written = outside.Write("shared/out.txt", "x");
        WriteFileList(repo, written);

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var uncacheable = Assert.IsType<OutputCollection.Uncacheable>(collection);
        Assert.Contains("outside the repository", uncacheable.Reason);
    }

    [Fact]
    public void Collect_Should_SkipListedFile_When_ItNoLongerExists()
    {
        using var repo = new TestDirectory();
        using var outside = new TestDirectory();
        var project = Lib(repo);
        var dll = repo.Write("src/Lib/bin/Debug/net10.0/Lib.dll", "dll");
        WriteFileList(repo, "src/Lib/Generated/Api.g.cs", outside.Combine("out.txt"));

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var success = Assert.IsType<OutputCollection.Success>(collection);
        Assert.Contains(dll, success.Files);
    }

    [Theory]
    [InlineData(true, "src/Lib/bin/Debug/net10.0/Lib.dll", "artifacts/Lib/Debug/net10.0/Lib.dll")]
    [InlineData(false, "artifacts/Lib/Debug/net10.0/Lib.dll", "src/Lib/bin/Debug/net10.0/Lib.dll")]
    public void Collect_Should_SkipFilesOfThePreviousLayout_When_WorktreeSharingWasSwitched(bool sharing, string previous, string current)
    {
        using var repo = new TestDirectory();
        var project = sharing ? SharedLib(repo) : Lib(repo);
        var leftover = repo.Write(previous, "old");
        var dll = repo.Write(current, "dll");
        WriteFileList(repo, current, previous);

        var collection = OutputCollector.Collect(project, Index(repo), []);

        var success = Assert.IsType<OutputCollection.Success>(collection);
        Assert.Contains(dll, success.Files);
        Assert.DoesNotContain(leftover, success.Files);
    }

    [Theory]
    [InlineData("src/Lib/bin/tools/Tool.dll")]
    [InlineData("artifacts/Other/Debug/net10.0/Other.dll")]
    public void Collect_Should_ReportUncacheable_When_ListedFileIsInNeitherLayout(string written)
    {
        using var repo = new TestDirectory();
        var project = SharedLib(repo);
        repo.Write(written, "x");
        WriteFileList(repo, written);

        var collection = OutputCollector.Collect(project, Index(repo), []);

        Assert.IsType<OutputCollection.Uncacheable>(collection);
    }

    [Fact]
    public void Collect_Should_ReportUncacheable_When_OutputFolderIsOutsideProject()
    {
        using var repo = new TestDirectory();
        var path = repo.Write("src/Lib/Lib.csproj", "<Project />");
        var project = Snapshots.Project(path, properties: [("OutputPath", "../../artifacts/bin/")]);

        var collection = OutputCollector.Collect(project, Index(repo), []);

        Assert.IsType<OutputCollection.Uncacheable>(collection);
    }

    [Fact]
    public void Collect_Should_SkipFiles_When_TheyMatchIgnoredPatterns()
    {
        using var repo = new TestDirectory();
        var project = Lib(repo);
        var dll = repo.Write("src/Lib/obj/Debug/net10.0/Lib.dll", "dll");
        repo.Write("src/Lib/obj/Debug/net10.0/Lib.assets.cache", "cache");

        var collection = OutputCollector.Collect(project, Index(repo), [new PathPattern("*.assets.cache")]);

        var success = Assert.IsType<OutputCollection.Success>(collection);
        Assert.Equal([dll], success.Files);
    }

    private static Projects.ProjectSnapshot Lib(TestDirectory repo)
        => Snapshots.Project(repo.Write("src/Lib/Lib.csproj", "<Project />"), properties: [("MSBuildProjectFile", "Lib.csproj")]);

    private static Projects.ProjectSnapshot SharedLib(TestDirectory repo)
    {
        var output = repo.Combine("artifacts", "Lib", "Debug", "net10.0") + Path.DirectorySeparatorChar;
        return Snapshots.Project(
            repo.Write("src/Lib/Lib.csproj", "<Project />"),
            properties:
            [
                ("MSBuildProjectFile", "Lib.csproj"),
                ("ChilliCreamBuildCacheShareWorktrees", "relative"),
                ("BaseOutputPath", repo.Combine("artifacts", "Lib") + Path.DirectorySeparatorChar),
                ("OutputPath", output),
                ("OutDir", output)
            ]);
    }

    private static void WriteFileList(TestDirectory repo, params string[] paths)
        => repo.Write(
            "src/Lib/obj/Debug/net10.0/Lib.csproj.FileListAbsolute.txt",
            string.Join('\n', paths.Select(path => Path.IsPathRooted(path) ? path : repo.Combine(path.Split('/')))));

    private static GitFileIndex Index(TestDirectory repo, params string[] files) => new(repo.Path, files);
}
