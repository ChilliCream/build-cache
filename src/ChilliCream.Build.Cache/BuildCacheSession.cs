using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChilliCream.Build.Cache.Git;
using ChilliCream.Build.Cache.Hashing;
using ChilliCream.Build.Cache.Keys;
using ChilliCream.Build.Cache.Outputs;
using ChilliCream.Build.Cache.Projects;
using ChilliCream.Build.Cache.Requests;
using ChilliCream.Build.Cache.Results;
using ChilliCream.Build.Cache.Settings;
using ChilliCream.Build.Cache.Storage;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Graph;
using Microsoft.Build.ProjectCache;

namespace ChilliCream.Build.Cache;

/// <summary>
/// The state of one build in which caching is active: the graph, every node's key and the store.
/// </summary>
internal sealed class BuildCacheSession
{
    public const string LogPrefix = "ChilliCream.Build.Cache: ";

    /// <summary>
    /// Outputs never stored: the assembly-reference cache, which records file timestamps (so it
    /// differs between equivalent builds) and which MSBuild rebuilds when missing without
    /// redoing anything else.
    /// </summary>
    /// <remarks>
    /// The package assets cache (<c>*.assets.cache</c>) is stored although MSBuild can rebuild it
    /// too: it is an input of the targets that write <c>deps.json</c> and
    /// <c>runtimeconfig.json</c>, so a rebuilt one makes a build without the cache write those
    /// again and copy them into every referencing project.
    /// </remarks>
    public static readonly IReadOnlyList<string> BuiltInIgnoredOutputPatterns =
    [
        "*.AssemblyReference.cache"
    ];

    /// <summary>
    /// Outputs allowed to differ in Verify mode. The static web assets manifests embed the
    /// <c>Last-Modified</c> time of every asset file, so two builds of the same inputs differ;
    /// the package assets cache is a binary cache whose bytes are not part of the build result.
    /// </summary>
    public static readonly IReadOnlyList<string> BuiltInVerifyIgnoredOutputPatterns =
    [
        "*.staticwebassets.endpoints.json",
        "staticwebassets.build.json",
        "staticwebassets.build.json.cache",
        "staticwebassets.build.endpoints.json",
        "*.dswa.cache.json",
        "*.assets.cache"
    ];

    private readonly GraphNodeIndex<ProjectGraphNode> _nodes;
    private readonly IReadOnlyDictionary<ProjectGraphNode, ProjectSnapshot> _snapshots;
    private readonly IReadOnlyDictionary<ProjectGraphNode, NodeKey> _keys;
    private readonly IReadOnlyDictionary<ProjectGraphNode, string> _missReasons;
    private readonly FileHashCache _hashes;
    private readonly GitFileIndex _files;
    private readonly CacheStore _store;
    private readonly IReadOnlyList<PathPattern> _ignoredOutputs;
    private readonly IReadOnlyList<PathPattern> _verifyIgnoredOutputs;
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly ConcurrentDictionary<ProjectGraphNode, PendingRequest> _pending = new();
    private readonly ConcurrentBag<Task> _publishing = [];
    private readonly ConcurrentQueue<(string Message, MessageImportance Importance)> _deferredMessages = new();
    private readonly ConcurrentBag<VerifyFinding> _verifyFindings = [];
    private readonly SemaphoreSlim _publishGate = new(Math.Max(1, Environment.ProcessorCount / 2));
    private readonly ConcurrentDictionary<ProjectGraphNode, NodeProducts> _products = new();
    private readonly ConcurrentDictionary<ProjectGraphNode, bool> _queried = new();
    private readonly Dictionary<ProjectGraphNode, long> _inputFloors = [];
    private readonly Dictionary<(string Name, string Hash), List<SourceTime>> _inputTimes = [];
    private readonly ConcurrentDictionary<string, bool> _portableBlobs = new(StringComparer.Ordinal);
    private int _servedBeforeReference;

