namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// The commands of <c>dotnet build-cache</c>.
/// </summary>
/// <param name="workingDirectory">
/// The folder the tool was started in.
/// </param>
/// <param name="output">
/// Where messages go.
/// </param>
internal sealed class BuildCacheTool(string workingDirectory, TextWriter output)
{
    public const string UserDirectoryVariable = "ChilliCreamBuildCacheUserDirectory";
    public const string LocalTargetsPath = "artifacts/build-cache/ChilliCream.Build.Cache.local.targets";

    private const string ImportFileName = "ChilliCream.Build.Cache.targets";

    public const string Usage =
        """
        Installs and configures ChilliCream.Build.Cache, the local build cache for dotnet build and dotnet test.

          dotnet build-cache install [--graph-root <folder>]   for every build of this user; no repository changes
          dotnet build-cache install --repository              for this clone only (the repository must import
                                                               artifacts/build-cache/ChilliCream.Build.Cache.local.targets)
          dotnet build-cache uninstall [--repository]
          dotnet build-cache enable|disable [--global]         cache on or off: this clone, or all repositories
          dotnet build-cache tests on|off [--global]           cache compilation for dotnet test (default on)
          dotnet build-cache hardlinks on|off [--global]       hard links instead of copies in bin/ folders
          dotnet build-cache worktrees on|off [--global]       share builds using per-checkout outputs (Unix)
          dotnet build-cache daemon run|status --socket <path> coordinate builds sharing a store (Unix)
          dotnet build-cache status [<project>]                what applies in the current repository, and why

        The cache, tests, hardlinks and worktrees switches are saved for the user or
        inside the git directory of a clone, which wins. A value on the command line
        (-p:ChilliCreamBuildCacheEnabled=...) or in a project file wins over both.

        MSBuild only asks cache plugins in graph builds, and reads -graph only from the command line or from
        the nearest Directory.Build.rsp in or above the repository. "install --graph-root <folder>" writes that
        file into a folder above your repositories; "enable" writes it into a repository that has none above
        it and hides it from git.
        """;

    /// <summary>
    /// Runs one command line and returns the exit code.
    /// </summary>
    public int Run(string[] arguments)
    {
        try
        {
            switch (arguments)
            {
                case ["install", "--repository"]:
                    InstallForRepository();
                    return 0;
                case ["install"]:
                    InstallForUser(graphRoot: null);
                    return 0;
                case ["install", "--graph-root", var graphRoot]:
                    InstallForUser(graphRoot);
                    return 0;
                case ["uninstall"]:
                    UninstallForUser();
                    return 0;
                case ["uninstall", "--repository"]:
                    UninstallForRepository();
                    return 0;
                case ["enable"] or ["disable"]:
                    SetSwitch(SwitchFile.Cache, arguments[0] == "enable", global: false);
                    return 0;
                case ["enable" or "disable", "--global"]:
                    SetSwitch(SwitchFile.Cache, arguments[0] == "enable", global: true);
                    return 0;
                case [SwitchFile.HardLinks or SwitchFile.Tests, "on" or "off"]:
                case [SwitchFile.HardLinks or SwitchFile.Tests, "on" or "off", "--global"]:
                    SetSwitch(arguments[0], arguments[1] == "on", global: arguments.Length == 3);
                    return 0;
                case ["worktrees", "on" or "off"]:
                case ["worktrees", "on" or "off", "--global"]:
                    ConfigureWorktrees(arguments[1] == "on", global: arguments.Length == 3);
                    return 0;
                case ["status"]:
                    ShowStatus(project: null);
                    return 0;
                case ["status", var project]:
                    ShowStatus(project);
                    return 0;
                default:
                    output.WriteLine(Usage);
                    return 2;
            }
        }
        catch (ToolException exception)
        {
            output.WriteLine($"build-cache: {exception.Message}");
            return 1;
        }
    }

