using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// Decides, for every output of an entry, whether its content must be written and which
/// modification time it must have so a later build without the cache sees it as up to date.
/// </summary>
/// <remarks>
/// MSBuild decides from timestamps what to redo. A target reruns when one of its inputs is newer
/// than one of its outputs, and the Copy task copies again unless the destination has the size
/// and the timestamp of its source. So the outputs fall into two groups:
/// <list type="bullet">
/// <item>
/// <b>Own outputs</b> are produced by the project: everything in its intermediate folder, the
/// output-folder files with the same content (the assembly, its symbols and documentation), and
/// the files the SDK generates in the output folder. They must not be older than the project's
/// inputs. When they are written they get the times the entry recorded, which were consistent
/// when it was built; when an input is newer than that (a checkout rewrote a source file), they
/// all get one new time instead.
/// </item>
/// <item>
/// <b>Copies</b> are the other output-folder files, copied from a package, from a referenced
/// project or from the source tree. They must have the time of their source, which
/// <see cref="RestoreTimes.ResolveSourceTime"/> finds among the outputs of referenced projects
/// and the input files; when it finds none, a written copy gets its recorded time (for a package
/// file that is the package file's own time).
/// </item>
/// </list>
/// A reference assembly whose content did not change keeps its time, as it does when MSBuild
/// compiles: projects that reference it are then not seen as stale.
/// </remarks>
internal static class RestorePlanner
{
    /// <summary>
    /// What follows the target name in output-folder files the SDK generates there, which are
    /// therefore not copies of an intermediate file.
    /// </summary>
    public static readonly IReadOnlyList<string> GeneratedOutputSuffixes =
    [
        ".deps.json",
        ".runtimeconfig.json",
        ".runtimeconfig.dev.json",
        ".staticwebassets.runtime.json",
        ".staticwebassets.endpoints.json",
        ".dll.config",
        ".exe.config"
    ];

    private static readonly HashSet<string> s_linkableExtensions =
        new([".dll", ".pdb", ".exe", ".so", ".dylib"], StringComparer.OrdinalIgnoreCase);

    public static RestorePlan Create(IReadOnlyList<RestoreCandidate> files, RestoreTimes times)
    {
        var own = FindOwnOutputs(files.Select(file => (file.Output, file.IsIntermediate)), times.TargetName);
        var ownFiles = files.Where(file => own.Contains(file.Output.Path)).ToArray();
        var anyOwnWritten = ownFiles.Any(file => !file.ContentMatches);

        // Without a new time, written own outputs put the whole group at the recorded times;
        // otherwise the group keeps the times it has on disk.
        var newestOwn = ownFiles.Length == 0
            ? 0
            : anyOwnWritten ? ownFiles.Max(file => file.Output.ModifiedTicks) : ownFiles.Max(file => file.OnDiskTicks);
        var restamp = ownFiles.Length > 0 && (times.FloorTicks > newestOwn || (anyOwnWritten && ownFiles.Any(file => file.Output.ModifiedTicks == 0)));
        var stamp = Math.Max(times.NowTicks, times.FloorTicks);

        var steps = new List<RestoreStep>(files.Count);
        foreach (var file in files)
        {
            var isOwn = own.Contains(file.Output.Path);
            long target;
            if (isOwn)
            {
                var keepsTime = file.ContentMatches
                    && string.Equals(file.Output.Path, times.ReferenceAssemblyPath, StringComparison.Ordinal);
                target = keepsTime || (!restamp && !anyOwnWritten)
                    ? 0
                    : restamp ? stamp : file.Output.ModifiedTicks;
            }
            else
            {
                var sourceTicks = times.ResolveSourceTime(GetFileName(file.Output.Path), file.Output.Hash, file.Output.ModifiedTicks);
                target = sourceTicks != 0
                    ? sourceTicks
                    : file.ContentMatches ? 0 : file.Output.ModifiedTicks;
            }

            steps.Add(new RestoreStep(file, isOwn, WriteContent: !file.ContentMatches, target));
        }

        return new RestorePlan(steps, restamp);
    }

