using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// The content-addressed store: read-only blobs named by their SHA-256, and JSON entries that
/// list the blobs of one build result.
/// </summary>
/// <remarks>
/// <para>
/// Safe for concurrent builds without a lock: blobs and entries are staged in a temp directory
/// on the same volume and moved into place atomically, and an entry is only written after all of
/// its blobs exist.
/// </para>
/// <para>
/// Blobs are never hard-linked into a work tree. Output files are linked to separate, writable
/// copies under <c>links/</c> instead (see <see cref="Materialize"/>), so a program that writes
/// to a linked output file in place can change other outputs linked to the same copy, but never
/// what the store holds. Such a copy is checked before each use and made again when it changed.
/// </para>
/// </remarks>
internal sealed class CacheStore
{
    private const int LinkAttempts = 3;

    private readonly ConcurrentDictionary<string, object> _linkFileLocks = new(StringComparer.Ordinal);
    private volatile bool _linksUnavailable;
    private long _linkSourceBytes;
    private long _linkedBytes;

    private const UnixFileMode BlobMode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const int CopyBufferSize = 1 << 20;

    private static readonly JsonSerializerOptions s_options = new() { WriteIndented = false };

    private readonly FileClone? _clone;

    public CacheStore(StoreLayout layout, bool cloneFiles = true)
    {
        _clone = cloneFiles ? new FileClone() : null;
        Layout = layout;
    }

    public StoreLayout Layout { get; }

    public long LinkSourceBytes => Interlocked.Read(ref _linkSourceBytes);

    public long LinkedBytes => Interlocked.Read(ref _linkedBytes);

    /// <summary>
    /// Returns the entry for <paramref name="key"/>, or <see langword="null"/> when there is none
    /// or it cannot be read.
    /// </summary>
    public CacheEntry? TryLoadEntry(string key)
    {
        var path = Layout.GetEntryPath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var entry = JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(path), s_options);
            return entry?.Schema == CacheEntry.CurrentSchema && string.Equals(entry.Key, key, StringComparison.Ordinal)
                ? entry
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes an entry. All of its blobs must already be in the store.
    /// </summary>
    public void SaveEntry(CacheEntry entry)
        => AtomicFile.WriteAllText(Layout.GetEntryPath(entry.Key), JsonSerializer.Serialize(entry, s_options), Layout.TempDirectory);

