namespace ChilliCream.Build.Cache.Settings;

/// <summary>
/// The plugin settings for one build, parsed from the metadata of the <c>ProjectCachePlugin</c> item.
/// </summary>
/// <param name="Mode">Whether hits are served and entries stored.</param>
/// <param name="Root">The store directory, or <see langword="null"/> to use the git common directory.</param>
/// <param name="MaxSizeInMegabytes">The store size above which old entries are evicted.</param>
/// <param name="Salt">A free-form value mixed into every key; changing it starts from an empty cache.</param>
/// <param name="EnvironmentVariables">Environment variables whose values are part of every key.</param>
/// <param name="IgnoredGlobalProperties">Global properties, in addition to the built-in list, left out of keys.</param>
/// <param name="IgnoredProperties">Evaluated properties, in addition to the built-in list, left out of keys.</param>
/// <param name="IgnoredOutputPatterns">Output paths (relative to the repository root) never captured.</param>
/// <param name="VerifyIgnoredOutputPatterns">Output paths allowed to differ in <see cref="BuildCacheMode.Verify"/>.</param>
/// <param name="Explain">Whether to log every key difference on a miss, rather than a summary.</param>
/// <param name="HardLinks">
/// Whether restored output-folder assemblies may be hard links into the store. It follows
/// <c>CreateHardLinksForCopyLocalIfPossible</c>, which also controls dependency links during compilation.
/// </param>
/// <param name="LinksRoot">Optional local root for writable link sources and their staging files.</param>
/// <param name="CloneFiles">Prefer copy-on-write restores where available.</param>
/// <param name="DaemonSocket">Optional Unix socket for coordinating misses against a shared store.</param>
internal sealed record BuildCacheSettings(
    BuildCacheMode Mode,
    string? Root,
    long MaxSizeInMegabytes,
    string Salt,
    IReadOnlyList<string> EnvironmentVariables,
    IReadOnlyList<string> IgnoredGlobalProperties,
    IReadOnlyList<string> IgnoredProperties,
    IReadOnlyList<string> IgnoredOutputPatterns,
    IReadOnlyList<string> VerifyIgnoredOutputPatterns,
    bool Explain,
    bool HardLinks = true,
    string? LinksRoot = null,
    bool CloneFiles = true,
    string? DaemonSocket = null)
{
    public const long DefaultMaxSizeInMegabytes = 20480;

    public bool CanServeHits => Mode is BuildCacheMode.ReadWrite or BuildCacheMode.ReadOnly;

    public bool CanStoreEntries => Mode is not BuildCacheMode.ReadOnly;
}
