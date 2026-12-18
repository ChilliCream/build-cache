using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Tool;

public class ResponseFileTests
{
    [Fact]
    public void FindNearest_Should_ReturnFileOfTheClosestFolder_When_SeveralExistAbove()
    {
        using var directory = new TestDirectory();
        directory.Write("Directory.Build.rsp", "-graph");
        var nearest = directory.Write("code/Directory.Build.rsp", "-nologo");
        Directory.CreateDirectory(directory.Combine("code", "repo", "src"));

        Assert.Equal(nearest, ResponseFile.FindNearest(directory.Combine("code", "repo", "src")));
    }

    [Theory]
    [InlineData("-graph", true)]
    [InlineData("  /graph:true  ", true)]
    [InlineData("-graphBuild", true)]
    [InlineData("-graph:false", false)]
    [InlineData("-nologo", false)]
    [InlineData("# -graph", false)]
    public void EnablesGraph_Should_RecognizeTheGraphSwitch_When_FileIsRead(string line, bool expected)
    {
        using var directory = new TestDirectory();
        var file = directory.Write("Directory.Build.rsp", "-nologo\n" + line + "\n");

        Assert.Equal(expected, ResponseFile.EnablesGraph(file));
    }

    [Fact]
    public void AddGraph_Should_AppendSwitchOnce_When_CalledTwice()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("Directory.Build.rsp", "-nologo\n");

        var first = ResponseFile.AddGraph(file);
        var second = ResponseFile.AddGraph(file);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(["-nologo", "-graph"], File.ReadAllLines(file));
        Assert.False(ResponseFile.HoldsOnlyGraph(file));
    }

    [Theory]
    [InlineData("-graph")]
    [InlineData("-nologo\r\n")]
    public void ConfigureWorktrees_Should_PreserveExistingOptions_When_Toggled(string original)
    {
        using var directory = new TestDirectory();
        var file = directory.Write("Directory.Build.rsp", original);
        ResponseFile.ConfigureWorktrees(file, true);
        var enabled = File.ReadAllText(file);
        ResponseFile.ConfigureWorktrees(file, true);
        Assert.Equal(enabled, File.ReadAllText(file));
        Assert.True(ResponseFile.EnablesGraph(file));
        Assert.Contains("%MSBuildThisFileDirectory%artifacts", enabled);
        ResponseFile.ConfigureWorktrees(file, false);
        Assert.Equal(original, File.ReadAllText(file));
    }

    [Fact]
    public void ConfigureWorktrees_Should_RejectConflictingSettings()
    {
        using var directory = new TestDirectory();
        var file = directory.Write("Directory.Build.rsp", "-p:ArtifactsPath=/custom");
        Assert.Throws<ToolException>(() => ResponseFile.ConfigureWorktrees(file, true));
        Assert.Equal("-p:ArtifactsPath=/custom", File.ReadAllText(file));
    }
}
