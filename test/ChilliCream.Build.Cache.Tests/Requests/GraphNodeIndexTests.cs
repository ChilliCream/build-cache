namespace ChilliCream.Build.Cache.Requests;

public class GraphNodeIndexTests
{
    private static readonly string s_lib = Path.Combine(Path.GetTempPath(), "repo", "Lib", "Lib.csproj");
    private static readonly string s_app = Path.Combine(Path.GetTempPath(), "repo", "App", "App.csproj");

    [Fact]
    public void Find_Should_ReturnNode_When_PathAndGlobalPropertiesMatch()
    {
        var index = Create(
            new Node("lib-net10", s_lib, Globals(("TargetFramework", "net10.0"))),
            new Node("lib-net9", s_lib, Globals(("TargetFramework", "net9.0"))),
            new Node("app", s_app, Globals()));

        Assert.Equal("lib-net9", index.Find(s_lib, Globals(("TargetFramework", "net9.0")))?.Name);
        Assert.Equal("app", index.Find(s_app, Globals())?.Name);
    }

    [Fact]
    public void Find_Should_MatchPropertyNamesIgnoringCase_When_RequestUsesDifferentCasing()
    {
        var index = Create(new Node("lib", s_lib, Globals(("Configuration", "Debug"))));

        Assert.Equal("lib", index.Find(s_lib, Globals(("configuration", "Debug")))?.Name);
    }

    [Fact]
    public void Find_Should_ReturnNull_When_PropertyValueDiffers()
    {
        var index = Create(new Node("lib", s_lib, Globals(("Configuration", "Debug"))));

        Assert.Null(index.Find(s_lib, Globals(("Configuration", "debug"))));
        Assert.Null(index.Find(s_lib, Globals(("Configuration", "Release"))));
    }

    [Fact]
    public void Find_Should_ReturnNull_When_RequestHasExtraProperty()
    {
        var index = Create(new Node("lib", s_lib, Globals()));

        Assert.Null(index.Find(s_lib, Globals(("TargetFramework", "net10.0"))));
    }

    [Fact]
    public void Find_Should_ReturnNull_When_PathIsUnknown()
    {
        var index = Create(new Node("lib", s_lib, Globals()));

        Assert.Null(index.Find(s_app, Globals()));
    }

    [Fact]
    public void Find_Should_ReturnNull_When_TwoNodesMatch()
    {
        var index = Create(new Node("first", s_lib, Globals()), new Node("second", s_lib, Globals()));

        Assert.Null(index.Find(s_lib, Globals()));
    }

    [Fact]
    public void Find_Should_NormalizePath_When_RequestPathHasRelativeSegments()
    {
        var index = Create(new Node("lib", s_lib, Globals()));
        var relative = Path.Combine(Path.GetDirectoryName(s_lib)!, "..", "Lib", "Lib.csproj");

        Assert.Equal("lib", index.Find(relative, Globals())?.Name);
    }

    private static GraphNodeIndex<Node> Create(params Node[] nodes)
        => GraphNodeIndex<Node>.Create(nodes, node => node.Path, node => node.GlobalProperties);

    private static Dictionary<string, string> Globals(params (string Name, string Value)[] properties)
        => properties.ToDictionary(property => property.Name, property => property.Value);

    private sealed record Node(string Name, string Path, IReadOnlyDictionary<string, string> GlobalProperties);
}
