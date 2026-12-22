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
internal sealed class TestBuildGraph(string runnerTarget, GraphNodeIndex<ProjectGraphNode> builtNodes)
{
    private const string VSTestTarget = "VSTest";
    private const string BuildTarget = "Build";

    private const string VSTestProxyTarget = "_ChilliCreamRunVSTest";
    private const string TestingPlatformProxyTarget = "_ChilliCreamMTPBuilt";

    private const string VSTestProperty = "IsTestProject";
    private const string TestingPlatformProperty = "IsTestingPlatformApplication";

    private const string IsCrossTargetingBuildProperty = "IsCrossTargetingBuild";
    private const string TargetFrameworkProperty = "TargetFramework";
    private const string TargetFrameworksProperty = "TargetFrameworks";
    private const string TestBuildEnabledProperty = "ChilliCreamBuildCacheTestBuild";
    private const string CacheEnabledProperty = "ChilliCreamBuildCacheEnabled";
    private const string NoBuildProperty = "VSTestNoBuild";
    private const string InsideVisualStudioProperty = "BuildingInsideVisualStudio";
    private const string DesignTimeBuildProperty = "DesignTimeBuild";

    /// <summary>
    /// Global properties <c>dotnet test</c> sets for the VSTest runner only. They reach every
    /// referenced project, so a new filter would otherwise give the whole graph new keys.
    /// Options that packages can act on during a build stay in: <c>VSTestCollect</c>,
    /// <c>VSTestSetting</c> and <c>VSTestTestAdapterPath</c>.
    /// </summary>
    private static readonly string[] s_runnerOnlyProperties =
    [
        "VSTestArtifactsProcessingMode",
        "VSTestBlame",
        "VSTestBlameCrash",
        "VSTestBlameCrashCollectAlways",
        "VSTestBlameCrashDumpType",
        "VSTestBlameHang",
        "VSTestBlameHangDumpType",
        "VSTestBlameHangTimeout",
        "VSTestCLIRunSettings",
        "VSTestDiag",
        "VSTestListTests",
        "VSTestLogger",
        "VSTestNoLogo",
        "VSTestResultsDirectory",
        "VSTestSessionCorrelationId",
        "VSTestTestCaseFilter",
        "VSTestVerbosity"
    ];

    public static TestBuildGraph? Build(CacheContext context, PluginLoggerBase logger, CancellationToken cancellationToken)
    {
        // A partial graph cannot establish which test projects share dependencies.
        if (context.Graph is not { } graph)
        {
            return null;
        }

        var target = context.RequestedTargets.Single();
        if (!TryCollectEntryPoints(graph, GetTestProperty(target), out var nodes, out var entryPoints)
            || !TryBuildEntryPoints(entryPoints, logger, cancellationToken))
        {
            return null;
        }

        var builtNodes = GraphNodeIndex<ProjectGraphNode>.Create(
            nodes,
            node => node.ProjectInstance.FullPath,
            node => CopyProperties(node.ProjectInstance.GlobalProperties));
        return new TestBuildGraph(target, builtNodes);
    }

    public CacheResult GetResult(BuildRequestData request)
    {
        if (!IsBuiltTestRequest(request))
        {
            return CacheResult.IndicateNonCacheHit(CacheResultType.CacheNotApplicable);
        }

        var proxyTargets = new Dictionary<string, string> { [GetProxyTarget(runnerTarget)] = runnerTarget };
        return CacheResult.IndicateCacheHit(new ProxyTargets(proxyTargets));
    }

    private bool IsBuiltTestRequest(BuildRequestData request)
    {
        if (!request.TargetNames.SequenceEqual([runnerTarget]))
        {
            return false;
        }

        var globalProperties = request.GlobalProperties.ToDictionary(
            property => property.Name,
            property => property.EvaluatedValue,
            StringComparer.OrdinalIgnoreCase);
        return builtNodes.Find(request.ProjectFullPath, globalProperties) is not null;
    }

    /// <summary>
    /// Collects the entry points of every test project in the graph. Returns <see langword="false"/>
    /// when there is nothing to build or when one of the test projects cannot be cached.
    /// </summary>
    private static bool TryCollectEntryPoints(
        ProjectGraph graph,
        string testProperty,
        out List<ProjectGraphNode> nodes,
        out List<ProjectGraphEntryPoint> entryPoints)
    {
        nodes = [];
        entryPoints = [];
        foreach (var node in graph.EntryPointNodes)
        {
            var project = node.ProjectInstance;

            // Both SDK cross-targeting runner targets build every outer entry point,
            // including libraries. IsTestProject may only be set in the inner builds.
            var isOuterBuild = IsOuterBuild(project);
            if (!isOuterBuild && !IsEnabled(project, testProperty))
            {
                continue;
            }

            if (!CanCacheTestBuild(project, isOuterBuild))
            {
                return false;
            }

            entryPoints.AddRange(isOuterBuild ? CreateInnerBuildEntryPoints(project) : [CreateEntryPoint(project)]);
            nodes.Add(node);
        }

        return entryPoints.Count > 0;
    }

