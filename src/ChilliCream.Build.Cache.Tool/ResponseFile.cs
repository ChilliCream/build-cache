namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// <c>Directory.Build.rsp</c>, the file MSBuild reads extra command-line switches from. MSBuild
/// only asks cache plugins in graph builds, and <c>-graph</c> can only come from the command
/// line or from the nearest such file in or above the project's folder.
/// </summary>
internal static class ResponseFile
{
    public const string FileName = "Directory.Build.rsp";

    /// <summary>
    /// Returns the nearest response file in or above <paramref name="directory"/>; MSBuild uses
    /// only that one.
    /// </summary>
    public static string? FindNearest(string directory)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns whether a response file turns graph builds on.
    /// </summary>
    public static bool EnablesGraph(string path)
        => File.ReadAllLines(path).Any(IsGraphSwitch);

    /// <summary>
    /// Adds <c>-graph</c> to a response file, creating it if needed. Returns whether it changed.
    /// </summary>
    public static bool AddGraph(string path)
    {
        if (File.Exists(path) && EnablesGraph(path))
        {
            return false;
        }

        File.AppendAllLines(path, ["-graph"]);
        return true;
    }

    /// <summary>
    /// Returns whether the file holds nothing but the graph switch, so it can be deleted again.
    /// </summary>
    public static bool HoldsOnlyGraph(string path)
        => File.ReadAllLines(path).Where(line => line.Trim().Length > 0).All(IsGraphSwitch);

    // The SDK chooses project.assets.json before package or user-level targets load.
    // MSBuild expands this token relative to the response file in each checkout.
    private const string ArtifactsOption = "ArtifactsPath=\"%MSBuildThisFileDirectory%artifacts\"";
    private const string WorktreeOptions =
        "-p:ChilliCreamBuildCacheShareWorktrees=relative -restoreProperty:" + ArtifactsOption + " -p:" + ArtifactsOption;

    public static void ConfigureWorktrees(string path, bool on)
    {
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new ToolException($"Cannot edit a symbolic link at {path}.");
        }

        var exists = File.Exists(path);
        var original = string.Empty;
        System.Text.Encoding encoding = new System.Text.UTF8Encoding(false, true);
        if (exists)
        {
            using var reader = new StreamReader(path, encoding, detectEncodingFromByteOrderMarks: true);
            original = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }

        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        const string marker = "# ChilliCream.Build.Cache worktrees";
        var block = newline + marker + newline;
        var suffix = WorktreeOptions + newline + "# End ChilliCream.Build.Cache worktrees" + newline;
        var graph = "-graph" + newline;
        var remaining = original.Replace(block + graph + suffix, "", StringComparison.Ordinal)
            .Replace(block + suffix, "", StringComparison.Ordinal);
        if (remaining.Contains(marker, StringComparison.Ordinal))
        {
            throw new ToolException($"The worktree settings in {path} were edited. Review them manually.");
        }

        var enabled = remaining != original;
        if (enabled == on)
        {
            return;
        }

        if (on)
        {
            string[] conflicts =
            [
                "ArtifactsPath", "UseArtifactsOutput", "PathMap", "ChilliCreamBuildCacheShareWorktrees",
                "OutDir", "OutputPath", "graph:false", "graphBuild:false"
            ];
            if (conflicts.Any(name => original.Contains(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ToolException($"Check existing worktree, graph or output settings in {path} before enabling sharing.");
            }

            remaining += block + (exists && EnablesGraph(path) ? "" : graph) + suffix;
        }

        if (remaining.Length == 0)
        {
            File.Delete(path);
            return;
        }

        File.WriteAllText(path, remaining, encoding);
    }

    private static bool IsGraphSwitch(string line)
    {
        var text = line.Trim();
        if (text.Length == 0 || (text[0] != '-' && text[0] != '/'))
        {
            return false;
        }

        text = text[1..];
        return string.Equals(text, "graph", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "graph:true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "graphBuild", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "graphBuild:true", StringComparison.OrdinalIgnoreCase);
    }
}
