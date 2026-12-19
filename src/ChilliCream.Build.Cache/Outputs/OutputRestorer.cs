using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// Writes the outputs of a cache entry into the work tree.
/// </summary>
internal static class OutputRestorer
{
    private static readonly StringComparer s_pathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Makes the work tree match the entry: writes every output whose content differs, gives
    /// outputs the modification times <see cref="RestorePlanner"/> decides, and deletes files in
    /// the project's output and intermediate folders that the entry does not list (leftovers of
    /// earlier builds), except those matching <see cref="RestoreRequest.KeptPatterns"/>.
    /// </summary>
    /// <remarks>
    /// Files in the output folder are never changed in place, neither content nor time: they can
    /// be hard links to a package file or to another project's output. Their directory entry is
    /// replaced instead.
    /// </remarks>
    public static RestoreResult Restore(RestoreRequest request, CacheStore store, FileHashCache hashes)
    {
        var entry = request.Entry;
        var listed = new HashSet<string>(s_pathComparer);
        var candidates = new List<RestoreCandidate>(entry.Outputs.Count);
        foreach (var output in entry.Outputs)
        {
            var destination = Path.Combine(request.WorkTreeRoot, output.Path.Replace('/', Path.DirectorySeparatorChar));
            listed.Add(destination);
            var hash = hashes.GetHash(destination, out var stamp);
            var matches = stamp != FileStamp.Missing
                && stamp.Size == output.Size
                && string.Equals(hash, output.Hash, StringComparison.Ordinal)
                && HasPermission(destination, output.Executable);
            candidates.Add(new RestoreCandidate(
                output,
                destination,
                IsUnder(destination, request.IntermediateDirectory),
                matches,
                stamp == FileStamp.Missing ? 0 : stamp.ModifiedTicks));
        }

        var plan = RestorePlanner.Create(
            candidates,
            new RestoreTimes(
                request.TargetName,
                request.ReferenceAssemblyPath,
                request.FloorTicks,
                DateTime.UtcNow.Ticks,
                request.ResolveSourceTime));

        var allPaths = entry.Outputs.Select(output => output.Path).ToHashSet(StringComparer.Ordinal);
        long writtenBytes = 0;
        var writtenFiles = 0;
        var linkedFiles = 0;
        var retimedFiles = 0;
        var products = new List<ProductOutput>();
        long referenceTicks = 0;
        long targetTicks = 0;
        foreach (var step in plan.Steps)
        {
            var file = step.File;
            var finalTicks = step.TargetTicks != 0 ? step.TargetTicks : file.OnDiskTicks;
            var linkable = request.AllowLinks && RestorePlanner.IsLinkable(file.Output.Path, file.IsIntermediate, allPaths);
            if (step.WriteContent)
            {
                if (Materialize(store, file, step.TargetTicks, linkable))
                {
                    linkedFiles++;
                }
                else
                {
                    writtenBytes += file.Output.Size;
                }

                hashes.Record(file.Destination, file.Output.Hash);
                writtenFiles++;
                if (step.TargetTicks == 0)
                {
                    finalTicks = FileStamp.Of(file.Destination).ModifiedTicks;
                }
            }
            else if (step.Retime)
            {
                if (file.IsIntermediate)
                {
                    File.SetLastWriteTimeUtc(file.Destination, new DateTime(step.TargetTicks, DateTimeKind.Utc));
                }
                else if (Materialize(store, file, step.TargetTicks, linkable))
                {
                    linkedFiles++;
                }
                else
                {
                    writtenBytes += file.Output.Size;
                }

                hashes.Record(file.Destination, file.Output.Hash);
                retimedFiles++;
            }

            if (step.IsOwn && !file.IsIntermediate)
            {
                products.Add(new ProductOutput(
                    RestorePlanner.GetFileName(file.Output.Path),
                    file.Output.Hash,
                    new SourceTime(file.Output.ModifiedTicks, finalTicks)));
            }

            if (string.Equals(file.Output.Path, request.ReferenceAssemblyPath, StringComparison.Ordinal))
            {
                referenceTicks = finalTicks;
            }

            if (string.Equals(file.Output.Path, request.TargetPath, StringComparison.Ordinal))
            {
                targetTicks = finalTicks;
            }
        }

        var deleted = 0;
        foreach (var directory in new[] { request.OutputDirectory, request.IntermediateDirectory }.OfType<string>().Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(request.WorkTreeRoot, file).Replace('\\', '/');
                if (!listed.Contains(file) && !PathPattern.MatchesAny(request.KeptPatterns, relative))
                {
                    File.Delete(file);
                    deleted++;
                }
            }
        }

