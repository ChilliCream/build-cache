using System.Diagnostics;
using System.Text.RegularExpressions;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.EndToEnd;

/// <summary>
/// A temporary git repository with two projects, <c>App</c> referencing <c>Lib</c>, wired to the
/// plugin from the test output and built with real <c>dotnet</c> invocations.
/// </summary>
internal sealed partial class BuildWorkspace : IDisposable
{
    private const string PackageName = "Microsoft.Build.Framework";

    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(5);
    private readonly TestDirectory _directory = new();
    private readonly TestDirectory _user = new();
    private readonly Dictionary<string, string> _environment = [];

    private BuildWorkspace()
    {
        // Builds must not see the developer's own configuration or user-level install: both
        // folders point into a folder of this workspace.
        // The data folder must exist before the first build: MSBuild derives properties from
        // it and falls back to another folder while it is missing, which would change every key
        // once a build created it.
        _environment["ChilliCreamBuildCacheUserDirectory"] = UserDirectory;
        _environment["XDG_DATA_HOME"] = Directory.CreateDirectory(_user.Combine("data")).FullName;
    }

    /// <summary>
    /// Gets the folder that stands in for the user's configuration folder.
    /// </summary>
    public string UserDirectory => _user.Combine("ChilliCream.Build.Cache");

    public string Root => _directory.Path;

    /// <summary>
    /// Gets the folder restored packages go to when the workspace references the plugin as a
    /// package, so test versions never reach the user's package folder.
    /// </summary>
    public string PackagesFolder => Path.Combine(Root, ".packages");

    public string EntriesDirectory => Path.Combine(Root, ".git", "chillicream-build-cache", "v1", "entries");

    public int EntryCount
        => Directory.Exists(EntriesDirectory) ? Directory.EnumerateFiles(EntriesDirectory, "*.json", SearchOption.AllDirectories).Count() : 0;

