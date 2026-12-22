using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Collects the files a project build can read, erring on the side of too many.
/// </summary>
internal static class InputFileCollector
{
    /// <summary>
    /// Files the build tools look up in every directory from the project up to the repository
    /// root. The compiler finds <c>.editorconfig</c> files while it runs, so they never appear as
    /// evaluated items.
    /// </summary>
    public static readonly IReadOnlyList<string> DirectoryConfigurationFiles =
    [
        ".editorconfig",
        ".globalconfig",
        "nuget.config",
        "NuGet.config",
        "NuGet.Config",
        "global.json",
        "Directory.Build.rsp"
    ];

    private static readonly StringComparer s_pathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Returns the input files of <paramref name="project"/>, sorted by path:
    /// <list type="bullet">
    ///   <item><description>every file git sees below the project directory (tracked, or untracked and not ignored);</description></item>
    ///   <item><description>every imported MSBuild file;</description></item>
    ///   <item><description>every existing file an evaluated item points at, except files below any project's output folders;</description></item>
    ///   <item><description>the directory configuration files from the project up to the repository root;</description></item>
    ///   <item><description>the restore result, <c>project.assets.json</c>.</description></item>
    /// </list>
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="files">The files git sees.</param>
    /// <param name="outputRoots">
    /// The output folders of all projects in the graph (see <see cref="GetOutputRoots"/>). Files
    /// below them are build results: a dependency's outputs are covered by its key.
    /// </param>
    public static IReadOnlyList<InputFile> Collect(ProjectSnapshot project, GitFileIndex files, IReadOnlyList<string> outputRoots)
    {
        var projectDirectory = Path.TrimEndingDirectorySeparator(project.Directory);
        var toolchainRoots = GetToolchainRoots(project);

        var inputs = new Dictionary<string, InputFile>(s_pathComparer);
        void Add(string path, bool hashContent)
        {
            if (!inputs.TryGetValue(path, out var existing) || (hashContent && !existing.HashContent))
            {
                inputs[path] = new InputFile(path, hashContent);
            }
        }

        var gitFilesInProject = files.GetFilesUnder(projectDirectory);
        foreach (var file in gitFilesInProject)
        {
            Add(file, hashContent: true);
        }

        var gitFileSet = new HashSet<string>(gitFilesInProject, s_pathComparer);

        foreach (var import in project.ImportPaths)
        {
            var full = Path.GetFullPath(ProjectSnapshot.NormalizeSeparators(import));
            Add(full, hashContent: !IsUnder(full, toolchainRoots));
        }

        foreach (var item in project.Items.Where(item => !NodeKeyBuilder.UnhashedItemTypes.Contains(item.ItemType)))
        {
            var full = TryResolve(item.EvaluatedInclude, projectDirectory);
            if (full is null || gitFileSet.Contains(full) || IsUnder(full, outputRoots))
            {
                continue;
            }

            if (IsUnder(full, toolchainRoots))
            {
                Add(full, hashContent: false);
            }
            else if (File.Exists(full))
            {
                Add(full, hashContent: true);
            }
        }

        foreach (var directory in DirectoriesUpToRoot(projectDirectory, files.WorkTreeRoot))
        {
            foreach (var name in DirectoryConfigurationFiles)
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    Add(candidate, hashContent: true);
                }
            }
        }

        var assetsFile = project.GetFullPathProperty("ProjectAssetsFile");
        if (assetsFile is not null)
        {
            // Recorded even when missing: "not restored" is a state of its own.
            Add(assetsFile, hashContent: true);
        }

        return inputs.Values.OrderBy(input => input.FullPath, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Returns the <c>bin</c> and <c>obj</c> folders (<c>BaseOutputPath</c>,
    /// <c>BaseIntermediateOutputPath</c>) of the given projects.
    /// </summary>
    public static IReadOnlyList<string> GetOutputRoots(IEnumerable<ProjectSnapshot> projects)
        => projects
            .SelectMany(project => new[] { project.GetFullPathProperty("BaseOutputPath"), project.GetFullPathProperty("BaseIntermediateOutputPath") })
            .OfType<string>()
            .Select(Path.TrimEndingDirectorySeparator)
            .Distinct(s_pathComparer)
            .ToArray();

    internal static string[] GetToolchainRoots(ProjectSnapshot project)
        => new[] { "NetCoreRoot", "NuGetPackageRoot", "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBuildBinPath" }
            .Select(project.GetProperty)
            .Select(ProjectSnapshot.NormalizeSeparators)
            .Where(value => value.Length > 0 && Path.IsPathRooted(value))
            .Select(value => Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)))
            .Distinct(s_pathComparer)
            .ToArray();

    internal static string? TryResolve(string include, string projectDirectory)
    {
        if (include.Length == 0 || include.AsSpan().IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return null;
        }

        try
        {
            var path = ProjectSnapshot.NormalizeSeparators(include);
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(projectDirectory, path));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsUnder(string path, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (path.Length > root.Length
                && path.StartsWith(root, s_pathComparison)
                && path[root.Length] == Path.DirectorySeparatorChar)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> DirectoriesUpToRoot(string directory, string root)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var path = Path.TrimEndingDirectorySeparator(current.FullName);
            yield return path;
            if (string.Equals(path, root, s_pathComparison) || path.Length < root.Length)
            {
                yield break;
            }
        }
    }
}
