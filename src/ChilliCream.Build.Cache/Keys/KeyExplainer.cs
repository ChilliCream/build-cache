namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Describes how two sets of key components differ, to explain a cache miss.
/// </summary>
internal static class KeyExplainer
{
    /// <summary>
    /// Returns one line per difference, most fundamental first: toolchain, environment, evaluated
    /// properties, items, files, dependencies.
    /// </summary>
    public static IReadOnlyList<string> Explain(KeyComponents previous, KeyComponents current)
    {
        var differences = new List<string>();

        if (!string.Equals(previous.Toolchain, current.Toolchain, StringComparison.Ordinal))
        {
            differences.Add($"toolchain changed ({previous.Toolchain} -> {current.Toolchain})");
        }

        if (previous.Environment.TryGetValue(NodeKeyBuilder.SourceRevisionName, out var previousCommit)
            && current.Environment.TryGetValue(NodeKeyBuilder.SourceRevisionName, out var currentCommit)
            && !string.Equals(previousCommit, currentCommit, StringComparison.Ordinal))
        {
            differences.Add($"source revision changed ({NodeKeyBuilder.SourceRevisionName} {previousCommit[..Math.Min(12, previousCommit.Length)]} -> {currentCommit[..Math.Min(12, currentCommit.Length)]})");
        }

        AddDictionaryDifferences(
            differences,
            "environment variable",
            Without(previous.Environment, NodeKeyBuilder.SourceRevisionName),
            Without(current.Environment, NodeKeyBuilder.SourceRevisionName));

        if (!string.Equals(previous.PropertiesHash, current.PropertiesHash, StringComparison.Ordinal))
        {
            if (previous.Properties is not null && current.Properties is not null)
            {
                AddDictionaryDifferences(differences, "property", previous.Properties, current.Properties, showValues: true);
            }
            else
            {
                differences.Add("evaluated properties changed (build with -p:ChilliCreamBuildCacheExplain=true twice to list them)");
            }
        }

        if (!string.Equals(previous.ItemsHash, current.ItemsHash, StringComparison.Ordinal))
        {
            differences.Add("evaluated items changed");
        }

        AddDictionaryDifferences(differences, "file", previous.Files, current.Files);
        AddDictionaryDifferences(differences, "dependency", previous.Dependencies, current.Dependencies);

        return differences;
    }

    /// <summary>
    /// Formats the first <paramref name="limit"/> differences on one line.
    /// </summary>
    public static string Summarize(IReadOnlyList<string> differences, int limit)
    {
        if (differences.Count == 0)
        {
            return "no recorded component changed";
        }

        var shown = string.Join("; ", differences.Take(limit));
        return differences.Count > limit ? $"{shown}; and {differences.Count - limit} more" : shown;
    }

    private static void AddDictionaryDifferences(
        List<string> differences,
        string kind,
        IReadOnlyDictionary<string, string> previous,
        IReadOnlyDictionary<string, string> current,
        bool showValues = false)
    {
        foreach (var (name, value) in current.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!previous.TryGetValue(name, out var previousValue))
            {
                differences.Add(showValues ? $"{kind} added: {name}={value}" : $"{kind} added: {name}");
            }
            else if (!string.Equals(previousValue, value, StringComparison.Ordinal))
            {
                differences.Add(showValues ? $"{kind} changed: {name} '{previousValue}' -> '{value}'" : $"{kind} changed: {name}");
            }
        }

        foreach (var name in previous.Keys.Where(name => !current.ContainsKey(name)).Order(StringComparer.Ordinal))
        {
            differences.Add($"{kind} removed: {name}");
        }
    }

    private static IReadOnlyDictionary<string, string> Without(IReadOnlyDictionary<string, string> values, string name)
        => values.ContainsKey(name) ? values.Where(entry => entry.Key != name).ToDictionary(StringComparer.Ordinal) : values;
}
