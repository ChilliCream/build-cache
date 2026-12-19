namespace ChilliCream.Build.Cache.Tool;

/// <summary>
/// A configuration file with one <c>name=value</c> switch per line (<c>cache=on</c>,
/// <c>hardlinks=off</c>), as the plugin's targets file reads it.
/// </summary>
internal static class SwitchFile
{
    public const string Worktrees = "worktrees";
    public const string Cache = "cache";
    public const string Tests = "tests";
    public const string HardLinks = "hardlinks";

    /// <summary>
    /// Sets one switch and keeps the other lines.
    /// </summary>
    public static void Set(string path, string name, bool on)
    {
        var lines = File.Exists(path)
            ? File.ReadAllLines(path).Where(line => line.Trim().Length > 0 && !IsSwitch(line, name)).ToList()
            : [];
        lines.Add($"{name}={(on ? "on" : "off")}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    /// <summary>
    /// Returns the value of a switch, or <see langword="null"/> when the file does not set it.
    /// </summary>
    public static bool? Get(string path, string name)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        bool? value = null;
        foreach (var line in File.ReadAllLines(path))
        {
            if (IsSwitch(line, name))
            {
                value = string.Equals(line.Split('=', 2)[1].Trim(), "on", StringComparison.OrdinalIgnoreCase);
            }
        }

        return value;
    }

    /// <summary>
    /// Returns the file's switches on one line, for display.
    /// </summary>
    public static string Describe(string path)
        => File.Exists(path)
            ? string.Join(", ", File.ReadAllLines(path).Select(line => line.Trim()).Where(line => line.Length > 0))
            : "(none)";

    private static bool IsSwitch(string line, string name)
    {
        var parts = line.Split('=', 2);
        return parts.Length == 2 && string.Equals(parts[0].Trim(), name, StringComparison.OrdinalIgnoreCase);
    }
}