    private void InstallForUser(string? graphRoot)
    {
        var user = GetUserDirectory();
        var plugin = PluginPayload.Install(Path.Combine(user, "plugin"));
        var entry = Path.Combine(plugin, PluginPayload.UserLevelTargetsFileName);
        foreach (var folder in GetImportFolders())
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(
                Path.Combine(folder, ImportFileName),
                $"""
                <Project>
                  <!-- Written by "dotnet build-cache install"; remove with "dotnet build-cache uninstall". -->
                  <Import Project="{entry}" Condition="Exists('{entry}')" />
                </Project>

                """);
        }

        if (!OperatingSystem.IsWindows())
        {
            var props = GetWorktreeImport();
            Directory.CreateDirectory(Path.GetDirectoryName(props)!);
            var config = System.Security.SecurityElement.Escape(Path.Combine(plugin, PluginPayload.ConfigurationFileName));
            File.WriteAllText(props, $"""
                <Project>
                  <PropertyGroup Condition="'$(CI)' != 'true' and '$(GITHUB_ACTIONS)' != 'true' and '$(TF_BUILD)' != 'true'
                                            and '$(ContinuousIntegrationBuild)' != 'true' and '$(MSBuildProjectExtension)' == '.csproj'
                                            and $([MSBuild]::VersionGreaterThanOrEquals('$(MSBuildVersion)', '18.3'))">
                    <ChilliCreamBuildCacheEarlyImport>true</ChilliCreamBuildCacheEarlyImport>
                  </PropertyGroup>
                  <Import Project="{config}" Condition="'$(ChilliCreamBuildCacheEarlyImport)' == 'true' and Exists('{config}')" />
                </Project>
                """);
        }

        output.WriteLine($"build-cache: installed for this user (plugin in {plugin}).");
        if (graphRoot is null)
        {
            output.WriteLine(
                "build-cache: builds use the cache where a Directory.Build.rsp with -graph is in or above the repository; "
                + "run \"dotnet build-cache enable\" in a repository to add one.");
            return;
        }

        var root = Path.GetFullPath(graphRoot, workingDirectory);
        if (!Directory.Exists(root))
        {
            throw new ToolException($"{root} is not a folder.");
        }

