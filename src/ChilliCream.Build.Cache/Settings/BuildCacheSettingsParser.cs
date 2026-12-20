using System.Globalization;

namespace ChilliCream.Build.Cache.Settings;

/// <summary>
/// Parses the metadata of the <c>ProjectCachePlugin</c> item into <see cref="BuildCacheSettings"/>.
/// </summary>
internal static class BuildCacheSettingsParser
{
    public const string ModeKey = "Mode";
    public const string LinksRootKey = "LinksRoot";
    public const string RootKey = "Root";
    public const string MaxSizeInMegabytesKey = "MaxSizeInMegabytes";
    public const string SaltKey = "Salt";
    public const string EnvironmentVariablesKey = "EnvironmentVariables";
    public const string IgnoredGlobalPropertiesKey = "IgnoredGlobalProperties";
    public const string IgnoredPropertiesKey = "IgnoredProperties";
    public const string IgnoredOutputPatternsKey = "IgnoredOutputPatterns";
    public const string VerifyIgnoredOutputPatternsKey = "VerifyIgnoredOutputPatterns";
    public const string ExplainKey = "Explain";
    public const string CloneFilesKey = "CloneFiles";
    public const string HardLinksKey = "HardLinks";

    public static SettingsParseResult Parse(IReadOnlyDictionary<string, string>? metadata)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (metadata is not null)
        {
            foreach (var (key, value) in metadata)
            {
                values[key] = value;
            }
        }

        var modeText = Get(values, ModeKey);
        var mode = BuildCacheMode.ReadWrite;
        if (modeText.Length > 0)
        {
            // Match names only: Enum.TryParse would also accept numbers such as "1".
            var modeName = Array.Find(
                Enum.GetNames<BuildCacheMode>(),
                name => name.Equals(modeText, StringComparison.OrdinalIgnoreCase));
            if (modeName is null)
            {
                return Fail(ModeKey, modeText, string.Join(", ", Enum.GetNames<BuildCacheMode>()));
            }

            mode = Enum.Parse<BuildCacheMode>(modeName);
        }

        var sizeText = Get(values, MaxSizeInMegabytesKey);
        var maxSize = BuildCacheSettings.DefaultMaxSizeInMegabytes;
        if (sizeText.Length > 0
            && (!long.TryParse(sizeText, NumberStyles.None, CultureInfo.InvariantCulture, out maxSize) || maxSize <= 0))
        {
            return Fail(MaxSizeInMegabytesKey, sizeText, "a positive whole number");
        }

        var explainText = Get(values, ExplainKey);
        var explain = false;
        if (explainText.Length > 0 && !bool.TryParse(explainText, out explain))
        {
            return Fail(ExplainKey, explainText, "true, false");
        }

        // The value is MSBuild's CreateHardLinksForCopyLocalIfPossible; empty means the build
        // does not import a targets file that sets it, and links are the default.
        var hardLinksText = Get(values, HardLinksKey);
        var hardLinks = true;
        if (hardLinksText.Length > 0 && !bool.TryParse(hardLinksText, out hardLinks))
        {
            return Fail(HardLinksKey, hardLinksText, "true, false");
        }

        var cloneText = Get(values, CloneFilesKey);
        var cloneFiles = true;
        if (cloneText.Length > 0 && !bool.TryParse(cloneText, out cloneFiles))
        {
            return Fail(CloneFilesKey, cloneText, "true, false");
        }

        var root = Get(values, RootKey);
        var linksRoot = Get(values, LinksRootKey);
        if (linksRoot.Length > 0 && !Path.IsPathFullyQualified(linksRoot))
        {
            return Fail(LinksRootKey, linksRoot, "an absolute directory path");
        }

        return new SettingsParseResult.Success(
            new BuildCacheSettings(
                mode,
                root.Length == 0 ? null : root,
                maxSize,
                Get(values, SaltKey),
                SplitList(Get(values, EnvironmentVariablesKey)),
                SplitList(Get(values, IgnoredGlobalPropertiesKey)),
                SplitList(Get(values, IgnoredPropertiesKey)),
                SplitList(Get(values, IgnoredOutputPatternsKey)),
                SplitList(Get(values, VerifyIgnoredOutputPatternsKey)),
                explain,
                hardLinks,
                linksRoot.Length == 0 ? null : linksRoot,
                cloneFiles,
                Get(values, "DaemonSocket") is { Length: > 0 } socket ? socket : null));
    }

    private static string Get(Dictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value.Trim() : string.Empty;

    private static IReadOnlyList<string> SplitList(string value)
        => value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static SettingsParseResult.Error Fail(string key, string value, string accepted)
        => new(
            $"ChilliCream.Build.Cache: the setting ChilliCreamBuildCache{key} has the invalid value '{value}'. "
            + $"Accepted values: {accepted}.");
}
