using System.Text.Json;
using AGENTSflow.Cli;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class KanbanAutoSyncRunnerAndCliTests
{
    private static readonly KanbanWorkspaceConfig SampleWs = new(
        WorkspaceId: "agentsflow",
        DisplayName: "AGENTSflow",
        RepoPath: string.Empty,
        GitHubRepository: "example/AGENTSflow",
        GitHubProjectOwner: "example",
        GitHubProjectNumber: 5);

    [Fact]
    public async Task Runner_EndToEnd_SyncsSwarmBusEvents_AutoAddsMissingIssue_AndIsIdempotent()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.StartWorkAsync(new SwarmStartWorkRequest("codex-issue-92", ["src/Scheduler/**"], PrNumber: 92, WorkspaceId: "agentsflow"));
        await store.SendMessageAsync(new SwarmSendRequest("claude", "codex", "delivered", "Slice 93 delivered", IssueNumber: 93, WorkspaceId: "agentsflow"));

        var fakeClient = new InMemoryFakeKanbanClient();
        fakeClient.SeedBoardItem(new KanbanBoardItemState("ITEM_92", 92, "NODE_92", "Sync", "OPEN", "Ready"));
        fakeClient.SeedRepoIssue(new KanbanGitHubIssueInfo(93, "NODE_93", "Missing issue", "OPEN"));

        var runner = new KanbanAutoSyncRunner(fakeClient, new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty)), clock);

        // Dry run performs 0 mutations
        var dryReport = await runner.RunAsync([SampleWs], fx.DbPath, dryRun: true);
        Assert.True(dryReport.Ok);
        Assert.Equal(2, dryReport.TotalUpdatedCount);
        Assert.Equal(1, dryReport.TotalAddedCount);
        Assert.Equal(0, fakeClient.AddCalls);
        Assert.Equal(0, fakeClient.UpdateCalls);

        // Live run mutates board and adds missing #93
        var liveReport = await runner.RunAsync([SampleWs], fx.DbPath, dryRun: false);
        Assert.True(liveReport.Ok);
        Assert.Equal(2, liveReport.TotalUpdatedCount);
        Assert.Equal(1, liveReport.TotalAddedCount);
        Assert.Equal(1, fakeClient.AddCalls);
        Assert.Equal(2, fakeClient.UpdateCalls);
        Assert.Equal("In progress", fakeClient.GetItem(92)!.KanbanStatus);
        Assert.Equal("codex-issue-92", fakeClient.GetItem(92)!.Writer);
        Assert.Equal("In review", fakeClient.GetItem(93)!.KanbanStatus);

        // Second run is strictly idempotent (0 mutations)
        var secondReport = await runner.RunAsync([SampleWs], fx.DbPath, dryRun: false);
        Assert.Equal(0, secondReport.TotalUpdatedCount);
        Assert.Equal(0, secondReport.TotalAddedCount);
        Assert.Equal(1, fakeClient.AddCalls);
        Assert.Equal(2, fakeClient.UpdateCalls);
    }

    [Fact]
    public async Task EngineAndCli_PersistSummaryToSwarmBusMeta_AndOutputJson()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 13, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.ClaimLocksAsync(new LockClaimRequest("claude-issue-12", ["docs/**"], PrNumber: 12, WorkspaceId: "agentsflow"));

        var configPath = Path.Combine(fx.RootPath, "swarm.config.json");
        await File.WriteAllTextAsync(configPath, """
            {
              "schemaVersion": "1.0",
              "swarmName": "Test",
              "defaultWorkspaceId": "agentsflow",
              "workspaces": [
                {
                  "id": "agentsflow",
                  "displayName": "AGENTSflow",
                  "repoPath": "",
                  "githubRepository": "example/AGENTSflow",
                  "githubProjectOwner": "example",
                  "githubProjectNumber": 5
                }
              ]
            }
            """);

        var fakeClient = new InMemoryFakeKanbanClient();
        fakeClient.SeedBoardItem(new KanbanBoardItemState("ITEM_12", 12, "NODE_12", "Docs", "OPEN", "Ready"));

        var workspaces = KanbanWorkspaceDiscovery.LoadFromSwarmConfigFile(configPath);
        Assert.Single(workspaces);

        var runner = new KanbanAutoSyncRunner(fakeClient, new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty)), clock);
        var engine = new RoutineSchedulerEngine(timeProvider: clock, kanbanSyncRunner: runner);

        var options = new RoutineSchedulerOptions
        {
            DryRun = false,
            SwarmBusDbPath = fx.DbPath,
            KanbanWorkspaces = [.. workspaces],
        };
        var report = await engine.RunKanbanSyncAsync(options);
        Assert.True(report.Ok);
        Assert.Equal(1, report.TotalUpdatedCount);

        var metaJson = SwarmBusReadOnlyInspector.TryReadMetaValue(fx.DbPath, RoutineSchedulerEngine.MetaKeyLastKanbanSync);
        Assert.False(string.IsNullOrWhiteSpace(metaJson));
        var parsedSummary = JsonSerializer.Deserialize<KanbanSyncLastSummary>(metaJson!, SchedulerReportFormatter.CompactJsonOptions);
        Assert.NotNull(parsedSummary);
        Assert.Equal(1, parsedSummary!.UpdatedCount);

        var cli = new CliApplication(engine, timeProvider: clock);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var originalConfigEnv = Environment.GetEnvironmentVariable("AGENTSFLOW_SWARM_CONFIG");
        Environment.SetEnvironmentVariable("AGENTSFLOW_SWARM_CONFIG", configPath);
        try
        {
            var exit = await cli.RunAsync(["kanban-sync", "--dry-run", "--json", "--db", fx.DbPath], stdout, stderr, CancellationToken.None);
            Assert.Equal(0, exit);
            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTSFLOW_SWARM_CONFIG", originalConfigEnv);
        }
    }

    [Fact]
    public async Task HostedService_Schedules15MinReconciliation_AndEventDrivenFingerprintDeduplication()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.EnsureInitializedAsync();

        var fakeClient = new InMemoryFakeKanbanClient();
        fakeClient.SeedBoardItem(new KanbanBoardItemState("ITEM_92", 92, "NODE_92", "Sync", "OPEN", "Ready"));

        var resolvedPaths = new ResolvedDashboardPaths(
            fx.RootPath, fx.RootPath, "", "", "", "", "", fx.DbPath,
            [new ResolvedWorkspaceInfo("agentsflow", "AGENTSflow", fx.RootPath, "example/AGENTSflow", "example", 5, 3)]);

        var service = new RoutineSchedulerHostedService(
            new SimpleOptionsMonitor<RoutineSchedulerOptions>(new RoutineSchedulerOptions
            {
                Enabled = true,
                KanbanSyncEnabled = true,
                KanbanSyncIntervalMinutes = 15,
                DailyAuditIntervalMinutes = 1440,
                MaintenanceIntervalMinutes = 360,
                KanbanWorkspaces = [SampleWs],
            }),
            new FakeResolvedPathsProvider(resolvedPaths),
            new FakeCommandRunner((_, _) => new CommandResult(0, string.Empty, string.Empty)),
            new NullLogger<RoutineSchedulerHostedService>(),
            new FakeHostEnvironment("Production"),
            clock,
            kanbanClient: fakeClient);

        // First tick runs KanbanSync (initial)
        var initialCycle = await service.ExecuteTickAsync(CancellationToken.None);
        Assert.NotNull(initialCycle);
        Assert.NotNull(initialCycle!.KanbanSyncReport);
        Assert.Equal(1, fakeClient.BoardQueryCalls);

        // Event-driven trigger with NO SwarmBus change skips gh completely
        var noChange = await service.ExecuteEventDrivenKanbanSyncIfChangedAsync(CancellationToken.None);
        Assert.Null(noChange);
        Assert.Equal(1, fakeClient.BoardQueryCalls);

        // Claim a lock on SwarmBus -> event-driven trigger fires immediately!
        await store.ClaimLocksAsync(new LockClaimRequest("codex-issue-92", ["src/**"], PrNumber: 92, WorkspaceId: "agentsflow"));
        var eventCycle = await service.ExecuteEventDrivenKanbanSyncIfChangedAsync(CancellationToken.None);
        Assert.NotNull(eventCycle);
        Assert.Equal(2, fakeClient.BoardQueryCalls);
        Assert.Equal("In progress", fakeClient.GetItem(92)!.KanbanStatus);

        // Advance 14 minutes -> 15m reconciliation not due yet
        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Null(await service.ExecuteTickAsync(CancellationToken.None));

        // Advance 2 more minutes (16m total) -> 15m reconciliation fires!
        clock.Advance(TimeSpan.FromMinutes(2));
        var periodicCycle = await service.ExecuteTickAsync(CancellationToken.None);
        Assert.NotNull(periodicCycle);
        Assert.NotNull(periodicCycle!.KanbanSyncReport);
        Assert.Equal(3, fakeClient.BoardQueryCalls);
    }

    [Fact]
    public async Task GhCliKanbanClient_ParsesBoardSchemaAndClearsEmptyFields()
    {
        var calls = new List<IReadOnlyList<string>>();
        var runner = new FakeProcessRunner((_, args) =>
        {
            calls.Add(args);
            var joined = string.Join(" ", args);
            if (joined.Contains("user(login:", StringComparison.Ordinal))
            {
                return new ProcessRunResult(0, """
                    {"data":{"user":{"projectV2":{"id":"PVT_5","fields":{"nodes":[
                      {"id":"F_ST","name":"Status","dataType":"SINGLE_SELECT","options":[{"id":"O_RDY","name":"Ready"},{"id":"O_PRG","name":"In progress"}]},
                      {"id":"F_WR","name":"Writer","dataType":"TEXT"},
                      {"id":"F_LA","name":"Locked areas","dataType":"TEXT"}
                    ]},"items":{"pageInfo":{"hasNextPage":false,"endCursor":null},"nodes":[
                      {"id":"IT_1","updatedAt":"2026-12-15T10:00:00Z","fieldValues":{"nodes":[
                        {"name":"In progress","field":{"name":"Status"}},
                        {"text":"codex","field":{"name":"Writer"}},
                        {"text":"src/**","field":{"name":"Locked areas"}}
                      ]},"content":{"__typename":"Issue","id":"ISS_1","number":1,"title":"Test","state":"OPEN","updatedAt":"2026-12-15T10:00:00Z"}}
                    ]}}}}}
                    """, string.Empty);
            }

            return new ProcessRunResult(0, """{"data":{"updateProjectV2ItemFieldValue":{"projectV2Item":{"id":"IT_1"}}}}""", string.Empty);
        });

        var client = new GhCliKanbanClient(runner);
        var snap = await client.GetBoardSnapshotAsync("example", 5);
        Assert.NotNull(snap);
        Assert.Equal("PVT_5", snap!.Schema.ProjectId);
        var item = Assert.Single(snap.Items);
        Assert.Equal("In progress", item.KanbanStatus);
        Assert.Equal("codex", item.Writer);
        Assert.Equal("src/**", item.LockedAreas);

        var clearChange = new KanbanPlannedChange(
            "agentsflow", 1, false, "IT_1", "ISS_1", "In progress", "Ready", "codex", string.Empty, "src/**", string.Empty, null, null,
            "Paused", HasMutation: true, StatusChanged: true, WriterChanged: true, LockedAreasChanged: true);
        await client.UpdateItemFieldsAsync("PVT_5", "IT_1", snap.Schema, clearChange);

        Assert.Contains(calls, a => string.Join(" ", a).Contains("clearProjectV2ItemFieldValue", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingDbDoesNotResetInProgress_AndIdleAfterDeliveryStillMovesToInReview()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 15, 0, 0, TimeSpan.Zero));

        // 1. Missing DB AND empty initialized DB must NOT reset active In progress cards with Locked areas back to Ready
        var missingDbPath = Path.Combine(fx.RootPath, "missing.db");
        var missingSignals = SwarmBusKanbanSignalReader.ReadWorkspaceSignals(
            missingDbPath,
            "agentsflow",
            clock.GetUtcNow(),
            boardInProgressWithSwarmLocks: new HashSet<int> { 42 });
        Assert.Empty(missingSignals);

        var emptyDbPath = Path.Combine(fx.RootPath, "empty-init.db");
        var emptyStore = new SwarmBusStore(emptyDbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await emptyStore.EnsureInitializedAsync();
        var emptyDbSignals = SwarmBusKanbanSignalReader.ReadWorkspaceSignals(
            emptyDbPath,
            "agentsflow",
            clock.GetUtcNow(),
            boardInProgressWithSwarmLocks: new HashSet<int> { 42 });
        Assert.Empty(emptyDbSignals);

        // 2. Delivered followed by bus_finish_work (session idle) must remain IsDelivered == true
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest("agentsflow", "codex", State: "building", IssueNumber: 92));
        await store.SendMessageAsync(new SwarmSendRequest("codex", "claude-opus", "delivered", "Done #92", IssueNumber: 92, WorkspaceId: "agentsflow"));
        clock.Advance(TimeSpan.FromSeconds(5));
        await store.FinishWorkAsync(new SwarmFinishWorkRequest("codex", WorkspaceId: "agentsflow", LifecyclePhase: "review"));

        var signals = SwarmBusKanbanSignalReader.ReadWorkspaceSignals(fx.DbPath, "agentsflow", clock.GetUtcNow());
        Assert.True(signals.TryGetValue(92, out var sig92));
        Assert.True(sig92!.IsDelivered);
        Assert.False(sig92.LocksReleasedWithoutDelivery);
    }

    [Fact]
    public async Task LockOnlyRelease_IssuePrefixGuard_ReopenedDone_AndSafeDiscovery_BehaveCorrectly()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 15, 16, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });

        // 1. Lock-only claim + release sets LocksReleasedWithoutDelivery while idle issue-123 never hits #12
        await store.ClaimLocksAsync(new LockClaimRequest("codex-issue-55", ["src/A/**"], PrNumber: 55, WorkspaceId: "agentsflow"));
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest("agentsflow", "other", State: "idle", Branch: "feat/issue-123"));
        clock.Advance(TimeSpan.FromSeconds(5));
        await store.ReleaseLocksAsync(new LockReleaseRequest("codex-issue-55", WorkspaceId: "agentsflow"));

        var sigs = SwarmBusKanbanSignalReader.ReadWorkspaceSignals(
            fx.DbPath, "agentsflow", clock.GetUtcNow(), boardInProgressWithSwarmLocks: new HashSet<int> { 12 });
        Assert.True(sigs.TryGetValue(55, out var sig55) && sig55.LocksReleasedWithoutDelivery);
        Assert.False(sigs.ContainsKey(12));

        // 2. Reopened Done item excluded by -status:Done snapshot is updated cleanly in-place without incrementing AddedCount
        await store.ClaimLocksAsync(new LockClaimRequest("codex-issue-88", ["src/B/**"], PrNumber: 88, WorkspaceId: "agentsflow"));
        var runner = new KanbanAutoSyncRunner(new ReopenedDoneFakeClient(), new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty)), clock);
        var report = await runner.RunAsync([SampleWs], fx.DbPath, dryRun: false);
        Assert.True(report.Ok);
        Assert.Equal(0, report.TotalAddedCount);
        Assert.Equal(1, report.TotalUpdatedCount);

        // 3. Discovery rejects parent traversal and handles string-valued githubProjectNumber safely
        var cfgPath = Path.Combine(fx.RootPath, "swarm.config.json");
        await File.WriteAllTextAsync(cfgPath, """
            {
              "workspaces": [
                { "id": "agentsflow", "repoPath": "../escape", "githubRepository": "example/AGENTSflow", "githubProjectOwner": "example", "githubProjectNumber": "5" }
              ]
            }
            """);
        var discovered = KanbanWorkspaceDiscovery.LoadFromSwarmConfigFile(cfgPath);
        var ws = Assert.Single(discovered);
        Assert.Equal(5, ws.GitHubProjectNumber);
        Assert.Equal(string.Empty, ws.RepoPath);
    }

    private sealed class ReopenedDoneFakeClient : IGitHubKanbanClient
    {
        public Task<KanbanBoardSnapshot?> GetBoardSnapshotAsync(string projectOwner, int projectNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult<KanbanBoardSnapshot?>(new KanbanBoardSnapshot(
                new KanbanBoardFieldSchema("PVT_5", "F_ST", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Ready"] = "O_R", ["In progress"] = "O_P", ["In review"] = "O_RV", ["Done"] = "O_D" }, "F_WR", "F_LA", "F_RV"),
                []));

        public Task<KanbanGitHubIssueInfo?> GetIssueAsync(string gitHubRepository, int issueNumber, int projectNumber, string? projectId = null, CancellationToken cancellationToken = default)
        {
            if (issueNumber != 88) return Task.FromResult<KanbanGitHubIssueInfo?>(null);
            var doneItem = new KanbanBoardItemState("ITEM_88", 88, "NODE_88", "Reopened", "OPEN", "Done");
            return Task.FromResult<KanbanGitHubIssueInfo?>(new KanbanGitHubIssueInfo(88, "NODE_88", "Reopened", "OPEN", doneItem));
        }

        public Task<string?> AddIssueToBoardAsync(string projectId, string issueNodeId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Must not re-add already-present Done item");

        public Task UpdateItemFieldsAsync(string projectId, string itemId, KanbanBoardFieldSchema schema, KanbanPlannedChange change, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyDictionary<int, int>> GetPrToIssueMapAsync(string gitHubRepository, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, int>>(new Dictionary<int, int>());
    }

    private sealed class InMemoryFakeKanbanClient : IGitHubKanbanClient
    {
        private readonly Dictionary<int, KanbanBoardItemState> _boardItems = new();
        private readonly Dictionary<int, KanbanGitHubIssueInfo> _repoIssues = new();

        public int BoardQueryCalls { get; private set; }
        public int AddCalls { get; private set; }
        public int UpdateCalls { get; private set; }

        public void SeedBoardItem(KanbanBoardItemState item) => _boardItems[item.IssueNumber] = item;

        public void SeedRepoIssue(KanbanGitHubIssueInfo issue) => _repoIssues[issue.Number] = issue;

        public KanbanBoardItemState? GetItem(int issueNumber) => _boardItems.GetValueOrDefault(issueNumber);

        public Task<KanbanBoardSnapshot?> GetBoardSnapshotAsync(string projectOwner, int projectNumber, CancellationToken cancellationToken = default)
        {
            BoardQueryCalls++;
            var schema = new KanbanBoardFieldSchema(
                "PVT_5",
                "F_ST",
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ready"] = "O_RDY",
                    ["In progress"] = "O_PRG",
                    ["In review"] = "O_REV",
                    ["Done"] = "O_DON",
                },
                "F_WR",
                "F_LA",
                "F_RV");

            return Task.FromResult<KanbanBoardSnapshot?>(new KanbanBoardSnapshot(schema, [.. _boardItems.Values]));
        }

        public Task<KanbanGitHubIssueInfo?> GetIssueAsync(string gitHubRepository, int issueNumber, int projectNumber, string? projectId = null, CancellationToken cancellationToken = default)
        {
            if (_boardItems.TryGetValue(issueNumber, out var existing))
            {
                return Task.FromResult<KanbanGitHubIssueInfo?>(new KanbanGitHubIssueInfo(issueNumber, existing.ContentNodeId ?? $"NODE_{issueNumber}", existing.Title, existing.GitHubState, existing));
            }

            return Task.FromResult(_repoIssues.GetValueOrDefault(issueNumber));
        }

        public Task<string?> AddIssueToBoardAsync(string projectId, string issueNodeId, CancellationToken cancellationToken = default)
        {
            AddCalls++;
            var match = _repoIssues.Values.FirstOrDefault(i => i.NodeId == issueNodeId);
            if (match is null)
            {
                return Task.FromResult<string?>(null);
            }

            var itemId = $"ITEM_{match.Number}";
            _boardItems[match.Number] = new KanbanBoardItemState(itemId, match.Number, match.NodeId, match.Title, match.State, KanbanStatus: null);
            return Task.FromResult<string?>(itemId);
        }

        public Task UpdateItemFieldsAsync(string projectId, string itemId, KanbanBoardFieldSchema schema, KanbanPlannedChange change, CancellationToken cancellationToken = default)
        {
            UpdateCalls++;
            if (_boardItems.TryGetValue(change.IssueNumber, out var existing))
            {
                _boardItems[change.IssueNumber] = existing with
                {
                    KanbanStatus = change.StatusChanged ? change.TargetStatus : existing.KanbanStatus,
                    Writer = change.WriterChanged ? (string.IsNullOrEmpty(change.TargetWriter) ? null : change.TargetWriter) : existing.Writer,
                    LockedAreas = change.LockedAreasChanged ? (string.IsNullOrEmpty(change.TargetLockedAreas) ? null : change.TargetLockedAreas) : existing.LockedAreas,
                    Review = change.ReviewChanged ? change.TargetReview : existing.Review,
                };
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<int, int>> GetPrToIssueMapAsync(string gitHubRepository, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, int>>(new Dictionary<int, int>());
    }
}
