namespace ChilliCream.Build.Cache.Settings;

/// <summary>
/// Controls whether the cache serves hits and whether it stores new entries.
/// </summary>
internal enum BuildCacheMode
{
    /// <summary>Serve hits and store entries for misses.</summary>
    ReadWrite,

    /// <summary>Serve hits; never store entries.</summary>
    ReadOnly,

    /// <summary>Never serve hits; store entries for every cacheable build.</summary>
    WriteOnly,

    /// <summary>
    /// Never serve hits. When an entry exists, build anyway and compare the outputs with it;
    /// when none exists, store one.
    /// </summary>
    Verify
}
