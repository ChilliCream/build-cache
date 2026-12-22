using ChilliCream.Build.Cache.EndToEnd;

namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// The real tool, run as a process against a test workspace and a test user folder.
/// </summary>
public class BuildCacheToolEndToEndTests
{
    [Fact]
    public void Install_Should_MakeBuildsUseCacheWithoutRepositoryChanges_When_FollowedByEnable()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create();
        workspace.MultiTargetLib();
        workspace.RemoveRepositoryPlugin();
        File.Delete(workspace.GetPath("Directory.Build.rsp"));
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "-a", "-m", "no cache files");

        var install = workspace.RunTool("install");
        var enable = workspace.RunTool("enable");
        var first = workspace.Build();
        workspace.WipeOutputs();
        var restored = workspace.Build();

        Assert.Equal(0, install.ExitCode);
        Assert.Contains("hid it from git", enable.Output);
        first.AssertCounts(hits: 0, misses: 3, stored: 3);
        restored.AssertCounts(hits: 3, misses: 0);
        Assert.Empty(TestSupport.GitCommand.Read(workspace.Root, "status", "--short"));
    }

    [Fact]
    public void Worktrees_Should_RespectCloneOverrideAndRestoreDefaultLayout_When_Disabled()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The relative layout requires Unix.");
        using var workspace = BuildWorkspace.Create();
        workspace.RemoveRepositoryPlugin();
        var response = workspace.GetPath("Directory.Build.rsp");
        var original = File.ReadAllText(response);
        var install = workspace.RunTool("install");
        Assert.True(install.ExitCode == 0, install.Output);
        var enable = workspace.RunTool("worktrees", "on", "--global");
        Assert.True(enable.ExitCode == 0, enable.Output);
        var shared = workspace.Build();
        Assert.True(shared.ExitCode == 0, shared.Output);
        Assert.True(File.Exists(workspace.GetPath("artifacts/App/Debug/net10.0/App.dll")));
        Assert.True(File.Exists(workspace.GetPath("App/obj/project.assets.json")));
        Assert.False(File.Exists(workspace.GetPath("App/bin/Debug/net10.0/App.dll")));

        var disable = workspace.RunTool("worktrees", "off");
        Assert.True(disable.ExitCode == 0, disable.Output);
        var standard = workspace.Build();
        Assert.True(standard.ExitCode == 0, standard.Output);
        Assert.Equal("1", workspace.RunApp());
        Assert.Equal(original, File.ReadAllText(response));
    }

    [Theory]
    [InlineData("off", "on")]
    [InlineData("on", "off")]
    public void Worktrees_Should_KeepStoringResults_When_SwitchedAfterABuild(string before, string after)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The relative layout requires Unix.");
        using var workspace = BuildWorkspace.Create();
        workspace.RemoveRepositoryPlugin();
        workspace.Write(".gitignore", "bin/\nobj/\n.plugin*/\n/artifacts/\n");
        Assert.Equal(0, workspace.RunTool("install").ExitCode);
        Assert.Equal(0, workspace.RunTool("worktrees", before).ExitCode);
        Assert.Equal(0, workspace.Build().ExitCode);

        Assert.Equal(0, workspace.RunTool("worktrees", after).ExitCode);
        workspace.SetLibValue("2");
        var switched = workspace.Build();

        Assert.Equal(0, switched.ExitCode);
        Assert.DoesNotContain("not stored", switched.Output);
        Assert.Equal(0, switched.RequireSummary().Uncacheable);
        Assert.NotEqual(0, switched.RequireSummary().Stored);
    }

    [Fact]
    public void Switches_Should_OverrideEachOther_When_SetForUserAndForClone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create(withPackage: true);
        workspace.RemoveRepositoryPlugin();
        workspace.RunTool("install");
        workspace.Build();

        workspace.RunTool("disable");
        var offForClone = workspace.Build();
        workspace.RunTool("disable", "--global");
        workspace.RunTool("enable");
        workspace.RunTool("hardlinks", "off", "--global");
        workspace.RunTool("tests", "on", "--global");
        workspace.RunTool("tests", "off");
        workspace.WipeOutputs();
        var onForCloneOnly = workspace.Build();
        var status = workspace.RunTool("status", "App/App.csproj");

        Assert.Null(offForClone.Summary);
        Assert.Equal(0, onForCloneOnly.ExitCode);
        Assert.NotNull(onForCloneOnly.Summary);
        Assert.Equal(0, onForCloneOnly.RequireSummary().LinkedFiles);
        Assert.Equal(0, onForCloneOnly.HardLinkedCopies);
        Assert.Contains("User-level install: yes", status.Output);
        Assert.Contains("cache enabled: true", status.Output);
        Assert.Contains("test compilation: false", status.Output);
        Assert.Contains("hard links:    false", status.Output);
        Assert.Contains("Graph builds: yes", status.Output);
    }

    [Fact]
    public void Uninstall_Should_LeaveBuildsAlone_When_PluginWasInstalledForTheUser()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The per-user import folder cannot be redirected on Windows.");
        using var workspace = BuildWorkspace.Create();
        workspace.RemoveRepositoryPlugin();
        workspace.RunTool("install");
        var installed = workspace.Build();

        var uninstall = workspace.RunTool("uninstall");
        var afterwards = workspace.Build();

        Assert.NotNull(installed.Summary);
        Assert.Equal(0, uninstall.ExitCode);
        Assert.Equal(0, afterwards.ExitCode);
        Assert.Null(afterwards.Summary);
    }

    [Fact]
    public void InstallForRepository_Should_TurnCacheOnForTheClone_When_RepositoryImportsTheLocalTargets()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.Write(
            "Directory.Build.targets",
            """
            <Project>
              <Import
                Project="$(MSBuildThisFileDirectory)artifacts/build-cache/ChilliCream.Build.Cache.local.targets"
                Condition="Exists('$(MSBuildThisFileDirectory)artifacts/build-cache/ChilliCream.Build.Cache.local.targets')" />
            </Project>
            """);
        workspace.Write(".gitignore", "bin/\nobj/\n.plugin*/\n/artifacts/\n/Directory.Build.rsp\n");
        File.Delete(workspace.GetPath("Directory.Build.rsp"));
        TestSupport.GitCommand.Run(workspace.Root, "rm", "--quiet", "--cached", "Directory.Build.rsp");
        TestSupport.GitCommand.Run(workspace.Root, "commit", "--quiet", "-a", "-m", "import the local targets");
        var before = workspace.Build();

        var install = workspace.RunTool("install", "--repository");
        var installed = workspace.Build();
        var uninstall = workspace.RunTool("uninstall", "--repository");
        var afterwards = workspace.Build();

        Assert.Null(before.Summary);
        Assert.Contains("on for this clone", install.Output);
        installed.AssertCounts(hits: 0, misses: 2, stored: 2);
        Assert.Equal(0, uninstall.ExitCode);
        Assert.Null(afterwards.Summary);
        Assert.False(File.Exists(workspace.GetPath("Directory.Build.rsp")));
        Assert.Empty(TestSupport.GitCommand.Read(workspace.Root, "status", "--short"));
    }

    [Fact]
    public void Run_Should_ExplainUsage_When_CommandIsUnknown()
    {
        using var output = new StringWriter();

        var exitCode = new BuildCacheTool(Path.GetTempPath(), output).Run(["frobnicate"]);

        Assert.Equal(2, exitCode);
        Assert.Contains("dotnet build-cache install", output.ToString());
    }
}
