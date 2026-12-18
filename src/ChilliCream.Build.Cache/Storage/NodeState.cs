using ChilliCream.Build.Cache.Keys;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// The key of a node in its last build and the components it was computed from.
/// </summary>
/// <param name="Key">The node key.</param>
/// <param name="Components">The key components.</param>
internal sealed record NodeState(string Key, KeyComponents Components);
