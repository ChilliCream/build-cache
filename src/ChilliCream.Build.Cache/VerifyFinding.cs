namespace ChilliCream.Build.Cache;

/// <summary>
/// A difference between a fresh build and the stored entry for the same key (Verify mode).
/// </summary>
/// <param name="Label">The node label.</param>
/// <param name="Key">The request key.</param>
/// <param name="Differences">One line per difference.</param>
internal sealed record VerifyFinding(string Label, string Key, IReadOnlyList<string> Differences);
