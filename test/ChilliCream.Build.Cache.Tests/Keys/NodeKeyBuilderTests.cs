using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Keys;

public class NodeKeyBuilderTests
{
    [Fact]
    public void Compute_Should_ReturnSameKey_When_InputsAreUnchanged()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var first = setup.Builder().Compute(setup.Project(), []);
        var second = setup.Builder().Compute(setup.Project(), []);

        Assert.Equal(first.Value, second.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_SourceFileChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var before = setup.Builder().Compute(setup.Project(), []);

        repo.Write("src/Lib/A.cs", "class A { int X; }");
        var after = setup.Builder().Compute(setup.Project(), []);

        Assert.NotEqual(before.Value, after.Value);
        Assert.Contains(KeyExplainer.Explain(before.Components, after.Components), line => line == "file changed: src/Lib/A.cs");
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_UntrackedFileIsAdded()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var before = setup.Builder().Compute(setup.Project(), []);

        repo.Write("src/Lib/B.cs", "class B {}");
        var after = setup.Builder(extraGitFiles: ["src/Lib/B.cs"]).Compute(setup.Project(), []);

        Assert.NotEqual(before.Value, after.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_EvaluatedPropertyChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var debug = setup.Builder().Compute(setup.Project(("Optimize", "false")), []);
        var optimized = setup.Builder().Compute(setup.Project(("Optimize", "true")), []);

        Assert.NotEqual(debug.Value, optimized.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_OnlySolutionPropertiesDiffer()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var fromProject = setup.Builder().Compute(setup.Project(("IsGraphBuild", "true")), []);
        var fromSolution = setup.Builder().Compute(
            setup.Project(("SolutionDir", repo.Path), ("SolutionName", "All"), ("CurrentSolutionConfigurationContents", "<SolutionConfiguration />")),
            []);

        Assert.Equal(fromProject.Value, fromSolution.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_EnvironmentDerivedPropertyChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var first = setup.Builder(environment: new() { ["SHLVL"] = "1" }).Compute(setup.Project(("SHLVL", "1")), []);
        var second = setup.Builder(environment: new() { ["SHLVL"] = "2" }).Compute(setup.Project(("SHLVL", "2")), []);

        Assert.Equal(first.Value, second.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_AllowlistedEnvironmentVariableChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var local = setup.Builder(environmentValues: [new("CI", null)]).Compute(setup.Project(), []);
        var ci = setup.Builder(environmentValues: [new("CI", "true")]).Compute(setup.Project(), []);

        Assert.NotEqual(local.Value, ci.Value);
        Assert.Contains(KeyExplainer.Explain(local.Components, ci.Components), line => line == "environment variable added: CI");
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_ItemMetadataChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var v1 = setup.Builder().Compute(setup.Project(items: [Snapshots.Item("PackageReference", "Foo", ("Version", "1.0.0"))]), []);
        var v2 = setup.Builder().Compute(setup.Project(items: [Snapshots.Item("PackageReference", "Foo", ("Version", "2.0.0"))]), []);

        Assert.NotEqual(v1.Value, v2.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_OnlyCachePluginSettingsChange()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var readWrite = setup.Builder().Compute(
            setup.Project(items: [Snapshots.Item("ProjectCachePlugin", "/plugins/a/ChilliCream.Build.Cache.dll", ("Mode", "ReadWrite"))]),
            []);
        var verify = setup.Builder().Compute(
            setup.Project(items: [Snapshots.Item("ProjectCachePlugin", "/plugins/b/ChilliCream.Build.Cache.dll", ("Mode", "Verify"), ("Explain", "true"))]),
            []);

        Assert.Equal(readWrite.Value, verify.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_HeadMovesAndProjectQueriesSourceControl()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var project = setup.Project(("EnableSourceControlManagerQueries", "true"));

        var before = setup.Builder(sourceRevision: "1111111111111111").Compute(project, []);
        var after = setup.Builder(sourceRevision: "2222222222222222").Compute(project, []);

        Assert.NotEqual(before.Value, after.Value);
        Assert.Contains(
            KeyExplainer.Explain(before.Components, after.Components),
            line => line == "source revision changed (git HEAD 111111111111 -> 222222222222)");
    }

    [Fact]
    public void Compute_Should_KeepKey_When_HeadMovesAndSourceControlQueriesAreOff()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var project = setup.Project(("EnableSourceControlManagerQueries", "false"));

        var before = setup.Builder(sourceRevision: "1111111111111111").Compute(project, []);
        var after = setup.Builder(sourceRevision: "2222222222222222").Compute(project, []);

        Assert.Equal(before.Value, after.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_DependencyKeyChanges()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var first = setup.Builder().Compute(setup.Project(), [new("src/Core/Core.csproj", "key-1")]);
        var second = setup.Builder().Compute(setup.Project(), [new("src/Core/Core.csproj", "key-2")]);

        Assert.NotEqual(first.Value, second.Value);
    }

    [Theory]
    [InlineData("salt")]
    [InlineData("toolchain")]
    [InlineData("root")]
    public void Compute_Should_ChangeKey_When_BuildWideComponentChanges(string component)
    {
        using var repo = new TestDirectory();
        using var otherRoot = new TestDirectory();
        var setup = Setup.Create(repo);
        var baseline = setup.Builder().Compute(setup.Project(), []);

        var changed = component switch
        {
            "salt" => setup.Builder(salt: "v2").Compute(setup.Project(), []),
            "toolchain" => setup.Builder(toolchain: "msbuild 18.12").Compute(setup.Project(), []),
            _ => setup.Builder(workTreeRoot: otherRoot.Path).Compute(setup.Project(), [])
        };

        Assert.NotEqual(baseline.Value, changed.Value);
    }

    [Fact]
    public void Compute_Should_RecordInputStamps_When_FilesAreHashed()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var key = setup.Builder().Compute(setup.Project(), []);

        Assert.Equal(FileStamp.Of(repo.Combine("src", "Lib", "A.cs")), key.InputStamps[repo.Combine("src", "Lib", "A.cs")]);
    }

    [Fact]
    public void Compute_Should_RecordProperties_When_ExplainingInDetail()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var first = setup.Builder(recordProperties: true).Compute(setup.Project(("Optimize", "false")), []);
        var second = setup.Builder(recordProperties: true).Compute(setup.Project(("Optimize", "true")), []);

        Assert.Contains(
            KeyExplainer.Explain(first.Components, second.Components),
            line => line == "property changed: Optimize 'false' -> 'true'");
    }

    [Fact]
    public void GetLabel_Should_ShowKeyedGlobalProperties_When_NodeHasThem()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var project = Snapshots.Project(
            setup.ProjectPath,
            globalProperties: [("TargetFramework", "net9.0"), ("SolutionDir", repo.Path)]);

        Assert.Equal("src/Lib/Lib.csproj (TargetFramework=net9.0)", setup.Builder().GetLabel(project));
    }

    [Fact]
    public void Compute_Should_KeepKey_When_SharedRootCasingDiffers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows paths are case-insensitive.");
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var first = setup.Builder(sharedRoot: @"C:\w\.git").Compute(setup.Project(), []);
        var second = setup.Builder(sharedRoot: @"c:\W\.GIT").Compute(setup.Project(), []);

        Assert.Equal(first.Value, second.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_NoRootPropertyDiffersOnlyByWorktree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path forms.");
        using var main = new TestDirectory();
        using var linked = new TestDirectory();
        var first = Setup.Create(main);
        var second = Setup.Create(linked);
        static string NoRoot(string path) => path[Path.GetPathRoot(path)!.Length..];

        var a = first.Builder(sharedRoot: @"C:\w\.git")
            .Compute(first.Project(("MSBuildProjectDirectoryNoRoot", NoRoot(main.Combine("src", "Lib")))), []);
        var b = second.Builder(sharedRoot: @"C:\w\.git")
            .Compute(second.Project(("MSBuildProjectDirectoryNoRoot", NoRoot(linked.Combine("src", "Lib")))), []);

        Assert.Equal(a.Value, b.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_PathPropertiesDifferOnlyByWorktree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path forms.");
        using var main = new TestDirectory();
        using var linked = new TestDirectory();
        var first = Setup.Create(main);
        var second = Setup.Create(linked);

        var a = first.Builder(sharedRoot: @"C:\w\.git")
            .Compute(first.Project(("TargetPath", main.Combine("src", "Lib", "bin", "Debug", "net10.0", "Lib.dll"))), []);
        var b = second.Builder(sharedRoot: @"C:\w\.git")
            .Compute(second.Project(("TargetPath", linked.Combine("src", "Lib", "bin", "Debug", "net10.0", "Lib.dll"))), []);

        Assert.Equal(a.Value, b.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_OnlyTheNewestImportDiffers()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);
        var obj = repo.Combine("src", "Lib", "obj");

        // MSBuild points MSBuildAllProjects at the most recently written import. Restore writes
        // nuget.g.props and nuget.g.targets within one clock tick, so which one wins varies.
        var props = setup.Builder().Compute(setup.Project(("MSBuildAllProjects", Path.Combine(obj, "Lib.csproj.nuget.g.props"))), []);
        var targets = setup.Builder().Compute(setup.Project(("MSBuildAllProjects", Path.Combine(obj, "Lib.csproj.nuget.g.targets"))), []);

        Assert.Equal(props.Value, targets.Value);
    }

    [Fact]
    public void Compute_Should_KeepKey_When_PathOutsideWorktreeDiffersOnlyInCasing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows paths are case-insensitive.");
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        // The SDK probes every ancestor folder for .globalconfig, spelled the way the build's
        // working directory was typed.
        var first = setup.Builder(sharedRoot: @"C:\w\.git")
            .Compute(setup.Project(items: [Snapshots.Item("GlobalAnalyzerConfigFiles", @"C:\Users\.globalconfig")]), []);
        var second = setup.Builder(sharedRoot: @"C:\w\.git")
            .Compute(setup.Project(items: [Snapshots.Item("GlobalAnalyzerConfigFiles", @"C:\USERS\.globalconfig")]), []);

        Assert.Equal(first.Value, second.Value);
    }

    [Fact]
    public void Compute_Should_ChangeKey_When_NonPathValueDiffersOnlyInCasing()
    {
        using var repo = new TestDirectory();
        var setup = Setup.Create(repo);

        var lower = setup.Builder(sharedRoot: @"C:\w\.git").Compute(setup.Project(("DefineConstants", "beta")), []);
        var upper = setup.Builder(sharedRoot: @"C:\w\.git").Compute(setup.Project(("DefineConstants", "BETA")), []);

        Assert.NotEqual(lower.Value, upper.Value);
    }

    [Fact]
    public void EntryKey_Should_DependOnlyOnNodeKey_When_Computed()
    {
        var key = new NodeKey(
            "node",
            new KeyComponents("x", "t", new Dictionary<string, string>(), "p", "i", new Dictionary<string, string>(), new Dictionary<string, string>(), null),
            new Dictionary<string, FileStamp>());

        var same = key with { Components = key.Components with { Label = "other" } };
        var different = key with { Value = "other-node" };

        Assert.Equal(key.EntryKey, same.EntryKey);
        Assert.NotEqual(key.EntryKey, different.EntryKey);
    }

    private sealed record Setup(TestDirectory Repo, string ProjectPath)
    {
        public static Setup Create(TestDirectory repo)
        {
            var project = repo.Write("src/Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            repo.Write("src/Lib/A.cs", "class A {}");
            repo.Write(".editorconfig", "root = true");
            return new Setup(repo, project);
        }

        public ProjectSnapshot Project(params (string Name, string Value)[] properties)
            => Snapshots.Project(ProjectPath, properties);

        public ProjectSnapshot Project(IEnumerable<ItemSnapshot> items)
            => Snapshots.Project(ProjectPath, items: items);

        public NodeKeyBuilder Builder(
            string[]? extraGitFiles = null,
            Dictionary<string, string>? environment = null,
            KeyValuePair<string, string?>[]? environmentValues = null,
            string salt = "",
            string toolchain = "msbuild 18.11",
            string? workTreeRoot = null,
            bool recordProperties = false,
            string? sourceRevision = null,
            string? sharedRoot = null)
        {
            var gitFiles = new[] { "src/Lib/Lib.csproj", "src/Lib/A.cs", ".editorconfig" }.Concat(extraGitFiles ?? []);
            var files = new GitFileIndex(workTreeRoot ?? Repo.Path, gitFiles);
            var context = new KeyContext(
                files,
                FileHashCache.CreateEmpty(),
                new PropertyFilter([], environment ?? []),
                toolchain,
                salt,
                environmentValues ?? [],
                InputFileCollector.GetOutputRoots([Project()]),
                sourceRevision);
            return new NodeKeyBuilder(context, recordProperties, sharedRoot);
        }
    }
}