    private static bool CanCacheTestBuild(ProjectInstance project, bool isOuterBuild)
    {
        return IsEnabled(project, TestBuildEnabledProperty)
            && IsEnabled(project, CacheEnabledProperty)
            && !IsEnabled(project, NoBuildProperty)
            && !IsEnabled(project, InsideVisualStudioProperty)
            && !IsEnabled(project, DesignTimeBuildProperty)
            && (isOuterBuild || HasValue(project, TargetFrameworkProperty));
    }

    private static bool IsOuterBuild(ProjectInstance project)
        => IsEnabled(project, IsCrossTargetingBuildProperty) && HasValue(project, TargetFrameworksProperty);

    private static ProjectGraphEntryPoint CreateEntryPoint(ProjectInstance project)
        => new(project.FullPath, CreateGlobalProperties(project));

    private static IEnumerable<ProjectGraphEntryPoint> CreateInnerBuildEntryPoints(ProjectInstance project)
    {
        var properties = CreateGlobalProperties(project);
        var frameworks = project.GetPropertyValue(TargetFrameworksProperty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var framework in frameworks)
        {
            var innerProperties = CopyProperties(properties);
            innerProperties[TargetFrameworkProperty] = framework;
            yield return new ProjectGraphEntryPoint(project.FullPath, innerProperties);
        }
    }

    private static Dictionary<string, string> CreateGlobalProperties(ProjectInstance project)
    {
        var properties = CopyProperties(project.GlobalProperties);

        // The build runs without them, so its keys describe what was built. The runner target
        // still sees them in the original request.
        foreach (var name in s_runnerOnlyProperties)
        {
            properties.Remove(name);
        }

        return properties;
    }

    private static bool TryBuildEntryPoints(
        List<ProjectGraphEntryPoint> entryPoints,
        PluginLoggerBase logger,
        CancellationToken cancellationToken)
    {
        using var collection = new ProjectCollection();
        using var manager = new BuildManager();
        var parameters = new BuildParameters(collection)
        {
            MaxNodeCount = Math.Min(4, Environment.ProcessorCount),
            Loggers = [new Reporter(logger)]
        };

        using var registration = cancellationToken.Register(manager.CancelAllSubmissions);
        cancellationToken.ThrowIfCancellationRequested();
        var result = manager.Build(parameters, new GraphBuildRequestData(entryPoints, [BuildTarget]));
        cancellationToken.ThrowIfCancellationRequested();

        if (result.OverallResult == BuildResultCode.Success)
        {
            return true;
        }

        logger.LogError($"{BuildCacheSession.LogPrefix}test project build failed. {result.Exception?.Message}");
        return false;
    }

    private static string GetTestProperty(string target)
        => target == VSTestTarget ? VSTestProperty : TestingPlatformProperty;

    private static string GetProxyTarget(string target)
        => target == VSTestTarget ? VSTestProxyTarget : TestingPlatformProxyTarget;

    private static bool IsEnabled(ProjectInstance project, string property)
        => project.GetPropertyValue(property).Equals("true", StringComparison.OrdinalIgnoreCase);

    private static bool HasValue(ProjectInstance project, string property)
        => project.GetPropertyValue(property).Length > 0;

    private static Dictionary<string, string> CopyProperties(IEnumerable<KeyValuePair<string, string>> properties)
        => new(properties, StringComparer.OrdinalIgnoreCase);

    private sealed class Reporter(PluginLoggerBase log) : ILogger
    {
        public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Normal;

        public string? Parameters { get; set; }

        public void Initialize(IEventSource source)
        {
            source.ErrorRaised += (_, e) => log.LogError(Format(e.File, e.LineNumber, e.ColumnNumber, e.Code, e.Message));
            source.WarningRaised += (_, e) => log.LogWarning(Format(e.File, e.LineNumber, e.ColumnNumber, e.Code, e.Message));
            source.MessageRaised += (_, e) =>
            {
                if (e.Message?.StartsWith(BuildCacheSession.LogPrefix, StringComparison.Ordinal) == true)
                {
                    log.LogMessage(e.Message, e.Importance);
                }
            };
        }

        public void Shutdown()
        {
        }

        private static string Format(string? file, int line, int column, string? code, string? message)
            => $"{file}({line},{column}): {code} {message}";
    }
}
