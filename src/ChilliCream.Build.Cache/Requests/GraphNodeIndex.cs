namespace ChilliCream.Build.Cache.Requests;

/// <summary>
/// Finds the project graph node for a build request by project path and global properties.
/// </summary>
/// <typeparam name="TNode">The node type; generic so the lookup can be tested without MSBuild.</typeparam>
internal sealed class GraphNodeIndex<TNode>
    where TNode : class
{
    private readonly Dictionary<string, List<Entry>> _entriesByPath;

    private GraphNodeIndex(Dictionary<string, List<Entry>> entriesByPath)
    {
        _entriesByPath = entriesByPath;
    }

    /// <summary>
    /// The comparer for project paths on the current platform.
    /// </summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public static GraphNodeIndex<TNode> Create(
        IEnumerable<TNode> nodes,
        Func<TNode, string> projectPath,
        Func<TNode, IReadOnlyDictionary<string, string>> globalProperties)
    {
        var entriesByPath = new Dictionary<string, List<Entry>>(PathComparer);
        foreach (var node in nodes)
        {
            var path = Path.GetFullPath(projectPath(node));
            if (!entriesByPath.TryGetValue(path, out var entries))
            {
                entries = [];
                entriesByPath.Add(path, entries);
            }

            entries.Add(new Entry(node, globalProperties(node)));
        }

        return new GraphNodeIndex<TNode>(entriesByPath);
    }

    /// <summary>
    /// Returns the node whose project path and global properties equal the request's, or
    /// <see langword="null"/> if there is none or more than one.
    /// </summary>
    public TNode? Find(string projectPath, IReadOnlyDictionary<string, string> globalProperties)
    {
        if (!_entriesByPath.TryGetValue(Path.GetFullPath(projectPath), out var entries))
        {
            return null;
        }

        TNode? match = null;
        foreach (var entry in entries)
        {
            if (!HaveSameProperties(entry.GlobalProperties, globalProperties))
            {
                continue;
            }

            if (match is not null)
            {
                return null;
            }

            match = entry.Node;
        }

        return match;
    }

    private static bool HaveSameProperties(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var rightByName = new Dictionary<string, string>(right.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in right)
        {
            rightByName[name] = value;
        }

        foreach (var (name, value) in left)
        {
            if (!rightByName.TryGetValue(name, out var other) || !string.Equals(value, other, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record Entry(TNode Node, IReadOnlyDictionary<string, string> GlobalProperties);
}
