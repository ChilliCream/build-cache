namespace ChilliCream.Build.Cache.Requests;

/// <summary>
/// Whether a build request can be served from, and stored in, the cache.
/// </summary>
internal abstract record RequestClassification
{
    private RequestClassification() { }

    /// <summary>The request builds the project and nothing else with side effects.</summary>
    /// <param name="Targets">The requested targets, sorted ordinally and ignoring case; part of the key.</param>
    public sealed record Cacheable(IReadOnlyList<string> Targets) : RequestClassification;

    /// <summary>The request must be built by MSBuild and its result is not stored.</summary>
    /// <param name="Reason">Why the request is not cacheable, for diagnostics.</param>
    public sealed record NotCacheable(string Reason) : RequestClassification;
}
