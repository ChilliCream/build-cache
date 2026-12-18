using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;

namespace ChilliCream.Build.Cache.Projects;

/// <summary>
/// Copies the evaluated state of an MSBuild <see cref="ProjectInstance"/>.
/// </summary>
internal static class ProjectSnapshotFactory
{
    /// <summary>
    /// The property a project sets to <c>false</c> to always build. The plugin item is then
    /// missing from that project, so MSBuild never queries the plugin for it.
    /// </summary>
    public const string EnabledProperty = "ChilliCreamBuildCacheEnabled";

    /// <summary>
    /// Copies the evaluation of a graph node.
    /// </summary>
    /// <remarks>
    /// MSBuild holds back the build of every project it queries the plugin for until the plugin
    /// has started, so their instances are not changing while they are copied. A project without
    /// the plugin item is not queried: MSBuild may already be running targets on its instance,
    /// which changes its items. Such projects are evaluated again instead.
    /// </remarks>
    public static ProjectSnapshot CreateForGraphNode(ProjectInstance project)
    {
        if (string.Equals(project.GetPropertyValue(EnabledProperty), "true", StringComparison.OrdinalIgnoreCase))
        {
            return Create(project);
        }

        using var collection = new ProjectCollection();
        return Create(new ProjectInstance(project.FullPath, project.GlobalProperties, toolsVersion: null, collection));
    }

    public static ProjectSnapshot Create(ProjectInstance project)
    {
        var properties = new Dictionary<string, string>(project.Properties.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var property in project.Properties)
        {
            properties[property.Name] = property.EvaluatedValue;
        }

        var items = new List<ItemSnapshot>(project.Items.Count);
        foreach (var item in project.Items)
        {
            var metadata = item.Metadata
                .Select(entry => new KeyValuePair<string, string>(entry.Name, entry.EvaluatedValue))
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            items.Add(new ItemSnapshot(item.ItemType, item.EvaluatedInclude, metadata));
        }

        return new ProjectSnapshot(
            project.FullPath,
            new Dictionary<string, string>(project.GlobalProperties, StringComparer.OrdinalIgnoreCase),
            properties,
            items,
            project.ImportPaths.ToArray(),
            project.DefaultTargets.ToArray(),
            project.InitialTargets.ToArray());
    }
}
