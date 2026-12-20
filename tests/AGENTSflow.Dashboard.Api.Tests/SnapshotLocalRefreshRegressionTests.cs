using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 finding A3: the local snapshot refresh runs outside the cache lock, concurrent
/// non-forced requests share one refresh, and the epoch guard keeps a stale in-flight refresh from overwriting a newer
/// cache generation.
/// </summary>
public sealed class SnapshotLocalRefreshRegressionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task DashboardSnapshotService_ConcurrentNonForcedRequests_ShareOneLocalRefresh()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        var service = CreateService(fx, worktrees);

        var requests = Enumerable.Range(0, 5)
            .Select(_ => Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None)))
            .ToArray();

        await worktrees.FirstListStarted.WaitAsync(TestTimeout);
        Assert.All(requests, r => Assert.False(r.IsCompleted));

        worktrees.OpenGate();
        var snapshots = await Task.WhenAll(requests).WaitAsync(TestTimeout);

        Assert.Equal(1, worktrees.ListCallCount);
        Assert.All(snapshots, s => Assert.Contains(s.Hygiene.Worktrees, w => w.Branch == "feat/generation-1"));
    }

    [Fact]
    public async Task DashboardSnapshotService_CachedRead_IsNotBlockedByInFlightForcedRefresh()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        var service = CreateService(fx, worktrees);

        var seeded = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Contains(seeded.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        worktrees.CloseGate();
        var forced = Task.Run(() => service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None));
        await worktrees.NextListStarted(expectedCallNumber: 2).WaitAsync(TestTimeout);

        // The forced refresh is parked inside git worktree list; a cached read must still be served immediately.
        var cached = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.False(forced.IsCompleted);
        Assert.Contains(cached.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        worktrees.OpenGate();
        var refreshed = await forced.WaitAsync(TestTimeout);
        Assert.Contains(refreshed.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
        Assert.Equal(2, worktrees.ListCallCount);
    }

    [Fact]
    public async Task DashboardSnapshotService_RefreshStartedBeforeInvalidation_DoesNotOverwriteNewerCacheGeneration()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        var service = CreateService(fx, worktrees);

        var staleRefresh = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None));
        await worktrees.FirstListStarted.WaitAsync(TestTimeout);

        // Invalidation bumps the local cache epoch while the first refresh is still collecting data.
        service.ExpireCachesForTesting();

        worktrees.OpenGate();
        var staleResult = await staleRefresh.WaitAsync(TestTimeout);
        Assert.Contains(staleResult.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        // The stale bundle must not have been cached, so the next non-forced read refreshes again.
        var next = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(next.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
        Assert.DoesNotContain(next.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        // The fresh generation is cached normally afterwards.
        var cached = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(cached.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
    }

    private static DashboardSnapshotService CreateService(TempDashboardFixture fx, GatedWorktreeRunner worktreeRunner)
    {
        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db"),
            // Keep the cache warm for the whole test so only explicit invalidation or forcing triggers a refresh.
            LocalCacheTtlSeconds = 600
        };

        var offlineRunner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
            fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(1, string.Empty, "offline"));

        return new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(offlineRunner),
            new WorktreeProvider(worktreeRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(offlineRunner),
            reviewFindingsProvider: new ReviewFindingsProvider(offlineRunner));
    }

    /// <summary>
    /// Serves <c>git worktree list</c> for the WorktreeProvider only, numbering each call as a data generation and
    /// optionally parking calls behind a gate so tests can interleave requests deterministically.
    /// </summary>
    private sealed class GatedWorktreeRunner(string repoPath) : ICommandRunner
    {
        private readonly object _sync = new();
        private readonly Dictionary<int, TaskCompletionSource> _listStarted = [];
        private TaskCompletionSource _gate = CreateOpenGate();
        private int _listCallCount;

        public int ListCallCount => Volatile.Read(ref _listCallCount);

        public Task FirstListStarted => NextListStarted(expectedCallNumber: 1);

        public Task NextListStarted(int expectedCallNumber)
        {
            lock (_sync)
            {
                return GetStartedSignal(expectedCallNumber).Task;
            }
        }

        public void CloseGate()
        {
            lock (_sync)
            {
                _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void OpenGate()
        {
            lock (_sync)
            {
                _gate.TrySetResult();
            }
        }

        public async Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (fileName != "git" || !arguments.Contains("worktree") || !arguments.Contains("list"))
            {
                // Merge-state and branch lookups: no local branches besides main, so the merge check trivially succeeds.
                return new CommandResult(0, string.Empty, string.Empty);
            }

            Task gate;
            int generation;
            lock (_sync)
            {
                generation = ++_listCallCount;
                gate = _gate.Task;
                GetStartedSignal(generation).TrySetResult();
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            var root = repoPath.Replace('\\', '/');
            var porcelain = $"""
                worktree {root}
                HEAD 72a78bd01ae219358776e665444550a1353ea2b2
                branch refs/heads/main

                worktree {root}/artifacts/worktrees/generation-{generation}
                HEAD a12e606311111111111111111111111111111111
                branch refs/heads/feat/generation-{generation}
                """;
            return new CommandResult(0, porcelain, string.Empty);
        }

        private TaskCompletionSource GetStartedSignal(int callNumber)
        {
            if (!_listStarted.TryGetValue(callNumber, out var signal))
            {
                signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _listStarted[callNumber] = signal;
            }

            return signal;
        }

        private static TaskCompletionSource CreateOpenGate()
        {
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            open.TrySetResult();
            return open;
        }
    }

    private sealed class StaticOptionsMonitor(DashboardOptions value) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => value;
        public DashboardOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }
}
