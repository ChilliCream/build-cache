namespace ChilliCream.Build.Cache.Settings;

/// <summary>
/// The outcome of parsing the plugin settings.
/// </summary>
internal abstract record SettingsParseResult
{
    private SettingsParseResult() { }

    /// <summary>The settings are valid.</summary>
    /// <param name="Settings">The parsed settings.</param>
    public sealed record Success(BuildCacheSettings Settings) : SettingsParseResult;

    /// <summary>A setting has an invalid value.</summary>
    /// <param name="ErrorMessage">A message naming the setting and the accepted values.</param>
    public sealed record Error(string ErrorMessage) : SettingsParseResult;
}
