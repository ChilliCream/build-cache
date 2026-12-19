namespace ChilliCream.Build.Cache.Settings;

public class BuildCacheSettingsParserTests
{
    [Fact]
    public void Parse_Should_AllowDisablingClonesIndependentlyOfHardLinks()
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("CloneFiles", "false")));
        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.False(settings.CloneFiles);
        Assert.True(settings.HardLinks);
        Assert.IsType<SettingsParseResult.Error>(BuildCacheSettingsParser.Parse(Metadata(("CloneFiles", "invalid"))));
    }

    [Fact]
    public void Parse_Should_RejectRelativeLinksRoot()
    {
        var result = BuildCacheSettingsParser.Parse(new Dictionary<string, string> { ["LinksRoot"] = "relative" });

        var error = Assert.IsType<SettingsParseResult.Error>(result);
        Assert.Contains("ChilliCreamBuildCacheLinksRoot", error.ErrorMessage);
    }

    [Fact]
    public void Parse_Should_ReturnDefaults_When_MetadataIsEmpty()
    {
        var result = BuildCacheSettingsParser.Parse(new Dictionary<string, string>());

        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.Equal(BuildCacheMode.ReadWrite, settings.Mode);
        Assert.Null(settings.Root);
        Assert.Equal(BuildCacheSettings.DefaultMaxSizeInMegabytes, settings.MaxSizeInMegabytes);
        Assert.Equal(string.Empty, settings.Salt);
        Assert.Empty(settings.EnvironmentVariables);
        Assert.Empty(settings.IgnoredGlobalProperties);
        Assert.Empty(settings.IgnoredProperties);
        Assert.Empty(settings.IgnoredOutputPatterns);
        Assert.Empty(settings.VerifyIgnoredOutputPatterns);
        Assert.False(settings.Explain);
        Assert.True(settings.CloneFiles);
    }

    [Fact]
    public void Parse_Should_ReturnDefaults_When_MetadataIsNull()
    {
        var result = BuildCacheSettingsParser.Parse(null);

        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.Equal(BuildCacheMode.ReadWrite, settings.Mode);
    }

    [Theory]
    [InlineData("ReadWrite", "ReadWrite")]
    [InlineData("readonly", "ReadOnly")]
    [InlineData("WRITEONLY", "WriteOnly")]
    [InlineData(" Verify ", "Verify")]
    public void Parse_Should_ReadMode_When_NameMatchesIgnoringCase(string value, string expected)
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("mode", value)));

        Assert.Equal(
            Enum.Parse<BuildCacheMode>(expected),
            Assert.IsType<SettingsParseResult.Success>(result).Settings.Mode);
    }

    [Theory]
    [InlineData("Sometimes")]
    [InlineData("1")]
    [InlineData("ReadWrite,Verify")]
    public void Parse_Should_ReturnError_When_ModeIsNotAName(string value)
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("Mode", value)));

        var error = Assert.IsType<SettingsParseResult.Error>(result);
        Assert.Contains("ChilliCreamBuildCacheMode", error.ErrorMessage);
        Assert.Contains($"'{value}'", error.ErrorMessage);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("12.5")]
    [InlineData("lots")]
    public void Parse_Should_ReturnError_When_MaxSizeIsNotPositiveWholeNumber(string value)
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("MaxSizeInMegabytes", value)));

        var error = Assert.IsType<SettingsParseResult.Error>(result);
        Assert.Contains("ChilliCreamBuildCacheMaxSizeInMegabytes", error.ErrorMessage);
    }

    [Fact]
    public void Parse_Should_ReadMaxSize_When_ValueIsPositive()
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("MaxSizeInMegabytes", "512")));

        Assert.Equal(512, Assert.IsType<SettingsParseResult.Success>(result).Settings.MaxSizeInMegabytes);
    }

    [Fact]
    public void Parse_Should_ReturnError_When_ExplainIsNotBoolean()
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("Explain", "yes")));

        Assert.Contains(
            "ChilliCreamBuildCacheExplain",
            Assert.IsType<SettingsParseResult.Error>(result).ErrorMessage);
    }

    [Fact]
    public void Parse_Should_SplitLists_When_ValuesAreSemicolonSeparated()
    {
        var result = BuildCacheSettingsParser.Parse(
            Metadata(
                ("EnvironmentVariables", " CI ; ;TF_BUILD;CI"),
                ("IgnoredGlobalProperties", "Foo"),
                ("IgnoredProperties", "Bar;Baz"),
                ("IgnoredOutputPatterns", "**/*.log"),
                ("VerifyIgnoredOutputPatterns", "**/*.cache;**/*.txt")));

        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.Equal(["CI", "TF_BUILD"], settings.EnvironmentVariables);
        Assert.Equal(["Foo"], settings.IgnoredGlobalProperties);
        Assert.Equal(["Bar", "Baz"], settings.IgnoredProperties);
        Assert.Equal(["**/*.log"], settings.IgnoredOutputPatterns);
        Assert.Equal(["**/*.cache", "**/*.txt"], settings.VerifyIgnoredOutputPatterns);
    }

    [Fact]
    public void Parse_Should_KeepRootAndSalt_When_Provided()
    {
        var result = BuildCacheSettingsParser.Parse(
            Metadata(("Root", " /tmp/cache "), ("Salt", "v2"), ("Explain", "True")));

        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.Equal("/tmp/cache", settings.Root);
        Assert.Equal("v2", settings.Salt);
        Assert.True(settings.Explain);
    }

    [Theory]
    [InlineData("ReadWrite", true, true)]
    [InlineData("ReadOnly", true, false)]
    [InlineData("WriteOnly", false, true)]
    [InlineData("Verify", false, true)]
    public void Mode_Should_ControlHitsAndStores_When_Set(string mode, bool servesHits, bool storesEntries)
    {
        var result = BuildCacheSettingsParser.Parse(Metadata(("Mode", mode)));

        var settings = Assert.IsType<SettingsParseResult.Success>(result).Settings;
        Assert.Equal(servesHits, settings.CanServeHits);
        Assert.Equal(storesEntries, settings.CanStoreEntries);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Parse_Should_ReadHardLinks_When_ValueIsEmptyOrBoolean(string value, bool expected)
    {
        var result = BuildCacheSettingsParser.Parse(new Dictionary<string, string> { ["HardLinks"] = value });

        var success = Assert.IsType<SettingsParseResult.Success>(result);
        Assert.Equal(expected, success.Settings.HardLinks);
    }

    [Fact]
    public void Parse_Should_ReturnError_When_HardLinksIsNotBoolean()
    {
        var result = BuildCacheSettingsParser.Parse(new Dictionary<string, string> { ["HardLinks"] = "sometimes" });

        var error = Assert.IsType<SettingsParseResult.Error>(result);
        Assert.Contains("ChilliCreamBuildCacheHardLinks", error.ErrorMessage);
    }

    private static Dictionary<string, string> Metadata(params (string Key, string Value)[] entries)
        => entries.ToDictionary(entry => entry.Key, entry => entry.Value);
}
