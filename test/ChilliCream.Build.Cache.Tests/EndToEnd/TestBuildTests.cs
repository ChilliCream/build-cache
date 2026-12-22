namespace ChilliCream.Build.Cache.EndToEnd;

/// <summary>
/// Real <c>dotnet test</c> runs, with VSTest and with Microsoft.Testing.Platform, against test
/// projects that reference a <c>Lib</c> project.
/// </summary>
public class TestBuildTests
{
    private const string ExpectedValueVariable = "EXPECTED_VALUE";

    private const string ProbeSource = """
        using System;
        using Xunit;

        public class Probe
        {
            [Fact]
            public void Check()
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "ran.txt"), "ran");
                Assert.Equal(Environment.GetEnvironmentVariable("EXPECTED_VALUE"), Lib.Value.Get().ToString());
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Test_Should_ReuseCompilationAndRunTestsAgain_When_OutputsWereDeleted(bool useMtp)
    {
        using var workspace = CreateWorkspace(useMtp);
        workspace.SetEnvironment(ExpectedValueVariable, "1");
        string[] testProject = useMtp ? ["--project", "App/App.csproj"] : ["App/App.csproj"];
        BuildOutcome RunTests(params string[] arguments) => RunDotnetTest(workspace, testProject, arguments);
        var compiledMarker = workspace.GetPath("App.net10.0.compiled");

        // The first run compiles the projects and stores them in the cache.
        var first = RunTests();
        AssertSucceeded(first);
        Assert.Equal(2, workspace.EntryCount);
        Assert.True(File.Exists(compiledMarker));

        // --no-build must not restore anything from the cache.
        File.Delete(compiledMarker);
        workspace.WipeOutputs();
        var noBuild = RunTests("--no-build");
        Assert.NotEqual(0, noBuild.ExitCode);
        Assert.False(File.Exists(workspace.GetPath("App/bin/Debug/net10.0/App.dll")));
        Assert.False(File.Exists(compiledMarker));

        // The restored outputs still run the tests, so a failing test fails the run.
        workspace.SetEnvironment(ExpectedValueVariable, "2");
        var failing = RunTests();
        Assert.NotEqual(0, failing.ExitCode);
        Assert.Contains("Probe.Check", failing.Output);
        Assert.False(File.Exists(compiledMarker));

        // With the test build cache turned off, the projects compile again.
        workspace.SetEnvironment(ExpectedValueVariable, "1");
        AssertSucceeded(workspace.RunTool("tests", "off", "--global"));
        workspace.WipeOutputs();
        var disabled = RunTests();
        AssertSucceeded(disabled);
        Assert.True(File.Exists(compiledMarker));
        File.Delete(compiledMarker);

        // Turned on again, the outputs come from the cache.
        AssertSucceeded(workspace.RunTool("tests", "on"));
        workspace.WipeOutputs();
        var enabled = RunTests();
        AssertSucceeded(enabled);
        Assert.False(File.Exists(compiledMarker));

        // Changing Lib misses the cache and compiles again.
        workspace.SetEnvironment(ExpectedValueVariable, "2");
        workspace.SetLibValue("2");
        var changed = RunTests();
        AssertSucceeded(changed);
        Assert.True(File.Exists(compiledMarker));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Test_Should_RestoreEveryProjectAndRunTestsAgain_When_SolutionOutputsWereDeleted(bool useMtp, bool multiTarget)
    {
        using var workspace = CreateWorkspace(useMtp, multiTarget, withSecondProject: true);
        workspace.SetEnvironment(ExpectedValueVariable, "1");
        string[] testSolution = useMtp ? ["--solution", "Tests.slnx"] : ["Tests.slnx"];
        BuildOutcome RunTests() => RunDotnetTest(workspace, testSolution, "-v:n");
        var expectedHits = multiTarget ? 6 : 3;
        var testProjects = new[] { "App", "Second" };
        var frameworks = multiTarget ? new[] { "net10.0", "net11.0" } : ["net10.0"];

        var first = RunTests();
        AssertSucceeded(first);
        Assert.Equal(expectedHits, workspace.EntryCount);

        foreach (var file in Directory.GetFiles(workspace.Root, "*.compiled"))
        {
            File.Delete(file);
        }

        workspace.WipeOutputs("Lib", "App", "Second");
        var restored = RunTests();

        AssertSucceeded(restored);
        Assert.Contains($"ChilliCream.Build.Cache: {expectedHits} hits", restored.Output);
        Assert.Empty(Directory.GetFiles(workspace.Root, "*.compiled"));
        foreach (var project in testProjects)
        {
            foreach (var framework in frameworks)
            {
                Assert.True(File.Exists(workspace.GetPath($"{project}/bin/Debug/{framework}/ran.txt")));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Test_Should_ReuseCompilationInLinkedWorktree_When_SharingIsEnabled(bool useMtp)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The relative layout requires Unix.");
        using var workspace = CreateWorkspace(useMtp);
        workspace.RemoveRepositoryPlugin();
        workspace.SetEnvironment(ExpectedValueVariable, "1");
        AssertSucceeded(workspace.RunTool("install"));
        AssertSucceeded(workspace.RunTool("worktrees", "on"));
        TestSupport.GitCommand.Run(workspace.Root, "add", "-A");
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "-m", "test projects");
        using var linked = new TestSupport.TestDirectory();
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", "--detach", linked.Path);

        string[] project = useMtp ? ["--project", "App/App.csproj"] : ["App/App.csproj"];
        AssertSucceeded(RunDotnetTest(workspace, project, "-v:n"));
        var restored = workspace.DotnetIn(linked.Path, ["test", .. project, "-v:n"]);

        AssertSucceeded(restored);
        Assert.Contains("ChilliCream.Build.Cache: 2 hits", restored.Output);
        Assert.Empty(Directory.GetFiles(linked.Path, "*.compiled"));
        Assert.True(File.Exists(linked.Combine("artifacts", "App", "Debug", "net10.0", "ran.txt")));
    }

    [Fact]
    public void Test_Should_ReuseTheEntriesOfTheBuild_When_OnlyVSTestRunOptionsDiffer()
    {
        using var workspace = CreateWorkspace(useMtp: false);
        workspace.SetEnvironment(ExpectedValueVariable, "1");
        var ranMarker = workspace.GetPath("App/bin/Debug/net10.0/ran.txt");
        BuildOutcome RunTests(params string[] arguments) => RunDotnetTest(workspace, ["App/App.csproj"], ["-v:n", .. arguments]);

        // MSBuild sometimes provides no graph (dotnet/msbuild#15310) and one project is not cached.
        // So this populates the cache until it has both entries, and asserts misses instead of hits.
        for (var attempt = 0; attempt < 5 && workspace.EntryCount < 2; attempt++)
        {
            AssertSucceeded(workspace.Build());
        }

        Assert.Equal(2, workspace.EntryCount);

        var filtered = RunTests("--filter", "FullyQualifiedName~Probe");

        AssertSucceeded(filtered);
        filtered.AssertCounts(misses: 0);
        Assert.True(File.Exists(ranMarker));

        // The runner still gets the options: this filter selects no test, and the results file is written.
        File.Delete(ranMarker);
        var unmatched = RunTests("--filter", "FullyQualifiedName~Missing");
        unmatched.AssertCounts(misses: 0);
        Assert.False(File.Exists(ranMarker));

        var logged = RunTests("--logger", "trx;LogFileName=run.trx", "--results-directory", workspace.GetPath("results"), "--blame-hang-timeout", "5m");
        AssertSucceeded(logged);
        logged.AssertCounts(misses: 0);
        Assert.True(File.Exists(workspace.GetPath("results/run.trx")));
        Assert.Equal(2, workspace.EntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Test_Should_RunTheLatestBuild_When_CacheIsTurnedOffForOneInvocation(bool useMtp)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The relative layout requires Unix.");
        const string cacheOff = "-p:ChilliCreamBuildCacheEnabled=false";
        using var workspace = CreateWorkspace(useMtp);
        workspace.RemoveRepositoryPlugin();
        AssertSucceeded(workspace.RunTool("install"));
        AssertSucceeded(workspace.RunTool("worktrees", "on"));
        string[] project = useMtp ? ["--project", "App/App.csproj"] : ["App/App.csproj"];
        BuildOutcome RunBuiltTests(params string[] arguments) => RunDotnetTest(workspace, project, ["--no-build", .. arguments]);

        // Built without the cache, changed, built with the cache, tested without it.
        AssertSucceeded(workspace.Build(cacheOff));
        workspace.SetLibValue("2");
        AssertSucceeded(workspace.Build());
        workspace.SetEnvironment(ExpectedValueVariable, "2");
        AssertSucceeded(RunBuiltTests(cacheOff));

        // The other way around.
        workspace.SetLibValue("3");
        AssertSucceeded(workspace.Build(cacheOff));
        workspace.SetEnvironment(ExpectedValueVariable, "3");
        AssertSucceeded(RunBuiltTests());
        Assert.False(Directory.Exists(workspace.GetPath("App/bin")));

        // Turning sharing off for one invocation is what brings the SDK layout back.
        const string sharingOff = "-p:ChilliCreamBuildCacheShareWorktrees=false";
        AssertSucceeded(workspace.Build(sharingOff));
        AssertSucceeded(RunBuiltTests(sharingOff));
        Assert.True(File.Exists(workspace.GetPath("App/bin/Debug/net10.0/App.dll")));
    }

    private static BuildWorkspace CreateWorkspace(bool useMtp, bool multiTarget = false, bool withSecondProject = false)
    {
        var workspace = BuildWorkspace.Create();
        if (useMtp)
        {
            workspace.Write("global.json", """{"test":{"runner":"Microsoft.Testing.Platform"}}""");
        }

        workspace.Write("Directory.Build.props", """
            <Project>
              <PropertyGroup>
                <NuGetAudit>false</NuGetAudit>
              </PropertyGroup>
            </Project>
            """);

        var frameworks = GetFrameworksXml(multiTarget);
        if (multiTarget)
        {
            workspace.Write("Lib/Lib.csproj", CreateLibProjectXml(frameworks));
        }

        var testProjectXml = CreateTestProjectXml(frameworks, useMtp);
        workspace.Write("App/App.csproj", testProjectXml);
        workspace.Write("App/Program.cs", ProbeSource);
        if (withSecondProject)
        {
            workspace.Write("Second/Second.csproj", testProjectXml);
            workspace.Write("Second/Program.cs", ProbeSource);
            workspace.Write("Tests.slnx", """
                <Solution>
                  <Project Path="App/App.csproj" />
                  <Project Path="Second/Second.csproj" />
                  <Project Path="Lib/Lib.csproj" />
                </Solution>
                """);
        }

        return workspace;
    }

    private static string GetFrameworksXml(bool multiTarget)
        => multiTarget
            ? "<TargetFrameworks>net10.0;net11.0</TargetFrameworks>"
            : "<TargetFramework>net10.0</TargetFramework>";

    private static string CreateLibProjectXml(string frameworksXml)
        => $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>{frameworksXml}</PropertyGroup>
              <Target Name="RecordCompilation" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="../Lib.$(TargetFramework).compiled" Lines="compiled" />
              </Target>
            </Project>
            """;

    private static string CreateTestProjectXml(string frameworksXml, bool useMtp)
    {
        var runnerPackages = useMtp
            ? """<PackageReference Include="xunit.v3.mtp-v2" Version="3.2.2" />"""
            : """
              <PackageReference Include="xunit.v3" Version="3.1.0" />
              <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
              <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
              """;

        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {frameworksXml}
                <OutputType>Exe</OutputType>
                <UseMicrosoftTestingPlatformRunner>{useMtp}</UseMicrosoftTestingPlatformRunner>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Lib/Lib.csproj" />
                {runnerPackages}
              </ItemGroup>
              <Target Name="RecordCompilation" BeforeTargets="CoreCompile">
                <WriteLinesToFile File="../$(MSBuildProjectName).$(TargetFramework).compiled" Lines="compiled" />
              </Target>
            </Project>
            """;
    }

    private static BuildOutcome RunDotnetTest(BuildWorkspace workspace, string[] testTarget, params string[] arguments)
        => workspace.Dotnet(["test", .. testTarget, .. arguments]);

    private static void AssertSucceeded(BuildOutcome outcome)
        => Assert.True(outcome.ExitCode == 0, outcome.Output);
}
