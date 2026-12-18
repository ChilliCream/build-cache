using System.Text.Json;

namespace ChilliCream.Build.Cache.Storage;

/// <summary>
/// Remembers the key and key components of each node from its last build, to explain the next miss.
/// </summary>
internal sealed class NodeStateStore
{
    private static readonly JsonSerializerOptions s_options = new() { WriteIndented = false };

    private readonly StoreLayout _layout;

    public NodeStateStore(StoreLayout layout)
    {
        _layout = layout;
    }

    /// <summary>
    /// Returns the state last saved for <paramref name="label"/>, or <see langword="null"/> when
    /// there is none or it cannot be read.
    /// </summary>
    public NodeState? Load(string label)
    {
        var path = _layout.GetNodePath(label);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<NodeState>(File.ReadAllText(path), s_options);
            return state?.Components is not null && string.Equals(state.Components.Label, label, StringComparison.Ordinal)
                ? state
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Save(NodeState state)
        => AtomicFile.WriteAllText(
            _layout.GetNodePath(state.Components.Label),
            JsonSerializer.Serialize(state, s_options),
            _layout.TempDirectory);
}
