using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Keys;

public class NodeKeyGraphTests
{
    [Fact]
    public void ComputeAll_Should_RecordReferenceKeys_When_NodeHasReferences()
    {
        using var repo = new TestDirectory();
        var graph = Graph.Create(repo);

        var keys = graph.Compute();

        Assert.Equal(keys["Lib"].Value, keys["App"].Components.Dependencies["src/Lib/Lib.csproj"]);
        Assert.Equal(keys["Core"].Value, keys["Lib"].Components.Dependencies["src/Core/Core.csproj"]);
        Assert.Empty(keys["Core"].Components.Dependencies);
    }

    [Fact]
    public void ComputeAll_Should_ChangeAllDependentKeys_When_TransitiveDependencyChanges()
    {
        using var repo = new TestDirectory();
        var graph = Graph.Create(repo);
        var before = graph.Compute();

        repo.Write("src/Core/Core.cs", "class Core { int Changed; }");
        var after = graph.Compute();

        Assert.NotEqual(before["Core"].Value, after["Core"].Value);
        Assert.NotEqual(before["Lib"].Value, after["Lib"].Value);
        Assert.NotEqual(before["App"].Value, after["App"].Value);
    }

    [Fact]
    public void ComputeAll_Should_KeepDependencyKeys_When_OnlyDependentChanges()
    {
        using var repo = new TestDirectory();
        var graph = Graph.Create(repo);
        var before = graph.Compute();

        repo.Write("src/App/App.cs", "class App { int Changed; }");
        var after = graph.Compute();

        Assert.Equal(before["Core"].Value, after["Core"].Value);
        Assert.Equal(before["Lib"].Value, after["Lib"].Value);
        Assert.NotEqual(before["App"].Value, after["App"].Value);
    }

    [Fact]
    public void ComputeAll_Should_ReturnSameKeys_When_ComputedSequentiallyOrInParallel()
    {
        using var repo = new TestDirectory();
        var graph = Graph.Create(repo);

        var sequential = graph.Compute(maxDegreeOfParallelism: 1);
        var parallel = graph.Compute(maxDegreeOfParallelism: 8);

        Assert.Equal(sequential["App"].Value, parallel["App"].Value);
    }

    private sealed record Graph(TestDirectory Repo, Dictionary<string, ProjectSnapshot> Snapshots, Dictionary<string, string[]> References)
    {
        public static Graph Create(TestDirectory repo)
        {
            var snapshots = new Dictionary<string, ProjectSnapshot>();
            foreach (var name in new[] { "Core", "Lib", "App" })
            {
                var project = repo.Write($"src/{name}/{name}.csproj", "<Project />");
                repo.Write($"src/{name}/{name}.cs", $"class {name} {{}}");
                snapshots[name] = TestSupport.Snapshots.Project(project);
            }

            return new Graph(repo, snapshots, new Dictionary<string, string[]> { ["App"] = ["Lib"], ["Lib"] = ["Core"], ["Core"] = [] });
        }

        public IReadOnlyDictionary<string, NodeKey> Compute(int maxDegreeOfParallelism = 4)
        {
            var files = new GitFileIndex(
                Repo.Path,
                Snapshots.Keys.SelectMany(name => new[] { $"src/{name}/{name}.csproj", $"src/{name}/{name}.cs" }));
            var context = new KeyContext(
                files,
                FileHashCache.CreateEmpty(),
                new PropertyFilter([], new Dictionary<string, string>()),
                "toolchain",
                string.Empty,
                [],
                InputFileCollector.GetOutputRoots(Snapshots.Values));
            var graph = new NodeKeyGraph<string>(Snapshots, name => References[name], new NodeKeyBuilder(context, recordProperties: false));
            return graph.ComputeAll(maxDegreeOfParallelism, CancellationToken.None);
        }
    }
}
