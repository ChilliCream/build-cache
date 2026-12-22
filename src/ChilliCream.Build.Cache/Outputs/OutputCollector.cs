using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// Finds the files a project build produced.
/// </summary>
/// <remarks>
/// Without a record of the files the build wrote, the outputs are everything below the
/// project's <c>OutputPath</c> and <c>IntermediateOutputPath</c> (<c>bin/Debug/net10.0/</c> and
/// <c>obj/Debug/net10.0/</c>), plus what the SDK's <c>FileListAbsolute.txt</c> lists elsewhere
/// below the project's <c>bin/</c> and <c>obj/</c>. A listed file anywhere else (the source
/// folder, another project, outside the repository) makes the project uncacheable: restoring it
/// would write into files the key reads. Restore outputs live at the <c>obj/</c> root and are
/// never included.
/// MSBuild never drops an entry outside the current output folders from that list, so entries of
/// earlier builds are skipped: files that no longer exist, and files in the output folder the
/// project had before worktree sharing was switched on or off.
/// </remarks>
internal static class OutputCollector
{
    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static OutputCollection Collect(ProjectSnapshot project, GitFileIndex files, IReadOnlyList<PathPattern> ignoredPatterns)
    {
        var projectDirectory = Path.TrimEndingDirectorySeparator(project.Directory);
        var outputDirectory = project.GetFullPathProperty("OutputPath");
        var intermediateDirectory = project.GetFullPathProperty("IntermediateOutputPath");
        if (outputDirectory is null || intermediateDirectory is null)
        {
            return new OutputCollection.Uncacheable("OutputPath or IntermediateOutputPath is not set");
        }

        var roots = new[] { Path.TrimEndingDirectorySeparator(outputDirectory), Path.TrimEndingDirectorySeparator(intermediateDirectory) };
        var baseRoots = new[] { project.GetFullPathProperty("BaseOutputPath"), project.GetFullPathProperty("BaseIntermediateOutputPath") }
            .OfType<string>()
            .Select(Path.TrimEndingDirectorySeparator)
            .Concat(roots)
            .ToArray();
        foreach (var root in roots)
        {
            if (!IsUnder(root, projectDirectory) && !WorkTreePaths.HasArtifactLayout(project, files.WorkTreeRoot))
            {
                return new OutputCollection.Uncacheable($"its output folder {root} is outside the project directory");
            }
        }

        var outputs = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(Directory.Exists))
        {
            outputs.UnionWith(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        }

        var previousRoot = WorkTreePaths.GetOutputFolderOfOtherLayout(project, files.WorkTreeRoot);
        var fileList = Path.Combine(roots[1], project.GetProperty("MSBuildProjectFile") + ".FileListAbsolute.txt");
        if (File.Exists(fileList))
        {
            foreach (var line in File.ReadLines(fileList))
            {
                var written = line.Trim();
                if (written.Length == 0)
                {
                    continue;
                }

                var full = Path.GetFullPath(ProjectSnapshot.NormalizeSeparators(written), projectDirectory);
                if (roots.Any(root => IsUnder(full, root)) || !File.Exists(full))
                {
                    continue;
                }

                if (files.ToRelative(full) is null)
                {
                    return new OutputCollection.Uncacheable($"it writes {full}, outside the repository");
                }

                if (files.Contains(full))
                {
                    return new OutputCollection.Uncacheable($"it writes {files.ToRelative(full)}, a file git tracks or sees");
                }

                if (previousRoot is not null && IsUnder(full, previousRoot))
                {
                    continue;
                }

                if (!baseRoots.Any(root => IsUnder(full, root)))
                {
                    return new OutputCollection.Uncacheable($"it writes {files.ToRelative(full)}, outside its bin/ and obj/ folders");
                }

                outputs.Add(full);
            }
        }

        return new OutputCollection.Success(
            outputs
                .Where(file => !PathPattern.MatchesAny(ignoredPatterns, files.ToRelative(file) ?? file))
                .Order(StringComparer.Ordinal)
                .ToArray());
    }

    private static bool IsUnder(string path, string directory)
        => path.Length > directory.Length
            && path.StartsWith(directory, s_pathComparison)
            && path[directory.Length] == Path.DirectorySeparatorChar;
}
