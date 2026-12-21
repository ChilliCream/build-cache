using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.Storage;
using Microsoft.Build.Evaluation;

namespace ChilliCream.Build.Cache;

internal static class WorkTreePaths
{
    // Windows file systems are case-insensitive, so the same checkout can be spelled in several casings.
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // PathMap separates entries with ',' and keys from values with '='. The compiler reads a doubled ',' or '='
    // as a literal, but the targets write the root without doubling them. Unix keeps its earlier refusal of '\'.
    private static readonly char[] UnmappableCharacters = OperatingSystem.IsWindows() ? [',', '='] : [',', '=', '\\'];

    public static bool CanShare(ProjectSnapshot project, string root)
        => root.IndexOfAny(UnmappableCharacters) < 0
            && HasMatchingMap(project, root)
            && project.GetProperty("Deterministic").Equals("true", StringComparison.OrdinalIgnoreCase)
            && project.FullPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool HasMatchingMap(ProjectSnapshot project, string root)
    {
        var mode = project.GetProperty("ChilliCreamBuildCacheShareWorktrees");
        var map = project.GetProperty("PathMap");
        if (mode.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(map, root + "=/_/repo", PathComparison);
        }

        if (!mode.Equals("relative", StringComparison.OrdinalIgnoreCase) || map != root + "/=../../../../")
        {
            return false;
        }

        return HasArtifactLayout(project, root);
    }

    // Restrict collection and pruning to the two SDK-owned directories for this project.
    public static bool HasArtifactLayout(ProjectSnapshot project, string root)
    {
        static bool IsSegment(string value)
            => value is not ("" or "." or "..") && !value.Contains('/') && !value.Contains('\\');

        var name = Path.GetFileNameWithoutExtension(project.FullPath);
        var configuration = project.GetProperty("Configuration");
        var framework = project.GetProperty("TargetFramework");
        if (!IsSegment(name) || !IsSegment(configuration) || !IsSegment(framework))
        {
            return false;
        }

        var bin = Path.Combine(root, "artifacts", name);
        var obj = Path.Combine(project.Directory, "obj");
        bool Matches(string property, string path)
            => project.GetFullPathProperty(property) is { } value && Path.TrimEndingDirectorySeparator(value) == path;

        return project.GetProperty("ChilliCreamBuildCacheShareWorktrees").Equals("relative", StringComparison.OrdinalIgnoreCase)
            && Matches("BaseOutputPath", bin)
            && Matches("BaseIntermediateOutputPath", obj)
            && Matches("OutputPath", Path.Combine(bin, configuration, framework))
            && Matches("IntermediateOutputPath", Path.Combine(obj, configuration, framework))
            && Matches("OutDir", Path.Combine(bin, configuration, framework));
    }

    public static string Normalize(string value, string root)
    {
        // Escape literal markers so paths and ordinary property values cannot alias each other.
        const string marker = "{worktree}";
        var escaped = value.Replace(marker, marker + marker, StringComparison.Ordinal);
        return string.Equals(escaped, root, PathComparison)
            ? marker
            : ReplacePrefixes(escaped, root, marker).Replace(root + "=", marker + "=", PathComparison);
    }

    // The spellings of a path under the checkout: the root followed by a separator. Windows tools
    // write the checkout with either separator, and project.assets.json stores it JSON-escaped
    // (C:\\repo\\src). Normalize, Rebase and FindLocalOutput must all agree on this list: a spelling
    // that keys treat as the checkout has to be relocated on a hit and detected before sharing.
    private static string[] Prefixes(string root)
        => OperatingSystem.IsWindows()
            ? [Json(root) + "\\\\", root + "\\", root + "/", Forward(root) + "/"]
            : [root + "/"];

    private static string ReplacePrefixes(string value, string from, string to)
    {
        var sources = Prefixes(from);
        var targets = Prefixes(to);
        for (var i = 0; i < sources.Length; i++)
        {
            value = value.Replace(sources[i], targets[i], PathComparison);
        }

        return value;
    }

    private static string Json(string root) => root.Replace("\\", "\\\\", StringComparison.Ordinal);

    private static string Forward(string root) => root.Replace('\\', '/');

