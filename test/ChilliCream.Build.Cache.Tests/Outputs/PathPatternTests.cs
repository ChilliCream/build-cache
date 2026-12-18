namespace ChilliCream.Build.Cache.Outputs;

public class PathPatternTests
{
    [Theory]
    [InlineData("Lib.assets.cache")]
    [InlineData("src/Lib/obj/Debug/net10.0/Lib.assets.cache")]
    public void IsMatch_Should_MatchFileNameAtAnyDepth_When_PatternHasNoSlash(string path)
    {
        var pattern = new PathPattern("*.assets.cache");

        Assert.True(pattern.IsMatch(path));
    }

    [Theory]
    [InlineData("src/obj/x.txt", true)]
    [InlineData("src/a/b/obj/x.txt", true)]
    [InlineData("test/obj/x.txt", false)]
    public void IsMatch_Should_MatchAnyNumberOfDirectories_When_PatternHasDoubleStar(string path, bool expected)
    {
        var pattern = new PathPattern("src/**/obj/x.txt");

        Assert.Equal(expected, pattern.IsMatch(path));
    }

    [Theory]
    [InlineData("src/a/x.txt", true)]
    [InlineData("src/a/b/x.txt", false)]
    public void IsMatch_Should_StayInOneDirectory_When_PatternHasSingleStar(string path, bool expected)
    {
        var pattern = new PathPattern("src/*/x.txt");

        Assert.Equal(expected, pattern.IsMatch(path));
    }

    [Theory]
    [InlineData("src/a/file1.txt", true)]
    [InlineData("src/a/file10.txt", false)]
    public void IsMatch_Should_MatchOneCharacter_When_PatternHasQuestionMark(string path, bool expected)
    {
        var pattern = new PathPattern("src/a/file?.txt");

        Assert.Equal(expected, pattern.IsMatch(path));
    }

    [Fact]
    public void IsMatch_Should_IgnoreCaseAndSeparatorStyle_When_Matching()
    {
        var pattern = new PathPattern(@"src\Lib\*.JSON");

        Assert.True(pattern.IsMatch(@"SRC\lib\appsettings.json"));
    }

    [Fact]
    public void IsMatch_Should_TreatRegexCharactersLiterally_When_PatternContainsThem()
    {
        var pattern = new PathPattern("obj/Lib.(x)+.cache");

        Assert.True(pattern.IsMatch("obj/Lib.(x)+.cache"));
        Assert.False(pattern.IsMatch("obj/Lib.xx.cache"));
    }

    [Fact]
    public void MatchesAny_Should_ReturnTrue_When_OnePatternMatches()
    {
        PathPattern[] patterns = [new("*.pdb"), new("*.json")];

        Assert.True(PathPattern.MatchesAny(patterns, "bin/app.json"));
        Assert.False(PathPattern.MatchesAny(patterns, "bin/app.dll"));
    }
}
