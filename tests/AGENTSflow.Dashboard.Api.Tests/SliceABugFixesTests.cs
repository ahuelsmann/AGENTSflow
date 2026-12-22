using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SliceABugFixesTests
{
    [Fact]
    public async Task ClaudeMonitorProvider_NormalizesSyntheticModelAcrossStandingAndClosedQuotaPause()
    {
        using var fx = new TempDashboardFixture();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var sessionId = "99999999-1111-4111-8111-999999999999";
        var projectDir = Path.Combine(fx.ClaudeHomePath, "projects", ClaudeMonitorProvider.EncodeProjectFolder(fx.MobaFlowPath));
        Directory.CreateDirectory(projectDir);
        var eventTime = DateTimeOffset.UtcNow.AddMinutes(-5);
        await File.WriteAllTextAsync(Path.Combine(projectDir, $"{sessionId}.jsonl"), $$$"""
            {"timestamp":"{{{eventTime:O}}}","type":"assistant","message":{"role":"assistant","model":"<synthetic>","content":[{"type":"text","text":"You've hit your monthly spend limit · your 5-hour limit resets 12am (UTC)"}]}}
            """);

        var now = eventTime.AddMinutes(1);
        var closedMonitor = await new ClaudeMonitorProvider(new FixedTimeProvider(now)).GetMonitorAsync(paths, CancellationToken.None);
        Assert.Equal("rate_limited", closedMonitor.State);
        Assert.Equal("Claude Opus 5.5", closedMonitor.Model);

        var sessionsDir = Path.Combine(fx.ClaudeHomePath, "sessions");
        Directory.CreateDirectory(sessionsDir);
        await File.WriteAllTextAsync(Path.Combine(sessionsDir, "8888.json"), $$"""
            { "sessionId": "{{sessionId}}", "name": "AGENTSflow Claude Opus", "status": "idle", "cwd": "{{fx.MobaFlowPath.Replace("\\", "\\\\")}}", "updatedAt": {{now.ToUnixTimeMilliseconds()}} }
            """);

        var standingMonitor = await new ClaudeMonitorProvider(new FixedTimeProvider(now)).GetMonitorAsync(paths, CancellationToken.None);
        Assert.Equal("rate_limited", standingMonitor.State);
        Assert.Equal("Claude Opus 5.5", standingMonitor.Model);
    }

    [Fact]
    public async Task GovernanceProvider_PreservesAllProhibitedClaudeFable52Phrasings()
    {
        using var fx = new TempDashboardFixture();
        var developerDocsDir = Path.Combine(fx.MobaFlowPath, "docs", "developer");
        Directory.CreateDirectory(developerDocsDir);

        await File.WriteAllTextAsync(Path.Combine(developerDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P4` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.5** (`Claude Fable 5.2` is strictly prohibited; prohibited: `Claude Fable 5.2`; Do not use Claude Fable 5.2; Claude Fable 5.2 must not be used; Claude Fable 5.2, which is prohibited; (Claude Fable 5.2) is strictly prohibited; [`Claude Fable 5.2`] must not be used; Claude Fable 5.2 (legacy) is prohibited. Writer: Claude Fable 5.2. Gemini 4 Hydrogen is prohibited. Active: Claude Fable 5.2, Gemini 4 Hydrogen is prohibited. Keep Claude Fable 5.20.) | Fast routine slices |
            """);

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        var p4 = Assert.Single(result.Profiles, p => p.Profile == "Builder");
        Assert.Contains("Claude Fable 5.2 is strictly prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("prohibited: Claude Fable 5.2", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Do not use Claude Fable 5.2", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 must not be used", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2, which is prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("(Claude Fable 5.2) is strictly prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("[Claude Fable 5.2] must not be used", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 (legacy) is prohibited.", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Writer: Claude Sonnet 5.5. Gemini 4 Hydrogen is prohibited.", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Active: Claude Sonnet 5.5, Gemini 4 Hydrogen is prohibited.", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Keep Claude Fable 5.20.", p4.Models, StringComparison.Ordinal);
        Assert.DoesNotContain("Do not use Claude Sonnet 5.5", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.5 is strictly prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.5 must not be used", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.5, which is prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("(Claude Sonnet 5.5) is strictly prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Claude Sonnet 5.5] must not be used", p4.Models, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Claude Sonnet 5.5 (legacy) is prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DashboardSnapshotService_ConcurrentForcedRefreshPreventsStaleAllProjectsCaching()
    {
        using var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var agentsHygieneSlowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agentsHygieneStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moneyHygieneRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phase2Active = 0;
        var pauseAgentsHygiene = 0;
        var moneyPrNumber = 22;

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/test" : "feat/old";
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
                return new CommandResult(0, "feat/test", string.Empty);
            }

            if (fileName == "git" && args.Contains("refs/heads"))
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoPath = cIndex >= 0 ? args[cIndex + 1] : string.Empty;
                if (repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) &&
                    Interlocked.CompareExchange(ref pauseAgentsHygiene, 0, 1) == 1)
                {
                    agentsHygieneStarted.TrySetResult();
                    agentsHygieneSlowGate.Task.Wait(TimeSpan.FromSeconds(10));
                }

                if (repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase))
                {
                    if (Volatile.Read(ref phase2Active) == 1)
                    {
                        moneyHygieneRead.TrySetResult();
                    }
                    return new CommandResult(0, "feat/test|\n", string.Empty);
                }

                return new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = Microsoft.Extensions.Options.Options.Create(new DashboardOptions
        {
            SwarmConfigPath = configPath,
            AgentsFlowRepoPath = Path.Combine(fx.RootPath, "AGENTSflow"),
            MobaFlowRepoPath = Path.Combine(fx.RootPath, "MOBAflow"),
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            GitHubCacheTtlSeconds = 60,
            LocalCacheTtlSeconds = 60
        });
        var monitor = new TestOptionsMonitor(options.Value);
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            monitor,
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner));

        // 1. Seed warm MONEYflow cache with PR #22 (feat/old), leaving feat/test branch stale.
        var initialMoney = await service.GetSnapshotAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(initialMoney.Pipeline.PullRequests, p => p.Number == 22);
        Assert.NotNull(initialMoney.Hygiene.Branches);
        Assert.Contains(initialMoney.Hygiene.Branches, b => b.Name == "feat/test" && b.Status == "stale");

        // 2. Start All Projects (computes stale MONEYflow hygiene from #22, then pauses in AGENTSflow hygiene).
        Volatile.Write(ref phase2Active, 1);
        Volatile.Write(ref pauseAgentsHygiene, 1);
        var inFlightAllTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await Task.WhenAll(moneyHygieneRead.Task, agentsHygieneStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));

            // 3. Force-refresh MONEYflow to PR #220 (headRefName=feat/test -> branch active #220) while All Projects is in flight.
            Volatile.Write(ref moneyPrNumber, 220);
            var forcedMoney = await service.GetSnapshotAsync(forceRefresh: true, "moneyflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(forcedMoney.Pipeline.PullRequests, p => p.Number == 220);
            Assert.NotNull(forcedMoney.Hygiene.Branches);
            Assert.Contains(forcedMoney.Hygiene.Branches, b => b.Name == "feat/test" && b.Status == "active" && b.LinkedPrNumber == 220);
        }
        finally
        {
            agentsHygieneSlowGate.TrySetResult();
        }

        // 4. Verify subsequent All Projects query does NOT serve stale pipeline or stale hygiene.
        await inFlightAllTask.WaitAsync(TimeSpan.FromSeconds(5));

        var afterAll = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(afterAll.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 220);
        Assert.DoesNotContain(afterAll.Pipeline.PullRequests, p => p.WorkspaceId == "moneyflow" && p.Number == 22);
        Assert.NotNull(afterAll.Hygiene.Branches);
        Assert.Contains(afterAll.Hygiene.Branches, b => b.WorkspaceId == "moneyflow" && b.Name == "feat/test" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    [Fact]
    public async Task DashboardSnapshotService_OverlappingColdAggregateAndScopedRequestsShareSingleGitHubFetch()
    {
        using var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var openPrFetchCounts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var moneyFetchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moneyFetchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    openPrFetchCounts.AddOrUpdate(repo, 1, static (_, c) => c + 1);
                    if (repo == "ahuelsmann/MONEYflow")
                    {
                        moneyFetchStarted.TrySetResult();
                        moneyFetchRelease.Task.GetAwaiter().GetResult();
                    }
                    return new CommandResult(0, "[]", string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = Microsoft.Extensions.Options.Options.Create(new DashboardOptions
        {
            SwarmConfigPath = configPath,
            AgentsFlowRepoPath = Path.Combine(fx.RootPath, "AGENTSflow"),
            MobaFlowRepoPath = Path.Combine(fx.RootPath, "MOBAflow"),
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            GitHubCacheTtlSeconds = 60
        });
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            new TestOptionsMonitor(options.Value),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner));

        var allTask = Task.Run(() => service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None));
        await moneyFetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var moneyTask = Task.Run(() => service.GetPipelineAsync(forceRefresh: false, "moneyflow", CancellationToken.None));
        await Task.Delay(50);
        moneyFetchRelease.SetResult();

        await Task.WhenAll(allTask, moneyTask);

        foreach (var repo in new[] { "ahuelsmann/MOBAflow", "ahuelsmann/MONEYflow", "ahuelsmann/AGENTSflow", "ahuelsmann/Civitas" })
        {
            Assert.Equal(1, openPrFetchCounts.GetValueOrDefault(repo));
        }
    }

    [Fact]
    public async Task DashboardSnapshotService_ExtraSessionsWarningSumsOverTargetSessions()
    {
        using var fx = new TempDashboardFixture();
        var sessionsDir = Path.Combine(fx.ClaudeHomePath, "sessions");
        Directory.CreateDirectory(sessionsDir);
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 4; i++)
        {
            var pid = 9000 + i;
            await File.WriteAllTextAsync(Path.Combine(sessionsDir, $"{pid}.json"), $$"""
                { "sessionId": "aaaaaaaa-0000-4000-8000-00000000000{{i}}", "name": "AGENTSflow Claude Opus {{i}}", "status": "busy", "cwd": "{{fx.MobaFlowPath.Replace("\\", "\\\\")}}", "updatedAt": {{now.ToUnixTimeMilliseconds()}} }
                """);
        }

        var options = Microsoft.Extensions.Options.Options.Create(new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            WorkspaceId = "mobaflow",
            GitHubCacheTtlSeconds = 60,
            LocalCacheTtlSeconds = 60
        });
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((_, _) => new CommandResult(0, "[]", string.Empty));
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            new TestOptionsMonitor(options.Value),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner));

        var snapshot = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None);
        var claudeHygiene = Assert.Single(snapshot.Hygiene.Sessions, s => s.Tool == "Claude Code");
        Assert.Equal(1, claudeHygiene.TargetCount);
        Assert.Equal(4, claudeHygiene.ActualCount);
        Assert.Equal("warning", claudeHygiene.Status);
        var nonSessionWarnings = snapshot.Governance.DriftCount
            + snapshot.Governance.MissingCount
            + snapshot.Hygiene.StaleWorktreeCount
            + snapshot.Hygiene.StaleLocalBranchCount
            + snapshot.Hygiene.StaleRemoteBranchCount
            + snapshot.Monitors.Monitors.Count(m => m.State == "rate_limited");
        Assert.Equal(nonSessionWarnings + 3, snapshot.WarningCount);
    }

    [Fact]
    public async Task DashboardSnapshotService_AggregatePausedBeforeLockDoesNotRepublishStaleDefaultPipeline()
    {
        using var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var baseWorktreeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var baseWorktreeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mobaPrNumber = 22;

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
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
                if (repoPath.EndsWith("MOBAflow", StringComparison.OrdinalIgnoreCase))
                {
                    baseWorktreeStarted.TrySetResult();
                    baseWorktreeRelease.Task.Wait(TimeSpan.FromSeconds(10));
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = new DashboardOptions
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
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            new TestOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner));

        // 1. Start All Projects: resolves baseSnapshot default pipeline (#22), then pauses inside baseSnapshot local worktree read before entering workspace pipeline lock.
        var allTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None));
        try
        {
            await baseWorktreeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 2. Concurrent forced refresh on default MOBAflow updates default pipeline cache to PR #220.
            Volatile.Write(ref mobaPrNumber, 220);
            var forcedDefault = await service.GetPipelineAsync(forceRefresh: true, "mobaflow", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains(forcedDefault.PullRequests, p => p.Number == 220);
        }
        finally
        {
            baseWorktreeRelease.TrySetResult();
        }

        // 3. Release All Projects: aggregate must read live #220 under workspace lock rather than stale pre-lock #22.
        var allResult = await allTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 220);
        Assert.DoesNotContain(allResult.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 22);

        var cachedAll = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(cachedAll.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 220);
        Assert.DoesNotContain(cachedAll.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 22);
    }

    [Fact]
    public async Task DashboardSnapshotService_StaleRefreshCompletionOrderCannotOverwriteNewerScopedHygiene()
    {
        using var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var moneyPrNumber = 22;
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    var num = repo == "ahuelsmann/MONEYflow" ? Volatile.Read(ref moneyPrNumber) : 11;
                    var branch = num == 220 ? "feat/test" : "feat/old";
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
                return repoPath.EndsWith("MONEYflow", StringComparison.OrdinalIgnoreCase)
                    ? new CommandResult(0, "feat/test|\n", string.Empty)
                    : new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = new DashboardOptions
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
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            new TestOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner));

        var paths = options.ResolvePaths();
        var targets = AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService.ResolveWorkspaceTargets(options, paths);

        // 1. Refresh A resolves older pipeline P1 (#22, feat/old -> feat/test stale) before computing hygiene.
        var (p1, gen1) = await service.GetWorkspacePipelineWithGenerationAsync(
            options, paths, targets, "moneyflow", forceRefresh: true, CancellationToken.None);

        // 2. Refresh B completes P2 (#220, feat/test active #220) + H2 cleanly first.
        Volatile.Write(ref moneyPrNumber, 220);
        var newer = await service.GetSnapshotAsync(forceRefresh: true, "moneyflow", CancellationToken.None);
        Assert.NotNull(newer.Hygiene.Branches);
        Assert.Contains(newer.Hygiene.Branches, b => b.Name == "feat/test" && b.Status == "active" && b.LinkedPrNumber == 220);

        // 3. Delayed Refresh A detects stale pipeline (P1, gen1), retries cleanly, and returns active #220 directly without overwriting H2.
        var delayedResult = await service.GetWorkspaceHygieneViewAsync(
            options, paths, targets, "moneyflow", forceRefresh: true, CancellationToken.None,
            resolvedPipeline: p1, resolvedPipelineGeneration: gen1);
        Assert.Contains(delayedResult.Branches, b => b.Name == "feat/test" && b.Status == "active" && b.LinkedPrNumber == 220);

        var after = await service.GetSnapshotAsync(forceRefresh: false, "moneyflow", CancellationToken.None);
        Assert.Contains(after.Pipeline.PullRequests, p => p.Number == 220);
        Assert.NotNull(after.Hygiene.Branches);
        Assert.Contains(after.Hygiene.Branches, b => b.Name == "feat/test" && b.Status == "active" && b.LinkedPrNumber == 220);
    }

    [Fact]
    public async Task DashboardSnapshotService_DefaultRefreshInvalidatesScopedDefaultAndSlowProviderKeepsTtlAndForcedAllReusesCache()
    {
        using var fx = new TempDashboardFixture();
        foreach (var folder in new[] { "MOBAflow", "MONEYflow", "AGENTSflow", "Civitas" })
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configPath = Path.Combine(fx.RootPath, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var mobaPrNumber = 22;
        var advanceDuringDefaultFetch = false;
        var mobaOpenPrFetches = 0;

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (args.Contains("pr") && args.Contains("open"))
                {
                    if (repo == "ahuelsmann/MOBAflow")
                    {
                        Interlocked.Increment(ref mobaOpenPrFetches);
                        if (advanceDuringDefaultFetch)
                        {
                            time.Advance(TimeSpan.FromSeconds(15));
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

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = new DashboardOptions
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
            GitHubCacheTtlSeconds = 5,
            LocalCacheTtlSeconds = 60
        };
        var service = new AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService(
            new TestOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner),
            timeProvider: time);

        // 1. Seed scoped default (mobaflow) with PR #22.
        var initialScoped = await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        Assert.Contains(initialScoped.Pipeline.PullRequests, p => p.Number == 22);
        var fetchesAfterSeed = Volatile.Read(ref mobaOpenPrFetches);

        // 2. Refresh default root pipeline while provider call outlasts the 5s TTL (advances 15s during fetch).
        Volatile.Write(ref mobaPrNumber, 220);
        advanceDuringDefaultFetch = true;
        var refreshedDefault = await service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None);
        advanceDuringDefaultFetch = false;
        Assert.Contains(refreshedDefault.Pipeline.PullRequests, p => p.Number == 220);
        var fetchesAfterDefaultRefresh = Volatile.Read(ref mobaOpenPrFetches);
        Assert.Equal(fetchesAfterSeed + 1, fetchesAfterDefaultRefresh);

        // 3. Subsequent scoped default read must NOT serve stale #22 AND must reuse warm #220 (TTL started after completion).
        var scopedAfterDefaultRefresh = await service.GetSnapshotAsync(forceRefresh: false, "mobaflow", CancellationToken.None);
        Assert.Contains(scopedAfterDefaultRefresh.Pipeline.PullRequests, p => p.Number == 220);
        Assert.DoesNotContain(scopedAfterDefaultRefresh.Pipeline.PullRequests, p => p.Number == 22);
        Assert.Equal(fetchesAfterDefaultRefresh, Volatile.Read(ref mobaOpenPrFetches));

        // 4. Forced All Projects read must publish & allow the next read to reuse its aggregate without re-fetching.
        var forcedAll = await service.GetPipelineAsync(forceRefresh: true, "all", CancellationToken.None);
        Assert.Contains(forcedAll.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 220);
        var fetchesAfterForcedAll = Volatile.Read(ref mobaOpenPrFetches);

        var cachedAll = await service.GetPipelineAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(cachedAll.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 220);
        Assert.Equal(fetchesAfterForcedAll, Volatile.Read(ref mobaOpenPrFetches));
    }

    private sealed class AdvanceableTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
        public override DateTimeOffset GetUtcNow() => _utcNow;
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

    private sealed class TestOptionsMonitor(DashboardOptions currentValue) : Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => currentValue;
        public DashboardOptions Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
