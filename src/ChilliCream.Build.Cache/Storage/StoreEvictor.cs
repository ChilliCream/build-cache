namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// Keeps the store below its size limit by deleting the least recently used entries and the
/// blobs only they referenced.
/// </summary>
/// <remarks>
/// The files under <c>links/</c> count towards the size and go first: they are copies of blobs
/// that are made again when needed, and deleting one leaves the output files linked to it intact.
/// A hit touches its entry file (<see cref="CacheStore.Touch"/>), so an entry's mtime is its last
/// use. Eviction shrinks the store to <see cref="TargetRatio"/> of the limit, so the next build
/// does not evict again. Blobs no entry references (left by an interrupted build) and staged
/// files are deleted once they are older than <see cref="OrphanAge"/>: a younger blob may belong
/// to an entry another build is about to write. A build that loses a blob to a concurrent
/// eviction sees it missing on its next lookup and treats the entry as a miss.
/// </remarks>
internal static class StoreEvictor
{
    public const double TargetRatio = 0.8;

    public static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);

    /// <summary>
    /// Evicts entries until the blobs fit in <see cref="TargetRatio"/> of
    /// <paramref name="maxBytes"/>. Does nothing while the store is below <paramref name="maxBytes"/>.
    /// </summary>
    public static EvictionResult Evict(CacheStore store, long maxBytes, DateTime utcNow)
    {
        var layout = store.Layout;
        var blobs = new Dictionary<string, (string Path, long Size, DateTime ModifiedUtc)>(StringComparer.Ordinal);
        long size = 0;
        foreach (var file in EnumerateFiles(layout.BlobsDirectory, "*"))
        {
            blobs[file.Name] = (file.FullName, file.Length, file.LastWriteTimeUtc);
            size += file.Length;
        }

        var links = EnumerateFiles(layout.StoreLinksDirectory, "*").ToArray();
        size += links.Sum(link => link.Length);
        if (size <= maxBytes)
        {
            return new EvictionResult(0, 0, 0, size);
        }

        var removedLinks = 0;
        long freedLinks = 0;
        foreach (var link in links)
        {
            if (utcNow - link.CreationTimeUtc > OrphanAge && TryDelete(link.FullName))
            {
                removedLinks++;
                freedLinks += link.Length;
                size -= link.Length;
            }
        }

        var references = new Dictionary<string, int>(StringComparer.Ordinal);
        var entries = new List<(FileInfo File, string[] Hashes)>();
        foreach (var file in EnumerateFiles(layout.EntriesDirectory, "*.json"))
        {
            var hashes = store.TryLoadEntry(Path.GetFileNameWithoutExtension(file.Name))?.Outputs
                .Select(output => output.Hash)
                .Distinct(StringComparer.Ordinal)
                .ToArray() ?? [];
            entries.Add((file, hashes));
            foreach (var hash in hashes)
            {
                references[hash] = references.GetValueOrDefault(hash) + 1;
            }
        }

        var target = (long)(maxBytes * TargetRatio);
        var removedEntries = 0;
        var removedBlobs = removedLinks;
        var freed = freedLinks;

        // Blobs no entry references are waste; they go before any entry.
        foreach (var (hash, blob) in blobs.Where(blob => !references.ContainsKey(blob.Key)).ToArray())
        {
            if (utcNow - blob.ModifiedUtc > OrphanAge && TryDelete(blob.Path))
            {
                blobs.Remove(hash);
                removedBlobs++;
                freed += blob.Size;
                size -= blob.Size;
            }
        }

        // Unreadable entries (an older schema, a torn file) can never be served; they go first.
        foreach (var (file, hashes) in entries.OrderBy(entry => entry.Hashes.Length == 0 ? DateTime.MinValue : entry.File.LastWriteTimeUtc))
        {
            if (size <= target)
            {
                break;
            }

            if (!TryDelete(file.FullName))
            {
                continue;
            }

            removedEntries++;
            foreach (var hash in hashes)
            {
                references[hash]--;
                if (references[hash] == 0 && blobs.Remove(hash, out var blob) && TryDelete(blob.Path))
                {
                    removedBlobs++;
                    freed += blob.Size;
                    size -= blob.Size;
                }
            }
        }

        foreach (var file in EnumerateFiles(layout.TempDirectory, "*"))
        {
            if (utcNow - file.LastWriteTimeUtc > OrphanAge)
            {
                TryDelete(file.FullName);
            }
        }

        return new EvictionResult(removedEntries, removedBlobs, freed, size);
    }

    private static IEnumerable<FileInfo> EnumerateFiles(string directory, string pattern)
        => Directory.Exists(directory)
            ? new DirectoryInfo(directory).EnumerateFiles(pattern, SearchOption.AllDirectories)
            : [];

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// What one eviction pass removed.
/// </summary>
/// <param name="RemovedEntries">The number of entries deleted.</param>
/// <param name="RemovedBlobs">The number of blobs deleted.</param>
/// <param name="FreedBytes">The bytes the deleted blobs held.</param>
/// <param name="SizeBytes">The size of all blobs after eviction.</param>
internal sealed record EvictionResult(int RemovedEntries, int RemovedBlobs, long FreedBytes, long SizeBytes);
