namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// A stored build result: the output files of one project request and the results MSBuild
/// returned for its targets.
/// </summary>
/// <param name="Schema">The entry format version.</param>
/// <param name="Key">The request key (node key plus targets).</param>
/// <param name="NodeKey">The node key.</param>
/// <param name="Label">The node label, for diagnostics.</param>
/// <param name="Targets">The requested targets, sorted.</param>
/// <param name="CreatedUtc">When the entry was stored.</param>
/// <param name="Outputs">The output files, sorted by path.</param>
/// <param name="TargetResults">The results of the requested targets, as MSBuild returned them.</param>
internal sealed record CacheEntry(
    int Schema,
    string Key,
    string NodeKey,
    string Label,
    IReadOnlyList<string> Targets,
    DateTime CreatedUtc,
    IReadOnlyList<OutputFile> Outputs,
    IReadOnlyList<StoredTargetResult> TargetResults)
{
    /// <summary>
    /// The entry format. 2 added <see cref="OutputFile.ModifiedTicks"/>; older entries are not
    /// served, because restoring them cannot give files the times MSBuild expects.
    /// </summary>
    public const int CurrentSchema = 2;

    public string? WorkTreeRoot { get; init; }
}

/// <summary>
/// One output file of a <see cref="CacheEntry"/>.
/// </summary>
/// <param name="Path">The path relative to the repository root, with forward slashes.</param>
/// <param name="Hash">The SHA-256 of the content, which is also the blob name.</param>
/// <param name="Size">The length in bytes.</param>
/// <param name="Executable">Whether the file has the owner execute permission (for example <c>apphost</c>).</param>
/// <param name="ModifiedTicks">
/// The modification time the file had when it was stored, in UTC ticks. MSBuild's Copy task gives
/// a copy the time of its source and later skips it only if the two still match, so a restored
/// copy needs this time back. 0 means unknown.
/// </param>
internal sealed record OutputFile(string Path, string Hash, long Size, bool Executable, long ModifiedTicks = 0)
{
    // Generated SDK text is rebased in memory on a cross-worktree hit, never published.
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? LocalContent { get; init; }
}

/// <summary>
/// The result of one target, replayed on a cache hit.
/// </summary>
/// <param name="Name">The target name.</param>
/// <param name="Succeeded">Whether the target succeeded.</param>
/// <param name="Items">The items the target returned.</param>
internal sealed record StoredTargetResult(string Name, bool Succeeded, IReadOnlyList<StoredItem> Items);

/// <summary>
/// One item returned by a target, with MSBuild escaping preserved.
/// </summary>
/// <param name="Spec">The escaped item spec.</param>
/// <param name="Metadata">The escaped custom metadata.</param>
internal sealed record StoredItem(string Spec, IReadOnlyDictionary<string, string> Metadata);
