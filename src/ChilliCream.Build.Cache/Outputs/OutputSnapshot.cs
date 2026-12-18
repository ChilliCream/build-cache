using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// Hashes (and optionally stores) the output files of a finished project build.
/// </summary>
internal static class OutputSnapshot
{
    /// <summary>
    /// Returns an <see cref="OutputFile"/> per file and the number of bytes added to the store.
    /// </summary>
    /// <param name="files">The output files (full paths, inside the work tree).</param>
    /// <param name="index">The work tree, to make paths relative.</param>
    /// <param name="hashes">The file hash cache; unchanged outputs are not read again.</param>
    /// <param name="store">The store to add content to, or <see langword="null"/> to only hash.</param>
    public static (IReadOnlyList<OutputFile> Outputs, long AddedBytes) Create(
        IReadOnlyList<string> files,
        GitFileIndex index,
        FileHashCache hashes,
        CacheStore? store)
    {
        var outputs = new List<OutputFile>(files.Count);
        long added = 0;
        foreach (var file in files)
        {
            var relative = index.ToRelative(file)
                ?? throw new InvalidOperationException($"The output {file} is outside the work tree.");

            var hash = hashes.GetHash(file, out var stamp);
            if (stamp == FileStamp.Missing)
            {
                // Deleted after it was listed, for example by a later target; it is not an output.
                continue;
            }

            var size = stamp.Size;
            if (store is not null)
            {
                (var storedHash, size, var addedBytes) = store.AddBlob(file, hash);
                if (!string.Equals(storedHash, hash, StringComparison.Ordinal))
                {
                    // The file changed while it was copied; the store has what was copied.
                    hash = storedHash;
                }

                added += addedBytes;
            }

            outputs.Add(new OutputFile(relative, hash, size, IsExecutable(file), stamp.ModifiedTicks));
        }

        return (outputs, added);
    }

    private static bool IsExecutable(string path)
        => !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;
}
