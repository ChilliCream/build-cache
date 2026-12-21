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

    // ',' and '=' would split the PathMap value; the compiler escapes them by doubling, which the targets do not do.
    public static bool CanShare(ProjectSnapshot project, string root)
        => root.IndexOfAny([',', '=']) < 0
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
        if (OperatingSystem.IsWindows())
        {
            // Windows values spell the checkout with either separator and in any casing, and
            // project.assets.json stores it JSON-escaped (C:\\repo\\src).
            const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
            if (string.Equals(escaped, root, ignoreCase))
            {
                return marker;
            }

            var json = root.Replace("\\", "\\\\", StringComparison.Ordinal);
            var forward = root.Replace('\\', '/');
            return escaped.Replace(json + "\\\\", marker + "\\\\", ignoreCase)
                .Replace(root + "\\", marker + "\\", ignoreCase)
                .Replace(root + "/", marker + "/", ignoreCase)
                .Replace(forward + "/", marker + "/", ignoreCase)
                .Replace(root + "=", marker + "=", ignoreCase);
        }

        return escaped == root
            ? marker
            : escaped.Replace(root + "/", marker + "/", StringComparison.Ordinal)
                .Replace(root + "=", marker + "=", StringComparison.Ordinal);
    }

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
            if (string.Equals(value, source, PathComparison))
            {
                return destination;
            }

            var mapped = value.Replace(source + "/", destination + "/", PathComparison);
            return OperatingSystem.IsWindows() ? mapped.Replace(source + "\\", destination + "\\", PathComparison) : mapped;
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
        var text = original.Replace(from + "/", root + "/", PathComparison);
        if (OperatingSystem.IsWindows())
        {
            text = text.Replace(from + "\\", root + "\\", PathComparison);
        }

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
    // checkout path, for example files emitted by generators or custom targets.
    public static string? FindLocalOutput(
        IReadOnlyList<OutputFile> outputs,
        string root,
        CacheStore store,
        ConcurrentDictionary<string, bool> checkedBlobs)
    {
        var utf8 = Encoding.UTF8.GetBytes(root);
        var unicode = Encoding.Unicode.GetBytes(root);
        var overlap = Math.Max(utf8.Length, unicode.Length) - 1;
        var buffer = ArrayPool<byte>.Shared.Rent(65536 + overlap);
        try
        {
            foreach (var output in outputs)
            {
                if (IsSdkText(output.Path) || output.Size < utf8.Length || checkedBlobs.ContainsKey(output.Hash))
                {
                    continue;
                }

                using var stream = File.OpenRead(store.Layout.GetBlobPath(output.Hash));
                var kept = 0;
                int read;
                while ((read = stream.Read(buffer.AsSpan(kept))) > 0)
                {
                    var bytes = buffer.AsSpan(0, kept + read);
                    if (bytes.IndexOf(utf8) >= 0 || bytes.IndexOf(unicode) >= 0)
                    {
                        return output.Path;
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
}