    /// <summary>
    /// Returns whether an output may be a hard link to a file shared with other outputs of the
    /// same content: an assembly, its symbols or documentation, or a native library in the
    /// output folder. MSBuild's Copy task replaces such files and never writes into them.
    /// Intermediate files stay copies, because the compiler rewrites its outputs in place, and so
    /// do other output-folder files, which build steps and tests may edit.
    /// </summary>
    /// <param name="path">The repository-relative path of the output.</param>
    /// <param name="isIntermediate">Whether it is in the intermediate folder.</param>
    /// <param name="allPaths">The paths of all outputs of the entry.</param>
    public static bool IsLinkable(string path, bool isIntermediate, IReadOnlySet<string> allPaths)
    {
        if (isIntermediate)
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return s_linkableExtensions.Contains(extension)
            || (string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase) && allPaths.Contains(path[..^4] + ".dll"));
    }

    /// <summary>
    /// Returns the paths of the outputs the project produces itself (see the remarks of this type).
    /// </summary>
    public static IReadOnlySet<string> FindOwnOutputs(IEnumerable<(OutputFile Output, bool IsIntermediate)> outputs, string targetName)
    {
        var all = outputs.ToArray();
        var intermediateHashes = all
            .Where(entry => entry.IsIntermediate)
            .Select(entry => entry.Output.Hash)
            .ToHashSet(StringComparer.Ordinal);
        var generatedNames = GeneratedOutputSuffixes
            .Select(suffix => targetName + suffix)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var own = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (output, isIntermediate) in all)
        {
            if (isIntermediate
                || intermediateHashes.Contains(output.Hash)
                || generatedNames.Contains(GetFileName(output.Path)))
            {
                own.Add(output.Path);
            }
        }

        return own;
    }

    /// <summary>
    /// Finds the current time of the file a copy was made from. Several files can have the same
    /// name and content (the documentation file of each target framework of a package, identical
    /// settings files), so candidates are told apart by the time the copy was stored with: a copy
    /// carries the time its source had then.
    /// </summary>
    /// <param name="candidates">The files with the copy's name and content: the time each had when its entry was stored and the time it has now.</param>
    /// <param name="storedTicks">The time the copy was stored with.</param>
    /// <returns>The source's current time, or 0 when it cannot be told.</returns>
    public static long ResolveSourceTime(IReadOnlyList<SourceTime> candidates, long storedTicks)
    {
        long resolved = 0;
        var matched = false;
        foreach (var candidate in candidates)
        {
            if (candidate.StoredTicks != storedTicks)
            {
                continue;
            }

            if (matched && candidate.CurrentTicks != resolved)
            {
                return 0;
            }

            matched = true;
            resolved = candidate.CurrentTicks;
        }

        if (matched)
        {
            return resolved;
        }

        // No candidate had the copy's time: the source was rewritten since. That is only
        // unambiguous when there is a single candidate time.
        foreach (var candidate in candidates)
        {
            if (resolved != 0 && candidate.CurrentTicks != resolved)
            {
                return 0;
            }

            resolved = candidate.CurrentTicks;
        }

        return resolved;
    }

    public static string GetFileName(string relativePath) => relativePath[(relativePath.LastIndexOf('/') + 1)..];
}

/// <summary>
/// A file an output-folder copy may have been made from.
/// </summary>
/// <param name="StoredTicks">The time the file had when its entry was stored (for an input file: the time it has now).</param>
/// <param name="CurrentTicks">The time the file has now.</param>
internal readonly record struct SourceTime(long StoredTicks, long CurrentTicks);

/// <summary>
/// One output of an entry and the state of its destination in the work tree.
/// </summary>
/// <param name="Output">The stored output.</param>
/// <param name="Destination">The full path it is restored to.</param>
/// <param name="IsIntermediate">Whether the destination is in the project's intermediate folder.</param>
/// <param name="ContentMatches">Whether the destination already has the stored content and permission.</param>
/// <param name="OnDiskTicks">The destination's modification time in UTC ticks, or 0 if it does not exist.</param>
internal sealed record RestoreCandidate(
    OutputFile Output,
    string Destination,
    bool IsIntermediate,
    bool ContentMatches,
    long OnDiskTicks);

/// <summary>
/// The times a project's outputs are measured against.
/// </summary>
/// <param name="TargetName">The project's target name (the assembly name without extension).</param>
/// <param name="ReferenceAssemblyPath">The repository-relative path of the reference assembly, if the project has one.</param>
/// <param name="FloorTicks">
/// The newest time among the project's input files and the outputs of referenced projects that
/// its compilation reads.
/// </param>
/// <param name="NowTicks">The current time.</param>
/// <param name="ResolveSourceTime">
/// Returns the current time of the file a copy with the given file name, content hash and stored
/// time was made from, or 0 if it is not known (see <see cref="RestorePlanner.ResolveSourceTime"/>).
/// </param>
internal sealed record RestoreTimes(
    string TargetName,
    string? ReferenceAssemblyPath,
    long FloorTicks,
    long NowTicks,
    Func<string, string, long, long> ResolveSourceTime);

/// <summary>
/// What to do with one output.
/// </summary>
/// <param name="File">The output and its destination.</param>
/// <param name="IsOwn">Whether the project produces the file itself.</param>
/// <param name="WriteContent">Whether the content must be written.</param>
/// <param name="TargetTicks">The modification time the file must have, or 0 to leave it as it is or as writing leaves it.</param>
internal sealed record RestoreStep(RestoreCandidate File, bool IsOwn, bool WriteContent, long TargetTicks)
{
    /// <summary>
    /// Gets whether only the modification time must change.
    /// </summary>
    public bool Retime => !WriteContent && TargetTicks != 0 && TargetTicks != File.OnDiskTicks;
}

/// <summary>
/// The steps for all outputs of one entry.
/// </summary>
/// <param name="Steps">One step per output, in entry order.</param>
/// <param name="Restamped">Whether the project's own outputs get a new time because an input is newer than them.</param>
internal sealed record RestorePlan(IReadOnlyList<RestoreStep> Steps, bool Restamped);

/// <summary>
/// The times of a served or built project's outputs that projects referencing it depend on.
/// </summary>
/// <param name="ReferenceTicks">The time of the assembly other projects compile against (the reference assembly if there is one).</param>
/// <param name="TargetTicks">The time of the project's primary output.</param>
/// <param name="Outputs">The project's own output-folder files, which referencing projects copy.</param>
internal sealed record NodeProducts(long ReferenceTicks, long TargetTicks, IReadOnlyList<ProductOutput> Outputs)
{
    public static NodeProducts None { get; } = new(0, 0, []);
}

/// <summary>
/// One own output-folder file of a served or built project.
/// </summary>
/// <param name="Name">The file name.</param>
/// <param name="Hash">The content hash.</param>
/// <param name="Time">The time it was stored with and the time it has now.</param>
internal sealed record ProductOutput(string Name, string Hash, SourceTime Time);