        return new RestoreResult(
            writtenBytes,
            writtenFiles,
            linkedFiles,
            retimedFiles,
            deleted,
            plan.Restamped,
            new NodeProducts(referenceTicks != 0 ? referenceTicks : targetTicks, targetTicks, products));
    }

    private static bool Materialize(CacheStore store, RestoreCandidate file, long ticks, bool linkable)
    {
        if (file.Output.LocalContent is not { } content)
        {
            return store.Materialize(file.Output.Hash, file.Output.Size, file.Destination, file.Output.Executable, ticks, linkable);
        }

        var temp = AtomicFile.CreateTempPath(Path.GetDirectoryName(file.Destination)!, file.Destination);
        File.WriteAllBytes(temp, content);
        AtomicFile.MoveReplacing(temp, file.Destination);
        if (ticks != 0)
        {
            File.SetLastWriteTimeUtc(file.Destination, new DateTime(ticks, DateTimeKind.Utc));
        }

        return false;
    }

    private static bool HasPermission(string path, bool executable)
        => OperatingSystem.IsWindows()
            || ((File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0) == executable;

    private static bool IsUnder(string path, string? directory)
    {
        if (directory is null)
        {
            return false;
        }

        var root = Path.TrimEndingDirectorySeparator(directory);
        return path.Length > root.Length
            && path.StartsWith(root, s_pathComparison)
            && path[root.Length] == Path.DirectorySeparatorChar;
    }
}

/// <summary>
/// What to restore and the times the outputs are measured against.
/// </summary>
/// <param name="Entry">The entry to restore.</param>
/// <param name="WorkTreeRoot">The repository root the entry's paths are relative to.</param>
/// <param name="OutputDirectory">The project's output folder (<c>bin/Debug/net10.0/</c>).</param>
/// <param name="IntermediateDirectory">The project's intermediate folder (<c>obj/Debug/net10.0/</c>).</param>
/// <param name="KeptPatterns">Files in those folders that are left alone although the entry does not list them.</param>
/// <param name="TargetName">The project's target name.</param>
/// <param name="TargetPath">The repository-relative path of the project's primary output.</param>
/// <param name="ReferenceAssemblyPath">The repository-relative path of its reference assembly, if it has one.</param>
/// <param name="FloorTicks">See <see cref="RestoreTimes.FloorTicks"/>.</param>
/// <param name="ResolveSourceTime">See <see cref="RestoreTimes.ResolveSourceTime"/>.</param>
/// <param name="AllowLinks">Whether output-folder assemblies may be hard links into the store (see <see cref="RestorePlanner.IsLinkable"/>).</param>
internal sealed record RestoreRequest(
    CacheEntry Entry,
    string WorkTreeRoot,
    string? OutputDirectory,
    string? IntermediateDirectory,
    IReadOnlyList<PathPattern> KeptPatterns,
    string TargetName,
    string? TargetPath,
    string? ReferenceAssemblyPath,
    long FloorTicks,
    Func<string, string, long, long> ResolveSourceTime,
    bool AllowLinks = true);

/// <summary>
/// What a restore did.
/// </summary>
/// <param name="WrittenBytes">The bytes copied into the work tree.</param>
/// <param name="WrittenFiles">The number of outputs whose content was written or linked.</param>
/// <param name="LinkedFiles">The number of outputs created as hard links instead of copies.</param>
/// <param name="RetimedFiles">The number of outputs that only got another modification time.</param>
/// <param name="DeletedFiles">The number of leftover files deleted.</param>
/// <param name="Restamped">Whether the project's own outputs got a new time because an input is newer than them.</param>
/// <param name="Products">The times projects referencing this one depend on.</param>
internal sealed record RestoreResult(
    long WrittenBytes,
    int WrittenFiles,
    int LinkedFiles,
    int RetimedFiles,
    int DeletedFiles,
    bool Restamped,
    NodeProducts Products);
