using ChilliCream.Build.Cache.Storage;

namespace ChilliCream.Build.Cache.Outputs;

/// <summary>
/// Compares a fresh build's outputs and target results with a stored entry (Verify mode).
/// </summary>
internal static class OutputComparer
{
    /// <summary>
    /// Returns one line per difference; empty when the fresh build matches the entry.
    /// </summary>
    public static IReadOnlyList<string> Compare(
        CacheEntry stored,
        IReadOnlyList<OutputFile> outputs,
        IReadOnlyList<StoredTargetResult> targetResults,
        IReadOnlyList<PathPattern> ignoredPatterns)
    {
        var differences = new List<string>();
        var expected = stored.Outputs
            .Where(output => !PathPattern.MatchesAny(ignoredPatterns, output.Path))
            .ToDictionary(output => output.Path, StringComparer.Ordinal);
        var actual = outputs
            .Where(output => !PathPattern.MatchesAny(ignoredPatterns, output.Path))
            .ToDictionary(output => output.Path, StringComparer.Ordinal);

        foreach (var (path, output) in actual.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!expected.TryGetValue(path, out var storedOutput))
            {
                differences.Add($"output not in entry: {path}");
            }
            else if (!string.Equals(storedOutput.Hash, output.Hash, StringComparison.Ordinal))
            {
                differences.Add($"output content differs: {path}");
            }
            else if (storedOutput.Executable != output.Executable)
            {
                differences.Add($"output permission differs: {path}");
            }
        }

        foreach (var path in expected.Keys.Where(path => !actual.ContainsKey(path)).Order(StringComparer.Ordinal))
        {
            differences.Add($"entry output not produced: {path}");
        }

        // Only targets both builds ran are comparable: an entry may hold results for more or fewer targets.
        var storedResults = stored.TargetResults.ToDictionary(result => result.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var result in targetResults)
        {
            if (storedResults.TryGetValue(result.Name, out var storedResult) && !SameItems(storedResult.Items, result.Items))
            {
                differences.Add($"target result differs: {result.Name}");
            }
        }

        return differences;
    }

    private static bool SameItems(IReadOnlyList<StoredItem> left, IReadOnlyList<StoredItem> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Spec, right[i].Spec, StringComparison.Ordinal)
                || left[i].Metadata.Count != right[i].Metadata.Count
                || left[i].Metadata.Any(entry => !right[i].Metadata.TryGetValue(entry.Key, out var value) || !string.Equals(value, entry.Value, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }
}