    private BuildCacheSession(
        BuildCacheSettings settings,
        StoreLayout layout,
        GraphNodeIndex<ProjectGraphNode> nodes,
        IReadOnlyDictionary<ProjectGraphNode, ProjectSnapshot> snapshots,
        IReadOnlyDictionary<ProjectGraphNode, NodeKey> keys,
        IReadOnlyDictionary<ProjectGraphNode, string> missReasons,
        FileHashCache hashes,
        GitFileIndex files)
    {
        Settings = settings;
        Layout = layout;
        _nodes = nodes;
        _snapshots = snapshots;
        _keys = keys;
        _missReasons = missReasons;
        _hashes = hashes;
        _files = files;
        _store = new CacheStore(layout, settings.CloneFiles);
        var ignored = BuiltInIgnoredOutputPatterns.Concat(settings.IgnoredOutputPatterns);
        if (keys.Values.Any(key => key.Shared))
        {
            // These SDK scratch files hash physical paths. Let MSBuild regenerate them locally.
            ignored = ignored.Concat(["*.csproj.CoreCompileInputs.cache", "*.genruntimeconfig.cache", "*.assets.cache"]);
        }

        _ignoredOutputs = ignored.Select(pattern => new PathPattern(pattern)).ToArray();
        _verifyIgnoredOutputs = BuiltInVerifyIgnoredOutputPatterns.Concat(settings.VerifyIgnoredOutputPatterns).Select(pattern => new PathPattern(pattern)).ToArray();

        // The times restored outputs are measured against: per node the newest input file, and
        // for all nodes the time of each input file by name and content (the source of files
        // MSBuild copies from the source tree into output folders).
        foreach (var (node, key) in keys)
        {
            long floor = 0;
            foreach (var (path, stamp) in key.InputStamps)
            {
                if (stamp == FileStamp.Missing)
                {
                    continue;
                }

                floor = Math.Max(floor, stamp.ModifiedTicks);
                if (key.Components.Files.TryGetValue(files.ToRelative(path) ?? path, out var hash))
                {
                    var id = (Path.GetFileName(path), hash);
                    if (!_inputTimes.TryGetValue(id, out var times))
                    {
                        _inputTimes[id] = times = [];
                    }

                    var time = new SourceTime(stamp.ModifiedTicks, stamp.ModifiedTicks);
                    if (!times.Contains(time))
                    {
                        times.Add(time);
                    }
                }
            }

            _inputFloors[node] = floor;
        }
    }

    public BuildCacheSettings Settings { get; }

    public StoreLayout Layout { get; }

    public BuildCacheStatistics Statistics { get; } = new();

