using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class LiveTelemetryAndSwrTests
{
    [Fact]
    public async Task StaleWhileRevalidate_ReturnsImmediatelyWithoutBlockingOnSlowGitHubAndDeduplicatesBackgroundRefresh()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var time = new AdvanceableTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var options = BuildOptions(fx, configPath);
        options.GitHubCacheTtlSeconds = 5;
        options.LocalCacheTtlSeconds = 60;

        var mobaPrNumber = 42;
        var mobaFetches = 0;
        var blockMobaRefresh = 0;
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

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
                        Interlocked.Increment(ref mobaFetches);
                        if (Volatile.Read(ref blockMobaRefresh) == 1)
                        {
                            slowStarted.TrySetResult();
                            await slowRelease.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                        }
                    }

                    var num = repo == "ahuelsmann/MOBAflow" ? Volatile.Read(ref mobaPrNumber) : 11;
                    return new CommandResult(0,
                        $$"""[{"number":{{num}},"title":"PR {{num}}","url":"https://github.com/{{repo}}/pull/{{num}}","headRefName":"feat/test","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-08T12:00:00Z"}]""",
                        string.Empty);
                }

                return (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                    ? new CommandResult(0, "[]", string.Empty)
                    : new CommandResult(1, string.Empty, "skip");
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var service = CreateService(fx, configPath, runner, options, time);

        // 1. Cold seed populates cache with PR #42.
        var initial = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(initial.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);
        Assert.Equal(1, Volatile.Read(ref mobaFetches));

        // 2. Advance past GitHubCacheTtlSeconds (5s) and block gh refresh.
        time.Advance(TimeSpan.FromSeconds(10));
        Volatile.Write(ref mobaPrNumber, 420);
        Volatile.Write(ref blockMobaRefresh, 1);

        try
        {
            // Multiple non-forced GetSnapshotAsync calls MUST return immediately (< 1s) without blocking on gh!
            var swr1 = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(1));
            var swr2 = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(1));
            var swrDefault = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(1));

            Assert.Contains(swr1.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);
            Assert.Contains(swr2.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 42);
            Assert.Contains(swrDefault.Pipeline.PullRequests, p => p.Number == 42);

            // Background refresh has started and is deduplicated (mobaFetches == 2, not 4).
            await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref mobaFetches));
        }
        finally
        {
            Volatile.Write(ref blockMobaRefresh, 0);
            slowRelease.TrySetResult();
        }

        await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // 3. After background refresh completes, subsequent GetSnapshotAsync returns fresh #420 immediately.
        var updated = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Contains(updated.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 420);

        // 4. forceRefresh: true still refreshes synchronously.
        Volatile.Write(ref mobaPrNumber, 421);
        var forced = await service.GetSnapshotAsync(forceRefresh: true, "all", CancellationToken.None);
        Assert.Contains(forced.Pipeline.PullRequests, p => p.WorkspaceId == "mobaflow" && p.Number == 421);
    }

    [Fact]
    public async Task SwarmLiveBroadcastService_OneSecondFastLaneBroadcastsWhenSubagentAttachesAndDetachesWithoutCallingGh()
    {
        using var fx = CreateMultiWorkspaceFixture(out var configPath);
        var options = BuildOptions(fx, configPath);
        Assert.Equal(1, options.LiveTelemetryIntervalSeconds);
        options.GitHubCacheTtlSeconds = 300;
        options.LocalCacheTtlSeconds = 60;

        var ghCallCount = 0;
        var runner = new AsyncCommandRunner((_, args, _) =>
        {
            if (args.Contains("pr") && args.Contains("open"))
            {
                Interlocked.Increment(ref ghCallCount);
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (repo == "ahuelsmann/AGENTSflow")
                {
                    return Task.FromResult(new CommandResult(0,
                        """[{"number":81,"title":"feat(dashboard): live telemetry","url":"https://github.com/ahuelsmann/AGENTSflow/pull/81","headRefName":"feat/80-second-accurate-live-telemetry","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-12-08T12:00:00Z","closingIssuesReferences":[{"number":80,"title":"Live Telemetry","url":"https://github.com/ahuelsmann/AGENTSflow/issues/80","state":"OPEN"}]}]""",
                        string.Empty));
                }

                return Task.FromResult(new CommandResult(0, "[]", string.Empty));
            }

            if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
            {
                return Task.FromResult(new CommandResult(0, "[]", string.Empty));
            }

            return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
        });

        var now = DateTimeOffset.UtcNow;
        var recentIso = now.AddMinutes(-1).ToString("O");
        var dbPath = Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db");
        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            DROP TABLE IF EXISTS conversation_summaries;
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                last_modified_time TEXT,
                source TEXT,
                not_fully_idle INTEGER,
                killed INTEGER,
                parent_conversation_id TEXT
            );
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            """);
        await WriteTranscriptAsync(fx.AntigravityHomePath, "argon-root", "{\"model\":\"gemini-4-carbon-medium\"}\n");

        var monitor = new TestOptionsMonitor(options);
        var service = CreateService(fx, configPath, runner, options);
        var seeded = await service.GetSnapshotAsync(forceRefresh: false, "all", CancellationToken.None);
        Assert.Contains(seeded.Pipeline.ActiveIssues, i => i.WorkspaceId == "agentsflow" && i.Number == 80 && i.ActiveSubAgents is null);
        var ghCallsAfterSeed = Volatile.Read(ref ghCallCount);

        var snapshots = new ConcurrentQueue<DashboardSnapshot>();
        var attachedSignal = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detachedSignal = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawAttached = 0;

        var hubContext = new RecordingSnapshotHubContext(snap =>
        {
            snapshots.Enqueue(snap);
            var issue80 = snap.Pipeline.ActiveIssues.FirstOrDefault(i => i.WorkspaceId == "agentsflow" && i.Number == 80);
            if (issue80?.ActiveSubAgents is { Count: 1 })
            {
                Volatile.Write(ref sawAttached, 1);
                attachedSignal.TrySetResult(snap);
            }
            else if (Volatile.Read(ref sawAttached) == 1 && (issue80?.ActiveSubAgents is null || issue80.ActiveSubAgents.Count == 0))
            {
                detachedSignal.TrySetResult(snap);
            }
        });

        var broadcaster = new SwarmLiveBroadcastService(
            service,
            hubContext,
            monitor,
            NullLogger<SwarmLiveBroadcastService>.Instance);
        broadcaster.LiveTelemetryIntervalOverride = TimeSpan.FromMilliseconds(150);

        using var cts = new CancellationTokenSource();
        await broadcaster.StartAsync(cts.Token);
        try
        {
            // Attach a live subagent whose prompt uses feat/80-... without #80 in title.
            await WriteTranscriptAsync(
                fx.AntigravityHomePath,
                "sub-live-80",
                "{\"step_index\":0,\"content\":\"Work in feat/80-second-accurate-live-telemetry for AGENTSflow\"}\n{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");

            TempDashboardFixture.CreateSqliteDb(dbPath, $"""
                INSERT INTO conversation_summaries VALUES ('sub-live-80', 'Live Telemetry Engineer', 'CASCADE_RUN_STATUS_RUNNING', '{DateTimeOffset.UtcNow.ToString("O")}', '', 1, 0, 'argon-root');
                """);

            var attachedSnap = await attachedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var attachedIssue = Assert.Single(attachedSnap.Pipeline.ActiveIssues, i => i.WorkspaceId == "agentsflow" && i.Number == 80);
            Assert.Single(attachedIssue.ActiveSubAgents!);
            Assert.Equal("all", attachedSnap.SelectedWorkspaceId);
            Assert.Equal(ghCallsAfterSeed, Volatile.Read(ref ghCallCount));

            // Detach (kill) the subagent and verify the fast tick broadcasts detachment immediately.
            TempDashboardFixture.CreateSqliteDb(dbPath, """
                UPDATE conversation_summaries SET killed = 1, not_fully_idle = 0 WHERE conversation_id = 'sub-live-80';
                """);

            var detachedSnap = await detachedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var detachedIssue = Assert.Single(detachedSnap.Pipeline.ActiveIssues, i => i.WorkspaceId == "agentsflow" && i.Number == 80);
            Assert.True(detachedIssue.ActiveSubAgents is null || detachedIssue.ActiveSubAgents.Count == 0);
            Assert.Equal(ghCallsAfterSeed, Volatile.Read(ref ghCallCount));
        }
        finally
        {
            cts.Cancel();
            await broadcaster.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WriteTranscriptAsync(string homePath, string id, string content)
    {
        var dir = Path.Combine(homePath, "brain", id, ".system_generated", "logs");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "transcript.jsonl"), content);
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
            timeProvider: timeProvider);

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

    private sealed class AdvanceableTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    private sealed class TestOptionsMonitor(DashboardOptions currentValue) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => currentValue;
        public DashboardOptions Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }

    private sealed class RecordingSnapshotHubContext(Action<DashboardSnapshot> onSnapshot)
        : IHubContext<SwarmDashboardHub, ISwarmDashboardClient>
    {
        private readonly ISwarmDashboardClient _all = new RecordingClient(onSnapshot);
        public IHubClients<ISwarmDashboardClient> Clients => new RecordingClients(_all);
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class RecordingClients(ISwarmDashboardClient all) : IHubClients<ISwarmDashboardClient>
        {
            public ISwarmDashboardClient All => all;
            public ISwarmDashboardClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => all;
            public ISwarmDashboardClient Client(string connectionId) => all;
            public ISwarmDashboardClient Clients(IReadOnlyList<string> connectionIds) => all;
            public ISwarmDashboardClient Group(string groupName) => all;
            public ISwarmDashboardClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => all;
            public ISwarmDashboardClient Groups(IReadOnlyList<string> groupNames) => all;
            public ISwarmDashboardClient User(string userId) => all;
            public ISwarmDashboardClient Users(IReadOnlyList<string> userIds) => all;
        }

        private sealed class RecordingClient(Action<DashboardSnapshot> onSnapshot) : ISwarmDashboardClient
        {
            public Task SwarmBusUpdated(SwarmBusResponse swarmBus) => Task.CompletedTask;
            public Task SnapshotUpdated(DashboardSnapshot snapshot)
            {
                onSnapshot(snapshot);
                return Task.CompletedTask;
            }
        }
    }
}
