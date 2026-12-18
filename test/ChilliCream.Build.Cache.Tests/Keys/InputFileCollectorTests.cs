using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Keys;

public class InputFileCollectorTests
{
    [Fact]
    public void Collect_Should_IncludeGitFilesBelowProject_When_SiblingProjectSharesPrefix()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");
        repo.Write("src/Lib/A.cs", "class A {}");
        repo.Write("src/Lib.Tests/T.cs", "class T {}");
        var files = Index(repo, "src/Lib/Lib.csproj", "src/Lib/A.cs", "src/Lib.Tests/T.cs");

        var inputs = Collect(Snapshots.Project(project), files);

        Assert.Contains(repo.Combine("src", "Lib", "A.cs"), inputs.Keys);
        Assert.DoesNotContain(repo.Combine("src", "Lib.Tests", "T.cs"), inputs.Keys);
    }

    [Fact]
    public void Collect_Should_HashImportsInRepository_When_ToolchainImportsAreRecordedByPath()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");
        var props = repo.Write("Directory.Build.props", "<Project />");
        var sdkTargets = Path.Combine(Snapshots.ToolchainRoot, "sdk", "11.0.100", "Sdk.targets");
        var packageTargets = Path.Combine(Snapshots.PackagesRoot, "some.package", "1.0.0", "build", "some.package.targets");

        var inputs = Collect(Snapshots.Project(project, imports: [props, sdkTargets, packageTargets]), Index(repo));

        Assert.True(inputs[props]);
        Assert.False(inputs[sdkTargets]);
        Assert.False(inputs[packageTargets]);
    }

    [Fact]
    public void Collect_Should_IncludeLinkedFile_When_ItemPointsOutsideProject()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");
        var shared = repo.Write("src/Shared/Shared.cs", "class Shared {}");

        var inputs = Collect(
            Snapshots.Project(project, items: [Snapshots.Item("Compile", "../Shared/Shared.cs", ("Link", "Shared.cs"))]),
            Index(repo));

        Assert.True(inputs[shared]);
    }

    [Fact]
    public void Collect_Should_SkipPluginAssembly_When_ProjectCachePluginItemPointsAtIt()
    {
        using var repo = new TestDirectory();
        using var plugins = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");
        var plugin = plugins.Write("a/ChilliCream.Build.Cache.dll", "plugin");

        var inputs = Collect(
            Snapshots.Project(project, items: [Snapshots.Item("ProjectCachePlugin", plugin, ("Mode", "ReadWrite"))]),
            Index(repo));

        Assert.DoesNotContain(plugin, inputs.Keys);
    }

    [Fact]
    public void Collect_Should_IncludeIgnoredFile_When_ItemPointsAtItInsideProject()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Web/Web.csproj", "<Project />");
        var local = repo.Write("src/Web/appsettings.local.json", "{}");

        var inputs = Collect(
            Snapshots.Project(project, items: [Snapshots.Item("None", "appsettings.local.json")]),
            Index(repo));

        Assert.True(inputs[local]);
    }

    [Fact]
    public void Collect_Should_SkipItems_When_TheyPointIntoAnyOutputFolder()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/App/App.csproj", "<Project />");
        repo.Write("src/App/obj/Debug/net10.0/App.dll", "own output");
        var analyzerOutput = repo.Write("src/Analyzers/bin/Debug/Analyzers.dll", "other project's output");
        var analyzers = Snapshots.Project(repo.Combine("src", "Analyzers", "Analyzers.csproj"));
        var app = Snapshots.Project(
            project,
            items:
            [
                // MSBuild keeps Windows separators in these values on every platform.
                Snapshots.Item("IntermediateAssembly", "obj\\Debug\\net10.0\\App.dll"),
                Snapshots.Item("None", analyzerOutput)
            ]);

        var inputs = InputFileCollector
            .Collect(app, Index(repo), InputFileCollector.GetOutputRoots([app, analyzers]))
            .ToDictionary(input => input.FullPath, input => input.HashContent);

        Assert.DoesNotContain(repo.Combine("src", "App", "obj", "Debug", "net10.0", "App.dll"), inputs.Keys);
        Assert.DoesNotContain(analyzerOutput, inputs.Keys);
    }

    [Fact]
    public void Collect_Should_SkipItem_When_ItIsNotAFile()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");

        var inputs = Collect(
            Snapshots.Project(project, items: [Snapshots.Item("PackageReference", "Newtonsoft.Json", ("Version", "13.0.3"))]),
            Index(repo));

        Assert.DoesNotContain(repo.Combine("src", "Lib", "Newtonsoft.Json"), inputs.Keys);
    }

    [Fact]
    public void Collect_Should_IncludeDirectoryConfigurationFiles_When_TheyExistUpToRoot()
    {
        using var parent = new TestDirectory();
        var outsideRepo = parent.Write(".editorconfig", "root = true");
        var repoRoot = parent.Combine("repo");
        var rootConfig = parent.Write("repo/.editorconfig", "root = true");
        var globalJson = parent.Write("repo/global.json", "{}");
        var rsp = parent.Write("repo/Directory.Build.rsp", "-graph");
        var projectConfig = parent.Write("repo/src/Lib/.editorconfig", "[*.cs]");
        var project = parent.Write("repo/src/Lib/Lib.csproj", "<Project />");

        var inputs = Collect(Snapshots.Project(project), new GitFileIndex(repoRoot, []));

        Assert.True(inputs[rootConfig]);
        Assert.True(inputs[globalJson]);
        Assert.True(inputs[rsp]);
        Assert.True(inputs[projectConfig]);
        Assert.DoesNotContain(outsideRepo, inputs.Keys);
    }

    [Fact]
    public void Collect_Should_IncludeAssetsFile_When_ProjectIsNotRestored()
    {
        using var repo = new TestDirectory();
        var project = repo.Write("src/Lib/Lib.csproj", "<Project />");

        var inputs = Collect(Snapshots.Project(project), Index(repo));

        Assert.True(inputs[repo.Combine("src", "Lib", "obj", "project.assets.json")]);
    }

    private static Dictionary<string, bool> Collect(Projects.ProjectSnapshot project, GitFileIndex files)
        => InputFileCollector
            .Collect(project, files, InputFileCollector.GetOutputRoots([project]))
            .ToDictionary(input => input.FullPath, input => input.HashContent);

    private static GitFileIndex Index(TestDirectory repo, params string[] files) => new(repo.Path, files);
}
