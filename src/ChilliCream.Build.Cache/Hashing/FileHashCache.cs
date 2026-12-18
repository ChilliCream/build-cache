using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace ChilliCream.Build.Cache.Hashing;

/// <summary>
/// Content hashes of files, remembered by path, size and modification time so unchanged files are
/// not read again on the next build.
/// </summary>
/// <remarks>
/// A file modified within <see cref="RacyWindow"/> of the moment its hash was recorded is always
/// rehashed: a second write in the same timestamp tick would otherwise go unnoticed (the problem
/// git calls "racy git").
/// </remarks>
internal sealed class FileHashCache
{
    public static readonly TimeSpan RacyWindow = TimeSpan.FromSeconds(2);

    private readonly ConcurrentDictionary<string, Entry> _entries;
    private readonly Func<DateTime> _utcNow;
    private int _rehashed;

    private FileHashCache(ConcurrentDictionary<string, Entry> entries, Func<DateTime> utcNow)
    {
        _entries = entries;
        _utcNow = utcNow;
    }

    /// <summary>The number of files read and hashed since the cache was loaded.</summary>
    public int RehashedFiles => _rehashed;

    public static FileHashCache CreateEmpty(Func<DateTime>? utcNow = null)
        => new(new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal), utcNow ?? (() => DateTime.UtcNow));

    /// <summary>
    /// Loads a cache saved by <see cref="Save"/>. A missing or unreadable file gives an empty cache.
    /// </summary>
    public static FileHashCache Load(string path, Func<DateTime>? utcNow = null)
    {
        var cache = CreateEmpty(utcNow);
        if (!File.Exists(path))
        {
            return cache;
        }

        try
        {
            foreach (var line in File.ReadLines(path))
            {
                var fields = line.Split('\t', 5);
                if (fields.Length == 5
                    && long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                    && long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var modified)
                    && long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var recorded))
                {
                    cache._entries[fields[4]] = new Entry(fields[0], size, modified, recorded);
                }
            }
        }
        catch (IOException)
        {
            return CreateEmpty(utcNow);
        }

        return cache;
    }

    /// <summary>
    /// Returns the content hash of a file, or <see cref="ContentHash.Missing"/> if it does not exist.
    /// </summary>
    public string GetHash(string fullPath) => GetHash(fullPath, out _);

    /// <summary>
    /// Returns the content hash of a file and the size and modification time it was read with.
    /// </summary>
    public string GetHash(string fullPath, out FileStamp stamp)
    {
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            stamp = FileStamp.Missing;
            return ContentHash.Missing;
        }

        stamp = new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks);
        if (_entries.TryGetValue(fullPath, out var entry)
            && entry.Size == stamp.Size
            && entry.ModifiedTicks == stamp.ModifiedTicks
            && entry.RecordedTicks - entry.ModifiedTicks > RacyWindow.Ticks)
        {
            return entry.Hash;
        }

        var recorded = _utcNow().Ticks;
        string hash;
        try
        {
            hash = ContentHash.OfFile(fullPath);
        }
        catch (FileNotFoundException)
        {
            stamp = FileStamp.Missing;
            return ContentHash.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            stamp = FileStamp.Missing;
            return ContentHash.Missing;
        }

        Interlocked.Increment(ref _rehashed);
        _entries[fullPath] = new Entry(hash, stamp.Size, stamp.ModifiedTicks, recorded);
        return hash;
    }

    /// <summary>
    /// Records the hash of a file the caller just wrote, so it is not read again to hash it.
    /// </summary>
    public void Record(string fullPath, string hash)
    {
        var stamp = FileStamp.Of(fullPath);
        if (stamp != FileStamp.Missing)
        {
            _entries[fullPath] = new Entry(hash, stamp.Size, stamp.ModifiedTicks, _utcNow().Ticks);
        }
    }

    /// <summary>
    /// Writes the cache atomically. Entries for files that no longer exist are dropped.
    /// </summary>
    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);

        var builder = new StringBuilder();
        foreach (var (file, entry) in _entries)
        {
            if (!File.Exists(file))
            {
                continue;
            }

            builder.Append(entry.Hash).Append('\t')
                .Append(entry.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.ModifiedTicks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.RecordedTicks.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(file).Append('\n');
        }

        var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temp, builder.ToString());
        File.Move(temp, path, overwrite: true);
    }

    private sealed record Entry(string Hash, long Size, long ModifiedTicks, long RecordedTicks);
}
