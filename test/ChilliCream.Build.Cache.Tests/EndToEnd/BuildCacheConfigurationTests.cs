namespace ChilliCream.Build.Cache.EndToEnd;

/// <summary>
/// The user and repository configuration files and the user-level install, with real builds.
/// </summary>
public class BuildCacheConfigurationTests
{
    [Fact]
    public void Build_Should_ReuseEntriesAndLinkLocally_When_OnlyLinksRootChanges()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Build().AssertCounts(hits: 0, misses: 2, stored: 2);
        workspace.WipeOutputs();
        var root = Path.Combine(workspace.UserDirectory, "links-root");

        var restored = workspace.Build("-p:ChilliCreamBuildCacheCloneFiles=false", $"-p:ChilliCreamBuildCacheLinksRoot={root}");

        restored.AssertCounts(hits: 2, misses: 0);
        Assert.True(restored.RequireSummary().LinkedFiles > 0, restored.Output);
        Assert.Contains("local links:", restored.Output);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(root, "v1", "links"), "*", SearchOption.AllDirectories));
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_LeaveBuildAlone_When_UserConfigurationTurnsCacheOff()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.WriteUserConfiguration("cache=off");

        var outcome = workspace.Build();

        // No plugin, no hard links, and the commit is in the informational version again.
        Assert.Equal(0, outcome.ExitCode);
        Assert.Null(outcome.Summary);
        Assert.Equal(0, outcome.HardLinkedCopies);
        Assert.Contains("+", GetInformationalVersion(workspace));
    }

    [Fact]
    public void Build_Should_UseCache_When_RepositoryConfigurationTurnsItOnAgainstUserConfiguration()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.WriteUserConfiguration("cache=off", "hardlinks=off");
        workspace.WriteRepositoryConfiguration("cache = on");

        var outcome = workspace.Build();

        outcome.AssertCounts(hits: 0, misses: 2, stored: 2);
        Assert.Equal(0, outcome.HardLinkedCopies);
    }

    [Fact]
    public void Build_Should_NotUseCache_When_RepositoryConfigurationTurnsItOffAgainstUserConfiguration()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.WriteUserConfiguration("cache=on");
        workspace.WriteRepositoryConfiguration("cache=off");

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public void Build_Should_UseCache_When_CommandLineTurnsItOnAgainstConfiguration()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.WriteRepositoryConfiguration("cache=off");

        var outcome = workspace.Build("-p:ChilliCreamBuildCacheEnabled=true");

        outcome.AssertCounts(hits: 0, misses: 2, stored: 2);
    }

    [Fact]
    public void Build_Should_KeepProjectOutOfCache_When_ProjectFileTurnsItOffAgainstConfiguration()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.WriteRepositoryConfiguration("cache=on");
        workspace.Write("Lib/Directory.Build.props", "<Project><PropertyGroup><ChilliCreamBuildCacheEnabled>false</ChilliCreamBuildCacheEnabled></PropertyGroup></Project>\n");
        workspace.Build();
        workspace.WipeOutputs();

        var outcome = workspace.Build();

        outcome.AssertCounts(hits: 1, misses: 0);
        outcome.AssertCompilerRuns(1);
    }

    [Fact]
    public void Build_Should_CopyInBuildAndRestore_When_RepositoryConfigurationTurnsHardLinksOff()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.WriteRepositoryConfiguration("hardlinks=off");

        var built = workspace.Build();
        workspace.WipeOutputs();
        var restored = workspace.Build();

        // The one switch covers MSBuild's copies and the plugin's restores.
        Assert.Equal(0, built.HardLinkedCopies);
        restored.AssertCounts(hits: 2, misses: 0);
        Assert.Equal(0, restored.RequireSummary().LinkedFiles);
        Assert.Equal("1", workspace.RunApp());
    }

    [Fact]
    public void Build_Should_ServeTheSameEntries_When_HardLinksAreTurnedOnAfterwards()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.WriteUserConfiguration("hardlinks=off");
        workspace.Build();
        workspace.WriteRepositoryConfiguration("hardlinks=on");
        workspace.WipeOutputs();

        var restored = workspace.Build("-p:ChilliCreamBuildCacheCloneFiles=false");

        restored.AssertCounts(hits: 2, misses: 0);
        Assert.True(restored.RequireSummary().LinkedFiles > 0, restored.Output);
    }

    [Fact]
    public void Build_Should_CompileAndCopyNothing_When_OnlyHardLinkConfigurationChanged()
    {
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.Build();
        workspace.WriteRepositoryConfiguration("hardlinks=off");

        // The configuration files are read, not imported, so they are not an input of any
        // compilation; and links that are already there stay.
        var cached = workspace.Build();
        var plain = workspace.BuildWithoutCache();

        cached.AssertCounts(hits: 2, misses: 0);
        plain.AssertCompilerRuns(0);
        plain.AssertCopiedFiles(0);
    }

    [Fact]
    public void Build_Should_RecompileOnce_When_CacheIsTurnedOffInConfiguration()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Build();
        workspace.WriteRepositoryConfiguration("cache=off");

        // With the cache off the build is left alone, so the commit is stamped into assemblies
        // again; that changes them once.
        var first = workspace.Build();
        var second = workspace.Build();

        Assert.Null(first.Summary);
        first.AssertCompilerRuns(2);
        second.AssertCompilerRuns(0);
    }

    [Fact]
    public void Build_Should_ReadRepositoryConfigurationOfTheClone_When_BuildingInWorktree()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.WriteRepositoryConfiguration("cache=off");
        var worktree = Path.Combine(workspace.Root, "..", Path.GetFileName(workspace.Root) + "-wt");
        TestSupport.GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", worktree);
        try
        {
            CopyPlugin(workspace.Root, worktree);

            var off = workspace.BuildIn(worktree);
            workspace.WriteRepositoryConfiguration("cache=on");
            var on = workspace.BuildIn(worktree);

            Assert.Equal(0, off.ExitCode);
            Assert.Null(off.Summary);
            on.AssertCounts(hits: 0, misses: 2, stored: 2);
        }
        finally
        {
            Directory.Delete(worktree, recursive: true);
        }
    }

    [Fact]
    public void Build_Should_UseCache_When_PluginIsOnlyInstalledForTheUser()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create();
        workspace.MultiTargetLib();
        workspace.RemoveRepositoryPlugin();
        workspace.InstallForUser();

        var first = workspace.Build();
        workspace.WipeOutputs();
        var restored = workspace.Build();
        workspace.WipeOutputs();
        var libOnly = workspace.BuildLib();

        // App and one build of Lib per target framework; nothing of the plugin is in the repository.
        first.AssertCounts(hits: 0, misses: 3, stored: 3);
        restored.AssertCounts(hits: 3, misses: 0);
        libOnly.AssertCounts(hits: 2, misses: 0);
        Assert.False(File.Exists(workspace.GetPath("Directory.Build.targets")));
    }

    [Fact]
    public void Build_Should_UseTheRepositorysPluginEverywhere_When_PluginIsAlsoInstalledForTheUser()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create();
        workspace.MultiTargetLib();
        workspace.InstallForUser();
        var repositoryPlugin = workspace.GetPath(".plugin-a/ChilliCream.Build.Cache.dll");

        var outcome = workspace.Build();
        var libOnly = workspace.BuildLib();

        // The user-level files are imported last in an ordinary build and first in an outer
        // build; the repository's plugin must be the only one in both.
        Assert.Equal([repositoryPlugin], workspace.GetRegisteredPlugins("App/App.csproj"));
        Assert.Equal([repositoryPlugin], workspace.GetRegisteredPlugins("Lib/Lib.csproj"));
        Assert.Equal([repositoryPlugin], workspace.GetRegisteredPlugins("Lib/Lib.csproj", "-p:TargetFramework=net10.0"));
        outcome.AssertCounts(hits: 0, misses: 3, stored: 3);
        Assert.Equal(0, libOnly.ExitCode);
        libOnly.AssertCounts(hits: 2, misses: 0);
    }

    [Fact]
    public void Build_Should_IgnoreUserLevelInstall_When_RunningInContinuousIntegration()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.RemoveRepositoryPlugin();
        workspace.InstallForUser();
        workspace.SetEnvironment("GITHUB_ACTIONS", "true");

        var outcome = workspace.Build();

        Assert.Equal(0, outcome.ExitCode);
        Assert.Null(outcome.Summary);
        Assert.Equal(0, outcome.HardLinkedCopies);
        Assert.Empty(workspace.GetRegisteredPlugins("App/App.csproj"));
    }

    private static string GetInformationalVersion(BuildWorkspace workspace)
        => File.ReadAllText(workspace.GetPath("Lib/obj/Debug/net10.0/Lib.AssemblyInfo.cs"))
            .Split("InformationalVersionAttribute(\"")[1]
            .Split('"')[0];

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
