using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Removes configuration file paths that only describe where a checkout is, so worktrees in
/// different folders can share keys.
/// </summary>
/// <remarks>
/// The compiler targets list an <c>.editorconfig</c> and a <c>.globalconfig</c> for every folder
/// above each source file, up to the file system root, whether or not the file exists. Files that
/// exist outside the checkout stay in the key, except an <c>.editorconfig</c> the compiler
/// ignores because the one at the checkout root sets <c>root = true</c>. A worktree inside
/// another checkout always sees the outer <c>.editorconfig</c>.
/// </remarks>
internal sealed partial class OutsideConfigFilter(string checkoutRoot)
{
    private const string EditorConfig = ".editorconfig";

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private readonly Lazy<bool> _checkoutIsEditorConfigRoot = new(() => IsEditorConfigRoot(Path.Combine(checkoutRoot, EditorConfig)));

    public ProjectSnapshot Apply(ProjectSnapshot project)
    {
        string[]? outsideSources = null;
        var items = project.Items.Where(item => !IsIrrelevant(item)).ToArray();
        return items.Length == project.Items.Count ? project : project with { Items = items };

        bool IsIrrelevant(ItemSnapshot item)
        {
            var isFolder = Is(item, "_AllDirectoriesAbove");
            var isProbe = Is(item, "PotentialEditorConfigFiles") || Is(item, "GlobalAnalyzerConfigFiles");
            if (!isFolder && !isProbe && !Is(item, "EditorConfigFiles"))
            {
                return false;
            }

            var path = InputFileCollector.TryResolve(item.EvaluatedInclude, project.Directory);
            if (path is null || IsSameOrUnder(path, checkoutRoot))
            {
                return false;
            }

            // The folder list only feeds the two probe lists.
            return isFolder || (isProbe && !File.Exists(path)) || IsOverridden(path);
        }

        bool IsOverridden(string path)
            => Path.GetFileName(path) == EditorConfig
                && Path.GetDirectoryName(path) is { } folder
                && IsSameOrUnder(checkoutRoot, folder)
                && _checkoutIsEditorConfigRoot.Value
                && !(outsideSources ??= GetOutsideSources(project)).Any(source => IsSameOrUnder(source, folder));
    }

    // "root = true" at the checkout root only covers files below it. Sources elsewhere, such as
    // content files of packages, which targets add during the build, still use the outer file.
    private string[] GetOutsideSources(ProjectSnapshot project)
        => project.Items
            .Where(item => Is(item, "Compile") || Is(item, "AdditionalFiles"))
            .Select(item => InputFileCollector.TryResolve(item.EvaluatedInclude, project.Directory))
            .OfType<string>()
            .Where(path => !IsSameOrUnder(path, checkoutRoot))
            .Concat(InputFileCollector.GetToolchainRoots(project))
            .ToArray();

    /// <summary>
    /// Removes the list of <c>nuget.config</c> files from the content of a
    /// <c>project.assets.json</c>. NuGet also reads those above the checkout. The package sources,
    /// folders and package hashes they lead to are separate values in the same file.
    /// </summary>
    public static string RemoveNuGetConfigPaths(string assets)
    {
        try
        {
            var root = JsonNode.Parse(assets);
            return root?["project"]?["restore"] is JsonObject restore && restore.Remove("configFilePaths")
                ? root.ToJsonString()
                : assets;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return assets;
        }
    }

    /// <summary>
    /// Returns whether the file sets <c>root = true</c> before its first section.
    /// </summary>
    internal static bool IsEditorConfigRoot(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var isRoot = false;
        foreach (var line in File.ReadLines(path))
        {
            if (line.AsSpan().TrimStart().StartsWith("["))
            {
                break;
            }

            if (RootProperty().Match(line) is { Success: true } match)
            {
                isRoot = match.Groups[1].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
        }

        return isRoot;
    }

    private static bool Is(ItemSnapshot item, string itemType) => item.ItemType.Equals(itemType, StringComparison.OrdinalIgnoreCase);

    private static bool IsSameOrUnder(string path, string folder)
        => path.StartsWith(folder, s_pathComparison)
            && (path.Length == folder.Length
                || Path.EndsInDirectorySeparator(folder)
                || path[folder.Length] == Path.DirectorySeparatorChar);

    [GeneratedRegex(@"^\s*root\s*[=:]\s*(.*?)\s*([#;].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootProperty();
}
