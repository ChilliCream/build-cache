using ChilliCream.Build.Cache.Settings;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Graph;
using Microsoft.Build.ProjectCache;

namespace ChilliCream.Build.Cache;

/// <summary>
/// The MSBuild project-cache plugin. MSBuild creates one instance per build and calls it for every
/// project request of a graph build.
/// </summary>
/// <remarks>
/// This must stay the only public <see cref="ProjectCachePluginBase"/> in the assembly: MSBuild
/// instantiates the exported plugin type it finds there. Unexpected failures turn caching off
/// for the rest of the build (with a warning) instead of failing it; only invalid settings fail
/// the build.
/// </remarks>
public sealed class BuildCachePlugin : ProjectCachePluginBase
{
    private BuildCacheSession? _session;
    private TestBuildGraph? _tests;

    /// <inheritdoc />
    public override Task BeginBuildAsync(
        CacheContext context,
        PluginLoggerBase logger,
        CancellationToken cancellationToken)
    {
        BuildCacheSettings settings;
        switch (BuildCacheSettingsParser.Parse(context.PluginSettings))
        {
            case SettingsParseResult.Error error:
                // An error logged here fails the build: invalid settings are a configuration mistake.
                logger.LogError(error.ErrorMessage);
                return Task.CompletedTask;

            case SettingsParseResult.Success success:
                settings = success.Settings;
                break;

            default:
                throw new InvalidOperationException("Unknown settings parse result.");
        }

        try
        {
            if (context.RequestedTargets is { Count: 1 }
                && context.RequestedTargets.Single() is "VSTest" or "_MTPBuild")
            {
                _tests = TestBuildGraph.Build(context, logger, cancellationToken);
                return Task.CompletedTask;
            }

            var graph = GetGraph(context, logger);
            if (graph is null)
            {
                logger.LogMessage(
                    BuildCacheSession.LogPrefix + "MSBuild provided no project graph, so no project is cached in this build.",
                    MessageImportance.High);
                return Task.CompletedTask;
            }

            _session = BuildCacheSession.Start(settings, graph, logger, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning($"{BuildCacheSession.LogPrefix}caching is off for this build: {exception}");
            _session = null;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task<CacheResult> GetCacheResultAsync(
        BuildRequestData buildRequest,
        PluginLoggerBase logger,
        CancellationToken cancellationToken)
    {
        if (_tests is not null)
        {
            return _tests.GetResult(buildRequest);
        }

        var session = _session;
        if (session is null)
        {
            return CacheResult.IndicateNonCacheHit(CacheResultType.CacheMiss);
        }

        try
        {
            return await session.GetCacheResultAsync(buildRequest, logger, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Disable(logger, exception);
            return CacheResult.IndicateNonCacheHit(CacheResultType.CacheMiss);
        }
    }

    /// <inheritdoc />
    public override Task HandleProjectFinishedAsync(
        FileAccessContext fileAccessContext,
        BuildResult buildResult,
        PluginLoggerBase logger,
        CancellationToken cancellationToken)
    {
        var session = _session;
        if (session is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            session.HandleProjectFinished(fileAccessContext, buildResult, logger);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Disable(logger, exception);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task EndBuildAsync(PluginLoggerBase logger, CancellationToken cancellationToken)
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            session.End(logger);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning($"{BuildCacheSession.LogPrefix}the build cache could not finish: {exception}");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns the build's project graph. MSBuild sometimes starts the plugin without it and
    /// passes only the first project it looked up as an entry point (dotnet/msbuild#15310); the
    /// graph is then built from those entry points, so at least that part of the build is cached.
    /// </summary>
    private static ProjectGraph? GetGraph(CacheContext context, PluginLoggerBase logger)
    {
        if (context.Graph is not null)
        {
            return context.Graph;
        }

        if (context.GraphEntryPoints is not { Count: > 0 } entryPoints)
        {
            return null;
        }

        logger.LogMessage(
            $"{BuildCacheSession.LogPrefix}MSBuild provided no project graph (dotnet/msbuild#15310); building it from "
            + string.Join(", ", entryPoints.Select(entryPoint => Path.GetFileName(entryPoint.ProjectFile))) + ".",
            MessageImportance.High);
        return new ProjectGraph(entryPoints);
    }

    private void Disable(PluginLoggerBase logger, Exception exception)
    {
        if (Interlocked.Exchange(ref _session, null) is { } session)
        {
            session.ReleasePendingLeases();
            logger.LogWarning($"{BuildCacheSession.LogPrefix}caching is off for the rest of this build: {exception}");
        }
    }
}