    /// <summary>
    /// Creates the workspace and commits it.
    /// </summary>
    /// <param name="libValue">
    /// The C# expression <c>Lib.Value.Get()</c> returns.
    /// </param>
    /// <param name="withPackage">
    /// Whether <c>App</c> references a NuGet package, so its output folder gets a copy of a
    /// package file. The package is one this test project references, so it is in the local
    /// package folder already.
    /// </param>
    public static BuildWorkspace Create(string libValue = "1", bool withPackage = false)
    {
        var workspace = new BuildWorkspace();
        workspace.UsePlugin(".plugin-a");
        workspace.Write("Directory.Build.rsp", "-graph");
        workspace.Write(".gitignore", "bin/\nobj/\n.plugin*/\n");
        workspace.Write(".editorconfig", "root = true\n");
        workspace.Write(
            "Lib/Lib.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        workspace.SetLibValue(libValue);
        workspace.Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Lib/Lib.csproj" />
                {{PackageReference}}
              </ItemGroup>
            </Project>
            """.Replace("{{PackageReference}}", withPackage ? GetPackageReference() : string.Empty, StringComparison.Ordinal));
        workspace.Write("App/Program.cs", "System.Console.WriteLine(Lib.Value.Get());\n");
        GitCommand.InitWithCommit(workspace.Root);
        GitCommand.Run(workspace.Root, "add", "-A");
        GitCommand.Run(workspace.Root, "commit", "--quiet", "-m", "projects");
        return workspace;
    }

    /// <summary>
    /// Creates a workspace that gets the plugin the way another repository would: as a NuGet
    /// package referenced from <c>Directory.Build.props</c>. <c>Lib</c> targets two frameworks,
    /// so building it directly starts with an outer build.
    /// </summary>
    public static BuildWorkspace CreateWithPackageReference()
    {
        var workspace = new BuildWorkspace();
        var version = $"0.0.0-test.{Guid.NewGuid():N}";
        var feed = Directory.CreateDirectory(Path.Combine(workspace.Root, ".feed")).FullName;
        var pack = Dotnet(
            FindPluginProjectDirectory(),
            useServer: false,
            workspace._environment,
            ["pack", "ChilliCream.Build.Cache.csproj", "--no-build", "-c", GetConfiguration(), "-o", feed, $"-p:Version={version}", "-noAutoResponse", "-p:ChilliCreamBuildCacheEnabled=false"]);
        if (pack.ExitCode != 0)
        {
            throw new InvalidOperationException($"Packing the plugin failed:\n{pack.Output}");
        }

        var userPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        workspace.Write(
            "nuget.config",
            $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="plugin" value="{feed}" />
              </packageSources>
              <fallbackPackageFolders>
                <add key="user" value="{userPackages}" />
              </fallbackPackageFolders>
              <config>
                <add key="globalPackagesFolder" value="{workspace.PackagesFolder}" />
              </config>
            </configuration>
            """);
        workspace.Write(
            "Directory.Build.props",
            $"""
            <Project>
              <ItemGroup>
                <PackageReference Include="ChilliCream.Build.Cache" Version="{version}" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        workspace.Write("Directory.Build.rsp", "-graph");
        workspace.Write(".gitignore", "bin/\nobj/\n.feed/\n.packages/\n");
        workspace.Write(
            "Lib/Lib.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net9.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);
        workspace.SetLibValue("1");
        workspace.Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Lib/Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        workspace.Write("App/Program.cs", "System.Console.WriteLine(Lib.Value.Get());\n");
        GitCommand.InitWithCommit(workspace.Root);
        GitCommand.Run(workspace.Root, "add", "-A");
        GitCommand.Run(workspace.Root, "commit", "--quiet", "-m", "projects");
        return workspace;
    }

    /// <summary>
    /// Copies the plugin assembly and targets into <paramref name="folder"/> and points the
    /// workspace's <c>Directory.Build.targets</c> at them.
    /// </summary>
    public void UsePlugin(string folder)
    {
        var target = Directory.CreateDirectory(Path.Combine(Root, folder)).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ChilliCream.Build.Cache.dll"), Path.Combine(target, "ChilliCream.Build.Cache.dll"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "EndToEnd", "ChilliCream.Build.Cache.targets"), Path.Combine(target, "ChilliCream.Build.Cache.targets"), overwrite: true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "EndToEnd", "ChilliCream.Build.Cache.Configuration.xml"), Path.Combine(target, "ChilliCream.Build.Cache.Configuration.xml"), overwrite: true);
        Write(
            "Directory.Build.targets",
            $"""
            <Project>
              <PropertyGroup>
                <ChilliCreamBuildCacheAssembly>$(MSBuildThisFileDirectory){folder}/ChilliCream.Build.Cache.dll</ChilliCreamBuildCacheAssembly>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory){folder}/ChilliCream.Build.Cache.targets" />
            </Project>
            """);
    }

    /// <summary>
    /// Makes MSBuild hard-link the dependency files it copies into output folders, as the
    /// repository's root <c>Directory.Build.props</c> does.
    /// </summary>
    public void UseHardLinksForCopies()
        => Write(
            "Directory.Build.props",
            "<Project><PropertyGroup><CreateHardLinksForCopyLocalIfPossible>true</CreateHardLinksForCopyLocalIfPossible></PropertyGroup></Project>\n");

    /// <summary>
    /// Returns the full path of a file below the workspace root.
    /// </summary>
    public string GetPath(string relativePath) => _directory.Combine(relativePath.Split('/'));

    /// <summary>
    /// Writes the user configuration file, which applies to every repository of the user.
    /// </summary>
    public void WriteUserConfiguration(params string[] lines)
    {
        Directory.CreateDirectory(UserDirectory);
        File.WriteAllLines(Path.Combine(UserDirectory, "config"), lines);
    }

    /// <summary>
    /// Writes the repository configuration file inside the git directory.
    /// </summary>
    public void WriteRepositoryConfiguration(params string[] lines)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Root, ".git", "chillicream-build-cache")).FullName;
        File.WriteAllLines(Path.Combine(directory, "config"), lines);
    }

    /// <summary>
    /// Installs the plugin the way <c>build-cache install</c> does: the plugin files in the user
    /// folder, and one importing file in each of MSBuild's two per-user import folders.
    /// </summary>
    public void InstallForUser()
    {
        var plugin = Directory.CreateDirectory(Path.Combine(UserDirectory, "plugin", "test")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ChilliCream.Build.Cache.dll"), Path.Combine(plugin, "ChilliCream.Build.Cache.dll"), overwrite: true);
        foreach (var name in new[] { "ChilliCream.Build.Cache.targets", "ChilliCream.Build.Cache.UserLevel.targets", "ChilliCream.Build.Cache.Configuration.xml" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "EndToEnd", name), Path.Combine(plugin, name), overwrite: true);
        }

        var entry = Path.Combine(plugin, "ChilliCream.Build.Cache.UserLevel.targets");
        foreach (var kind in new[] { "Microsoft.Common.targets", "Microsoft.Common.CrossTargeting.targets" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(_environment["XDG_DATA_HOME"], "Microsoft", "MSBuild", "Current", kind, "ImportAfter")).FullName;
            File.WriteAllText(
                Path.Combine(folder, "ChilliCream.Build.Cache.targets"),
                $"<Project><Import Project=\"{entry}\" Condition=\"Exists('{entry}')\" /></Project>\n");
        }
    }

    /// <summary>
    /// Removes the repository's own import of the plugin, so only a user-level install is left.
    /// </summary>
    public void RemoveRepositoryPlugin() => File.Delete(GetPath("Directory.Build.targets"));

    /// <summary>
    /// Makes <c>Lib</c> target two frameworks, so that building it starts with an outer build.
    /// </summary>
    public void MultiTargetLib()
        => Write(
            "Lib/Lib.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net9.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);

    /// <summary>
    /// Sets an environment variable for all later builds of this workspace.
    /// </summary>
    public void SetEnvironment(string name, string value) => _environment[name] = value;

    /// <summary>
    /// Evaluates a project and returns the plugin assemblies it registers (the
    /// <c>ProjectCachePlugin</c> items).
    /// </summary>
    public IReadOnlyList<string> GetRegisteredPlugins(string project, params string[] arguments)
    {
        var outcome = Dotnet(Root, useServer: false, _environment, ["msbuild", project, "-getItem:ProjectCachePlugin", .. arguments]);
        Assert.Equal(0, outcome.ExitCode);
        return PluginIdentityPattern().Matches(outcome.Output).Select(match => match.Groups["path"].Value).ToArray();
    }

    public void SetLibValue(string expression)
        => Write("Lib/Value.cs", $"namespace Lib;\n\npublic static class Value\n{{\n    public static int Get() => {expression};\n}}\n");

    public string Write(string relativePath, string content) => _directory.Write(relativePath, content);

    public void Append(string relativePath, string content)
        => File.AppendAllText(_directory.Combine(relativePath.Split('/')), content);

    /// <summary>
    /// Deletes <c>bin/</c> and <c>obj/Debug/</c> of the given projects (both by default); restore
    /// files stay.
    /// </summary>
    public void WipeOutputs(params string[] projects)
    {
        foreach (var project in projects.Length == 0 ? ["Lib", "App"] : projects)
        {
            foreach (var folder in new[] { _directory.Combine(project, "bin"), _directory.Combine(project, "obj", "Debug") })
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }
    }

    public BuildOutcome Build(params string[] arguments) => Dotnet(Root, useServer: false, _environment, ["build", "App/App.csproj", "-v:n", .. arguments]);

    /// <summary>
    /// Builds <c>App</c> until both projects have an entry. MSBuild sometimes provides no graph
    /// (dotnet/msbuild#15310), and one project of that build is not cached. Later builds can hit
    /// that too, so assert their misses instead of their hits.
    /// </summary>
    public void PopulateCache()
    {
        for (var attempt = 0; attempt < 5 && EntryCount < 2; attempt++)
        {
            var outcome = Build();
            Assert.True(outcome.ExitCode == 0, outcome.Output);
        }

        Assert.Equal(2, EntryCount);
    }

    /// <summary>
    /// Builds <c>Lib</c> on its own; when it targets several frameworks that is an outer build.
    /// </summary>
    public BuildOutcome BuildLib() => Dotnet(Root, useServer: false, _environment, ["build", "Lib/Lib.csproj", "-v:n"]);

    public BuildOutcome BuildWithServer(params string[] arguments) => Dotnet(Root, useServer: true, _environment, ["build", "App/App.csproj", "-v:n", .. arguments]);

    /// <summary>
    /// Builds <c>App</c> the way an IDE or <c>dotnet test</c> does: no graph build, no cache.
    /// </summary>
    public BuildOutcome BuildWithoutCache()
        => Dotnet(Root, useServer: false, _environment, ["build", "App/App.csproj", "-v:n", "-noAutoResponse", "-p:ChilliCreamBuildCacheEnabled=false"]);

    /// <summary>
    /// Builds <c>App</c> in another work tree of the same repository, such as a git worktree.
    /// </summary>
    public BuildOutcome BuildIn(string workTree) => Dotnet(workTree, useServer: false, _environment, ["build", "App/App.csproj", "-v:n"]);

    /// <summary>
    /// Runs any <c>dotnet</c> command in the workspace with the MSBuild server off.
    /// </summary>
    public BuildOutcome Dotnet(params string[] arguments) => Dotnet(Root, useServer: false, _environment, arguments);

    public BuildOutcome DotnetIn(string worktree, params string[] arguments)
        => Dotnet(worktree, useServer: false, _environment, arguments);

    /// <summary>
    /// Runs <c>dotnet build-cache</c> (the tool built next to the tests) in the workspace.
    /// </summary>
    public BuildOutcome RunTool(params string[] arguments)
        => Dotnet(Root, useServer: false, _environment, [Path.Combine(AppContext.BaseDirectory, "ChilliCream.Build.Cache.Tool.dll"), .. arguments]);

    public BuildOutcome RunFromArtifactDirectory(string worktree)
        => Dotnet(Path.Combine(worktree, "artifacts", "App", "Debug", "net10.0"), useServer: false, _environment, ["App.dll"]);

    /// <summary>
    /// Runs the built <c>App</c> and returns what it printed.
    /// </summary>
    public string RunApp()
    {
        var outcome = Dotnet(Root, useServer: false, _environment, [Path.Combine(Root, "App", "bin", "Debug", "net10.0", "App.dll")]);
        Assert.Equal(0, outcome.ExitCode);
        return outcome.Output.Trim();
    }

    public void Dispose()
    {
        _directory.Dispose();
        _user.Dispose();
    }

    /// <summary>
    /// Finds the plugin's project folder above the test output, where the plugin was built.
    /// </summary>
    private static string FindPluginProjectDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "ChilliCream.Build.Cache");
            if (File.Exists(Path.Combine(candidate, "ChilliCream.Build.Cache.csproj")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("The plugin project was not found above the test output folder.");
    }

    /// <summary>
    /// Returns the configuration the tests were built in (the folder above the target framework).
    /// </summary>
    private static string GetConfiguration()
        => new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";

    private static string GetPackageReference()
    {
        var dependencies = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ChilliCream.Build.Cache.Tests.deps.json"));
        var match = PackageVersionPattern().Match(dependencies);
        return match.Success
            ? $"<PackageReference Include=\"{PackageName}\" Version=\"{match.Groups["version"].Value}\" />"
            : throw new InvalidOperationException($"The test project no longer references {PackageName}.");
    }

    [GeneratedRegex("\"" + PackageName + "/(?<version>[^\"]+)\"")]
    private static partial Regex PackageVersionPattern();

    [GeneratedRegex("\"Identity\":\\s*\"(?<path>[^\"]+)\"")]
    private static partial Regex PluginIdentityPattern();

    private static bool IsInheritedBuildVariable(string name)
        => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
            || name is "CI" or "CI_BUILD" or "ContinuousIntegrationBuild" or "TF_BUILD" or "GITHUB_ACTIONS";

    private static BuildOutcome Dotnet(string workingDirectory, bool useServer, IReadOnlyDictionary<string, string> environment, string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // MTP forwards MSBuild-only switches such as -nodeReuse to the test executable.
        if (arguments[0] is "build" or "pack" or "msbuild")
        {
            startInfo.ArgumentList.Add("-nologo");
            startInfo.ArgumentList.Add("-tl:off");
            startInfo.ArgumentList.Add("-nodeReuse:false");
        }

        // The test host runs inside dotnet test, which exports MSBuild variables that would make
        // the child build use the test host's SDK resolution and node settings.
        // CI variables change the plugin's defaults and its keys; the tests describe local builds.
        foreach (var name in startInfo.Environment.Keys.Where(IsInheritedBuildVariable).ToArray())
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = useServer ? "1" : "0";
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(s_timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"dotnet {string.Join(' ', arguments)} did not finish in {s_timeout}.");
        }

        return BuildOutcome.Parse(process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }
}
