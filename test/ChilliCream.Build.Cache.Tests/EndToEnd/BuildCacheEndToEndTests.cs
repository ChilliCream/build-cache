namespace ChilliCream.Build.Cache.EndToEnd;

/// <summary>
/// Real <c>dotnet build</c> runs against a two-project repository.
/// </summary>
public class BuildCacheEndToEndTests
{
    [Fact]
    public void Build_Should_RestoreOutputsWithoutCompiling_When_OutputsWereDeleted()
    {
        using var workspace = BuildWorkspace.Create();
        var first = workspace.Build();
        workspace.WipeOutputs();

        var second = workspace.Build();

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(2, first.RequireSummary().Stored);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(2, second.RequireSummary().Hits);
        Assert.Equal(0, second.RequireSummary().Misses);
        second.AssertCompilerRuns(0);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_StayUpToDateWithoutCache_When_OutputsWereRestored()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Build();
        workspace.WipeOutputs();
        workspace.Build();

        var plain = workspace.BuildWithoutCache();

        Assert.Equal(0, plain.ExitCode);
        Assert.Null(plain.Summary);
        plain.AssertCompilerRuns(0);
        plain.AssertCopiedFiles(0);
    }

    [Theory]
    [InlineData("2", "System.Console.WriteLine(Lib.Value.Get());")]
    [InlineData("2; public static int Other => 5", "System.Console.WriteLine(Lib.Value.Get() + Lib.Value.Other);")]
    public void Build_Should_StayUpToDateWithoutCache_When_EarlierStateIsRestoredAfterAnEdit(string editedValue, string editedProgram)
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Build();
        workspace.SetLibValue(editedValue);
        workspace.Write("App/Program.cs", editedProgram + "\n");
        var edited = workspace.Build();

        // Like a checkout back to the first state: the old content returns with a new timestamp.
        workspace.SetLibValue("1");
        workspace.Write("App/Program.cs", "System.Console.WriteLine(Lib.Value.Get());\n");
        var restored = workspace.Build();
        var plain = workspace.BuildWithoutCache();

        Assert.Equal(0, edited.ExitCode);
        restored.AssertCounts(hits: 2, misses: 0);
        restored.AssertCompilerRuns(0);
        Assert.Equal(0, plain.ExitCode);
        plain.AssertCompilerRuns(0);
        plain.AssertCopiedFiles(0);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_StayUpToDateWithoutCache_When_OnlyOneProjectsOutputsWereDeleted()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Build();
        workspace.WipeOutputs("App");
        workspace.Build();

        var plain = workspace.BuildWithoutCache();