        var response = Path.Combine(root, ResponseFile.FileName);
        ResponseFile.AddGraph(response);
        output.WriteLine($"build-cache: builds below {root} are graph builds ({response}).");
    }

    private void UninstallForUser()
    {
        foreach (var folder in GetImportFolders())
        {
            File.Delete(Path.Combine(folder, ImportFileName));
        }

        var user = GetUserDirectory();
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(GetWorktreeImport());
        }

        var plugins = Path.Combine(user, "plugin");
        if (Directory.Exists(plugins))
        {
            Directory.Delete(plugins, recursive: true);
        }

        output.WriteLine(
            $"build-cache: removed the user-level install. The configuration ({Path.Combine(user, "config")}), "
            + "the stores (.git/chillicream-build-cache) and Directory.Build.rsp files are left as they are.");
    }

    /// <summary>
    /// Puts the plugin into the clone itself, for a repository whose <c>Directory.Build.targets</c>
    /// imports <see cref="LocalTargetsPath"/> when it exists. Everything written is expected to be
    /// git-ignored by that repository.
    /// </summary>
    private void InstallForRepository()
    {
        var root = GetRepositoryRoot();
        var localTargets = Path.Combine(root, LocalTargetsPath);
        var plugin = PluginPayload.Install(Path.Combine(Path.GetDirectoryName(localTargets)!, "plugin"));
        var folder = Path.GetFileName(plugin);
        File.WriteAllText(
            localTargets,
            $"""
            <Project>
              <!-- Written by dotnet build-cache (install for this repository) and imported by the root Directory.Build.targets. -->
              <PropertyGroup>
                <ChilliCreamBuildCacheAssembly>$(MSBuildThisFileDirectory)plugin/{folder}/{PluginPayload.AssemblyFileName}</ChilliCreamBuildCacheAssembly>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)plugin/{folder}/{PluginPayload.TargetsFileName}" />
            </Project>

            """);
        ResponseFile.AddGraph(Path.Combine(root, ResponseFile.FileName));

        var rootTargets = Path.Combine(root, "Directory.Build.targets");
        if (!File.Exists(rootTargets) || !File.ReadAllText(rootTargets).Contains(Path.GetFileName(LocalTargetsPath), StringComparison.Ordinal))
        {
            output.WriteLine(
                $"build-cache: {rootTargets} does not import {LocalTargetsPath}, so this install has no effect here. "
                + "Add that import, or use \"dotnet build-cache install\" (for the user) instead.");
            return;
        }

        output.WriteLine($"build-cache: on for this clone (plugin {folder}). \"dotnet build\" now caches project outputs in .git/chillicream-build-cache.");
    }

    private void UninstallForRepository()
    {
        var root = GetRepositoryRoot();
        File.Delete(Path.Combine(root, LocalTargetsPath));
        var response = Path.Combine(root, ResponseFile.FileName);
        if (File.Exists(response) && ResponseFile.HoldsOnlyGraph(response) && !IsTracked(root, ResponseFile.FileName))
        {
            File.Delete(response);
        }

        output.WriteLine("build-cache: turned off for this clone (the store in .git/chillicream-build-cache is kept).");
    }

    private void SetSwitch(string name, bool on, bool global)
    {
        var file = global ? Path.Combine(GetUserDirectory(), "config") : GetRepositoryConfiguration();
        SwitchFile.Set(file, name, on);
        output.WriteLine($"build-cache: {name}={(on ? "on" : "off")} in {file}.");
        if (name == SwitchFile.Cache && on && !global)
        {
            EnsureGraphBuild();
        }
    }

    /// <summary>
    /// Makes builds of the current repository graph builds when no response file above it does.
    /// </summary>
    private void EnsureGraphBuild()
    {
        var root = GetRepositoryRoot();
        var nearest = ResponseFile.FindNearest(root);
        if (nearest is null)
        {
            var response = Path.Combine(root, ResponseFile.FileName);
            ResponseFile.AddGraph(response);
            if (ProcessRunner.Run("git", root, "check-ignore", "-q", ResponseFile.FileName).ExitCode != 0)
            {
                var exclude = Path.Combine(GetGitCommonDirectory(), "info", "exclude");
                Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
                File.AppendAllLines(exclude, ["/" + ResponseFile.FileName]);
            }

            output.WriteLine($"build-cache: wrote {response} (-graph) and hid it from git.");
        }
        else if (!ResponseFile.EnablesGraph(nearest))
        {
            output.WriteLine($"build-cache: {nearest} has no -graph line, so builds here do not use the cache. Add the line \"-graph\" to it.");
        }
    }

    private static string GetWorktreeImport()
        => Path.Combine(GetMSBuildProperty("MSBuildUserExtensionsPath"), "Current", "Imports",
            "Microsoft.Common.props", "ImportBefore", "ChilliCream.Build.Cache.props");

    private void ConfigureWorktrees(bool on, bool global)
    {
        if (on && OperatingSystem.IsWindows())
        {
            throw new ToolException("Relative worktree sharing requires Unix.");
        }

        if (on && !File.Exists(GetWorktreeImport()))
        {
            throw new ToolException("Run dotnet build-cache install before enabling worktree sharing.");
        }

        SetSwitch(SwitchFile.Worktrees, on, global);
    }

    private void ShowStatus(string? project)
    {
        var user = GetUserDirectory();
        var installed = GetImportFolders().Any(folder => File.Exists(Path.Combine(folder, ImportFileName)));
        output.WriteLine($"User-level install: {(installed ? "yes" : "no")}");
        output.WriteLine("Configuration files (the repository file wins):");
        output.WriteLine($"  {Path.Combine(user, "config")}: {SwitchFile.Describe(Path.Combine(user, "config"))}");

        var (exitCode, root) = ProcessRunner.Run("git", workingDirectory, "rev-parse", "--show-toplevel");
        if (exitCode != 0)
        {
            output.WriteLine("Not inside a git repository: only the user configuration applies here.");
            return;
        }

        var configuration = GetRepositoryConfiguration();
        output.WriteLine($"  {configuration}: {SwitchFile.Describe(configuration)}");

        var nearest = ResponseFile.FindNearest(root);
        output.WriteLine(
            nearest is not null && ResponseFile.EnablesGraph(nearest)
                ? $"Graph builds: yes ({nearest})"
                : $"Graph builds: no ({nearest ?? $"no {ResponseFile.FileName} in or above {root}"}); the cache is not used without -graph");

        project ??= ProcessRunner.Run("git", root, "ls-files", "*.csproj").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (project is null)
        {
            return;
        }

        output.WriteLine($"What a build of {project} gets:");
        output.WriteLine($"  cache enabled: {GetBuildValue(root, project, "-getProperty:ChilliCreamBuildCacheEnabled")}");
        output.WriteLine($"  worktree sharing: {GetBuildValue(root, project, "-getProperty:ChilliCreamBuildCacheShareWorktrees")}");
        output.WriteLine($"  test compilation: {GetBuildValue(root, project, "-getProperty:ChilliCreamBuildCacheTestBuild")}");
        output.WriteLine($"  hard links:    {GetBuildValue(root, project, "-getProperty:CreateHardLinksForCopyLocalIfPossible")}");
        var plugins = GetBuildValue(root, project, "-getItem:ProjectCachePlugin")
            .Split('\n')
            .Where(line => line.Contains("\"Identity\"", StringComparison.Ordinal))
            .Select(line => line.Split('"')[3])
            .ToArray();
        output.WriteLine($"  plugin:        {(plugins.Length == 0 ? "(none)" : string.Join(", ", plugins))}");
    }

    private static string GetBuildValue(string root, string project, string query)
        => ProcessRunner.Run("dotnet", root, "msbuild", project, "-nologo", query).Output;

    /// <summary>
    /// Returns the folder for the user configuration and the user-level plugin, as the targets
    /// file computes it: MSBuild's <c>LocalAppData</c>, unless the environment names another.
    /// </summary>
    private string GetUserDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(UserDirectoryVariable);
        return string.IsNullOrEmpty(configured)
            ? Path.Combine(GetMSBuildProperty("LocalAppData"), "ChilliCream.Build.Cache")
            : configured;
    }

    /// <summary>
    /// Returns MSBuild's two per-user import folders: one for ordinary builds, one for the outer
    /// build of a multi-targeted project.
    /// </summary>
    private string[] GetImportFolders()
    {
        var extensions = GetMSBuildProperty("MSBuildUserExtensionsPath");
        return
        [
            Path.Combine(extensions, "Current", "Microsoft.Common.targets", "ImportAfter"),
            Path.Combine(extensions, "Current", "Microsoft.Common.CrossTargeting.targets", "ImportAfter")
        ];
    }

    /// <summary>
    /// Asks MSBuild for one of its own properties, so the folders are the ones builds really use.
    /// </summary>
    private static string GetMSBuildProperty(string name)
    {
        var probe = Directory.CreateTempSubdirectory("build-cache-probe").FullName;
        try
        {
            File.WriteAllText(Path.Combine(probe, "probe.proj"), "<Project />");
            var (exitCode, value) = ProcessRunner.Run("dotnet", probe, "msbuild", "probe.proj", "-noAutoResponse", "-nologo", $"-getProperty:{name}");
            if (exitCode != 0 || value.Length == 0)
            {
                throw new ToolException($"could not ask MSBuild for {name}; is the .NET SDK on the path?");
            }

            return value.Replace('\\', Path.DirectorySeparatorChar);
        }
        finally
        {
            Directory.Delete(probe, recursive: true);
        }
    }

    private string GetRepositoryRoot()
    {
        var (exitCode, root) = ProcessRunner.Run("git", workingDirectory, "rev-parse", "--show-toplevel");
        return exitCode == 0 ? root : throw new ToolException("this folder is not inside a git repository.");
    }

    private string GetGitCommonDirectory()
    {
        var (exitCode, directory) = ProcessRunner.Run("git", workingDirectory, "rev-parse", "--path-format=absolute", "--git-common-dir");
        return exitCode == 0 ? directory : throw new ToolException("this folder is not inside a git repository.");
    }

    private string GetRepositoryConfiguration()
        => Path.Combine(GetGitCommonDirectory(), "chillicream-build-cache", "config");

    private static bool IsTracked(string root, string path)
        => ProcessRunner.Run("git", root, "ls-files", "--error-unmatch", path).ExitCode == 0;
}
