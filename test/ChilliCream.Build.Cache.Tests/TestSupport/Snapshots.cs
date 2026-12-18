using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.TestSupport;

/// <summary>
/// Builds <see cref="ProjectSnapshot"/> instances shaped like evaluated SDK projects.
/// </summary>
internal static class Snapshots
{
    public static readonly string ToolchainRoot = Path.Combine(Path.GetTempPath(), "fake-dotnet");
    public static readonly string PackagesRoot = Path.Combine(Path.GetTempPath(), "fake-nuget-packages");

    /// <summary>
    /// Returns a snapshot for <paramref name="projectPath"/> with the properties an SDK project
    /// has, overridden or extended by <paramref name="properties"/>.
    /// </summary>
    public static ProjectSnapshot Project(
        string projectPath,
        IEnumerable<(string Name, string Value)>? properties = null,
        IEnumerable<ItemSnapshot>? items = null,
        IEnumerable<string>? imports = null,
        IEnumerable<(string Name, string Value)>? globalProperties = null)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Configuration"] = "Debug",
            ["TargetFramework"] = "net10.0",
            ["BaseOutputPath"] = "bin" + Path.DirectorySeparatorChar,
            ["BaseIntermediateOutputPath"] = "obj" + Path.DirectorySeparatorChar,
            ["OutputPath"] = Path.Combine("bin", "Debug", "net10.0") + Path.DirectorySeparatorChar,
            ["IntermediateOutputPath"] = Path.Combine("obj", "Debug", "net10.0") + Path.DirectorySeparatorChar,
            ["ProjectAssetsFile"] = Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", "project.assets.json"),
            ["NetCoreRoot"] = ToolchainRoot + Path.DirectorySeparatorChar,
            ["NuGetPackageRoot"] = PackagesRoot + Path.DirectorySeparatorChar
        };

        var globals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in globalProperties ?? [])
        {
            globals[name] = value;
            all[name] = value;
        }

        foreach (var (name, value) in properties ?? [])
        {
            all[name] = value;
        }

        return new ProjectSnapshot(
            projectPath,
            globals,
            all,
            (items ?? []).ToArray(),
            (imports ?? []).ToArray(),
            ["Build"],
            []);
    }

    public static ItemSnapshot Item(string itemType, string include, params (string Name, string Value)[] metadata)
        => new(
            itemType,
            include,
            metadata
                .Select(entry => new KeyValuePair<string, string>(entry.Name, entry.Value))
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray());
}
