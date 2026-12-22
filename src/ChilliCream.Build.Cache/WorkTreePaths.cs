using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.Storage;
using Microsoft.Build.Evaluation;

namespace ChilliCream.Build.Cache;

internal static class WorkTreePaths
{
    public static bool CanShare(ProjectSnapshot project, string root)
        => !OperatingSystem.IsWindows()
            && root.IndexOfAny([',', '=', '\\']) < 0
            && HasMatchingMap(project, root)
            && project.GetProperty("Deterministic").Equals("true", StringComparison.OrdinalIgnoreCase)
            && project.FullPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool HasMatchingMap(ProjectSnapshot project, string root)
    {
        var mode = project.GetProperty("ChilliCreamBuildCacheShareWorktrees");
        var map = project.GetProperty("PathMap");
        if (mode.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return map == root + "=/_/repo";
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

    /// <summary>
    /// Returns the output folder this project has with worktree sharing switched the other way:
    /// <c>bin/</c> for the artifacts layout and the artifacts folder for the SDK's <c>bin/</c>.
    /// Returns <see langword="null"/> for any other layout.
    /// </summary>
    public static string? GetOutputFolderOfOtherLayout(ProjectSnapshot project, string root)
    {
        var name = Path.GetFileNameWithoutExtension(project.FullPath);
        var framework = Path.Combine(project.GetProperty("Configuration"), project.GetProperty("TargetFramework"));
        var standard = Path.Combine(project.Directory, "bin", framework);
        if (HasArtifactLayout(project, root))
        {
            return standard;
        }

        return project.GetFullPathProperty("OutputPath") is { } output && Path.TrimEndingDirectorySeparator(output) == standard
            ? Path.Combine(root, "artifacts", name, framework)
            : null;
    }

    public static string Normalize(string value, string root)
    {
        // Escape literal markers so paths and ordinary property values cannot alias each other.
        const string marker = "{worktree}";
        var escaped = value.Replace(marker, marker + marker, StringComparison.Ordinal);
        return escaped == root
            ? marker
            : escaped.Replace(root + "/", marker + "/", StringComparison.Ordinal)
                .Replace(root + "=", marker + "=", StringComparison.Ordinal);
    }

    public static CacheEntry Rebase(CacheEntry entry, string root, CacheStore store, bool resultsOnly = false)
    {
        if (entry.WorkTreeRoot is not { } from || from == root)
        {
            return entry;
        }

        var source = ProjectCollection.Escape(from);
        var destination = ProjectCollection.Escape(root);
        string Map(string value) => value == source ? destination : value.Replace(source + "/", destination + "/", StringComparison.Ordinal);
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

        if (IsStaticWebAssetsManifest(output.Path))
        {
            from = JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(from);
            root = JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(root);
        }

        // Keep the BOM in the decoded text so it survives the round trip.
        // The coverage SDK writes UTF-16LE, unlike MSBuild's UTF-8 file lists.
        var bytes = File.ReadAllBytes(store.Layout.GetBlobPath(output.Hash));
        var encoding = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode : Encoding.UTF8;
        var original = encoding.GetString(bytes);
        var text = original.Replace(from + "/", root + "/", StringComparison.Ordinal);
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
            || Path.GetFileName(path).StartsWith(".msCoverageSourceRootsMapping_", StringComparison.Ordinal)
            || IsStaticWebAssetsManifest(path);

    // The Web and Razor SDKs list physical content folders in these files, such as
    // staticwebassets.build.json, which publishing reads, and App.staticwebassets.runtime.json,
    // which the app reads when it starts in development.
    private static bool IsStaticWebAssetsManifest(string path)
        => path.EndsWith(".staticwebassets.runtime.json", StringComparison.Ordinal)
            || (Path.GetFileName(path).StartsWith("staticwebassets.", StringComparison.Ordinal)
                && path.EndsWith(".json", StringComparison.Ordinal));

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
