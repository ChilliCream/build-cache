namespace ChilliCream.Build.Cache.Projects;

/// <summary>
/// One evaluated item of a <see cref="ProjectSnapshot"/>.
/// </summary>
/// <param name="ItemType">The item type, such as <c>Compile</c>.</param>
/// <param name="EvaluatedInclude">The evaluated include, usually a path relative to the project.</param>
/// <param name="Metadata">The item's metadata, sorted by name ignoring case.</param>
internal sealed record ItemSnapshot(
    string ItemType,
    string EvaluatedInclude,
    IReadOnlyList<KeyValuePair<string, string>> Metadata);
