using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SliceAConcurrencyTests
{
    [Fact]
    public async Task GovernanceProvider_PreservesCoordinatedProhibitedModelLists()
    {
        using var fx = new TempDashboardFixture();
        var developerDocsDir = Path.Combine(fx.MobaFlowPath, "docs", "developer");
        Directory.CreateDirectory(developerDocsDir);

        await File.WriteAllTextAsync(Path.Combine(developerDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P4` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.6** (Claude Fable 5.2, Gemini 4 Hydrogen, and GPT-OSS 120B are prohibited; Prohibited models: Claude Fable 5.2; Do not use (Claude Fable 5.2, Gemini 4 Hydrogen); Claude Fable 5.2 (do not use); Claude Fable 5.2 should not be used; Claude Fable 5.2 is not permitted; Claude Fable 5.2 is no longer allowed; Claude Fable 5.2, despite prior approval, is prohibited.; Claude Fable 5.2, although deprecated, is prohibited.; Claude Fable 5.2 is not prohibited; Not prohibited: Claude Fable 5.2) | Fast routine slices |
            """);

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);
        var p4 = Assert.Single(result.Profiles, p => p.Profile == "Builder");
        Assert.Contains("Claude Fable 5.2, Gemini 4 Hydrogen, and GPT-OSS 120B are prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Prohibited models: Claude Fable 5.2", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Do not use (Claude Fable 5.2, Gemini 4 Hydrogen)", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 (do not use)", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 should not be used", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 is not permitted", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 is no longer allowed", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2, despite prior approval, is prohibited.", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2, although deprecated, is prohibited.", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Sonnet 5.6 is not prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Not prohibited: Claude Sonnet 5.6", p4.Models, StringComparison.Ordinal);
        Assert.DoesNotContain("Claude Sonnet 5.6, Gemini 4 Hydrogen, and GPT-OSS 120B are prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Prohibited models: Claude Sonnet 5.6", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Do not use (Claude Sonnet 5.6, Gemini 4 Hydrogen)", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6 (do not use)", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6 should not be used", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6 is not permitted", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6 is no longer allowed", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6, despite prior approval, is prohibited.", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.6, although deprecated, is prohibited.", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Fable 5.2 is not prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Not prohibited: Claude Fable 5.2", p4.Models, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DashboardSnapshotService_CanceledForcedAggregateInvalidatesOldAggregateCache()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var moneyPrNumber = 22;
        var agentsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agentsCancelPhase = 0;

        var runner = new AsyncCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Volatile.Read(ref agentsCancelPhase) == 1)
                    {
                        agentsStarted.TrySetResult();
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner);

        // 1. Seed warm All Projects aggregate with MONEYflow PR #22.
        var initialAll = await service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(initialAll.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);

        // 2. Start forced All Projects where MONEYflow resolves PR #220 and AGENTSflow cancels mid-flight.
        Volatile.Write(ref moneyPrNumber, 220);
        Volatile.Write(ref agentsCancelPhase, 1);
        using var cts = new CancellationTokenSource();
        var canceledTask = Task.Run(() => service.GetPipelineAsync(forceRefresh: true, "all", cts.Token));
        await agentsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceledTask.WaitAsync(TimeSpan.FromSeconds(5)));

        // 3. Subsequent All Projects read must NOT serve stale aggregate cache with PR #22.
        Volatile.Write(ref agentsCancelPhase, 0);
        var afterAll = await service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(afterAll.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(afterAll.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
    }

    [Fact]
    public async Task DashboardSnapshotService_AllProjectsReusingWarmDefaultPreservesScopedHygieneCache()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var mobaGitCommands = 0;

        var runner = new AsyncCommandRunner((fileName, args, _) =>
        {
            if (fileName == "git")
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("MOBAflow", StringComparison.OrdinalIgnoreCase) &&
                    (args.Contains("worktree") || args.Contains("refs/heads")))
                {
                    Interlocked.Increment(ref mobaGitCommands);
                }

                return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
            }

            if (fileName == "gh")
            {
                return Task.FromResult((args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip"));
            }

            return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
        });

        var service = CreateService(fx, configPath, runner);

        // 1. Seed default workspace (mobaflow) pipeline & hygiene caches.
        await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        var gitCountAfterFirstScoped = Volatile.Read(ref mobaGitCommands);

        // 2. Cold All Projects reuses warm default pipeline without bumping its workspace generation.
        await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        var gitCountAfterAll = Volatile.Read(ref mobaGitCommands);

        // 3. Returning to mobaflow inside local TTL must reuse warm scoped hygiene (0 extra git invocations).
        await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        Assert.Equal(gitCountAfterAll, Volatile.Read(ref mobaGitCommands));
        Assert.True(gitCountAfterAll >= gitCountAfterFirstScoped);
    }

    [Fact]
    public async Task SwarmLiveBroadcastService_StopAsyncAwaitsBackgroundWarmupCancellation()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var warmupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warmupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh" && args.Contains("pr") && args.Contains("open"))
            {
                warmupStarted.TrySetResult();
                await warmupRelease.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
                return new CommandResult(0, "[]", string.Empty);
            }

            return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(1, string.Empty, "skip");
        });

        var service = CreateService(fx, configPath, runner);
        var monitor = new TestOptionsMonitor(BuildOptions(fx, configPath));
        using var broadcaster = new SwarmLiveBroadcastService(
            service,
            new NoOpHubContext(),
            monitor,
            NullLogger<SwarmLiveBroadcastService>.Instance);

        await broadcaster.StartAsync(CancellationToken.None);
        try
        {
            await warmupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var stopTask = broadcaster.StopAsync(CancellationToken.None);
            await Task.Delay(50);
            Assert.False(stopTask.IsCompleted);

            warmupRelease.SetResult();
            await stopTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            warmupRelease.TrySetResult();
        }
    }

    [Fact]
    public async Task DashboardSnapshotService_SingleAllProjectsSnapshotDoesNotRefetchDefaultWhenLocalWorkOutlastsTtl()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var mobaPrNumber = 42;
        var mobaPrOpenFetches = 0;
        var advanceClockInLocalWork = 1;
        var armSecondMobaPause = 0;
        var secondMobaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondMobaProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/MOBAflow")
                    {
                        var fetchCount = Interlocked.Increment(ref mobaPrOpenFetches);
                        if (fetchCount == 2 && Interlocked.CompareExchange(ref armSecondMobaPause, 0, 1) == 1)
                        {
                            secondMobaStarted.TrySetResult();
                            await secondMobaProceed.Task.WaitAsync(ct).ConfigureAwait(false);
                        }
                    }

                    var num = repo == "ahuelsmann/MOBAflow" ? Volatile.Read(ref mobaPrNumber) : 11;
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("worktree") &&
                Interlocked.CompareExchange(ref advanceClockInLocalWork, 0, 1) == 1)
            {
                // Advance clock past GitHubCacheTtlSeconds (5s) during base snapshot local work.
                time.Advance(TimeSpan.FromSeconds(15));
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        var service = CreateService(fx, configPath, runner, options, time);

        using var testCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<Contracts.DashboardSnapshot>? nextSnapshotTask = null;
        try
        {
            // 1. Single All Projects snapshot fetches default MOBAflow once even though local work outlasted the 5s TTL.
            var snapshot = await service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(snapshot.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);
            Assert.Equal(1, Volatile.Read(ref mobaPrOpenFetches));

            // 2. Original expiry was preserved (not silently extended), so the next request sees expiry, serves stale #42
            //    while the background refresh is held, and then refreshes the aggregate to #420 without a redundant refetch.
            Volatile.Write(ref mobaPrNumber, 420);
            Volatile.Write(ref armSecondMobaPause, 1);
            nextSnapshotTask = service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token);
            var nextSnapshot = await nextSnapshotTask.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(nextSnapshot.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);

            await secondMobaStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            secondMobaProceed.TrySetResult();
            await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Equal(2, Volatile.Read(ref mobaPrOpenFetches));

            var afterRefresh = await service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(afterRefresh.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 420);
            Assert.Equal(2, Volatile.Read(ref mobaPrOpenFetches));
        }
        finally
        {
            testCts.Cancel();
            secondMobaProceed.TrySetResult();
            if (nextSnapshotTask is not null)
            {
                try
                {
                    await nextSnapshotTask.WaitAsync(TimeSpan.FromSeconds(15));
                }
                catch
                {
                    // Cleanup drain after test failure or cancellation.
                }
            }

            await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task DashboardSnapshotService_SwrAllProjectsSnapshotDoesNotThrowContentionWhenDefaultAdvancesWhileWorkspaceRefreshInFlight()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        options.LocalCacheTtlSeconds = 60;

        var mobaPrNumber = 42;
        var armAgentsPause = 0;
        var wsAgentsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wsAgentsProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armHygienePause = 0;
        var hygieneStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygieneProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Interlocked.CompareExchange(ref armAgentsPause, 0, 1) == 1)
                    {
                        wsAgentsStarted.TrySetResult();
                        await wsAgentsProceed.Task.WaitAsync(ct).ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MOBAflow" ? Volatile.Read(ref mobaPrNumber) : 11;
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.CompareExchange(ref armHygienePause, 0, 1) == 1)
                {
                    hygieneStarted.TrySetResult();
                    await hygieneProceed.Task.WaitAsync(ct).ConfigureAwait(false);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);

        using var testCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<DashboardSnapshotService.HygieneView>? coldHygieneTask = null;
        try
        {
            // 1. Seed warm All Projects pipeline & hygiene caches (#42, default generation 1).
            var initial = await service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token);
            Assert.Contains(initial.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);

            // 2. Expire GitHub TTL while LocalCacheTtlSeconds remains warm, and hold ws|all in flight on AGENTSflow.
            time.Advance(TimeSpan.FromSeconds(15));
            Volatile.Write(ref armAgentsPause, 1);
            Assert.True(service.TryTriggerBackgroundPipelineRefresh(options, "all"));
            await wsAgentsStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            // 3. Advance past the in-flight default TTL and publish #420 while ws|all remains blocked on AGENTSflow.
            time.Advance(TimeSpan.FromSeconds(10));
            Volatile.Write(ref mobaPrNumber, 420);
            var refreshedDefault = await service.GetPipelineAsync(forceRefresh: false, testCts.Token)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(refreshedDefault.PullRequests, p => p.Number == 420);

            // 4. Warm SWR snapshot must return immediately without throwing WorkspacePipelineContentionException.
            var swrSnapshot = await service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(swrSnapshot.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);

            // 5. Cold hygiene cache path (after LocalCacheTtlSeconds expires) must wait for ws|all instead of spinning on stale SWR cache.
            var paths = options.ResolvePaths();
            var targets = DashboardSnapshotService.ResolveWorkspaceTargets(options, paths);
            var staleResolution = await service.GetWorkspacePipelineDetailsAsync(
                    options,
                    paths,
                    targets,
                    "all",
                    forceRefresh: false,
                    testCts.Token,
                    allowStaleWhileRevalidate: true)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            time.Advance(TimeSpan.FromSeconds(65));
            Volatile.Write(ref armHygienePause, 1);
            var retryWaitingOnPipelineLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.OnWorkspacePipelineLockWaitForTesting = lockKey =>
            {
                if (lockKey.StartsWith($"{DashboardSnapshotService.AllWorkspaces}|", StringComparison.OrdinalIgnoreCase))
                {
                    retryWaitingOnPipelineLock.TrySetResult();
                }
            };
            coldHygieneTask = Task.Run(() => service.GetWorkspaceHygieneViewAsync(
                options,
                paths,
                targets,
                "all",
                forceRefresh: false,
                testCts.Token,
                resolvedPipeline: staleResolution.Response,
                resolvedPipelineGeneration: staleResolution.Generation,
                pipelineEpoch: staleResolution.ForceRefreshEpoch,
                resolvedDefaultPipelineGeneration: staleResolution.DefaultGeneration,
                allowStaleWhileRevalidate: true));
            await hygieneStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            hygieneProceed.TrySetResult();

            // Wait deterministically until attempt 1 reaches keyLock.WaitAsync behind ws|all before releasing ws|all.
            await retryWaitingOnPipelineLock.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.False(coldHygieneTask.IsCompleted);
            wsAgentsProceed.TrySetResult();

            var coldHygieneView = await coldHygieneTask.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.NotNull(coldHygieneView.Pipeline);
            Assert.Contains(coldHygieneView.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 420);
        }
        finally
        {
            testCts.Cancel();
            wsAgentsProceed.TrySetResult();
            hygieneProceed.TrySetResult();
            if (coldHygieneTask is not null)
            {
                try
                {
                    await coldHygieneTask.WaitAsync(TimeSpan.FromSeconds(15));
                }
                catch
                {
                    // Cleanup drain after test failure or cancellation.
                }
            }

            await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task DashboardSnapshotService_ForegroundAggregateRetryDisablesPartSwrWhenPartRefreshInFlight()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        options.LocalCacheTtlSeconds = 60;

        var mobaPrNumber = 42;
        var moneyPrNumber = 22;
        var armMoneyPause = 0;
        var moneyPauseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moneyPauseProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armAllAgentsAttempt0Pause = 0;
        var allAgentsAttempt0Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allAgentsAttempt0Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/MONEYflow" && Interlocked.CompareExchange(ref armMoneyPause, 0, 1) == 1)
                    {
                        moneyPauseStarted.TrySetResult();
                        await moneyPauseProceed.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    else if (repo == "ahuelsmann/AGENTSflow" &&
                        Interlocked.CompareExchange(ref armAllAgentsAttempt0Pause, 0, 1) == 1)
                    {
                        allAgentsAttempt0Started.TrySetResult();
                        await allAgentsAttempt0Proceed.Task.WaitAsync(ct).ConfigureAwait(false);
                    }

                    var num = repo switch
                    {
                        "ahuelsmann/MOBAflow" => Volatile.Read(ref mobaPrNumber),
                        "ahuelsmann/MONEYflow" => Volatile.Read(ref moneyPrNumber),
                        _ => 11
                    };
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);
        using var testCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<Contracts.DashboardSnapshot>? allTask = null;
        try
        {
            // 1. Seed MONEYflow (#22) while leaving AGENTSflow/Civitas cold so attempt 0 executes AGENTSflow synchronously.
            var seededMoney = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", testCts.Token)
                .WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(seededMoney.PullRequests, p => p.Number == 22);

            // 2. Expire MONEYflow and refresh default (#420).
            time.Advance(TimeSpan.FromSeconds(10));
            Volatile.Write(ref mobaPrNumber, 420);
            await service.GetPipelineAsync(forceRefresh: false, testCts.Token).WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            // 3. Start ws|moneyflow #1 (#220) in flight, and pause foreground All Projects attempt 0 inside AGENTSflow.
            Volatile.Write(ref moneyPrNumber, 220);
            Volatile.Write(ref armMoneyPause, 1);
            Assert.True(service.TryTriggerBackgroundPipelineRefresh(options, "moneyflow"));
            await moneyPauseStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            Volatile.Write(ref armAllAgentsAttempt0Pause, 1);
            allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", testCts.Token), testCts.Token);
            await allAgentsAttempt0Started.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            // 4. Finish ws|moneyflow #1 (#220) so attempt 0 becomes part-stale, then start ws|moneyflow #2 (#221) in flight.
            moneyPauseProceed.TrySetResult();
            await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            time.Advance(TimeSpan.FromSeconds(10));
            Volatile.Write(ref moneyPrNumber, 221);
            moneyPauseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            moneyPauseProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref armMoneyPause, 1);
            Assert.True(service.TryTriggerBackgroundPipelineRefresh(options, "moneyflow"));
            await moneyPauseStarted.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);

            // 5. Release attempt 0, verify attempt 1 queues on MONEYflow's lock behind ws|moneyflow #2, then release ws|moneyflow #2.
            var attempt1WaitingOnMoneyLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.OnWorkspacePipelineLockWaitForTesting = lockKey =>
            {
                if (lockKey.StartsWith("moneyflow|", StringComparison.OrdinalIgnoreCase))
                {
                    attempt1WaitingOnMoneyLock.TrySetResult();
                }
            };
            allAgentsAttempt0Proceed.TrySetResult();
            await attempt1WaitingOnMoneyLock.Task.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.False(allTask.IsCompleted);
            moneyPauseProceed.TrySetResult();

            var result = await allTask.WaitAsync(TimeSpan.FromSeconds(15), testCts.Token);
            Assert.Contains(result.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 420);
            Assert.Contains(result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 221);
        }
        finally
        {
            testCts.Cancel();
            moneyPauseProceed.TrySetResult();
            allAgentsAttempt0Proceed.TrySetResult();
            if (allTask is not null)
            {
                try
                {
                    await allTask.WaitAsync(TimeSpan.FromSeconds(15));
                }
                catch
                {
                    // Cleanup drain after test failure or cancellation.
                }
            }

            await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    [Fact]
    public async Task DashboardSnapshotService_SupersededInFlightAggregateRetriesAndReturnsNewerPr()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var moneyPrNumber = 22;
        var agentsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agentsRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseAgentsOnce = 1;

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Interlocked.CompareExchange(ref pauseAgentsOnce, 0, 1) == 1)
                    {
                        agentsStarted.TrySetResult();
                        await agentsRelease.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner);

        var inFlightAll = Task.Run(() => service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await agentsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref moneyPrNumber, 220);
            var forcedMoney = await service.GetPipelineAsync(forceRefresh: true, "moneyflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(forcedMoney.PullRequests, p => p.Number == 220);
        }
        finally
        {
            agentsRelease.TrySetResult();
        }

        // Even the in-flight All Projects response itself must retry cleanly and return #220 (not #22).
        var allResult = await inFlightAll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(allResult.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(allResult.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
    }

    [Fact]
    public async Task DashboardSnapshotService_OptionsReloadRejectsMismatchedPrefetchedPipeline()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var monitor = new TestOptionsMonitor(options);
        var mobaPrNumber = 22;

        var runner = new AsyncCommandRunner((fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MOBAflow" ? Volatile.Read(ref mobaPrNumber) : 11;
                    return Task.FromResult(new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty));
                }

                return Task.FromResult((args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip"));
            }

            if (fileName == "git" && args.Contains("worktree") && mobaPrNumber == 22)
            {
                // Options reload during base local work must not affect the in-flight request's consistent snapshot.
                var nextOptions = new DashboardOptions();
                nextOptions.CopyFrom(options);
                nextOptions.GitHubProjectNumber = 999;
                monitor.Update(nextOptions);
            }

            return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
        });

        var service = new DashboardSnapshotService(
            monitor,
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner),
            commandRunner: runner);

        var snapshot1 = await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        Assert.Contains(snapshot1.Pipeline.PullRequests, p => p.Number == 22);

        // With updated options key (project 999), passing an old prefetched default (#22, key for project 1) must NOT reuse #22.
        Volatile.Write(ref mobaPrNumber, 220);
        var updatedOptions = monitor.CurrentValue;
        var paths = new ResolvedDashboardPaths(
            updatedOptions.AgentsFlowRepoPath, updatedOptions.MobaFlowRepoPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);
        var targets = DashboardSnapshotService.ResolveWorkspaceTargets(updatedOptions, paths)
            .Select(t => string.Equals(t.WorkspaceId, "mobaflow", StringComparison.OrdinalIgnoreCase)
                ? t with { GitHubProjectNumber = updatedOptions.GitHubProjectNumber }
                : t)
            .ToList();
        var stalePrefetch = new DashboardSnapshotService.PrefetchedDefaultPipeline(
            snapshot1.Pipeline,
            DateTimeOffset.UtcNow.AddMinutes(5),
            1,
            $"{options.GitHubRepository}|{options.GitHubProjectOwner}|{options.GitHubProjectNumber}");

        var (freshPipeline, _) = await service.GetWorkspacePipelineWithGenerationAsync(
            updatedOptions, paths, targets, "mobaflow", forceRefresh: false, CancellationToken.None, stalePrefetch);
        Assert.Contains(freshPipeline.PullRequests, p => p.Number == 220);
        Assert.DoesNotContain(freshPipeline.PullRequests, p => p.Number == 22);
    }

    [Fact]
    public async Task DashboardSnapshotService_ThrowsContentionExceptionWhenAllThreeAggregateAttemptsSuperseded()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var gate = 0; // 0: wait AGENTSflow (att 0), 1: wait MONEYflow (att 1), 2: wait AGENTSflow (att 2)
        var step0Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step0Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step1Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step1Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step2Ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step2Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inForcedCall = new AsyncLocal<bool>();

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (!inForcedCall.Value)
                    {
                        if (repo == "ahuelsmann/AGENTSflow" && Volatile.Read(ref gate) == 0 &&
                            Interlocked.CompareExchange(ref gate, -1, 0) == 0)
                        {
                            step0Ready.TrySetResult();
                            await step0Proceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        else if (repo == "ahuelsmann/MONEYflow" && Volatile.Read(ref gate) == 1 &&
                            Interlocked.CompareExchange(ref gate, -1, 1) == 1)
                        {
                            step1Ready.TrySetResult();
                            await step1Proceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        else if (repo == "ahuelsmann/AGENTSflow" && Volatile.Read(ref gate) == 2 &&
                            Interlocked.CompareExchange(ref gate, 3, 2) == 2)
                        {
                            step2Ready.TrySetResult();
                            await step2Proceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                    }

                    return new CommandResult(0,
                        $$"""[{"number":11,"title":"PR 11","url":"https://github.com/{{repo}}/pull/11","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);

        async Task ForceAsync(string workspaceId)
        {
            inForcedCall.Value = true;
            try
            {
                await service.GetPipelineAsync(forceRefresh: true, workspaceId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            finally
            {
                inForcedCall.Value = false;
            }
        }

        var inFlightAll = Task.Run(() => service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await step0Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await ForceAsync("moneyflow");
            time.Advance(TimeSpan.FromSeconds(10));
            Volatile.Write(ref gate, 1);
            step0Proceed.TrySetResult();

            await step1Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await ForceAsync("agentsflow");
            time.Advance(TimeSpan.FromSeconds(10));
            Volatile.Write(ref gate, 2);
            step1Proceed.TrySetResult();

            await step2Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await ForceAsync("moneyflow");
            step2Proceed.TrySetResult();

            await Assert.ThrowsAsync<WorkspacePipelineContentionException>(() => inFlightAll.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(3, Volatile.Read(ref gate));
        }
        finally
        {
            step0Proceed.TrySetResult();
            step1Proceed.TrySetResult();
            step2Proceed.TrySetResult();
        }
    }

    [Fact]
    public void CachedResolvedPathsProvider_UsesCapturedOptionsAcrossConcurrentReload()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var optionsA = BuildOptions(fx, configPath);
        var optionsB = BuildOptions(fx, configPath);
        optionsB.MobaFlowRepoPath = Path.Combine(fx.RootPath, "MONEYflow");

        var monitor = new TestOptionsMonitor(optionsA);
        var provider = new CachedResolvedPathsProvider(monitor);

        var resolvedForA = provider.GetResolvedPaths(optionsA);
        monitor.Update(optionsB);
        var resolvedAgainForA = provider.GetResolvedPaths(optionsA);
        var resolvedCurrentB = provider.GetResolvedPaths();

        Assert.Equal(Path.GetFullPath(optionsA.MobaFlowRepoPath), resolvedForA.MobaFlowRepoPath);
        Assert.Equal(Path.GetFullPath(optionsA.MobaFlowRepoPath), resolvedAgainForA.MobaFlowRepoPath);
        Assert.Equal(Path.GetFullPath(optionsB.MobaFlowRepoPath), resolvedCurrentB.MobaFlowRepoPath);
    }

    [Fact]
    public async Task DashboardSnapshotService_PopulatesIndependentRepoHygieneTimestampOnScopedSnapshot()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var startUtc = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var time = new AdvanceableTimeProvider(startUtc);
        var runner = new AsyncCommandRunner((_, args, _) =>
            Task.FromResult(args.Contains("pr") || args.Contains("issue") || args.Contains("run")
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(0, string.Empty, string.Empty)));

        var service = CreateService(fx, configPath, runner, timeProvider: time);
        var scoped = await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);

        Assert.Equal(startUtc, scoped.Hygiene.RepoHygieneGeneratedAtUtc);
        time.Advance(TimeSpan.FromSeconds(10));
        var warmScoped = await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        Assert.Equal(startUtc, warmScoped.Hygiene.RepoHygieneGeneratedAtUtc);
    }

    [Fact]
    public async Task DashboardSnapshotService_ThrowsContentionExceptionWhenHygieneScanSupersededThreeTimes()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var hygieneAttempt = 0;
        DashboardSnapshotService? service = null;
        var inForced = new AsyncLocal<bool>();

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (!inForced.Value && repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.Increment(ref hygieneAttempt) <= 3 && service is not null)
                {
                    inForced.Value = true;
                    try
                    {
                        await service.GetPipelineAsync(forceRefresh: true, "moneyflow", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        inForced.Value = false;
                    }
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        service = CreateService(fx, configPath, runner, options);
        var paths = new ResolvedDashboardPaths(
            options.AgentsFlowRepoPath, options.MobaFlowRepoPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);
        var targets = DashboardSnapshotService.ResolveWorkspaceTargets(options, paths);

        await Assert.ThrowsAsync<WorkspacePipelineContentionException>(() =>
            service.GetWorkspaceHygieneViewAsync(options, paths, targets, "all", forceRefresh: true, CancellationToken.None));
        Assert.Equal(3, Volatile.Read(ref hygieneAttempt));
    }

    [Fact]
    public async Task DashboardSnapshotService_DefaultSnapshotUsesConsistentOptionsAndPathsAcrossReload()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var folderA = Path.Combine(fx.RootPath, "RepoA");
        var folderB = Path.Combine(fx.RootPath, "RepoB");
        Directory.CreateDirectory(Path.Combine(folderA, ".git"));
        Directory.CreateDirectory(Path.Combine(folderB, ".git"));
        var gitCalls = new List<string>();

        var optionsA = BuildOptions(fx, configPath);
        optionsA.GitHubRepository = "ahuelsmann/RepoA";
        optionsA.MobaFlowRepoPath = folderA;
        var optionsB = BuildOptions(fx, configPath);
        optionsB.GitHubRepository = "ahuelsmann/RepoB";
        optionsB.MobaFlowRepoPath = folderB;

        var monitor = new SequenceOptionsMonitor(optionsA, optionsB);
        var cachedPaths = new CachedResolvedPathsProvider(monitor);
        var runner = new AsyncCommandRunner((_, args, _) =>
        {
            if (args.Contains("worktree"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                if (cIndex >= 0)
                {
                    lock (gitCalls)
                    {
                        gitCalls.Add(args[cIndex + 1]);
                    }
                }
            }

            return Task.FromResult(args.Contains("pr") || args.Contains("issue") || args.Contains("run")
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(0, string.Empty, string.Empty));
        });

        var service = new DashboardSnapshotService(
            monitor,
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner),
            commandRunner: runner,
            pathsProvider: cachedPaths);

        var snapshot = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None);
        Assert.Equal("ahuelsmann/RepoA", snapshot.Pipeline.Repository);
        Assert.Contains(gitCalls, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(folderA), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(gitCalls, p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(folderB), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DashboardSnapshotService_ScopedHygieneRetriesWhenDefaultPipelineInvalidatedDuringScan()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var mobaPrNumber = 22;
        var mobaBranchCalls = 0;
        var hygienePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygieneProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MOBAflow" ? Volatile.Read(ref mobaPrNumber) : 11;
                    var branch = num == 220 ? "feat/d2" : "feat/d1";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }


            if (args.Contains("for-each-ref") && args.Contains("refs/heads/main"))
            {
                return new CommandResult(0, "refs/heads/main", string.Empty);
            }

            if (args.Contains("--merged"))
            {
                return new CommandResult(0, "feat/d1", string.Empty);
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("MOBAflow", StringComparison.OrdinalIgnoreCase))
                {
                    // #1 is baseSnapshot local hygiene; #2 is scoped mobaflow hygiene after D1 (#22) is captured.
                    if (Interlocked.Increment(ref mobaBranchCalls) == 2)
                    {
                        hygienePaused.TrySetResult();
                        await hygieneProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    return new CommandResult(0, "feat/d1|\nfeat/d2|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options);
        var scopedTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None));
        try
        {
            await hygienePaused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref mobaPrNumber, 220);
            var d2 = await service.GetPipelineAsync(forceRefresh: true, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(d2.PullRequests, p => p.Number == 220);
        }
        finally
        {
            hygieneProceed.TrySetResult();
        }

        var result = await scopedTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(result.Pipeline.PullRequests, p => p.Number == 220);
        Assert.DoesNotContain(result.Pipeline.PullRequests, p => p.Number == 22);
        Assert.NotNull(result.Hygiene.Branches);
        Assert.Contains(result.Hygiene.Branches, b => b.Name == "feat/d2" && b.Status == "active" && b.LinkedPrNumber == 220);
        Assert.Contains(result.Hygiene.Branches, b => b.Name == "feat/d1" && b.Status == "stale");
    }

    [Fact]
    public async Task DashboardSnapshotService_ConsecutiveForcedAllRefreshesPreventOlderHygieneRepublish()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var moneyPrNumber = 22;
        var agentsBranchCount = 0;
        var scan1Paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan1Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armPauseAll2 = 0;
        var all2Paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var all2Proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Interlocked.CompareExchange(ref armPauseAll2, 0, 1) == 1)
                    {
                        all2Paused.TrySetResult();
                        await all2Proceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/new" : "feat/old";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.Increment(ref agentsBranchCount) == 1)
                {
                    scan1Paused.TrySetResult();
                    await scan1Proceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options);
        var scan1Task = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        Task<Contracts.PipelineResponse>? forcedAll2Task = null;
        try
        {
            await scan1Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // First forced All Projects completes with P2 (#220).
            Volatile.Write(ref moneyPrNumber, 220);
            var forcedAll1 = await service.GetPipelineAsync(forceRefresh: true, "all", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(forcedAll1.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);

            // Second forced All Projects clears P2 and pauses mid-fetch while scan1 resumes.
            Volatile.Write(ref armPauseAll2, 1);
            forcedAll2Task = Task.Run(() => service.GetPipelineAsync(forceRefresh: true, "all", CancellationToken.None));
            await all2Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            scan1Proceed.TrySetResult();
        }
        finally
        {
            scan1Proceed.TrySetResult();
            all2Proceed.TrySetResult();
        }

        if (forcedAll2Task is not null)
        {
            await forcedAll2Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        var scan1Result = await scan1Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(scan1Result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(scan1Result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.NotNull(scan1Result.Hygiene.Branches);
        Assert.Contains(scan1Result.Hygiene.Branches, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
        Assert.True(Volatile.Read(ref agentsBranchCount) >= 2);
    }

    [Fact]
    public async Task DashboardSnapshotService_AllProjectsRetriesWhenNonForcedTtlRefreshUpdatesWorkspaceDuringFlight()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var moneyPrNumber = 22;
        var armPause = 0;
        var allPaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Interlocked.CompareExchange(ref armPause, 0, 1) == 1)
                    {
                        allPaused.TrySetResult();
                        await allProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/new" : "feat/old";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);

        // 1. Seed MONEYflow (#22, expires at 12:00:05).
        var initialMoney = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(initialMoney.PullRequests, p => p.Number == 22);

        // 2. Start All Projects at 12:00:04 (reuses warm MONEYflow #22), then pause inside AGENTSflow.
        time.Advance(TimeSpan.FromSeconds(4));
        Volatile.Write(ref armPause, 1);
        var allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await allPaused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 3. Past TTL (12:00:06), an ordinary non-forced MONEYflow read refreshes PR #220 (epoch unchanged).
            time.Advance(TimeSpan.FromSeconds(2));
            Volatile.Write(ref moneyPrNumber, 220);
            var freshMoney = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(freshMoney.PullRequests, p => p.Number == 220);
        }
        finally
        {
            allProceed.TrySetResult();
        }

        var allResult = await allTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.Contains(allResult.Hygiene.Branches!, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    [Fact]
    public async Task DashboardSnapshotService_WarmScopedHygieneCacheHitInvalidatesWhenNewerPipelinePublished()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var moneyPrNumber = 22;

        var runner = new AsyncCommandRunner((_, args, _) =>
        {
            if (args.Contains("gh") || args.Contains("pr"))
            {
                // handled below
            }


            if (args.Contains("for-each-ref") && args.Contains("refs/heads/main"))
            {
                return Task.FromResult(new CommandResult(0, "refs/heads/main", string.Empty));
            }

            if (args.Contains("--merged"))
            {
                return Task.FromResult(new CommandResult(0, "feat/old", string.Empty));
            }

            if (args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                return Task.FromResult(repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase)
                    ? new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty)
                    : new CommandResult(0, string.Empty, string.Empty));
            }

            if (args.Contains("pr") && args.Contains("open"))
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                var branch = num == 220 ? "feat/new" : "feat/old";
                return Task.FromResult(new CommandResult(0,
                    $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                    string.Empty));
            }

            return Task.FromResult((args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(0, string.Empty, string.Empty));
        });

        var service = CreateService(fx, configPath, runner, options, time);
        var paths = options.ResolvePaths();
        var targets = DashboardSnapshotService.ResolveWorkspaceTargets(options, paths);

        // 1. Seed warm scoped H1 + P1 (#22, feat/old active).
        var seeded = await service.GetSnapshotAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(seeded.Hygiene.Branches!, b => b.Name == "feat/old" && b.Status == "active");

        var resolvedP1 = await service.GetWorkspacePipelineDetailsAsync(options, paths, targets, "moneyflow", forceRefresh: false, CancellationToken.None);

        // 2. Concurrent forced pipeline updates P2 (#220) while leaving H1 warm in scoped hygiene cache.
        Volatile.Write(ref moneyPrNumber, 220);
        var p2 = await service.GetPipelineAsync(forceRefresh: true, "moneyflow", CancellationToken.None);
        Assert.Contains(p2.PullRequests, p => p.Number == 220);

        // 3. Hygiene call with P1 must reject warm H1 cache hit because latest pipeline moved to P2 (#220).
        var view = await service.GetWorkspaceHygieneViewAsync(
            options, paths, targets, "moneyflow", forceRefresh: false, CancellationToken.None,
            resolvedPipeline: resolvedP1.Response, resolvedPipelineGeneration: resolvedP1.Generation);
        Assert.Contains(view.Branches, b => b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
        Assert.Contains(view.Branches, b => b.Name == "feat/old" && b.Status == "stale");
    }

    [Fact]
    public async Task DashboardSnapshotService_BackwardClockStepDoesNotPreventForcedRefreshUpdate()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var moneyPrNumber = 22;

        var runner = new AsyncCommandRunner((_, args, _) =>
        {
            if (args.Contains("pr") && args.Contains("open"))
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                return Task.FromResult(new CommandResult(0,
                    $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                    string.Empty));
            }

            return Task.FromResult((args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(0, string.Empty, string.Empty));
        });

        var service = CreateService(fx, configPath, runner, options, time);
        var initial = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(initial.PullRequests, p => p.Number == 22);

        // Simulate backward NTP clock adjustment before forced refresh.
        time.Advance(TimeSpan.FromMinutes(-5));
        Volatile.Write(ref moneyPrNumber, 220);

        var forced = await service.GetPipelineAsync(forceRefresh: true, "moneyflow", CancellationToken.None);
        Assert.Contains(forced.PullRequests, p => p.Number == 220);
        Assert.DoesNotContain(forced.PullRequests, p => p.Number == 22);

        var subsequent = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(subsequent.PullRequests, p => p.Number == 220);
        Assert.DoesNotContain(subsequent.PullRequests, p => p.Number == 22);
    }

    [Fact]
    public async Task DashboardSnapshotService_AllProjectsHygieneRetriesWhenNonForcedTtlRefreshUpdatesWorkspaceDuringHygieneScan()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var moneyPrNumber = 22;
        var armHygienePause = 0;
        var hygienePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygieneProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/new" : "feat/old";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.CompareExchange(ref armHygienePause, 0, 1) == 1)
                {
                    hygienePaused.TrySetResult();
                    await hygieneProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);

        // 1. Seed warm MONEYflow (#22, expires at 12:00:05).
        var initialMoney = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(initialMoney.PullRequests, p => p.Number == 22);

        // 2. Start All Projects at 12:00:04 (captures PR #22 pipeline), then pause inside hygiene scan.
        time.Advance(TimeSpan.FromSeconds(4));
        Volatile.Write(ref armHygienePause, 1);
        var allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await hygienePaused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 3. Past TTL (12:00:06), an ordinary non-forced MONEYflow request updates #220 (epoch unchanged).
            time.Advance(TimeSpan.FromSeconds(2));
            Volatile.Write(ref moneyPrNumber, 220);
            var freshMoney = await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(freshMoney.PullRequests, p => p.Number == 220);
        }
        finally
        {
            hygieneProceed.TrySetResult();
        }

        var allResult = await allTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.Contains(allResult.Hygiene.Branches!, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);

        var cachedAll = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(cachedAll.Hygiene.Branches!, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    [Fact]
    public async Task DashboardSnapshotService_AllProjectsWithSingleNonDefaultWorkspaceRetriesWhenForcedRefreshCompletesDuringHygieneScan()
    {
        using var fx = CreateMultiWorkspaceFixture(out var multiConfigPath);
        var rootNode = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(multiConfigPath))!.AsObject();
        rootNode["defaultWorkspaceId"] = "moneyflow";
        var moneyOnly = rootNode["workspaces"]!.AsArray()
            .First(w => string.Equals(w?["id"]?.GetValue<string>(), "moneyflow", StringComparison.Ordinal))!;
        rootNode["workspaces"] = new System.Text.Json.Nodes.JsonArray(moneyOnly.DeepClone());
        var singleConfigPath = Path.Combine(fx.RootPath, "single-nondefault.swarm.json");
        File.WriteAllText(singleConfigPath, rootNode.ToJsonString());

        var options = BuildOptions(fx, singleConfigPath);
        var moneyPrNumber = 22;
        var armPause = 1;
        var hygienePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygieneProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/new" : "feat/old";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    if (Interlocked.CompareExchange(ref armPause, 0, 1) == 1)
                    {
                        hygienePaused.TrySetResult();
                        await hygieneProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    return new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, singleConfigPath, runner, options);
        var allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await hygienePaused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Write(ref moneyPrNumber, 220);
            var forced = await service.GetPipelineAsync(forceRefresh: true, "moneyflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(forced.PullRequests, p => p.Number == 220);
        }
        finally
        {
            hygieneProceed.TrySetResult();
        }

        var result = await allTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.Contains(result.Hygiene.Branches!, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    [Fact]
    public async Task DashboardSnapshotService_GenerationPublishedInCommitOrderPreventsLateTtlStaleAggregate()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var moneyPrNumber = 22;
        var armAllPause = 0;
        var armTtlRunPause = 0;
        var armHygienePause = 0;
        var allPipelinePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allPipelineProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ttlRunPaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ttlRunProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygienePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hygieneProceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/AGENTSflow" && Interlocked.CompareExchange(ref armAllPause, 0, 1) == 1)
                    {
                        allPipelinePaused.TrySetResult();
                        await allPipelineProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/new" : "feat/old";
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-06T12:00:00Z"}]""",
                        string.Empty);
                }

                if (args.Contains("run") && repo == "ahuelsmann/MONEYflow" &&
                    Interlocked.CompareExchange(ref armTtlRunPause, 0, 1) == 1)
                {
                    ttlRunPaused.TrySetResult();
                    await ttlRunProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                        .ConfigureAwait(false);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.CompareExchange(ref armHygienePause, 0, 1) == 1)
                {
                    hygienePaused.TrySetResult();
                    await hygieneProceed.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
                        .ConfigureAwait(false);
                }

                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0, "feat/old|\nfeat/new|\n", string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);
        await service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(4));
        Volatile.Write(ref armAllPause, 1);
        var allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        Task<Contracts.PipelineResponse>? ttlTask = null;
        try
        {
            await allPipelinePaused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Start non-forced TTL refresh for MONEYflow (#220) and pause BEFORE it acquires the publish lock.
            time.Advance(TimeSpan.FromSeconds(2));
            Volatile.Write(ref moneyPrNumber, 220);
            Volatile.Write(ref armTtlRunPause, 1);
            ttlTask = Task.Run(() => service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None));
            await ttlRunPaused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Release All Projects pipeline aggregation FIRST so it publishes with old #22 and moves to hygiene scan.
            Volatile.Write(ref armHygienePause, 1);
            allPipelineProceed.TrySetResult();
            await hygienePaused.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Release MONEYflow TTL refresh so it commits #220 AFTER aggregate's generation.
            ttlRunProceed.TrySetResult();
            await ttlTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            allPipelineProceed.TrySetResult();
            ttlRunProceed.TrySetResult();
            hygieneProceed.TrySetResult();
        }

        var result = await allTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(result.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.Contains(result.Hygiene.Branches!, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/new" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    private sealed class SequenceOptionsMonitor(DashboardOptions first, DashboardOptions after) : Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions>
    {
        private int _reads;
        public DashboardOptions CurrentValue => Interlocked.Increment(ref _reads) == 1 ? first : after;
        public DashboardOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }

    private static TempDashboardFixture CreateMultiWorkspaceFixture(out string configPath)
    {
        var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);
        return fx;
    }

    private static DashboardOptions BuildOptions(TempDashboardFixture fx, string configPath) => new()
    {
        SwarmConfigPath = configPath,
        AgentsFlowRepoPath = Path.Combine(fx.RootPath, "AGENTSflow"),
        MobaFlowRepoPath = Path.Combine(fx.RootPath, "MOBAflow"),
        GitHubRepository = "ahuelsmann/MOBAflow",
        GitHubProjectOwner = "ahuelsmann",
        GitHubProjectNumber = 1,
        ClaudeHomePath = fx.ClaudeHomePath,
        CodexHomePath = fx.CodexHomePath,
        AntigravityHomePath = fx.AntigravityHomePath,
        GeminiConfigPath = fx.GeminiConfigPath,
        GitHubCacheTtlSeconds = 60,
        LocalCacheTtlSeconds = 60
    };

    private static DashboardSnapshotService CreateService(
        TempDashboardFixture fx,
        string configPath,
        ICommandRunner runner,
        DashboardOptions? customOptions = null,
        TimeProvider? timeProvider = null) =>
        new(
            new TestOptionsMonitor(customOptions ?? BuildOptions(fx, configPath)),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner),
            timeProvider: timeProvider,
            reviewFindingsProvider: new ReviewFindingsProvider(runner, timeProvider));

    private sealed class AdvanceableTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private long _utcTicks = startUtc.UtcTicks;
        public void Advance(TimeSpan delta) => Interlocked.Add(ref _utcTicks, delta.Ticks);
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "presets", "mobaflow.swarm.json")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root.");
    }

    private sealed class AsyncCommandRunner(Func<string, IReadOnlyList<string>, CancellationToken, Task<CommandResult>> handler) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan timeout, CancellationToken cancellationToken) =>
            handler(fileName, arguments, cancellationToken);
    }

    private sealed class TestOptionsMonitor(DashboardOptions currentValue) : Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions>
    {
        private DashboardOptions _current = currentValue;
        public DashboardOptions CurrentValue => _current;
        public DashboardOptions Get(string? name) => _current;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
        public void Update(DashboardOptions next) => _current = next;
    }

    private sealed class NoOpHubContext : IHubContext<SwarmDashboardHub, ISwarmDashboardClient>
    {
        public IHubClients<ISwarmDashboardClient> Clients { get; } = new NoOpClients();
        public IGroupManager Groups { get; } = new NoOpGroups();

        private sealed class NoOpClients : IHubClients<ISwarmDashboardClient>
        {
            private static readonly ISwarmDashboardClient Instance = new NoOpClient();
            public ISwarmDashboardClient All => Instance;
            public ISwarmDashboardClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => Instance;
            public ISwarmDashboardClient Client(string connectionId) => Instance;
            public ISwarmDashboardClient Clients(IReadOnlyList<string> connectionIds) => Instance;
            public ISwarmDashboardClient Group(string groupName) => Instance;
            public ISwarmDashboardClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Instance;
            public ISwarmDashboardClient Groups(IReadOnlyList<string> groupNames) => Instance;
            public ISwarmDashboardClient User(string userId) => Instance;
            public ISwarmDashboardClient Users(IReadOnlyList<string> userIds) => Instance;
        }

        private sealed class NoOpClient : ISwarmDashboardClient
        {
            public Task SnapshotUpdated(Contracts.DashboardSnapshot snapshot) => Task.CompletedTask;
            public Task SwarmBusUpdated(Contracts.SwarmBusResponse swarmBus) => Task.CompletedTask;
        }

        private sealed class NoOpGroups : IGroupManager
        {
            public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