    public static CacheEntry Rebase(CacheEntry entry, string root, CacheStore store, bool resultsOnly = false)
    {
        if (entry.WorkTreeRoot is not { } from || string.Equals(from, root, PathComparison))
        {
            return entry;
        }

        var source = ProjectCollection.Escape(from);
        var destination = ProjectCollection.Escape(root);
        string Map(string value)
        {
            return string.Equals(value, source, PathComparison) ? destination : ReplacePrefixes(value, source, destination);
        }

        StoredItem Adjust(StoredItem item)
            => new(Map(item.Spec), item.Metadata.ToDictionary(pair => pair.Key, pair => Map(pair.Value)));

        return entry with
        {
            WorkTreeRoot = root,
            TargetResults = entry.TargetResults.Select(target => target with
            {
                Items = target.Items.Select(Adjust).ToArray()
            }).ToArray(),
            Outputs = resultsOnly ? entry.Outputs : entry.Outputs.Select(output => RebaseText(output, from, root, store)).ToArray()
        };
    }

    private static OutputFile RebaseText(OutputFile output, string from, string root, CacheStore store)
    {
        if (!IsSdkText(output.Path))
        {
            return output;
        }

        // Keep the BOM in the decoded text so it survives the round trip.
        // The coverage SDK writes UTF-16LE, unlike MSBuild's UTF-8 file lists.
        var bytes = File.ReadAllBytes(store.Layout.GetBlobPath(output.Hash));
        var encoding = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode : Encoding.UTF8;
        var original = encoding.GetString(bytes);
        var text = ReplacePrefixes(original, from, root);
        if (original == text)
        {
            return output;
        }

        var content = encoding.GetBytes(text);
        return output with
        {
            Hash = Convert.ToHexStringLower(SHA256.HashData(content)),
            Size = content.Length,
            LocalContent = content
        };
    }

    private static bool IsSdkText(string path)
        => path.EndsWith(".csproj.FileListAbsolute.txt", StringComparison.Ordinal)
            || path.EndsWith(".GeneratedMSBuildEditorConfig.editorconfig", StringComparison.Ordinal)
            || Path.GetFileName(path).StartsWith(".msCoverageSourceRootsMapping_", StringComparison.Ordinal);

    // PathMap only applies to the compiler. Reject outputs that still contain the physical
    // checkout path, for example files emitted by generators or custom targets. Every spelling that
    // Normalize treats as the checkout counts; on Windows, ASCII letters match in either case.
    public static string? FindLocalOutput(
        IReadOnlyList<OutputFile> outputs,
        string root,
        CacheStore store,
        ConcurrentDictionary<string, bool> checkedBlobs)
    {
        var foldCase = OperatingSystem.IsWindows();
        string[] spellings = foldCase ? [root, Forward(root), Json(root)] : [root];
        var needles = spellings
            .SelectMany(spelling => new[] { Encoding.UTF8.GetBytes(spelling), Encoding.Unicode.GetBytes(spelling) })
            .ToArray();
        if (foldCase)
        {
            foreach (var needle in needles)
            {
                FoldCase(needle);
            }
        }

        var shortest = needles.Min(needle => needle.Length);
        var overlap = needles.Max(needle => needle.Length) - 1;
        var buffer = ArrayPool<byte>.Shared.Rent(65536 + overlap);
        try
        {
            foreach (var output in outputs)
            {
                if (IsSdkText(output.Path) || output.Size < shortest || checkedBlobs.ContainsKey(output.Hash))
                {
                    continue;
                }

                using var stream = File.OpenRead(store.Layout.GetBlobPath(output.Hash));
                var kept = 0;
                int read;
                while ((read = stream.Read(buffer.AsSpan(kept))) > 0)
                {
                    if (foldCase)
                    {
                        FoldCase(buffer.AsSpan(kept, read));
                    }

                    var bytes = buffer.AsSpan(0, kept + read);
                    foreach (var needle in needles)
                    {
                        if (bytes.IndexOf(needle) >= 0)
                        {
                            return output.Path;
                        }
                    }

                    kept = Math.Min(bytes.Length, overlap);
                    bytes[^kept..].CopyTo(buffer);
                }

                checkedBlobs.TryAdd(output.Hash, true);
            }

            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Folds ASCII upper-case bytes to lower case. Applied to both the content and the needles, so it
    // also folds bytes of UTF-16 or binary data; a match that folding creates only refuses sharing.
    private static void FoldCase(Span<byte> bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is >= (byte)'A' and <= (byte)'Z')
            {
                bytes[i] += 'a' - 'A';
            }
        }
    }
}
