namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// The outputs of a finished project build, or why they cannot be cached.
/// </summary>
internal abstract record OutputCollection
{
    private OutputCollection() { }

    /// <summary>The outputs were found.</summary>
    /// <param name="Files">The full paths of the output files, sorted.</param>
    public sealed record Success(IReadOnlyList<string> Files) : OutputCollection;

    /// <summary>The project writes files the cache cannot restore safely.</summary>
    /// <param name="Reason">What the project writes, for diagnostics.</param>
    public sealed record Uncacheable(string Reason) : OutputCollection;
}