    /// <summary>
    /// Prepares caching for a graph build: snapshots every node, finds the git work tree and the
    /// store, and computes all keys. Returns <see langword="null"/> (after logging why) when
    /// caching cannot work in this build.
    /// </summary>
    public static BuildCacheSession? Start(
        BuildCacheSettings settings,
        ProjectGraph graph,
        PluginLoggerBase logger,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        // Copy the evaluation results first: graph builds execute targets on these instances.
        var snapshots = graph.ProjectNodes.ToDictionary(node => node, node => ProjectSnapshotFactory.CreateForGraphNode(node.ProjectInstance));

        var entryProject = graph.EntryPointNodes.FirstOrDefault()?.ProjectInstance.FullPath
            ?? graph.ProjectNodes.First().ProjectInstance.FullPath;
        var repository = GitRepository.Discover(Path.GetDirectoryName(entryProject)!);
        if (repository is null)
        {
            logger.LogMessage(LogPrefix + "the build is not inside a git work tree, so no project is cached.", MessageImportance.High);
            return null;
        }

        IReadOnlyList<string> gitFiles;
        try
        {
            gitFiles = repository.ListFiles(cancellationToken);
        }
        catch (GitException exception)
        {
            logger.LogMessage($"{LogPrefix}{exception.Message} No project is cached in this build.", MessageImportance.High);
            return null;
        }

        var layout = new StoreLayout(
            settings.Root ?? StoreLayout.GetDefaultRoot(repository.CommonDirectory),
            repository.WorkTreeRoot,
            settings.LinksRoot);
        var hashes = FileHashCache.Load(layout.HashCacheFile);
        var files = new GitFileIndex(repository.WorkTreeRoot, gitFiles);
        var context = new KeyContext(
            files,
            hashes,
            new PropertyFilter(settings.IgnoredProperties, ReadEnvironment()),
            DescribeToolchain(),
            settings.Salt,
            settings.EnvironmentVariables
                .Order(StringComparer.Ordinal)
                .Select(name => new KeyValuePair<string, string?>(name, Environment.GetEnvironmentVariable(name)))
                .ToArray(),
            InputFileCollector.GetOutputRoots(snapshots.Values),
            repository.GetHeadCommit(cancellationToken));

        var sharedRoot = snapshots.Values.All(project => WorkTreePaths.CanShare(project, files.WorkTreeRoot))
            ? repository.CommonDirectory
            : null;
        if (sharedRoot is null && snapshots.Values.Any(project =>
            project.GetProperty("ChilliCreamBuildCacheShareWorktrees").Equals("true", StringComparison.OrdinalIgnoreCase)
            || project.GetProperty("ChilliCreamBuildCacheShareWorktrees").Equals("relative", StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogMessage(LogPrefix + "using checkout-specific keys. Sharing requires a deterministic C# graph with the expected PathMap on Unix.", MessageImportance.High);
        }

        var keyGraph = new NodeKeyGraph<ProjectGraphNode>(
            snapshots,
            static node => node.ProjectReferences,
            new NodeKeyBuilder(context, recordProperties: settings.Explain, sharedRoot));
        var keys = keyGraph.ComputeAll(Environment.ProcessorCount, cancellationToken);

        var missReasons = CompareWithLastBuild(new NodeStateStore(layout), keys, out var changed, out var added);
        if (settings.Explain)
        {
            foreach (var (node, reason) in missReasons.OrderBy(entry => keys[entry.Key].Components.Label, StringComparer.Ordinal))
            {
                logger.LogMessage($"{LogPrefix}key changed for {keys[node].Components.Label}: {reason}", MessageImportance.High);
            }
        }

        var nodes = GraphNodeIndex<ProjectGraphNode>.Create(
            graph.ProjectNodes,
            static node => node.ProjectInstance.FullPath,
            node => snapshots[node].GlobalProperties);

        logger.LogMessage(
            $"{LogPrefix}mode {settings.Mode}, store {layout.Root}. Keys for {keys.Count} nodes in {stopwatch.ElapsedMilliseconds} ms "
            + $"({changed} changed since the last build, {added} new; {hashes.RehashedFiles} files hashed).",
            MessageImportance.High);

        return new BuildCacheSession(settings, layout, nodes, snapshots, keys, missReasons, hashes, files);
    }

    /// <summary>
    /// Answers a cache query: serves a hit when allowed and possible, otherwise remembers the
    /// request so its result can be stored when the project finishes.
    /// </summary>
    public async Task<CacheResult> GetCacheResultAsync(
        BuildRequestData request, PluginLoggerBase logger, CancellationToken cancellationToken)
    {
        var node = Find(request.ProjectFullPath, ToDictionary(request.GlobalProperties));
        var snapshot = node is null ? null : _snapshots[node];
        if (node is not null)
        {
            _queried[node] = true;
        }

        var classification = RequestClassifier.Classify(
            request.TargetNames.ToArray(),
            snapshot?.DefaultTargets ?? [],
            hasGraphNode: node is not null,
            isOuterBuild: snapshot?.IsOuterBuild ?? false);

        if (classification is not RequestClassification.Cacheable cacheable)
        {
            Statistics.RecordNotCacheable();
            logger.LogMessage(
                $"{LogPrefix}{Path.GetFileName(request.ProjectFullPath)}: not cacheable, {((RequestClassification.NotCacheable)classification).Reason}.",
                MessageImportance.Low);
            return CacheResult.IndicateNonCacheHit(CacheResultType.CacheNotApplicable);
        }

        var key = _keys[node!];
        var requestKey = key.EntryKey;
        var label = key.Components.Label;

        CacheResult? Lookup(out string reason)
        {
            var entry = _store.TryLoadEntry(requestKey);
            var uncovered = entry is null ? [] : cacheable.Targets.Except(entry.Targets, StringComparer.OrdinalIgnoreCase).ToArray();
            var missingBlob = entry is null || uncovered.Length > 0 ? null : _store.FindMissingBlob(entry);
            if (entry is not null && uncovered.Length == 0 && missingBlob is null)
            {
                reason = string.Empty;
                entry = WorkTreePaths.Rebase(entry, _files.WorkTreeRoot, _store);
                var stopwatch = Stopwatch.StartNew();
                var restored = OutputRestorer.Restore(CreateRestoreRequest(node!, snapshot!, entry), _store, _hashes);
                _products[node!] = restored.Products;
                _store.Touch(requestKey);
                Statistics.RecordHit(restored.WrittenBytes, restored.LinkedFiles);
                logger.LogMessage(
                    $"{LogPrefix}{label}: hit; {entry.Outputs.Count} outputs, {restored.WrittenFiles} written ({restored.WrittenBytes} bytes copied, {restored.LinkedFiles} linked), "
                    + $"{restored.RetimedFiles} re-timed{(restored.Restamped ? " (inputs are newer than the stored outputs)" : string.Empty)}, "
                    + $"{restored.DeletedFiles} leftover files deleted, {stopwatch.ElapsedMilliseconds} ms.",
                    MessageImportance.Normal);
                var requested = entry.TargetResults
                    .Where(result => cacheable.Targets.Contains(result.Name, StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                return CacheResult.IndicateCacheHit(TargetResultSerializer.ToPluginResults(requested));
            }

            reason = entry is null
                ? _missReasons.TryGetValue(node!, out var explanation) ? explanation : "no entry for this key"
                : uncovered.Length > 0
                    ? $"the entry has no results for {string.Join(", ", uncovered)}"
                    : $"the stored output {missingBlob} is no longer in the store";
            return null;
        }

        BuildLease? lease = null;
        try
        {
            var reason = $"mode {Settings.Mode} never serves hits";
            if (Settings.CanServeHits && Lookup(out reason) is { } hit)
            {
                return hit;
            }

            if (Settings.Mode == BuildCacheMode.ReadWrite && Settings.DaemonSocket is { } path
                && !OperatingSystem.IsWindows() && Path.IsPathFullyQualified(path))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                while (true)
                {
                    bool retry;
                    try
                    {
                        (lease, retry) = await BuildLease.AcquireAsync(path, _sessionId, requestKey, timeout.Token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ArgumentException
                        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        logger.LogMessage($"{LogPrefix}{label}: daemon unavailable, building locally.", MessageImportance.Normal);
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    // Publication may have happened between our first miss and the grant.
                    if (Lookup(out reason) is { } published)
                    {
                        logger.LogMessage($"{LogPrefix}{label}: reused concurrent build.", MessageImportance.Normal);
                        return published;
                    }

                    if (!retry)
                    {
                        break;
                    }
                }
            }

            LogMiss(logger, label, reason, requestKey);
            Statistics.RecordMiss();
            if (Settings.CanStoreEntries)
            {
                var pending = new PendingRequest(requestKey, cacheable.Targets, lease);
                if (_pending.TryAdd(node!, pending))
                {
                    lease = null; // Ownership passes to the pending request until publication finishes.
                }
            }

            return CacheResult.IndicateNonCacheHit(CacheResultType.CacheMiss);
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <summary>
    /// Stores (or, in Verify mode, compares) the result of a project that was built after a miss.
    /// </summary>
    public void HandleProjectFinished(FileAccessContext context, BuildResult result, PluginLoggerBase logger)
    {
        var node = Find(context.ProjectFullPath, context.GlobalProperties);
        if (node is null || !_pending.TryGetValue(node, out var pending))
        {
            return;
        }

        var snapshot = _snapshots[node];
        var reported = context.Targets.Except(snapshot.InitialTargets, StringComparer.OrdinalIgnoreCase).ToArray();
        if (RequestClassifier.Classify(reported, snapshot.DefaultTargets, hasGraphNode: true, isOuterBuild: false) is not RequestClassification.Cacheable cacheable
            || !cacheable.Targets.SequenceEqual(pending.Targets, StringComparer.OrdinalIgnoreCase)
            || !_pending.TryRemove(new KeyValuePair<ProjectGraphNode, PendingRequest>(node, pending)))
        {
            // A just-in-time request (for example GetTargetFrameworks) for a node whose cacheable
            // request is still running or already finished.
            return;
        }

        var publishing = false;
        try
        {
            var key = _keys[node];
            var label = key.Components.Label;
            if (result.OverallResult != BuildResultCode.Success)
            {
                Statistics.RecordFailed();
                return;
            }

            var changedInput = FindChangedInput(key);
            if (changedInput is not null)
            {
                Statistics.RecordUncacheable();
                logger.LogMessage(
                    $"{LogPrefix}{label}: not stored, the input {_files.ToRelative(changedInput) ?? changedInput} changed during the build.",
                    MessageImportance.High);
                return;
            }

            var targetResults = TargetResultSerializer.Capture(result, pending.Targets);
            if (targetResults is null)
            {
                Statistics.RecordUncacheable();
                logger.LogMessage($"{LogPrefix}{label}: not stored, a requested target has no successful result.", MessageImportance.High);
                return;
            }

            // Projects that reference this one and are served from the cache compare their outputs
            // with what this build just wrote.
            _products[node] = ReadBuiltProducts(snapshot);
            _publishing.Add(Task.Run(() => PublishAsync(node, snapshot, key, pending, targetResults)));
            publishing = true;
        }
        finally
        {
            if (!publishing)
            {
                pending.Lease?.Dispose();
            }
        }
    }

    public void ReleasePendingLeases()
    {
        foreach (var request in _pending.Values)
        {
            request.Lease?.Dispose();
        }
    }

    public void End(PluginLoggerBase logger)
    {
        ReleasePendingLeases();
        Task.WaitAll(_publishing.ToArray());

        foreach (var (node, _) in _pending)
        {
            Statistics.RecordUnfinished();
            logger.LogMessage(
                $"{LogPrefix}{_keys[node].Components.Label}: not stored, MSBuild reported no matching finished request.",
                MessageImportance.High);
        }

        while (_deferredMessages.TryDequeue(out var message))
        {
            logger.LogMessage(message.Message, message.Importance);
        }

        if (Settings.Mode == BuildCacheMode.Verify)
        {
            ReportVerification(logger);
        }

        if (_servedBeforeReference > 0)
        {
            logger.LogMessage(
                $"{LogPrefix}{_servedBeforeReference} references of restored projects had not been queried yet; their restored copies may be copied again by a build without the cache.",
                MessageImportance.Normal);
        }

        if (Settings.CanStoreEntries)
        {
            Evict(logger);
        }

        try
        {
            _hashes.Save(Layout.HashCacheFile);
        }
        catch (IOException exception)
        {
            logger.LogMessage($"{LogPrefix}the file hash cache could not be saved: {exception.Message}", MessageImportance.Normal);
        }

        logger.LogMessage(LogPrefix + Statistics.Describe(), MessageImportance.High);
        if (Settings.LinksRoot is not null)
        {
            logger.LogMessage(
                $"{LogPrefix}local links: {BuildCacheStatistics.FormatBytes(_store.LinkSourceBytes)} copied from blobs, "
                + $"{BuildCacheStatistics.FormatBytes(_store.LinkedBytes)} restored via hard links.",
                MessageImportance.High);
        }
    }

    private void Evict(PluginLoggerBase logger)
    {
        try
        {
            var result = StoreEvictor.Evict(_store, Settings.MaxSizeInMegabytes * 1024 * 1024, DateTime.UtcNow);
            if (result.RemovedEntries > 0 || result.RemovedBlobs > 0)
            {
                logger.LogMessage(
                    $"{LogPrefix}the store was over {Settings.MaxSizeInMegabytes} MB: removed {result.RemovedEntries} least recently used entries "
                    + $"and {result.RemovedBlobs} files ({BuildCacheStatistics.FormatBytes(result.FreedBytes)}); "
                    + $"{BuildCacheStatistics.FormatBytes(result.SizeBytes)} remain.",
                    MessageImportance.High);
            }
        }
        catch (IOException exception)
        {
            logger.LogMessage($"{LogPrefix}eviction failed: {exception.Message}", MessageImportance.Normal);
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogMessage($"{LogPrefix}eviction failed: {exception.Message}", MessageImportance.Normal);
        }
    }

    private async Task PublishAsync(
        ProjectGraphNode node,
        ProjectSnapshot snapshot,
        NodeKey key,
        PendingRequest pending,
        IReadOnlyList<StoredTargetResult> targetResults)
    {
        await _publishGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var label = key.Components.Label;
            switch (OutputCollector.Collect(snapshot, _files, _ignoredOutputs))
            {
                case OutputCollection.Uncacheable uncacheable:
                    Statistics.RecordUncacheable();
                    Defer($"{label}: not stored, {uncacheable.Reason}.", MessageImportance.High);
                    return;

                case OutputCollection.Success success when Settings.Mode == BuildCacheMode.Verify && _store.TryLoadEntry(pending.Key) is { } stored:
                    var (fresh, _) = OutputSnapshot.Create(success.Files, _files, _hashes, store: null);
                    stored = WorkTreePaths.Rebase(stored, _files.WorkTreeRoot, _store);
                    var comparable = stored.TargetResults
                        .Where(result => pending.Targets.Contains(result.Name, StringComparer.OrdinalIgnoreCase))
                        .ToArray();
                    var differences = OutputComparer.Compare(stored with { TargetResults = comparable }, fresh, targetResults, _verifyIgnoredOutputs);
                    Statistics.RecordVerified();
                    if (differences.Count > 0)
                    {
                        _verifyFindings.Add(new VerifyFinding(label, pending.Key, differences));
                    }

                    return;

                case OutputCollection.Success success:
                    var (outputs, added) = OutputSnapshot.Create(success.Files, _files, _hashes, _store);
                    if (key.Shared && WorkTreePaths.FindLocalOutput(outputs, _files.WorkTreeRoot, _store, _portableBlobs) is { } local)
                    {
                        Statistics.RecordUncacheable();
                        Defer($"{label}: not stored, {local} contains a local checkout path.", MessageImportance.High);
                        return;
                    }

                    _products.AddOrUpdate(
                        node,
                        static (_, built) => NodeProducts.None with { Outputs = built },
                        static (_, existing, built) => existing with { Outputs = built },
                        GetOwnOutputs(snapshot, outputs));
                    var entry = Merge(
                        _store.TryLoadEntry(pending.Key) is { } previous
                            ? WorkTreePaths.Rebase(previous, _files.WorkTreeRoot, _store, resultsOnly: true)
                            : null,
                        new CacheEntry(
                            CacheEntry.CurrentSchema,
                            pending.Key,
                            key.Value,
                            label,
                            pending.Targets,
                            DateTime.UtcNow,
                            outputs,
                            targetResults)
                        {
                            WorkTreeRoot = key.Shared ? _files.WorkTreeRoot : null
                        });
                    _store.SaveEntry(entry);
                    Statistics.RecordStored(added);
                    Defer($"{label}: stored {outputs.Count} outputs ({added} new bytes).", MessageImportance.Normal);
                    return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Statistics.RecordUncacheable();
            Defer($"{key.Components.Label}: not stored, {exception.Message}", MessageImportance.High);
        }
        finally
        {
            pending.Lease?.Dispose();
            _publishGate.Release();
        }
    }

    private void ReportVerification(PluginLoggerBase logger)
    {
        var findings = _verifyFindings.OrderBy(finding => finding.Label, StringComparer.Ordinal).ToArray();
        foreach (var finding in findings)
        {
            logger.LogMessage(
                $"{LogPrefix}verify: {finding.Label} differs from its entry: {KeyExplainer.Summarize(finding.Differences, limit: 10)}",
                MessageImportance.High);
        }

        Directory.CreateDirectory(Layout.VerifyDirectory);
        var reportPath = Path.Combine(
            Layout.VerifyDirectory,
            $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Layout.RepositoryId}.json");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(findings, new JsonSerializerOptions { WriteIndented = true }));

        logger.LogMessage(
            $"{LogPrefix}verify: {Statistics.Verified} projects compared with their entries, {findings.Length} differ. Report: {reportPath}",
            MessageImportance.High);
    }

    /// <summary>
    /// Combines a new entry with the existing entry for the same key, keeping the existing
    /// results for targets the new build was not asked for. Both come from the same inputs, so
    /// their outputs are the same.
    /// </summary>
    internal static CacheEntry Merge(CacheEntry? existing, CacheEntry fresh)
    {
        if (existing is null)
        {
            return fresh;
        }

        var results = fresh.TargetResults.ToList();
        results.AddRange(existing.TargetResults.Where(old => !fresh.TargetResults.Any(result => string.Equals(result.Name, old.Name, StringComparison.OrdinalIgnoreCase))));
        return fresh with
        {
            Targets = results.Select(result => result.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            TargetResults = results.OrderBy(result => result.Name, StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    private RestoreRequest CreateRestoreRequest(ProjectGraphNode node, ProjectSnapshot snapshot, CacheEntry entry)
    {
        var floor = _inputFloors.GetValueOrDefault(node);
        var dependencyOutputs = new Dictionary<(string Name, string Hash), List<SourceTime>>();
        var outputReferences = GetOutputReferences(snapshot);
        foreach (var reference in node.ProjectReferences)
        {
            if (_products.TryGetValue(reference, out var products))
            {
                // A compilation reads the reference assembly of a referenced project, but the
                // primary output of one referenced as an analyzer.
                floor = Math.Max(
                    floor,
                    outputReferences.Contains(reference.ProjectInstance.FullPath) ? products.TargetTicks : products.ReferenceTicks);
                foreach (var output in products.Outputs)
                {
                    if (!dependencyOutputs.TryGetValue((output.Name, output.Hash), out var times))
                    {
                        dependencyOutputs[(output.Name, output.Hash)] = times = [];
                    }

                    times.Add(output.Time);
                }
            }
            else if (!_queried.ContainsKey(reference))
            {
                Interlocked.Increment(ref _servedBeforeReference);
            }
        }

        return new RestoreRequest(
            entry,
            _files.WorkTreeRoot,
            snapshot.GetFullPathProperty("OutputPath"),
            snapshot.GetFullPathProperty("IntermediateOutputPath"),
            _ignoredOutputs,
            snapshot.GetProperty("TargetName"),
            ToRelative(snapshot.GetFullPathProperty("TargetPath")),
            ToRelative(snapshot.GetFullPathProperty("TargetRefPath")),
            floor,
            ResolveSourceTime,
            Settings.HardLinks);

        // A copy comes from a referenced project's output or, failing that, from the source tree.
        long ResolveSourceTime(string name, string hash, long storedTicks)
        {
            var resolved = dependencyOutputs.TryGetValue((name, hash), out var outputs)
                ? RestorePlanner.ResolveSourceTime(outputs, storedTicks)
                : 0;
            return resolved != 0 || !_inputTimes.TryGetValue((name, hash), out var inputs)
                ? resolved
                : RestorePlanner.ResolveSourceTime(inputs, storedTicks);
        }
    }

    /// <summary>
    /// Returns the projects a project references for their output file rather than to compile
    /// against (analyzers and the like, which set <c>OutputItemType</c>).
    /// </summary>
    private static HashSet<string> GetOutputReferences(ProjectSnapshot snapshot)
    {
        var references = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot.Items)
        {
            if (string.Equals(item.ItemType, "ProjectReference", StringComparison.OrdinalIgnoreCase)
                && item.Metadata.Any(entry => string.Equals(entry.Key, "OutputItemType", StringComparison.OrdinalIgnoreCase) && entry.Value.Length > 0))
            {
                references.Add(Path.GetFullPath(Path.Combine(snapshot.Directory, ProjectSnapshot.NormalizeSeparators(item.EvaluatedInclude))));
            }
        }

        return references;
    }

    /// <summary>
    /// Reads the times of the outputs a build just wrote that referencing projects depend on.
    /// </summary>
    private static NodeProducts ReadBuiltProducts(ProjectSnapshot snapshot)
    {
        var target = snapshot.GetFullPathProperty("TargetPath") is { } targetPath ? FileStamp.Of(targetPath) : FileStamp.Missing;
        var reference = snapshot.GetFullPathProperty("TargetRefPath") is { } referencePath ? FileStamp.Of(referencePath) : FileStamp.Missing;
        var targetTicks = target == FileStamp.Missing ? 0 : target.ModifiedTicks;
        return NodeProducts.None with
        {
            ReferenceTicks = reference == FileStamp.Missing ? targetTicks : reference.ModifiedTicks,
            TargetTicks = targetTicks
        };
    }

    private List<ProductOutput> GetOwnOutputs(ProjectSnapshot snapshot, IReadOnlyList<OutputFile> outputs)
    {
        var intermediate = ToRelative(snapshot.GetFullPathProperty("IntermediateOutputPath"));
        var prefix = intermediate is null ? null : intermediate.TrimEnd('/') + "/";
        bool IsIntermediate(OutputFile output) => prefix is not null && output.Path.StartsWith(prefix, StringComparison.Ordinal);

        var own = RestorePlanner.FindOwnOutputs(outputs.Select(output => (output, IsIntermediate(output))), snapshot.GetProperty("TargetName"));
        var products = new List<ProductOutput>();
        foreach (var output in outputs)
        {
            if (own.Contains(output.Path) && !IsIntermediate(output))
            {
                products.Add(new ProductOutput(
                    RestorePlanner.GetFileName(output.Path),
                    output.Hash,
                    new SourceTime(output.ModifiedTicks, output.ModifiedTicks)));
            }
        }

        return products;
    }

    private string? ToRelative(string? fullPath)
        => fullPath is null ? null : _files.ToRelative(Path.TrimEndingDirectorySeparator(fullPath));

    private static string? FindChangedInput(NodeKey key)
    {
        foreach (var (path, stamp) in key.InputStamps)
        {
            if (FileStamp.Of(path) != stamp)
            {
                return path;
            }
        }

        return null;
    }

    private void LogMiss(PluginLoggerBase logger, string label, string reason, string requestKey)
        => logger.LogMessage(
            $"{LogPrefix}{label}: miss ({reason}); key {requestKey[..12]}.",
            Settings.Explain ? MessageImportance.High : MessageImportance.Normal);

    private void Defer(string message, MessageImportance importance)
        => _deferredMessages.Enqueue((LogPrefix + message, importance));

    private ProjectGraphNode? Find(string projectFullPath, IReadOnlyDictionary<string, string> globalProperties)
        => _nodes.Find(projectFullPath, globalProperties);

    private static Dictionary<string, string> ToDictionary(IEnumerable<ProjectPropertyInstance> properties)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in properties)
        {
            dictionary[property.Name] = property.EvaluatedValue;
        }

        return dictionary;
    }

    private static Dictionary<ProjectGraphNode, string> CompareWithLastBuild(
        NodeStateStore states,
        IReadOnlyDictionary<ProjectGraphNode, NodeKey> keys,
        out int changed,
        out int added)
    {
        var reasons = new Dictionary<ProjectGraphNode, string>();
        changed = 0;
        added = 0;
        foreach (var (node, key) in keys)
        {
            var previous = states.Load(key.Components.Label);
            if (previous is not null && string.Equals(previous.Key, key.Value, StringComparison.Ordinal))
            {
                continue;
            }

            if (previous is null)
            {
                added++;
                reasons[node] = "first build of this node";
            }
            else
            {
                changed++;
                reasons[node] = KeyExplainer.Summarize(KeyExplainer.Explain(previous.Components, key.Components), limit: 5);
            }

            states.Save(new NodeState(key.Value, key.Components));
        }

        return reasons;
    }

    private static Dictionary<string, string> ReadEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                environment[name] = value;
            }
        }

        return environment;
    }

    private static string DescribeToolchain()
    {
        var plugin = typeof(BuildCacheSession).Assembly.ManifestModule.ModuleVersionId.ToString("N");
        var msbuild = typeof(ProjectInstance).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ProjectInstance).Assembly.GetName().Version?.ToString()
            ?? "unknown";
        return $"plugin {plugin}; msbuild {msbuild}; {RuntimeInformation.RuntimeIdentifier}";
    }

    private sealed record PendingRequest(string Key, IReadOnlyList<string> Targets, BuildLease? Lease);
}
