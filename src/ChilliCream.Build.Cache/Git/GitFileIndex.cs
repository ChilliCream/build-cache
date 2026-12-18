namespace ChilliCream.Build.Cache.Git;

/// <summary>
/// The files git sees in the work tree, queryable by directory.
/// </summary>
internal sealed class GitFileIndex
{
    private readonly string[] _sortedRelativePaths;

    public GitFileIndex(string workTreeRoot, IEnumerable<string> relativePaths)
    {
        WorkTreeRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workTreeRoot));
        _sortedRelativePaths = relativePaths
            .Select(path => path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public string WorkTreeRoot { get; }

    public int Count => _sortedRelativePaths.Length;

    /// <summary>
    /// Returns the full paths of all files at any depth below <paramref name="directory"/>.
    /// Returns nothing for a directory outside the work tree.
    /// </summary>
    public IReadOnlyList<string> GetFilesUnder(string directory)
    {
        var relative = ToRelative(directory);
        if (relative is null)
        {
            return [];
        }

        if (relative.Length == 0)
        {
            return _sortedRelativePaths.Select(ToFull).ToArray();
        }

        var prefix = relative + "/";
        var start = Array.BinarySearch(_sortedRelativePaths, prefix, StringComparer.Ordinal);
        if (start < 0)
        {
            start = ~start;
        }

        var files = new List<string>();
        for (var i = start; i < _sortedRelativePaths.Length && _sortedRelativePaths[i].StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            files.Add(ToFull(_sortedRelativePaths[i]));
        }

        return files;
    }

    /// <summary>
    /// Returns whether git sees the file at <paramref name="path"/> (tracked, or untracked and not ignored).
    /// </summary>
    public bool Contains(string path)
    {
        var relative = ToRelative(path);
        return relative is not null && Array.BinarySearch(_sortedRelativePaths, relative, StringComparer.Ordinal) >= 0;
    }

    /// <summary>
    /// Returns the path relative to the work tree root with forward slashes, the empty string for
    /// the root itself, or <see langword="null"/> when the path is outside the work tree.
    /// </summary>
    public string? ToRelative(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.Length == WorkTreeRoot.Length)
        {
            return string.Equals(full, WorkTreeRoot, StringComparison.Ordinal) ? string.Empty : null;
        }

        if (full.Length > WorkTreeRoot.Length
            && full.StartsWith(WorkTreeRoot, StringComparison.Ordinal)
            && full[WorkTreeRoot.Length] == Path.DirectorySeparatorChar)
        {
            return full[(WorkTreeRoot.Length + 1)..].Replace('\\', '/');
        }

        return null;
    }

    private string ToFull(string relative)
        => Path.Combine(WorkTreeRoot, relative.Replace('/', Path.DirectorySeparatorChar));
}
