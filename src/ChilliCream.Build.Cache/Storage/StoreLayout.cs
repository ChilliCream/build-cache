using ChilliCream.Build.Cache.Hashing;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// The directory layout of the cache store.
/// </summary>
/// <remarks>
/// <code>
/// root/v1/cas/aa/sha256           content blobs, read-only
/// root/v1/links/aa/sha256.ticks   copies of blobs that output files are hard links to
/// root/v1/entries/aa/key.json     cache entries
/// root/v1/nodes/repo/label.json   last key components per node, to explain misses
/// root/v1/hashcache/repo.tsv      file hash cache per work tree
/// root/v1/verify/                 Verify-mode reports
/// root/v1/tmp/                    staging for atomic writes
/// </code>
/// "repo" is a short hash of the work tree root, so several worktrees can share one store.
/// </remarks>
internal sealed class StoreLayout
{
    public const string DefaultDirectoryName = "chillicream-build-cache";
    public const string Version = "v1";

    public StoreLayout(string root, string workTreeRoot, string? linksRoot = null)
    {
        Root = Path.GetFullPath(root);
        VersionRoot = Path.Combine(Root, Version);
        LinkVersionRoot = linksRoot is null ? VersionRoot : Path.Combine(Path.GetFullPath(linksRoot), Version);
        RepositoryId = ContentHash.ShortId(workTreeRoot);
    }

    public string Root { get; }

    public string VersionRoot { get; }

    public string RepositoryId { get; }

    public string BlobsDirectory => Path.Combine(VersionRoot, "cas");

    private string LinkVersionRoot { get; }

    // Only the store's own links belong to its eviction budget.
    public string StoreLinksDirectory => Path.Combine(VersionRoot, "links");

    public string LinksDirectory => Path.Combine(LinkVersionRoot, "links");

    public string LinkTempDirectory => Path.Combine(LinkVersionRoot, "tmp");

    public string EntriesDirectory => Path.Combine(VersionRoot, "entries");

    public string NodesDirectory => Path.Combine(VersionRoot, "nodes", RepositoryId);

    public string HashCacheFile => Path.Combine(VersionRoot, "hashcache", RepositoryId + ".tsv");

    public string VerifyDirectory => Path.Combine(VersionRoot, "verify");

    public string TempDirectory => Path.Combine(VersionRoot, "tmp");

    public string GetBlobPath(string hash) => Path.Combine(BlobsDirectory, hash[..2], hash);

    /// <summary>
    /// Returns the path of the file that outputs with this content, modification time and
    /// permission are hard links to. A hard link shares its time and permission with every other
    /// link to the same file, so each combination needs a file of its own.
    /// </summary>
    public string GetLinkPath(string hash, long modifiedTicks, bool executable)
        => Path.Combine(LinksDirectory, hash[..2], FormattableString.Invariant($"{hash}.{modifiedTicks}{(executable ? ".x" : string.Empty)}"));

    public string GetEntryPath(string key) => Path.Combine(EntriesDirectory, key[..2], key + ".json");

    public string GetNodePath(string label) => Path.Combine(NodesDirectory, ContentHash.ShortId(label) + ".json");

    /// <summary>
    /// Returns the default store root for a clone: a directory inside the git common directory,
    /// shared by all worktrees and removed together with the clone.
    /// </summary>
    public static string GetDefaultRoot(string gitCommonDirectory)
        => Path.Combine(gitCommonDirectory, DefaultDirectoryName);
}
