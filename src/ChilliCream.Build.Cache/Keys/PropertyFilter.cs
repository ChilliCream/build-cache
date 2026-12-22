namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Decides which evaluated properties are part of a project's key.
/// </summary>
/// <remarks>
/// Left out are: properties that describe how the build was started rather than what it builds
/// (solution metadata, graph-build flags, the startup directory), the plugin's own settings, and
/// properties that MSBuild created from environment variables. Environment variables are noise in
/// general (<c>PWD</c>, <c>SHLVL</c>, terminal settings); the ones that matter are listed in the
/// <c>EnvironmentVariables</c> setting and hashed separately. A variable that flows into another
/// property still changes the key through that property.
/// </remarks>
internal sealed class PropertyFilter
{
    public const string SettingsPrefix = "ChilliCreamBuildCache";

    /// <summary>
    /// Properties that never affect build outputs but differ between equivalent builds.
    /// </summary>
    public static readonly IReadOnlyList<string> BuiltInIgnoredProperties =
    [
        // Set by solution builds only; a project built on its own must get the same key.
        "BuildingSolutionFile",
        "CurrentSolutionConfigurationContents",
        "SolutionDir",
        "SolutionExt",
        "SolutionFileName",
        "SolutionName",
        "SolutionPath",
        "_MSDeployUserAgent",

        // Set by the dotnet CLI or graph builds depending on how the build was started.
        "IsGraphBuild",
        "NuGetInteractive",

        // Depend on the invocation, not on the project.
        "MSBuildNodeCount",
        "MSBuildStartupDirectory",

        // The .NET SDK resolves this relative path against the process working directory, so it
        // differs with the directory dotnet build was started from. Only the Windows-only CsWinRT
        // targets use it (Microsoft.NET.Windows.targets).
        "_CsWinRTGeneratorInteropAssemblyPath",

        // Whether dependency files in output folders are hard links or copies; their content,
        // which is what an entry stores, is the same either way.
        "CreateHardLinksForCopyLocalIfPossible",

        // MSBuild sets this to the most recently modified import, for up-to-date checks. Restore
        // writes nuget.g.props and nuget.g.targets in quick succession; when both get the same
        // timestamp (common on Windows) the pick varies between otherwise identical checkouts.
        "MSBuildAllProjects"
    ];

    private readonly HashSet<string> _ignored;
    private readonly Dictionary<string, string> _environment;

    /// <summary>
    /// Creates a filter for one build.
    /// </summary>
    /// <param name="additionalIgnoredProperties">Names from the settings, added to the built-in list.</param>
    /// <param name="environment">The build's environment variables.</param>
    public PropertyFilter(
        IEnumerable<string> additionalIgnoredProperties,
        IReadOnlyDictionary<string, string> environment)
    {
        _ignored = new HashSet<string>(BuiltInIgnoredProperties, StringComparer.OrdinalIgnoreCase);
        _ignored.UnionWith(additionalIgnoredProperties);

        // MSBuild property names ignore case; on Unix two variables may differ only in case.
        // Keep all values so a property matching any of them counts as environment-derived.
        _environment = environment
            .GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => string.Join('\0', group.Select(entry => entry.Value)),
                StringComparer.OrdinalIgnoreCase);
    }

    public bool Includes(string name, string value)
    {
        if (_ignored.Contains(name) || name.StartsWith(SettingsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !_environment.TryGetValue(name, out var environmentValues)
            || !environmentValues.Split('\0').Contains(value, StringComparer.Ordinal);
    }
}
