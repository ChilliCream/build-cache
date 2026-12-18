using System.Collections;
using ChilliCream.Build.Cache.Storage;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.ProjectCache;
using TaskItem = Microsoft.Build.Utilities.TaskItem;

namespace ChilliCream.Build.Cache.Results;

/// <summary>
/// Converts between MSBuild target results and their stored form.
/// </summary>
internal static class TargetResultSerializer
{
    /// <summary>
    /// Copies the results of <paramref name="targets"/> from a build result. Returns
    /// <see langword="null"/> when a target is missing or did not succeed: such a result must not
    /// be replayed.
    /// </summary>
    public static IReadOnlyList<StoredTargetResult>? Capture(BuildResult result, IReadOnlyList<string> targets)
    {
        var stored = new List<StoredTargetResult>(targets.Count);
        foreach (var target in targets)
        {
            var targetResult = Find(result, target);
            if (targetResult is null || targetResult.ResultCode != TargetResultCode.Success)
            {
                return null;
            }

            stored.Add(new StoredTargetResult(target, Succeeded: true, targetResult.Items.Select(ToStoredItem).ToArray()));
        }

        return stored;
    }

    /// <summary>
    /// Converts stored results into the form a cache hit returns to MSBuild.
    /// </summary>
    public static PluginTargetResult[] ToPluginResults(IReadOnlyList<StoredTargetResult> results)
        => results
            .Select(result => new PluginTargetResult(
                result.Name,
                result.Items
                    .Select(item => (ITaskItem2)new TaskItem(item.Spec, new Dictionary<string, string>(item.Metadata, StringComparer.OrdinalIgnoreCase)))
                    .ToArray(),
                result.Succeeded ? BuildResultCode.Success : BuildResultCode.Failure))
            .ToArray();

    internal static StoredItem ToStoredItem(ITaskItem item)
    {
        var metadata = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (item is ITaskItem2 escaped)
        {
            foreach (DictionaryEntry entry in escaped.CloneCustomMetadataEscaped())
            {
                metadata[(string)entry.Key] = entry.Value as string ?? string.Empty;
            }

            return new StoredItem(escaped.EvaluatedIncludeEscaped, metadata);
        }

        foreach (DictionaryEntry entry in item.CloneCustomMetadata())
        {
            metadata[(string)entry.Key] = ProjectCollection.Escape(entry.Value as string ?? string.Empty);
        }

        return new StoredItem(ProjectCollection.Escape(item.ItemSpec), metadata);
    }

    private static TargetResult? Find(BuildResult result, string target)
    {
        if (result.ResultsByTarget.TryGetValue(target, out var exact))
        {
            return exact;
        }

        foreach (var (name, targetResult) in result.ResultsByTarget)
        {
            if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase))
            {
                return targetResult;
            }
        }

        return null;
    }
}