    /// <summary>
    /// Marks an entry as used now, so eviction removes the least recently used entries first.
    /// </summary>
    public void Touch(string key)
    {
        try
        {
            File.SetLastWriteTimeUtc(Layout.GetEntryPath(key), DateTime.UtcNow);
        }
        catch (IOException)
        {
            // The entry was evicted concurrently; the next lookup treats it as a miss.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }

    public bool HasBlob(string hash) => File.Exists(Layout.GetBlobPath(hash));

    /// <summary>
    /// Returns the path of the first output of <paramref name="entry"/> whose blob is missing, or
    /// <see langword="null"/> when all are present.
    /// </summary>
    public string? FindMissingBlob(CacheEntry entry)
    {
        foreach (var output in entry.Outputs)
        {
            if (!HasBlob(output.Hash))
            {
                return output.Path;
            }
        }

        return null;
    }

    /// <summary>
    /// Adds a file's content to the store.
    /// </summary>
    /// <returns>
    /// The hash and size of the content that was stored, and the number of bytes the store grew
    /// by (0 when the content was already there). When builds race to add the same content, more
    /// than one can count it (see <see cref="AtomicFile.MoveIfAbsent"/>).
    /// </returns>
    /// <param name="source">The file to add.</param>
    /// <param name="knownHash">The file's current hash, from the file hash cache.</param>
    public (string Hash, long Size, long AddedBytes) AddBlob(string source, string knownHash)
    {
        // Checking first avoids writing content the store already has, such as the same
        // dependency copied into many output folders.
        var hash = knownHash;
        if (HasBlob(hash))
        {
            return (hash, new FileInfo(source).Length, 0);
        }

        // The source can change between hashing and copying; name the blob after what was copied.
        var staged = AtomicFile.CreateTempPath(Layout.TempDirectory, source);
        try
        {
            var (stagedHash, size) = CopyAndHash(source, staged);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(staged, BlobMode);
            }

            return AtomicFile.MoveIfAbsent(staged, Layout.GetBlobPath(stagedHash)) ? (stagedHash, size, size) : (stagedHash, size, 0);
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    /// <summary>
    /// Copies a blob to <paramref name="destination"/> through a staged file next to it, so the
    /// destination is replaced atomically and is independent of the blob. An existing
    /// destination is never written to: it may be a hard link to a file elsewhere.
    /// </summary>
    /// <param name="hash">The blob to copy.</param>
    /// <param name="destination">The file to create or replace.</param>
    /// <param name="executable">Whether the file gets the execute permission.</param>
    /// <param name="modifiedTicks">The modification time to give the file in UTC ticks, or 0 for the time of the copy.</param>
    public void CopyBlobTo(string hash, string destination, bool executable, long modifiedTicks = 0)
        => StageCopy(hash, destination, executable, modifiedTicks, clone: null);

    private bool StageCopy(string hash, string destination, bool executable, long modifiedTicks, FileClone? clone)
    {
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        var staged = Path.Combine(directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.restore");
        try
        {
            var source = Layout.GetBlobPath(hash);
            if (clone is null)
            {
                File.Copy(source, staged, overwrite: false);
            }
            else if (!clone.TryCreate(source, staged))
            {
                return false;
            }

            SetMode(staged, executable);

            if (modifiedTicks != 0)
            {
                File.SetLastWriteTimeUtc(staged, new DateTime(modifiedTicks, DateTimeKind.Utc));
            }

            File.Move(staged, destination, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    /// <summary>
    /// Prefers a private clone, then a hard link when allowed, then an ordinary copy.
    /// An existing destination is never written to.
    /// </summary>
    /// <param name="hash">The blob.</param>
    /// <param name="size">The blob's length in bytes.</param>
    /// <param name="destination">The file to create or replace.</param>
    /// <param name="executable">Whether the file gets the execute permission.</param>
    /// <param name="modifiedTicks">The modification time to give the file in UTC ticks, or 0 for the current time.</param>
    /// <param name="allowLink">Whether the file may share a writable copy with other outputs of the same content.</param>
    /// <returns><see langword="true"/> if the destination is a hard link, <see langword="false"/> if it is a copy.</returns>
    public bool Materialize(string hash, long size, string destination, bool executable, long modifiedTicks, bool allowLink)
    {
        if (_clone is { Available: true } && StageCopy(hash, destination, executable, modifiedTicks, _clone))
        {
            return false;
        }

        if (allowLink && !_linksUnavailable && modifiedTicks != 0)
        {
            var directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            var staged = Path.Combine(directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.restore");
            try
            {
                // Linking fails when another build replaces the link file at that moment (a file
                // without a directory entry cannot be linked), so try again with the new file.
                for (var attempt = 0; attempt < LinkAttempts; attempt++)
                {
                    string source;
                    try
                    {
                        source = GetLinkSource(hash, size, modifiedTicks, executable);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A local staging directory may be unavailable even when the blob is readable.
                        break;
                    }

                    var result = HardLink.TryCreate(source, staged);
                    if (result == HardLinkResult.Created)
                    {
                        File.Move(staged, destination, overwrite: true);
                        Interlocked.Add(ref _linkedBytes, size);
                        return true;
                    }

                    if (result == HardLinkResult.OtherFileSystem)
                    {
                        // No output of this work tree can be linked; stop trying.
                        _linksUnavailable = true;
                        break;
                    }
                }
            }
            finally
            {
                if (File.Exists(staged))
                {
                    File.Delete(staged);
                }
            }
        }

        CopyBlobTo(hash, destination, executable, modifiedTicks);
        return false;
    }

    /// <summary>
    /// Returns the file under <c>links/</c> for this content, time and permission, creating it
    /// from the blob when it is missing or no longer has the expected size and time (something
    /// wrote to it through a linked output file).
    /// </summary>
    private string GetLinkSource(string hash, long size, long modifiedTicks, bool executable)
    {
        var path = Layout.GetLinkPath(hash, modifiedTicks, executable);
        if (IsValidLinkFile(path, size, modifiedTicks))
        {
            return path;
        }

        // Projects restored in parallel often need the same file (a package assembly every test
        // project copies); one of them makes it, the others wait and find it.
        lock (_linkFileLocks.GetOrAdd(path, static _ => new object()))
        {
            if (IsValidLinkFile(path, size, modifiedTicks))
            {
                return path;
            }

            var staged = AtomicFile.CreateTempPath(Layout.LinkTempDirectory, path);
            try
            {
                File.Copy(Layout.GetBlobPath(hash), staged, overwrite: false);
                Interlocked.Add(ref _linkSourceBytes, size);
                SetMode(staged, executable);
                File.SetLastWriteTimeUtc(staged, new DateTime(modifiedTicks, DateTimeKind.Utc));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                // Creating the file as a link fails if another build made it meanwhile; a valid
                // file is never replaced, because outputs may be linking to it right now.
                if (HardLink.TryCreate(staged, path) != HardLinkResult.Created && !IsValidLinkFile(path, size, modifiedTicks))
                {
                    File.Move(staged, path, overwrite: true);
                }
            }
            finally
            {
                if (File.Exists(staged))
                {
                    File.Delete(staged);
                }
            }
        }

        return path;
    }

    private static bool IsValidLinkFile(string path, long size, long modifiedTicks)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == size && info.LastWriteTimeUtc.Ticks == modifiedTicks;
    }

    private static void SetMode(string path, bool executable)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        if (executable)
        {
            mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        }

        File.SetUnixFileMode(path, mode);
    }

    private static (string Hash, long Size) CopyAndHash(string source, string destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        var buffer = new byte[CopyBufferSize];
        long size = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
            size += read;
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), size);
    }
}
