namespace ChilliCream.Build.Cache;

/// <summary>
/// Counters for the end-of-build summary. Thread-safe: MSBuild queries the plugin in parallel.
/// </summary>
internal sealed class BuildCacheStatistics
{
    private int _hits;
    private int _misses;
    private int _notCacheable;
    private int _stored;
    private int _uncacheable;
    private int _failed;
    private int _unfinished;
    private int _verified;
    private long _restoredBytes;
    private long _linkedFiles;
    private long _storedBytes;

    public int Hits => _hits;

    public int Misses => _misses;

    public int NotCacheable => _notCacheable;

    public int Stored => _stored;

    public int Uncacheable => _uncacheable;

    public int Failed => _failed;

    public int Unfinished => _unfinished;

    public int Verified => _verified;

    public void RecordHit(long restoredBytes, long linkedFiles = 0)
    {
        Interlocked.Increment(ref _hits);
        Interlocked.Add(ref _restoredBytes, restoredBytes);
        Interlocked.Add(ref _linkedFiles, linkedFiles);
    }

    public void RecordMiss() => Interlocked.Increment(ref _misses);

    public void RecordNotCacheable() => Interlocked.Increment(ref _notCacheable);

    public void RecordStored(long storedBytes)
    {
        Interlocked.Increment(ref _stored);
        Interlocked.Add(ref _storedBytes, storedBytes);
    }

    public void RecordUncacheable() => Interlocked.Increment(ref _uncacheable);

    public void RecordFailed() => Interlocked.Increment(ref _failed);

    public void RecordUnfinished() => Interlocked.Increment(ref _unfinished);

    public void RecordVerified() => Interlocked.Increment(ref _verified);

    /// <summary>
    /// Summarizes the build. Every miss ends in exactly one of: stored, verified, uncacheable,
    /// failed or unfinished.
    /// </summary>
    public string Describe()
        => $"{_hits} hits ({FormatBytes(_restoredBytes)} copied, {_linkedFiles} files linked), {_misses} misses, {_notCacheable} requests not cacheable. "
            + $"Misses: {_stored} stored ({FormatBytes(_storedBytes)} new content), {_verified} verified, {_uncacheable} uncacheable, "
            + $"{_failed} failed, {_unfinished} unfinished.";

    internal static string FormatBytes(long bytes)
        => bytes switch
        {
            >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
            >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
            >= 1L << 10 => $"{bytes / (double)(1L << 10):0.0} KB",
            _ => $"{bytes} B"
        };
}
