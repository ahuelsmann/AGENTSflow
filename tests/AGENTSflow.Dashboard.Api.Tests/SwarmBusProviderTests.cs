using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Core.Wake;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SwarmBusProviderTests
{
    [Fact]
    public async Task ReturnsEmptyOkWhenSwarmBusDbDoesNotExist()
    {
        using var fx = new TempDashboardFixture();
        var missingDb = Path.Combine(fx.RootPath, "missing", "swarm-bus.db");
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            missingDb);

        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Equal(0, result.UnreadCount);
        Assert.Equal(0, result.ActiveLockCount);
        Assert.Empty(result.RecentMessages);
        Assert.Empty(result.ActiveLocks);
    }

    [Fact]
    public async Task ReadsMessagesAndFiltersExpiredLocksReadOnly()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus.db");
        var now = DateTimeOffset.UtcNow;
        var futureIso = now.AddMinutes(30).ToString("O");
        var pastIso = now.AddMinutes(-10).ToString("O");
        var createdIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL UNIQUE,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, pr_number, priority, status)
            VALUES ('{createdIso}', 'antigravity-gemini', 'codex', 'review-pass', 'P3 PASS on PR #541', 541, 'high', 'unread');
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, pr_number, priority, status, acked_by, acked_at_utc)
            VALUES ('{createdIso}', 'watchdog', 'claude-opus', 'CiOrSonarFailed', 'Sonar S6505 on PR #537', 537, 'high', 'acked', 'claude-opus', '{createdIso}');
            INSERT INTO locks (agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('codex', 'MOBAdemo/app/src/shell', 541, '{createdIso}', '{futureIso}');
            INSERT INTO locks (agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('claude-opus', 'expired/path', 536, '{pastIso}', '{pastIso}');
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            dbPath);

        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Equal(1, result.UnreadCount);
        Assert.Equal(2, result.RecentMessages.Count);
        Assert.Equal("watchdog", result.RecentMessages[0].Sender);
        Assert.Equal("antigravity-gemini", result.RecentMessages[1].Sender);
        Assert.Single(result.ActiveLocks);
        Assert.Equal("MOBAdemo/app/src/shell", result.ActiveLocks[0].PathPattern);
        Assert.Null(result.RecentMessages[0].WorkspaceId);
    }

    [Fact]
    public async Task ReadsProjectSubTasksIndependentlyAndToleratesMissingTableOrColumns()
    {
        using var fx = new TempDashboardFixture();
        var now = DateTimeOffset.UtcNow.ToString("O");
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-subtasks.db");
        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT, created_at_utc TEXT NOT NULL, sender TEXT NOT NULL, recipient TEXT NOT NULL,
              topic TEXT NOT NULL, body TEXT NOT NULL, pr_number INTEGER, issue_number INTEGER, priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER, status TEXT NOT NULL DEFAULT 'unread', acked_by TEXT, acked_at_utc TEXT);
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT, agent TEXT NOT NULL, path_pattern TEXT NOT NULL UNIQUE, pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL, expires_at_utc TEXT NOT NULL);
            CREATE TABLE project_subtasks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              issue_number INTEGER NULL,
              title TEXT NOT NULL,
              execution_mode TEXT NOT NULL DEFAULT 'parallel',
              status TEXT NOT NULL DEFAULT 'pending',
              assigned_family TEXT NOT NULL DEFAULT 'claude',
              assigned_model TEXT NULL,
              role TEXT NULL,
              owner_agent TEXT NULL,
              risk_class TEXT NOT NULL DEFAULT 'M',
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL
            );
            INSERT INTO project_subtasks (workspace_id, issue_number, title, execution_mode, status, assigned_family, assigned_model, risk_class, created_at_utc, updated_at_utc)
            VALUES ('agentsflow', 42, 'Schema', 'sequential', 'in_progress', 'openai', 'GPT-6.2 Sol', 'H', '{now}', '{now}');
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty, dbPath);
        var result = await new SwarmBusProvider().GetSwarmBusAsync(paths, CancellationToken.None);

        var task = Assert.Single(result.SubTasks!);
        Assert.Equal("agentsflow", task.WorkspaceId);
        Assert.Equal(42, task.IssueNumber);
        Assert.Equal("sequential", task.ExecutionMode);
        Assert.Equal("openai", task.AssignedFamily);
        Assert.Equal("H", task.RiskClass);

        var badDb = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-subtasks-bad.db");
        TempDashboardFixture.CreateSqliteDb(badDb, """
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT, created_at_utc TEXT NOT NULL, sender TEXT NOT NULL, recipient TEXT NOT NULL,
              topic TEXT NOT NULL, body TEXT NOT NULL, pr_number INTEGER, issue_number INTEGER, priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER, status TEXT NOT NULL DEFAULT 'unread', acked_by TEXT, acked_at_utc TEXT);
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT, agent TEXT NOT NULL, path_pattern TEXT NOT NULL UNIQUE, pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL, expires_at_utc TEXT NOT NULL);
            CREATE TABLE project_subtasks (id INTEGER PRIMARY KEY, title TEXT);
            """);
        var bad = await new SwarmBusProvider().GetSwarmBusAsync(paths with { SwarmBusDbPath = badDb }, CancellationToken.None);
        Assert.Empty(bad.SubTasks!);
        Assert.Equal("degraded", bad.Source.Status);
    }

    [Fact]
    public async Task ReadsWorkspaceIdFromV2DatabaseWhenColumnExists()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-v2.db");
        var now = DateTimeOffset.UtcNow;
        var futureIso = now.AddMinutes(30).ToString("O");
        var createdIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status)
            VALUES ('moneyflow', '{createdIso}', 'antigravity-gemini', 'codex', 'p2-moneyflow', 'MONEYflow msg', 'unread');
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('agentsflow', 'codex', 'src', 58, '{createdIso}', '{futureIso}');
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            dbPath);

        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Equal("moneyflow", Assert.Single(result.RecentMessages).WorkspaceId);
        Assert.Equal("agentsflow", Assert.Single(result.ActiveLocks).WorkspaceId);
    }

    [Fact]
    public async Task EvaluatesStuckHandoffsFromReadSnapshotWithoutExtraDbQueries()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-stuck.db");
        var fixedNow = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        var stuckIso = fixedNow.AddMinutes(-45).ToString("O");
        var freshIso = fixedNow.AddMinutes(-5).ToString("O");
        var ackedIso = fixedNow.AddMinutes(-2).ToString("O");

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, issue_number, status)
            VALUES ('agentsflow', '{stuckIso}', 'codex', 'antigravity-gemini', 'review-request', 'Please wake Nova', 106, 'unread');
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status)
            VALUES ('agentsflow', '{stuckIso}', 'agentsflow-watchdog', 'antigravity-gemini', 'watchdog-stuck-1', 'Self alert', 'unread');
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status, acked_by, acked_at_utc)
            VALUES ('agentsflow', '{stuckIso}', 'codex', 'antigravity-gemini', 'old-acked', 'Done', 'acked', 'antigravity-gemini', '{ackedIso}');
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status)
            VALUES ('agentsflow', '{freshIso}', 'codex', 'antigravity-gemini', 'fresh', 'Too new', 'unread');
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            dbPath);

        var spyReadModel = new CountingReadModel(new SqliteSwarmBusReadModel(new FixedTimeProvider(fixedNow)));
        var result = await new SwarmBusProvider(spyReadModel).GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal(1, spyReadModel.ReadCount);
        var alert = Assert.Single(result.StuckHandoffs!);
        Assert.Equal(1, alert.MessageId);
        Assert.Equal("agentsflow", alert.WorkspaceId);
        Assert.Equal("antigravity-gemini", alert.Recipient);
        Assert.Equal(106, alert.IssueNumber);
        Assert.Equal(45, alert.AgeMinutes);
        Assert.True(alert.RequiresManualWake);
        Assert.Equal("watchdog-stuck-1", alert.DeduplicationKey);
        Assert.Contains(result.RecentMessages, m => m.Status == "acked" && m.AckedAtUtc is not null);
    }

    [Fact]
    public async Task SurfacesSameCodexWakeHealthReasonsAsBusStatusWithoutLeakingThreadIdsOrContent()
    {
        var previousThreadEnv = Environment.GetEnvironmentVariable(CodexWakeDispatcher.CodexThreadIdEnvVar);
        var previousLegacyEnv = Environment.GetEnvironmentVariable("MOBADEV_CODEX_THREAD_ID");
        Environment.SetEnvironmentVariable(CodexWakeDispatcher.CodexThreadIdEnvVar, null);
        Environment.SetEnvironmentVariable("MOBADEV_CODEX_THREAD_ID", null);
        try
        {
            using var fx = new TempDashboardFixture();
            var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-wake-health.db");
            var store = new SwarmBusStore(dbPath, new SwarmBusStoreOptions
            {
                WakeDispatcher = (ctx, _) => Task.FromResult(new SwarmWakeResult(
                    Attempted: true,
                    Ok: false,
                    Target: ctx.Recipient,
                    ThreadId: ctx.CodexThreadId,
                    Reason: "cli_exit_nonzero",
                    Error: "Sensitive stderr output should never leak"))
            });

            // Workspace A: standing Codex session missing thread ID -> missing_or_expired_route
            await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
                WorkspaceId: "workspace-a",
                Agent: "codex",
                SessionId: null,
                Tool: "codex-cli",
                State: "idle"));

            // Workspace B: fresh Codex session + failed wake dispatch -> dispatch_failed
            await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
                WorkspaceId: "workspace-b",
                Agent: "codex",
                SessionId: "thread-dashboard-secret-b",
                Tool: "codex-cli",
                State: "building"));
            await store.SendMessageAsync(new SwarmSendRequest(
                From: "claude-opus",
                To: "codex",
                Topic: "handoff",
                Body: "Private message body should not leak into wake health",
                Wake: true,
                WorkspaceId: "workspace-b"));

            // Workspace C: fresh Codex session -> healthy
            await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
                WorkspaceId: "workspace-c",
                Agent: "codex",
                SessionId: "thread-dashboard-secret-c",
                Tool: "codex-cli",
                State: "idle"));

            var busStatusA = await store.GetStatusAsync(workspaceId: "workspace-a");
            var busStatusB = await store.GetStatusAsync(workspaceId: "workspace-b");
            var busStatusC = await store.GetStatusAsync(workspaceId: "workspace-c");

            var paths = new ResolvedDashboardPaths(
                fx.AgentsFlowPath,
                fx.MobaFlowPath,
                fx.ClaudeHomePath,
                fx.CodexHomePath,
                fx.AntigravityHomePath,
                fx.GeminiConfigPath,
                string.Empty,
                dbPath);

            var provider = new SwarmBusProvider();
            var dashboardBus = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

            Assert.NotNull(dashboardBus.CodexWakeHealth);
            Assert.Equal(CodexWakeHealthStatus.Unhealthy, dashboardBus.CodexWakeHealth!.Status);
            Assert.Equal(2, dashboardBus.CodexWakeHealth.UnhealthyWorkspaceCount);

            var byWs = dashboardBus.CodexWakeHealth.Workspaces.ToDictionary(w => w.WorkspaceId, StringComparer.Ordinal);
            Assert.Equal(busStatusA.CodexWakeHealth!.Reason, byWs["workspace-a"].Reason);
            Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, byWs["workspace-a"].Reason);
            Assert.Equal(busStatusB.CodexWakeHealth!.Reason, byWs["workspace-b"].Reason);
            Assert.Equal(CodexWakeHealthReason.DispatchFailed, byWs["workspace-b"].Reason);
            Assert.Equal("cli_exit_nonzero", byWs["workspace-b"].LastDispatchFailureCode);
            Assert.Equal(busStatusC.CodexWakeHealth!.Reason, byWs["workspace-c"].Reason);
            Assert.Equal(CodexWakeHealthReason.Healthy, byWs["workspace-c"].Reason);

            var serializedHealth = JsonSerializer.Serialize(dashboardBus.CodexWakeHealth);
            Assert.DoesNotContain("thread-dashboard-secret-b", serializedHealth, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("thread-dashboard-secret-c", serializedHealth, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Private message body should not leak", serializedHealth, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Sensitive stderr output", serializedHealth, StringComparison.OrdinalIgnoreCase);

            // Slice 2A: SwarmBusSessionInfo must never expose raw Codex/Antigravity thread UUIDs
            Assert.NotNull(dashboardBus.Sessions);
            var sessionsByWs = dashboardBus.Sessions!.ToDictionary(s => s.WorkspaceId, StringComparer.Ordinal);
            Assert.Null(sessionsByWs["workspace-a"].SessionId);
            Assert.False(sessionsByWs["workspace-a"].HasSessionId);
            Assert.Null(sessionsByWs["workspace-b"].SessionId);
            Assert.True(sessionsByWs["workspace-b"].HasSessionId);
            Assert.Null(sessionsByWs["workspace-c"].SessionId);
            Assert.True(sessionsByWs["workspace-c"].HasSessionId);

            var serializedSessions = JsonSerializer.Serialize(dashboardBus.Sessions);
            Assert.DoesNotContain("thread-dashboard-secret-b", serializedSessions, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("thread-dashboard-secret-c", serializedSessions, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CodexWakeDispatcher.CodexThreadIdEnvVar, previousThreadEnv);
            Environment.SetEnvironmentVariable("MOBADEV_CODEX_THREAD_ID", previousLegacyEnv);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class CountingReadModel(ISwarmBusReadModel inner) : ISwarmBusReadModel
    {
        public int ReadCount { get; private set; }

        public Task<SwarmBusReadSnapshot> ReadSnapshotAsync(string? databasePath, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return inner.ReadSnapshotAsync(databasePath, cancellationToken);
        }

        public FlowDeckReadSnapshot GetFlowDeckSnapshot(string? workspaceFilter = null, int threadLimit = 25, int recentTurnLimit = 60) =>
            inner.GetFlowDeckSnapshot(workspaceFilter, threadLimit, recentTurnLimit);

        public Task<FlowDeckReadSnapshot> GetFlowDeckSnapshotAsync(string? databasePath, string? workspaceFilter = null, int threadLimit = 25, int recentTurnLimit = 60, CancellationToken cancellationToken = default) =>
            inner.GetFlowDeckSnapshotAsync(databasePath, workspaceFilter, threadLimit, recentTurnLimit, cancellationToken);

        public FlowDeckThreadEventsSnapshot GetFlowDeckThreadEvents(string threadId, long afterSeq = 0, int limit = 200) =>
            inner.GetFlowDeckThreadEvents(threadId, afterSeq, limit);

        public Task<FlowDeckThreadEventsSnapshot> GetFlowDeckThreadEventsAsync(string? databasePath, string threadId, long afterSeq = 0, int limit = 200, CancellationToken cancellationToken = default) =>
            inner.GetFlowDeckThreadEventsAsync(databasePath, threadId, afterSeq, limit, cancellationToken);
    }
}
