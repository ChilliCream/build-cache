namespace ChilliCream.Build.Cache.Requests;

/// <summary>
/// Decides from the requested targets whether a build request is cacheable.
/// </summary>
/// <remarks>
/// Only <c>Build</c>, optionally together with targets that just report information to the
/// referencing project, is cacheable. Anything else (<c>VSTest</c>, <c>Pack</c>,
/// <c>ComputeRunArguments</c>, ...) has effects the cache cannot replay.
/// </remarks>
internal static class RequestClassifier
{
    public const string BuildTarget = "Build";

    /// <summary>
    /// Targets that referencing projects call alongside <c>Build</c>; they only return items.
    /// </summary>
    public static readonly IReadOnlySet<string> InformationTargets = new HashSet<string>(
        [
            "GetTargetFrameworks",
            "GetTargetFrameworksWithPlatformForSingleTargetFramework",
            "GetNativeManifest",
            "GetCopyToOutputDirectoryItems",
            "GetTargetPath"
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Classifies a request.
    /// </summary>
    /// <param name="requestedTargets">The targets of the request; empty means the default targets.</param>
    /// <param name="defaultTargets">The project's default targets.</param>
    /// <param name="hasGraphNode">Whether the request matches a node of the project graph.</param>
    /// <param name="isOuterBuild">Whether the node is the outer build of a multi-targeted project.</param>
    public static RequestClassification Classify(
        IReadOnlyCollection<string> requestedTargets,
        IReadOnlyCollection<string> defaultTargets,
        bool hasGraphNode,
        bool isOuterBuild)
    {
        if (!hasGraphNode)
        {
            return new RequestClassification.NotCacheable("the request does not match a node of the project graph");
        }

        if (isOuterBuild)
        {
            return new RequestClassification.NotCacheable("outer builds of multi-targeted projects are not cached");
        }

        var targets = requestedTargets.Count > 0 ? requestedTargets : defaultTargets;
        var sorted = targets
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var buildsProject = false;
        foreach (var target in sorted)
        {
            if (target.Equals(BuildTarget, StringComparison.OrdinalIgnoreCase))
            {
                buildsProject = true;
            }
            else if (!InformationTargets.Contains(target))
            {
                return new RequestClassification.NotCacheable($"the request runs the target '{target}'");
            }
        }

        if (!buildsProject)
        {
            return new RequestClassification.NotCacheable("the request does not run the Build target");
        }

        return new RequestClassification.Cacheable(sorted);
    }
}