        plain.AssertCompilerRuns(0);
        plain.AssertCopiedFiles(0);
    }

    [Fact]
    public void Build_Should_LinkOutputFolderAssemblies_When_OutputsWereRestored()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        var first = workspace.Build();
        workspace.WipeOutputs();

        var restored = workspace.Build("-p:ChilliCreamBuildCacheCloneFiles=false");

        // Lib.dll and Lib.pdb in both output folders, App.dll and App.pdb, and the package assembly.
        Assert.Equal(0, first.RequireSummary().LinkedFiles);
        Assert.True(restored.RequireSummary().LinkedFiles >= 7, restored.Output);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_RepairOutputAndKeepStoreIntact_When_LinkedFileWasChangedInPlace()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.WipeOutputs();
        workspace.Build();
        var linked = workspace.GetPath("App/bin/Debug/net10.0/Lib.dll");
        var original = File.ReadAllBytes(linked);

        // What a tool that edits an assembly in its output folder would do.
        using (var stream = new FileStream(linked, FileMode.Open, FileAccess.Write))
        {
            stream.Write("corrupted"u8);
        }

        var repaired = workspace.Build();
        workspace.WipeOutputs();
        var again = workspace.Build();

        repaired.AssertCounts(hits: 2, misses: 0);
        Assert.Equal(original, File.ReadAllBytes(linked));
        again.AssertCounts(hits: 2, misses: 0);
        Assert.Equal(original, File.ReadAllBytes(linked));
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_StayUpToDateWithoutCache_When_BuildHardLinksItsCopies()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.UseHardLinksForCopies();
        workspace.Build();
        workspace.WipeOutputs();
        var restored = workspace.Build();

        var plain = workspace.BuildWithoutCache();
        workspace.SetLibValue("2");
        var rebuilt = workspace.BuildWithoutCache();
        workspace.SetLibValue("1");
        var back = workspace.Build();

        restored.AssertCounts(hits: 2, misses: 0);
        plain.AssertCompilerRuns(0);
        plain.AssertCopiedFiles(0);
        Assert.Equal(0, rebuilt.ExitCode);
        back.AssertCounts(hits: 2, misses: 0);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_UseCache_When_PluginIsReferencedAsPackageAndProjectIsMultiTargeted()
    {
        using var workspace = BuildWorkspace.CreateWithPackageReference();
        var first = workspace.Build();
        workspace.WipeOutputs();

        var restored = workspace.Build();
        var printed = workspace.RunApp();
        workspace.WipeOutputs();
        var libOnly = workspace.BuildLib();

        // App and one build of Lib per target framework.
        first.AssertCounts(hits: 0, misses: 3, stored: 3);
        Assert.Equal(0, first.ExitCode);
        restored.AssertCounts(hits: 3, misses: 0);
        restored.AssertCompilerRuns(0);
        Assert.Equal("1", printed);

        // Built on its own, Lib starts with an outer build, which gets the plugin from the
        // package's buildMultiTargeting folder.
        Assert.Equal(0, libOnly.ExitCode);
        libOnly.AssertCounts(hits: 2, misses: 0);
        libOnly.AssertCompilerRuns(0);
        Assert.False(Directory.Exists(workspace.GetPath(".plugin-a")));
    }

    [Fact]
    public void Build_Should_HardLinkCopiedDependencies_When_RepositoryDoesNotSetTheProperty()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);

        var withCache = workspace.Build();
        workspace.WipeOutputs();
        var withoutCache = workspace.BuildWithoutCache();

        // Lib.dll and Lib.pdb into App's output folder, and the package assembly.
        Assert.Equal(0, withCache.ExitCode);
        Assert.True(withCache.HardLinkedCopies >= 3, withCache.Output);
        Assert.True(withoutCache.HardLinkedCopies >= 3, withoutCache.Output);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_CopyDependencies_When_RepositoryTurnsHardLinksOff()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Write(
            "Directory.Build.props",
            "<Project><PropertyGroup><CreateHardLinksForCopyLocalIfPossible>false</CreateHardLinksForCopyLocalIfPossible></PropertyGroup></Project>\n");

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(0, outcome.HardLinkedCopies);
        Assert.True(outcome.CopiedFiles >= 3, outcome.Output);
    }

    [Fact]
    public void Build_Should_ServeHits_When_OnlyHeadCommitChanges()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "--allow-empty", "-m", "empty");

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        outcome.AssertCounts(hits: 2);
        Assert.DoesNotContain(
            "+",
            File.ReadAllText(Path.Combine(workspace.Root, "Lib", "obj", "Debug", "net10.0", "Lib.AssemblyInfo.cs")).Split("InformationalVersionAttribute(\"")[1].Split('"')[0]);
    }

    [Fact]
    public void Build_Should_MissAfterCommit_When_SourceRevisionIsKept()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build("-p:ChilliCreamBuildCacheKeepSourceRevision=true");
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "--allow-empty", "-m", "empty");

        var outcome = workspace.Build("-p:ChilliCreamBuildCacheKeepSourceRevision=true");

        Assert.Equal(0, outcome.ExitCode);
        outcome.AssertCounts(misses: 2);
    }

    [Theory]
    [InlineData("--disable-build-servers")]
    [InlineData("-p:UseSharedCompilation=false")]
    public void Build_Should_ReuseEntries_When_CompilerServerIsTurnedOff(string argument)
    {
        using var workspace = BuildWorkspace.Create();
        workspace.PopulateCache();

        var outcome = workspace.Build(argument);

        Assert.Equal(0, outcome.ExitCode);
        outcome.AssertCounts(misses: 0);
        Assert.Equal(2, workspace.EntryCount);
    }

    [Fact]
    public void Build_Should_RebuildProjectAndDependents_When_SourceChanges()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.SetLibValue("2");

        var changed = workspace.Build();

        Assert.Equal(0, changed.ExitCode);
        Assert.Equal(2, changed.RequireSummary().Misses);
        Assert.Equal(2, changed.RequireSummary().Stored);
        Assert.Equal("2", workspace.RunApp());

        workspace.SetLibValue("1");
        var reverted = workspace.Build();

        Assert.Equal(2, reverted.RequireSummary().Hits);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_ServeDependencyAndRebuildDependent_When_OnlyDependentChanges()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.WipeOutputs();
        workspace.Write("App/Program.cs", "System.Console.WriteLine(Lib.Value.Get() + 40);\n");

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(1, outcome.RequireSummary().Hits);
        Assert.Equal(1, outcome.RequireSummary().Misses);
        Assert.Equal("41", workspace.RunApp());
    }

    [Theory]
    [InlineData(".editorconfig", "[*.cs]\nindent_size = 4\n")]
    [InlineData("Directory.Build.props", "<Project><PropertyGroup><Deterministic>true</Deterministic></PropertyGroup></Project>\n")]
    public void Build_Should_RebuildAllProjects_When_ConfigurationUpTheTreeChanges(string file, string content)
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.Write(file, content);

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(2, outcome.RequireSummary().Misses);
    }

    [Fact]
    public void Build_Should_RebuildLib_When_UntrackedSourceFileIsAdded()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.Write("Lib/Extra.cs", "namespace Lib;\n\npublic static class Extra;\n");

        var outcome = workspace.Build();

        Assert.Equal(2, outcome.RequireSummary().Misses);
    }

    [Fact]
    public void Build_Should_StoreNothing_When_BuildFails()
    {
        using var workspace = BuildWorkspace.Create(libValue: "not valid C#");

        var failed = workspace.Build();

        Assert.NotEqual(0, failed.ExitCode);
        Assert.Equal(0, failed.RequireSummary().Stored);
        Assert.Equal(0, workspace.EntryCount);

        workspace.SetLibValue("1");
        var fixedBuild = workspace.Build();

        Assert.Equal(0, fixedBuild.ExitCode);
        Assert.Equal(2, fixedBuild.RequireSummary().Stored);
    }

    [Fact]
    public void Pack_Should_NeitherStoreNorServe_When_TargetIsNotBuild()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        var entries = workspace.EntryCount;

        var pack = workspace.Dotnet("pack", "Lib/Lib.csproj", "-v:n");

        Assert.Equal(0, pack.ExitCode);
        Assert.Equal(0, pack.RequireSummary().Hits);
        Assert.Equal(0, pack.RequireSummary().Stored);
        Assert.True(pack.RequireSummary().NotCacheable > 0);
        Assert.Equal(entries, workspace.EntryCount);
    }

    [Fact]
    public void Build_Should_ReportUncacheable_When_ProjectWritesIntoItsSourceFolder()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Write(
            "Lib/Directory.Build.targets",
            """
            <Project>
              <Import Project="../Directory.Build.targets" />
              <Target Name="WriteIntoSources" AfterTargets="Build">
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/written.txt" Lines="generated" Overwrite="true" />
                <ItemGroup>
                  <FileWrites Include="$(MSBuildProjectDirectory)/written.txt" />
                </ItemGroup>
                <WriteLinesToFile File="$(IntermediateOutputPath)$(MSBuildProjectFile).FileListAbsolute.txt" Lines="@(FileWrites->'%(FullPath)')" Overwrite="true" />
              </Target>
            </Project>
            """);

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(1, outcome.RequireSummary().Uncacheable);
        Assert.Contains("written.txt", outcome.Output);
    }

    [Fact]
    public void Build_Should_AlwaysBuildProject_When_ProjectOptsOut()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Write("Lib/Directory.Build.props", "<Project><PropertyGroup><ChilliCreamBuildCacheEnabled>false</ChilliCreamBuildCacheEnabled></PropertyGroup></Project>\n");
        workspace.Build();
        workspace.WipeOutputs();

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.DoesNotContain("caching is off", outcome.Output);
        Assert.Equal(1, outcome.RequireSummary().Hits);
        Assert.Equal(0, outcome.RequireSummary().Misses);
        outcome.AssertCompilerRuns(1);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_ReportNoFindings_When_VerifyingDeterministicProjects()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.WipeOutputs();

        var verify = workspace.Build("-p:ChilliCreamBuildCacheMode=Verify");

        Assert.Equal(0, verify.ExitCode);
        Assert.Equal(2, verify.RequireSummary().Verified);
        Assert.Empty(verify.VerifyFindings);
    }

    [Fact]
    public void Build_Should_ReportFinding_When_VerifyingNonDeterministicOutput()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Write(
            "Lib/Directory.Build.targets",
            """
            <Project>
              <Import Project="../Directory.Build.targets" />
              <Target Name="WriteRandomOutput" AfterTargets="Build">
                <WriteLinesToFile File="$(OutputPath)random.txt" Lines="$([System.Guid]::NewGuid())" Overwrite="true" />
              </Target>
            </Project>
            """);
        workspace.Build();
        workspace.WipeOutputs();

        var verify = workspace.Build("-p:ChilliCreamBuildCacheMode=Verify");

        Assert.Equal(0, verify.ExitCode);
        var finding = Assert.Single(verify.VerifyFindings);
        Assert.Contains("random.txt", finding);
    }

    [Fact]
    public void Build_Should_ServeHits_When_MSBuildServerIsRunning()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.BuildWithServer();
        workspace.WipeOutputs();

        var second = workspace.BuildWithServer();

        // A new plugin path rewrites Directory.Build.targets, an input of every key, so the next
        // build misses; the one after must be served by the plugin loaded from the new path.
        workspace.UsePlugin(".plugin-b");
        var afterPluginMove = workspace.BuildWithServer();
        workspace.WipeOutputs();
        var fromNewPlugin = workspace.BuildWithServer();

        Assert.Equal(0, second.ExitCode);
        second.AssertCounts(hits: 2);
        Assert.Equal(0, afterPluginMove.ExitCode);
        afterPluginMove.AssertCounts(misses: 2, stored: 2);
        Assert.Equal(0, fromNewPlugin.ExitCode);
        fromNewPlugin.AssertCounts(hits: 2);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_ShareStoreButNotEntries_When_BuildingInSecondWorktree()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        var entries = workspace.EntryCount;
        var worktree = Path.Combine(workspace.Root, "..", Path.GetFileName(workspace.Root) + "-wt");
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", worktree);
        try
        {
            CopyPlugin(workspace.Root, worktree);

            var outcome = workspace.BuildIn(worktree);

            Assert.Equal(0, outcome.ExitCode);
            Assert.Equal(0, outcome.RequireSummary().Hits);
            Assert.Equal(2, outcome.RequireSummary().Stored);
            Assert.Equal(entries + 2, workspace.EntryCount);
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public void Build_Should_ShareEntries_When_ProjectsHaveStaticWebAssets()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Sharing requires Unix.");
        using var workspace = BuildWorkspace.Create();
        workspace.SetEnvironment("ChilliCreamBuildCacheShareWorktrees", "true");
        foreach (var (project, sdk) in new[] { ("Lib", "Microsoft.NET.Sdk.Razor"), ("App", "Microsoft.NET.Sdk.Web") })
        {
            var file = workspace.GetPath($"{project}/{project}.csproj");
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"Microsoft.NET.Sdk\"", $"\"{sdk}\"", StringComparison.Ordinal));
            workspace.Write($"{project}/wwwroot/{project}.txt", project);
        }

        TestSupport.GitCommand.Run(workspace.Root, "add", "-A");
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "-m", "static web assets");
        workspace.PopulateCache();
        var worktree = workspace.Root + "-web";
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", "--detach", worktree);
        try
        {
            CopyPlugin(workspace.Root, worktree);

            var outcome = workspace.BuildIn(worktree);

            Assert.True(outcome.ExitCode == 0, outcome.Output);
            outcome.AssertCounts(misses: 0);
            foreach (var manifest in new[]
            {
                "App/bin/Debug/net10.0/App.staticwebassets.runtime.json",
                "App/obj/Debug/net10.0/staticwebassets.build.json",
                "App/obj/Debug/net10.0/staticwebassets.development.json",
                "Lib/obj/Debug/net10.0/staticwebassets.pack.json"
            })
            {
                var content = File.ReadAllText(Path.Combine(worktree, manifest));
                Assert.Contains(worktree + "/Lib/wwwroot/", content);
                Assert.DoesNotContain(workspace.Root + "/", content);
            }
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public void RelativeWorktrees_Should_RestoreAndReadFixtureFromCurrentCheckout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Sharing requires Unix.");
        using var workspace = BuildWorkspace.Create();
        workspace.Write("App/Program.cs", """
            using System.IO;
            using System.Runtime.CompilerServices;
            static string Here([CallerFilePath] string path = "") => path;
            System.Console.WriteLine(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Here())!, "fixture.txt")));
            """);
        workspace.Append(".gitignore", "artifacts/\nfixture.txt\n");
        workspace.Write("App/fixture.txt", "second");
        var targets = workspace.GetPath("Directory.Build.targets");
        File.WriteAllText(targets, File.ReadAllText(targets).Replace("</Project>", """
              <Target Name="WriteTestCoverageMapping" AfterTargets="Build">
                <WriteLinesToFile File="$(OutputPath).msCoverageSourceRootsMapping_App"
                                  Lines="$(MSBuildProjectFullPath)" Encoding="Unicode" Overwrite="true" />
              </Target>
            </Project>
            """, StringComparison.Ordinal));
        var install = workspace.RunTool("install");
        Assert.True(install.ExitCode == 0, install.Output);
        var setup = workspace.RunTool("worktrees", "on");
        Assert.True(setup.ExitCode == 0, setup.Output);
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "-am", "relative paths");
        var first = workspace.Build();
        first.AssertCounts(hits: 0, misses: 2, stored: 2);
        File.Delete(workspace.GetPath("App/fixture.txt"));
        var worktree = workspace.Root + "-relative";
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", "--detach", worktree);
        try
        {
            CopyPlugin(workspace.Root, worktree);
            File.WriteAllText(Path.Combine(worktree, "App", "fixture.txt"), "second");
            var restored = workspace.BuildIn(worktree);
            restored.AssertCounts(hits: 2, misses: 0);
            restored.AssertCompilerRuns(0);
            var coverage = Path.Combine(worktree, "artifacts/App/Debug/net10.0/.msCoverageSourceRootsMapping_App");
            var bytes = File.ReadAllBytes(coverage);
            Assert.True(bytes.AsSpan().StartsWith(System.Text.Encoding.Unicode.Preamble));
            Assert.Contains(worktree + "/App/App.csproj", File.ReadAllText(coverage));
            var result = workspace.RunFromArtifactDirectory(worktree);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal("second", result.Output.Trim());
            workspace.SetEnvironment("ChilliCreamBuildCacheMode", "Verify");
            var verified = workspace.BuildIn(worktree);
            Assert.Equal(2, verified.RequireSummary().Verified);
            Assert.Empty(verified.VerifyFindings);
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public void Build_Should_ShareEntries_When_WorktreesOptIn()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = BuildWorkspace.Create();
        workspace.SetEnvironment("ChilliCreamBuildCacheShareWorktrees", "true");
        workspace.Build().AssertCounts(hits: 0, misses: 2, stored: 2);
        workspace.WipeOutputs();
        var entries = workspace.EntryCount;
        var worktree = Path.Combine(workspace.Root, "..", Path.GetFileName(workspace.Root) + "-wt");
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", worktree);
        try
        {
            CopyPlugin(workspace.Root, worktree);

            var outcome = workspace.BuildIn(worktree);

            Assert.Equal(0, outcome.ExitCode);
            outcome.AssertCounts(hits: 2, misses: 0);
            outcome.AssertCompilerRuns(0);
            Assert.Equal(entries, workspace.EntryCount);
            var directory = Path.Combine(worktree, "Lib", "obj", "Debug", "net10.0");
            foreach (var suffix in new[] { "csproj.FileListAbsolute.txt", "GeneratedMSBuildEditorConfig.editorconfig" })
            {
                Assert.Contains(Path.GetFullPath(worktree) + "/", File.ReadAllText(Path.Combine(directory, "Lib." + suffix)));
            }

            workspace.SetEnvironment("ChilliCreamBuildCacheMode", "Verify");
            var verified = workspace.BuildIn(worktree);
            Assert.Equal(2, verified.RequireSummary().Verified);
            Assert.Empty(verified.VerifyFindings);
            workspace.SetEnvironment("ChilliCreamBuildCacheMode", "ReadWrite");

            // The producing tree has no outputs. Replaying stale reference paths would break compilation.
            File.AppendAllText(Path.Combine(worktree, "App", "Program.cs"), "System.Console.WriteLine(2);");
            var changed = workspace.BuildIn(worktree);
            Assert.Equal(0, changed.ExitCode);
            changed.AssertCounts(hits: 1, misses: 1);
            changed.AssertCompilerRuns(1);
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public void Build_Should_RejectSharedEntry_When_OutputContainsPhysicalPath()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = BuildWorkspace.Create();
        workspace.SetEnvironment("ChilliCreamBuildCacheShareWorktrees", "true");
        workspace.Write("App/Program.cs", $"System.Console.WriteLine(@\"{workspace.Root}/secret\");");
        var build = workspace.Build();
        build.AssertCounts(hits: 0, misses: 2, stored: 1);
        Assert.Contains("contains a local checkout path", build.Output);
    }

    private static void CopyPlugin(string from, string to)
    {
        var source = Path.Combine(from, ".plugin-a");
        var target = Directory.CreateDirectory(Path.Combine(to, ".plugin-a")).FullName;
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }
}
