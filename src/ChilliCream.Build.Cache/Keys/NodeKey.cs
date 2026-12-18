using ChilliCream.Build.Cache.Hashing;

namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// The key of a project graph node, computed from its inputs and the keys of its references.
/// </summary>
/// <param name="Value">The SHA-256 of all components.</param>
/// <param name="Components">The components, for explaining differences.</param>
/// <param name="InputStamps">The size and write time of every content-hashed input file when it was hashed.</param>
internal sealed record NodeKey(
    string Value,
    KeyComponents Components,
    IReadOnlyDictionary<string, FileStamp> InputStamps)
{
    public bool Shared { get; init; }

    /// <summary>
    /// Returns the key of the entry for building this node. Every cacheable request runs
    /// <c>Build</c>; the information targets requested alongside it do not change the outputs,
    /// so they are not part of the key. An entry records the targets it has results for, and a
    /// request is only served when the entry covers all of its targets.
    /// </summary>
    public string EntryKey => ContentHash.OfText(Value + "\0Build");
}
