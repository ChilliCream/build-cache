using ChilliCream.Build.Cache.Requests;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Graph;
using Microsoft.Build.ProjectCache;

namespace ChilliCream.Build.Cache;

/// <summary>
/// Coordinates a single Build request for the test entry points of a graph invocation.
/// Runner targets remain in the original MSBuild session.
/// </summary>
internal sealed class TestBuildGraph(string target, GraphNodeIndex<ProjectGraphNode> built)
{
    public static TestBuildGraph? Build(CacheContext context, PluginLoggerBase logger, CancellationToken cancellationToken)
    {
        // A partial graph cannot establish which test projects share dependencies.
        if (context.Graph is not { } graph)
        {
            return null;
        }

        var target = context.RequestedTargets.Single();
        var testProperty = target == "VSTest" ? "IsTestProject" : "IsTestingPlatformApplication";
        var projects = new List<ProjectGraphNode>();
        var entries = new List<ProjectGraphEntryPoint>();
        foreach (var node in graph.EntryPointNodes)
        {
            var project = node.ProjectInstance;
            bool Enabled(string name) => project.GetPropertyValue(name).Equals("true", StringComparison.OrdinalIgnoreCase);
            // Both SDK cross-targeting runner targets build every outer entry point,
            // including libraries. IsTestProject may only be set in the inner builds.
            var outer = Enabled("IsCrossTargetingBuild") && project.GetPropertyValue("TargetFrameworks").Length > 0;
            if (!outer && !Enabled(testProperty))
            {
                continue;
            }

            if (!Enabled("ChilliCreamBuildCacheTestBuild") || !Enabled("ChilliCreamBuildCacheEnabled")
                || Enabled("VSTestNoBuild") || Enabled("BuildingInsideVisualStudio") || Enabled("DesignTimeBuild")
                || (!outer && project.GetPropertyValue("TargetFramework").Length == 0))
            {
                return null;
            }

            var properties = new Dictionary<string, string>(project.GlobalProperties, StringComparer.OrdinalIgnoreCase);
            // Keep this per-run ID with the runner. It would invalidate every build key.
            properties.Remove("VSTestSessionCorrelationId");
            if (outer)
            {
                foreach (var framework in project.GetPropertyValue("TargetFrameworks")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var inner = new Dictionary<string, string>(properties, StringComparer.OrdinalIgnoreCase)
                    {
                        ["TargetFramework"] = framework
                    };
                    entries.Add(new ProjectGraphEntryPoint(project.FullPath, inner));
                }
            }
            else
            {
                entries.Add(new ProjectGraphEntryPoint(project.FullPath, properties));
            }

            projects.Add(node);
        }

        if (entries.Count == 0)
        {
            return null;
        }

        using var collection = new ProjectCollection();
        using var manager = new BuildManager();
        var parameters = new BuildParameters(collection)
        {
            MaxNodeCount = Math.Min(4, Environment.ProcessorCount),
            Loggers = [new Reporter(logger)]
        };
        using var registration = cancellationToken.Register(manager.CancelAllSubmissions);
        cancellationToken.ThrowIfCancellationRequested();
        var result = manager.Build(parameters, new GraphBuildRequestData(entries, ["Build"]));
        cancellationToken.ThrowIfCancellationRequested();
        if (result.OverallResult != BuildResultCode.Success)
        {
            logger.LogError($"{BuildCacheSession.LogPrefix}test project build failed. {result.Exception?.Message}");
            return null;
        }

        return new TestBuildGraph(target, GraphNodeIndex<ProjectGraphNode>.Create(
            projects, n => n.ProjectInstance.FullPath,
            n => new Dictionary<string, string>(n.ProjectInstance.GlobalProperties, StringComparer.OrdinalIgnoreCase)));
    }

    public CacheResult GetResult(BuildRequestData request)
    {
        if (request.TargetNames.SequenceEqual([target])
            && built.Find(request.ProjectFullPath, request.GlobalProperties.ToDictionary(
                p => p.Name, p => p.EvaluatedValue, StringComparer.OrdinalIgnoreCase)) is not null)
        {
            var proxy = target == "VSTest" ? "_ChilliCreamRunVSTest" : "_ChilliCreamMTPBuilt";
            return CacheResult.IndicateCacheHit(new ProxyTargets(new Dictionary<string, string> { [proxy] = target }));
        }

        return CacheResult.IndicateNonCacheHit(CacheResultType.CacheNotApplicable);
    }

    private sealed class Reporter(PluginLoggerBase log) : ILogger
    {
        public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Normal;
        public string? Parameters { get; set; }

        public void Initialize(IEventSource source)
        {
            source.ErrorRaised += (_, e) => log.LogError($"{e.File}({e.LineNumber},{e.ColumnNumber}): {e.Code} {e.Message}");
            source.WarningRaised += (_, e) => log.LogWarning($"{e.File}({e.LineNumber},{e.ColumnNumber}): {e.Code} {e.Message}");
            source.MessageRaised += (_, e) =>
            {
                if (e.Message?.StartsWith(BuildCacheSession.LogPrefix, StringComparison.Ordinal) == true)
                {
                    log.LogMessage(e.Message, e.Importance);
                }
            };
        }

        public void Shutdown() { }
    }
}
