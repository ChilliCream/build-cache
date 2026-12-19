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
