using System.Collections.Concurrent;
using ChilliCream.Build.Cache.Projects;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// Computes the keys of all nodes of a project graph, each after the keys of its references.
/// </summary>
/// <typeparam name="TNode">The node type; generic so the traversal can be tested without MSBuild.</typeparam>
internal sealed class NodeKeyGraph<TNode>
    where TNode : notnull
{
    private readonly ConcurrentDictionary<TNode, Lazy<NodeKey>> _keys = new();
    private readonly IReadOnlyDictionary<TNode, ProjectSnapshot> _snapshots;
    private readonly Func<TNode, IEnumerable<TNode>> _references;
    private readonly NodeKeyBuilder _builder;

    public NodeKeyGraph(
        IReadOnlyDictionary<TNode, ProjectSnapshot> snapshots,
        Func<TNode, IEnumerable<TNode>> references,
        NodeKeyBuilder builder)
    {
        _snapshots = snapshots;
        _references = references;
        _builder = builder;
    }

    /// <summary>
    /// Computes every node's key, using up to <paramref name="maxDegreeOfParallelism"/> threads.
    /// </summary>
    public IReadOnlyDictionary<TNode, NodeKey> ComputeAll(int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        Parallel.ForEach(
            _snapshots.Keys,
            new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, CancellationToken = cancellationToken },
            node => _ = Get(node));

        return _snapshots.Keys.ToDictionary(node => node, Get);
    }

    /// <summary>
    /// Returns the key of <paramref name="node"/>, computing it and its references' keys on first use.
    /// </summary>
    public NodeKey Get(TNode node)
        => _keys.GetOrAdd(node, key => new Lazy<NodeKey>(() => Compute(key), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private NodeKey Compute(TNode node)
    {
        var dependencies = new List<KeyValuePair<string, string>>();
        foreach (var reference in _references(node))
        {
            var referenceKey = Get(reference);
            dependencies.Add(new KeyValuePair<string, string>(referenceKey.Components.Label, referenceKey.Value));
        }

        return _builder.Compute(_snapshots[node], dependencies);
    }
}
