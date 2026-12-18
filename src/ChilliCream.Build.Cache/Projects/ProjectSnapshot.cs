namespace ChilliCream.Build.Cache.Projects;

/// <summary>
/// The evaluated state of one project graph node, copied before any project builds.
/// </summary>
/// <remarks>
/// Graph builds reuse the graph's project instances, and executing targets changes their
/// properties and items. The key must be computed from the evaluation result, so the plugin
/// copies it into this immutable snapshot first.
/// </remarks>
/// <param name="FullPath">The project file path.</param>
/// <param name="GlobalProperties">The node's global properties.</param>
/// <param name="Properties">All evaluated properties, by name ignoring case.</param>
/// <param name="Items">All evaluated items in evaluation order.</param>
/// <param name="ImportPaths">The full paths of all imported MSBuild files.</param>
/// <param name="DefaultTargets">The project's default targets.</param>
/// <param name="InitialTargets">The project's initial targets, which MSBuild runs before any requested target.</param>
internal sealed record ProjectSnapshot(
    string FullPath,
    IReadOnlyDictionary<string, string> GlobalProperties,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<ItemSnapshot> Items,
    IReadOnlyList<string> ImportPaths,
    IReadOnlyList<string> DefaultTargets,
    IReadOnlyList<string> InitialTargets)
{
    public string Directory => Path.GetDirectoryName(FullPath)!;

    public string GetProperty(string name) => Properties.TryGetValue(name, out var value) ? value : string.Empty;

    /// <summary>
    /// Whether this node is the outer build of a multi-targeted project, which only dispatches
    /// the per-framework inner builds.
    /// </summary>
    public bool IsOuterBuild => string.Equals(GetProperty("IsCrossTargetingBuild"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves a path property (such as <c>OutputPath</c>) against the project directory.
    /// Returns <see langword="null"/> when the property is empty.
    /// </summary>
    public string? GetFullPathProperty(string name)
    {
        var value = GetProperty(name);
        return value.Length == 0 ? null : Path.GetFullPath(Path.Combine(Directory, NormalizeSeparators(value)));
    }

    /// <summary>
    /// Converts <c>\</c> to the platform separator on Unix. MSBuild keeps Windows separators in
    /// property values such as <c>BaseOutputPath</c> (<c>bin\</c>) and only fixes them up when a
    /// task uses the path.
    /// </summary>
    public static string NormalizeSeparators(string path)
        => Path.DirectorySeparatorChar == '\\' ? path : path.Replace('\\', Path.DirectorySeparatorChar);
}
