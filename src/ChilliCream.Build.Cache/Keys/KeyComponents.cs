namespace ChilliCream.Build.Cache.Keys;

/// <summary>
/// The parts a node key was computed from, kept to explain why a later key differs.
/// </summary>
/// <param name="Label">The node label: project path relative to the repository root plus its global properties.</param>
/// <param name="Toolchain">The toolchain description from <see cref="KeyContext.Toolchain"/>.</param>
/// <param name="Environment">The allowlisted environment variables (an unset variable has no entry).</param>
/// <param name="PropertiesHash">The hash of the included evaluated properties.</param>
/// <param name="ItemsHash">The hash of the evaluated items.</param>
/// <param name="Files">Input files (relative to the repository root when inside it) and their hashes.</param>
/// <param name="Dependencies">Referenced nodes by label and their node keys.</param>
/// <param name="Properties">The included evaluated properties; only recorded when explaining in detail.</param>
internal sealed record KeyComponents(
    string Label,
    string Toolchain,
    IReadOnlyDictionary<string, string> Environment,
    string PropertiesHash,
    string ItemsHash,
    IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<string, string> Dependencies,
    IReadOnlyDictionary<string, string>? Properties);
