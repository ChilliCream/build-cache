using ChilliCream.Build.Cache.EndToEnd;
using ChilliCream.Build.Cache.TestSupport;

namespace ChilliCream.Build.Cache.Tool;

public class BuildDaemonTests
{
    [Fact]
    public void Acquire_Should_BypassCycleAndAllowIndependentKeys()
    {
        var coordinator = new BuildCoordinator();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using var a = coordinator.Acquire(first, "a");
        using var b = coordinator.Acquire(second, "b");
        Assert.True(a.IsOwner);
        Assert.True(b.IsOwner);
        using var wait = coordinator.Acquire(first, "b");
        Assert.NotNull(wait.Ready);
        Assert.False(wait.Ready.IsCompleted);
        using var cycle = coordinator.Acquire(second, "a");
        Assert.False(cycle.IsOwner);
        Assert.Null(cycle.Ready);
        b.Dispose();
        Assert.True(wait.Ready.IsCompleted);
        using var retry = coordinator.Acquire(first, "b");
        Assert.True(retry.IsOwner);
    }

    [Fact]
    public async Task Acquire_Should_AllowRetry_When_OwnerDisconnectsWithoutPublishing()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var directory = new TestDirectory();
        var path = directory.Combine("private", "d");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var service = new BuildDaemon();
        var running = service.RunAsync(path, stop.Token);
        try
        {
            var key = new string('a', 64);
            var first = await BuildLease.AcquireAsync(path, Guid.NewGuid(), key, stop.Token);
            using var owner = first.Lease;
            Assert.NotNull(owner);
            var second = Guid.NewGuid();
            var waiting = BuildLease.AcquireAsync(path, second, key, stop.Token);
            while (!service.HasWaiters)
            {
                await Task.Delay(10, stop.Token);
            }

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var cancelled = BuildLease.AcquireAsync(path, Guid.NewGuid(), key, cancellation.Token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            Assert.False(waiting.IsCompleted);

            owner.Dispose();
            Assert.True((await waiting).Retry);
            var next = await BuildLease.AcquireAsync(path, second, key, stop.Token);
            using var replacement = next.Lease;
            Assert.NotNull(replacement);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
    }

    [Fact]
    public async Task Build_Should_CompileOnce_When_TwoWorktreesMissTogether()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var workspace = BuildWorkspace.Create();
        using var linked = new TestDirectory();
        using var directory = new TestDirectory();
        var path = directory.Combine("private", "d");
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var daemon = new BuildDaemon();
        var running = daemon.RunAsync(path, stop.Token);
        try
        {
            workspace.RemoveRepositoryPlugin();
            Assert.Equal(0, workspace.RunTool("install").ExitCode);
            Assert.Equal(0, workspace.RunTool("worktrees", "on").ExitCode);
            workspace.SetEnvironment("ChilliCreamBuildCacheDaemonSocket", path);
            workspace.SetEnvironment("PROBE_GATE", directory.Combine("release"));
            workspace.Write("Directory.Build.targets", """
                <Project>
                  <Target Name="WaitForSecondBuild" BeforeTargets="CoreCompile">
                    <Exec Command="while [ ! -f &quot;$(PROBE_GATE)&quot; ]; do sleep 0.1; done" Timeout="20000" />
                  </Target>
                </Project>
                """);
            GitCommand.Run(workspace.Root, "commit", "--quiet", "-am", "hold first compilation");
            GitCommand.Run(workspace.Root, "worktree", "add", "--quiet", "--detach", linked.Path);
            var builds = Task.WhenAll(
                Task.Run(() => workspace.Build(), stop.Token),
                Task.Run(() => workspace.BuildIn(linked.Path), stop.Token));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!daemon.HasWaiters && !builds.IsCompleted && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, stop.Token);
            }

            directory.Write("release", "");
            var results = await builds;
            Assert.All(results, result => Assert.True(result.ExitCode == 0, result.Output));
            Assert.Contains(results, result => result.Output.Contains("reused concurrent build.", StringComparison.Ordinal));
            Assert.Equal(2, results.Sum(result => result.CompilerRuns));
            Assert.Equal(2, results.Sum(result => result.RequireSummary().Hits));
            Assert.Equal("1", workspace.RunFromArtifactDirectory(linked.Path).Output.Trim());
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        }
    }

    [Fact]
    public void Build_Should_FallBack_When_DaemonIsMissing()
    {
        using var workspace = BuildWorkspace.Create();
        workspace.SetEnvironment("ChilliCreamBuildCacheDaemonSocket", workspace.GetPath("missing.sock"));
        workspace.Build().AssertCounts(hits: 0, misses: 2, stored: 2);
        workspace.WipeOutputs();
        workspace.Build().AssertCounts(hits: 2);
    }
}
