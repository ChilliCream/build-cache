using ChilliCream.Build.Cache.Keys;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Storage;

public class NodeStateStoreTests
{
    private static readonly KeyComponents s_components = new(
        "src/Lib/Lib.csproj (TargetFramework=net10.0)",
        "toolchain",
        new Dictionary<string, string> { ["CI"] = "true" },
        "properties",
        "items",
        new Dictionary<string, string> { ["src/Lib/A.cs"] = "hash" },
        new Dictionary<string, string> { ["src/Core/Core.csproj"] = "core" },
        new Dictionary<string, string> { ["Optimize"] = "true" });

    [Fact]
    public void Load_Should_ReturnSavedState_When_StateWasSaved()
    {
        using var root = new TestDirectory();
        var store = new NodeStateStore(new StoreLayout(root.Path, "/repo"));

        store.Save(new NodeState("key", s_components));
        var loaded = store.Load(s_components.Label);

        Assert.NotNull(loaded);
        Assert.Equal("key", loaded.Key);
        Assert.Empty(KeyExplainer.Explain(s_components, loaded.Components));
        Assert.Equal("true", loaded.Components.Properties!["Optimize"]);
    }

    [Fact]
    public void Load_Should_ReturnNull_When_NothingWasSaved()
    {
        using var root = new TestDirectory();
        var store = new NodeStateStore(new StoreLayout(root.Path, "/repo"));

        Assert.Null(store.Load(s_components.Label));
    }

    [Fact]
    public void Load_Should_ReturnNull_When_FileIsDamaged()
    {
        using var root = new TestDirectory();
        var layout = new StoreLayout(root.Path, "/repo");
        Directory.CreateDirectory(Path.GetDirectoryName(layout.GetNodePath(s_components.Label))!);
        File.WriteAllText(layout.GetNodePath(s_components.Label), "{ not json");

        Assert.Null(new NodeStateStore(layout).Load(s_components.Label));
    }

    [Fact]
    public void Load_Should_KeepWorkTreesApart_When_TheyShareTheStore()
    {
        using var root = new TestDirectory();
        new NodeStateStore(new StoreLayout(root.Path, "/repo")).Save(new NodeState("key", s_components));

        Assert.Null(new NodeStateStore(new StoreLayout(root.Path, "/repo-worktree")).Load(s_components.Label));
    }
}
