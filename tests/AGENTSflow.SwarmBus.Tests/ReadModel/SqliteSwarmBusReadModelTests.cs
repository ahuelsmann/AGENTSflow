using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests.ReadModel;

public sealed class SqliteSwarmBusReadModelTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ReadSnapshotAsync_WhenPathIsNullOrWhitespace_ReturnsEmptyUninitializedSnapshotAtProviderTime(string? dbPath)
    {
        var fixedNow = new DateTimeOffset(2026, 12, 1, 22, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(fixedNow);
        var readModel = new SqliteSwarmBusReadModel(clock);

        var snapshot = await readModel.ReadSnapshotAsync(dbPath, CancellationToken.None);

        Assert.Equal(fixedNow, snapshot.GeneratedAtUtc);
        Assert.Equal("ok", snapshot.Source.Status);
        Assert.Equal(fixedNow, snapshot.Source.UpdatedAtUtc);
        Assert.Equal("Swarm bus not initialized yet.", snapshot.Source.Notice);
        Assert.Equal(0, snapshot.UnreadCount);
        Assert.Equal(0, snapshot.ActiveLockCount);
        Assert.Empty(snapshot.RecentMessages);
        Assert.Empty(snapshot.ActiveLocks);
        Assert.Empty(snapshot.Sessions);
        Assert.Empty(snapshot.Projects);
        Assert.Empty(snapshot.QueuedIdeas);
        Assert.Empty(snapshot.SubTasks);
    }

    [Fact]
    public async Task ReadSnapshotAsync_WhenDatabaseFileDoesNotExist_ReturnsEmptyUninitializedSnapshot()
    {
        using var fx = new TempBusFixture();
        var missingDbPath = Path.Combine(fx.RootPath, "missing", "swarm-bus-v2.db");
        var fixedNow = new DateTimeOffset(2026, 12, 1, 22, 15, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(fixedNow);
        var readModel = new SqliteSwarmBusReadModel(clock);

        var snapshot = await readModel.ReadSnapshotAsync(missingDbPath, CancellationToken.None);

        Assert.Equal(fixedNow, snapshot.GeneratedAtUtc);
        Assert.Equal("ok", snapshot.Source.Status);
        Assert.Empty(snapshot.RecentMessages);
        Assert.Empty(snapshot.ActiveLocks);
        Assert.Empty(snapshot.Sessions);
        Assert.Empty(snapshot.Projects);
        Assert.Empty(snapshot.QueuedIdeas);
        Assert.Empty(snapshot.SubTasks);
    }

    [Fact]
    public async Task ReadSnapshotAsync_EvaluatesLockExpirySessionStalenessAndLeadLeaseDeterministicallyViaTimeProvider()
    {
        using var fx = new TempBusFixture();
        var t0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(t0);
        var readModel = new SqliteSwarmBusReadModel(clock);

        var claimedIso = FormatIso(t0.AddMinutes(-5));
        var lockExpiresAtT5 = FormatIso(t0.AddMinutes(5));
        var lockExpiresAtT20 = FormatIso(t0.AddMinutes(20));
        var sessionExpiresAtT10 = FormatIso(t0.AddMinutes(10));
        var leadExpiresAtT15 = FormatIso(t0.AddMinutes(15));

        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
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
              acked_by TEXT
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
            CREATE TABLE agent_sessions (
              workspace_id TEXT NOT NULL,
              agent TEXT NOT NULL COLLATE NOCASE,
              session_id TEXT,
              tool TEXT,
              model TEXT,
              state TEXT NOT NULL DEFAULT 'idle',
              activity TEXT,
              issue_number INTEGER,
              branch TEXT,
              registered_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL,
              activity_expires_utc TEXT,
              PRIMARY KEY (workspace_id, agent)
            );
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL
            );

            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES
              ('agentsflow', 'codex', 'src/short-lease', 71, '{claimedIso}', '{lockExpiresAtT5}'),
              ('agentsflow', 'claude-opus', 'src/long-lease', 71, '{claimedIso}', '{lockExpiresAtT20}');

            INSERT INTO agent_sessions (
              workspace_id, agent, session_id, tool, model, state, activity, issue_number, branch,
              registered_at_utc, updated_at_utc, activity_expires_utc)
            VALUES (
              'agentsflow', 'codex', 'sess-1', 'ChatGPT Codex', 'GPT-6.2 Sol', 'building', 'Slice 6 read model', 71,
              'feat/rf01-slice6-read-model', '{claimedIso}', '{claimedIso}', '{sessionExpiresAtT10}');

            INSERT INTO project_state (
              workspace_id, active_goal, current_slice, lead_agent, lead_lease_expires_utc, decisions_json, updated_at_utc, updated_by)
            VALUES (
              'agentsflow', 'RF-01', 'Slice 6', 'codex', '{leadExpiresAtT15}', '["Typed ISwarmBusReadModel"]', '{claimedIso}', 'codex');
            """);

        // At t0: both locks active, session is 'building', lead baton is active
        var atT0 = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);
        Assert.Equal(t0, atT0.GeneratedAtUtc);
        Assert.Equal(2, atT0.ActiveLockCount);
        Assert.Equal(2, atT0.ActiveLocks.Count);
        Assert.Equal("building", Assert.Single(atT0.Sessions).EffectiveState);
        Assert.True(Assert.Single(atT0.Projects).IsLeadActive);

        // At t0 + 5m (exact lock boundary expiresAt <= now): short lock expires, session & lead still active
        clock.Advance(TimeSpan.FromMinutes(5));
        var atT5 = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);
        Assert.Equal(1, atT5.ActiveLockCount);
        Assert.Equal("src/long-lease", Assert.Single(atT5.ActiveLocks).PathPattern);
        Assert.Equal("building", Assert.Single(atT5.Sessions).EffectiveState);
        Assert.True(Assert.Single(atT5.Projects).IsLeadActive);

        // At t0 + 10m (exact session boundary activityExpiresUtc <= now): session degrades to idle, raw State preserved
        clock.Advance(TimeSpan.FromMinutes(5));
        var atT10 = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);
        var staleSession = Assert.Single(atT10.Sessions);
        Assert.Equal("building", staleSession.State);
        Assert.Equal("idle", staleSession.EffectiveState);
        Assert.True(Assert.Single(atT10.Projects).IsLeadActive);

        // At t0 + 15m (exact lead boundary leadLeaseExpiresUtc <= now): lead baton becomes inactive
        clock.Advance(TimeSpan.FromMinutes(5));
        var atT15 = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);
        Assert.False(Assert.Single(atT15.Projects).IsLeadActive);
    }

    [Fact]
    public async Task ReadSnapshotAsync_CanonicalizesLegacyAliasesDeduplicatesWorkspaceRowsAndAttachesSubTasks()
    {
        using var fx = new TempBusFixture();
        var now = new DateTimeOffset(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        var readModel = new SqliteSwarmBusReadModel(clock);

        var olderIso = FormatIso(now.AddMinutes(-10));
        var newerIso = FormatIso(now.AddMinutes(-1));
        var futureIso = FormatIso(now.AddMinutes(30));

        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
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
              acked_by TEXT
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
            CREATE TABLE agent_sessions (
              workspace_id TEXT NOT NULL,
              agent TEXT NOT NULL COLLATE NOCASE,
              state TEXT NOT NULL DEFAULT 'idle',
              registered_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL,
              activity_expires_utc TEXT,
              PRIMARY KEY (workspace_id, agent)
            );
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL,
              lifecycle_phase TEXT NOT NULL DEFAULT 'plan',
              round_number INTEGER NOT NULL DEFAULT 1,
              sol_round_status TEXT NOT NULL DEFAULT 'pending',
              opus_round_status TEXT NOT NULL DEFAULT 'pending',
              gemini_round_status TEXT NOT NULL DEFAULT 'pending'
            );
            CREATE TABLE project_ideas (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              title TEXT NOT NULL,
              details TEXT,
              priority INTEGER NOT NULL DEFAULT 2,
              status TEXT NOT NULL DEFAULT 'queued',
              issue_number INTEGER,
              created_by TEXT NOT NULL,
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL
            );
            CREATE TABLE project_subtasks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              issue_number INTEGER,
              title TEXT NOT NULL,
              execution_mode TEXT NOT NULL DEFAULT 'parallel',
              status TEXT NOT NULL DEFAULT 'pending',
              assigned_family TEXT NOT NULL DEFAULT 'claude',
              assigned_model TEXT,
              role TEXT,
              owner_agent TEXT,
              risk_class TEXT NOT NULL DEFAULT 'M',
              updated_at_utc TEXT NOT NULL
            );

            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status)
            VALUES
              ('mobadev', '{newerIso}', 'codex', 'claude-opus', 'review', 'Legacy mobadev message', 'unread'),
              ('SentiX', '{newerIso}', 'antigravity-gemini', 'codex', 'sync', 'Legacy sentix message', 'acked');

            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('AiSwarmX', 'codex', 'src/**', 71, '{newerIso}', '{futureIso}');

            INSERT INTO agent_sessions (workspace_id, agent, state, registered_at_utc, updated_at_utc, activity_expires_utc)
            VALUES
              ('mobadev', 'codex', 'planning', '{olderIso}', '{olderIso}', '{futureIso}'),
              ('agentsflow', 'codex', 'building', '{olderIso}', '{newerIso}', '{futureIso}'),
              ('SentiX', 'claude-opus', 'reviewing', '{newerIso}', '{newerIso}', '{futureIso}');

            INSERT INTO project_state (
              workspace_id, active_goal, current_slice, lead_agent, lead_lease_expires_utc, decisions_json,
              updated_at_utc, updated_by, lifecycle_phase, round_number, sol_round_status, opus_round_status, gemini_round_status)
            VALUES
              ('mobadev', 'Legacy goal', 'Legacy slice', 'codex', '{futureIso}', '["Legacy"]', '{olderIso}', 'codex', 'plan', 1, 'pending', 'pending', 'pending'),
              ('agentsflow', 'Ship RF-01', 'Slice 6', 'antigravity-gemini', '{futureIso}', '["Unify aliases"]', '{newerIso}', 'antigravity-gemini', 'implement', 2, 'pass', 'active', 'active'),
              ('SentiX', 'Telemetry v2', 'Slice 1', NULL, NULL, '[]', '{newerIso}', 'codex', 'plan', 1, 'pending', 'pending', 'pending');

            INSERT INTO project_ideas (workspace_id, title, details, priority, status, issue_number, created_by, created_at_utc, updated_at_utc)
            VALUES
              ('AiSwarmX', 'Consolidate read model', 'Move SQL into Core', 1, 'queued', 71, 'claude-opus', '{newerIso}', '{newerIso}'),
              ('SentiX', 'Shipped idea', NULL, 0, 'done', NULL, 'codex', '{olderIso}', '{olderIso}');

            INSERT INTO project_subtasks (workspace_id, issue_number, title, execution_mode, status, assigned_family, assigned_model, risk_class, updated_at_utc)
            VALUES
              ('mobadev', 71, 'Consolidate WorkspaceIdAliases', 'sequential', 'done', 'gemini', 'Gemini 4 Carbon', 'M', '{olderIso}'),
              ('AiSwarmX', 71, 'Extract SqliteSwarmBusReadModel', 'sequential', 'in_progress', 'gemini', 'Gemini 4 Carbon', 'M', '{newerIso}'),
              ('SentiX', 12, 'Backtest pipeline', 'parallel', 'pending', 'openai', 'GPT-6.2 Sol', 'L', '{newerIso}');
            """);

        var snapshot = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);

        Assert.Equal("ok", snapshot.Source.Status);
        Assert.Equal(1, snapshot.UnreadCount);

        // Messages & locks canonicalized
        Assert.Equal(["moneyflow", "agentsflow"], snapshot.RecentMessages.Select(m => m.WorkspaceId ?? string.Empty).ToArray());
        Assert.Equal("agentsflow", Assert.Single(snapshot.ActiveLocks).WorkspaceId);

        // Duplicate 'mobadev' + 'agentsflow' sessions for 'codex' collapse to the newer canonical row
        Assert.Equal(2, snapshot.Sessions.Count);
        var agentsFlowSession = Assert.Single(snapshot.Sessions, s => s.WorkspaceId == "agentsflow");
        Assert.Equal("building", agentsFlowSession.EffectiveState);
        Assert.Single(snapshot.Sessions, s => s.WorkspaceId == "moneyflow");

        // Duplicate 'mobadev' + 'agentsflow' project_state rows collapse to canonical 'agentsflow', with sub-tasks attached!
        Assert.Equal(2, snapshot.Projects.Count);
        var agentsFlowProject = Assert.Single(snapshot.Projects, p => p.WorkspaceId == "agentsflow");
        Assert.Equal("Ship RF-01", agentsFlowProject.ActiveGoal);
        Assert.Equal("implement", agentsFlowProject.RoundState.LifecyclePhase);
        Assert.Equal(2, agentsFlowProject.RoundState.RoundNumber);
        Assert.Equal(2, agentsFlowProject.SubTasks.Count);
        Assert.All(agentsFlowProject.SubTasks, t => Assert.Equal("agentsflow", t.WorkspaceId));

        var moneyFlowProject = Assert.Single(snapshot.Projects, p => p.WorkspaceId == "moneyflow");
        Assert.Equal("Backtest pipeline", Assert.Single(moneyFlowProject.SubTasks).Title);

        // Queued ideas filtered & canonicalized
        var idea = Assert.Single(snapshot.QueuedIdeas);
        Assert.Equal("agentsflow", idea.WorkspaceId);
        Assert.Equal("Consolidate read model", idea.Title);
    }

    [Fact]
    public async Task ReadSnapshotAsync_IsolatesPerTableSchemaDriftWithoutLosingMessagesLocksOrValidTables()
    {
        using var fx = new TempBusFixture();
        var now = new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        var readModel = new SqliteSwarmBusReadModel(clock);
        var nowIso = FormatIso(now);
        var futureIso = FormatIso(now.AddMinutes(20));

        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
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
              acked_by TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            CREATE TABLE agent_sessions (
              workspace_id TEXT NOT NULL,
              agent TEXT NOT NULL
            );
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{nowIso}', 'codex', 'claude-opus', 'handoff', 'Legacy schema msg', 'unread');
            INSERT INTO locks (agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('codex', 'src', 71, '{nowIso}', '{futureIso}');
            """);

        var snapshot = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);

        Assert.Equal("degraded", snapshot.Source.Status);
        Assert.Contains("agent_sessions schema missing required columns.", snapshot.Source.Notice, StringComparison.Ordinal);
        var msg = Assert.Single(snapshot.RecentMessages);
        Assert.Null(msg.WorkspaceId);
        var lease = Assert.Single(snapshot.ActiveLocks);
        Assert.Null(lease.WorkspaceId);
        Assert.Empty(snapshot.Sessions);
    }

    [Theory]
    [InlineData("agentsflow", "agentsflow", true, false, false)]
    [InlineData(" mobadev ", "agentsflow", true, false, false)]
    [InlineData("AiSwarmX", "agentsflow", true, false, false)]
    [InlineData("moneyflow", "moneyflow", false, true, false)]
    [InlineData(" SentiX ", "moneyflow", false, true, false)]
    [InlineData("Civitas", "civitas", false, false, true)]
    [InlineData("MOBAflow", "mobaflow", false, false, false)]
    [InlineData(null, "", false, false, false)]
    [InlineData("   ", "", false, false, false)]
    public void WorkspaceIdAliases_NormalizeAndPredicates_HandleCanonicalAndLegacyValues(
        string? input,
        string expectedNormalized,
        bool expectedAgentsFlow,
        bool expectedMoneyFlow,
        bool expectedCivitas)
    {
        Assert.Equal(expectedNormalized, WorkspaceIdAliases.Normalize(input));
        Assert.Equal(expectedAgentsFlow, WorkspaceIdAliases.IsAgentsFlow(input));
        Assert.Equal(expectedMoneyFlow, WorkspaceIdAliases.IsMoneyFlow(input));
        Assert.Equal(expectedCivitas, WorkspaceIdAliases.IsCivitas(input));
    }

    [Fact]
    public void WorkspaceIdAliases_ConstantsRepositoryMappingAndCheckoutFolders_AreConsistent()
    {
        Assert.Equal("mobaflow", WorkspaceIdAliases.MobaFlow);
        Assert.Equal("agentsflow", WorkspaceIdAliases.AgentsFlow);
        Assert.Equal("moneyflow", WorkspaceIdAliases.MoneyFlow);
        Assert.Equal("civitas", WorkspaceIdAliases.Civitas);

        Assert.Equal("ahuelsmann/AGENTSflow", WorkspaceIdAliases.MapGitHubRepository(" ahuelsmann/MOBAdev "));
        Assert.Equal("ahuelsmann/AGENTSflow", WorkspaceIdAliases.MapGitHubRepository("ahuelsmann/AISwarmX"));
        Assert.Equal("ahuelsmann/MONEYflow", WorkspaceIdAliases.MapGitHubRepository("AHUELSMANN/sentix"));
        Assert.Equal("ahuelsmann/MOBAflow", WorkspaceIdAliases.MapGitHubRepository("ahuelsmann/MOBAflow"));
        Assert.Throws<ArgumentNullException>(() => WorkspaceIdAliases.MapGitHubRepository(null!));

        Assert.Equal(["MOBAdev", "AiSwarmX"], WorkspaceIdAliases.GetLegacyCheckoutFolderNames("AGENTSflow"));
        Assert.Equal(["SentiX"], WorkspaceIdAliases.GetLegacyCheckoutFolderNames("MONEYflow"));
        Assert.Empty(WorkspaceIdAliases.GetLegacyCheckoutFolderNames("Civitas"));
        Assert.Throws<ArgumentNullException>(() => WorkspaceIdAliases.GetLegacyCheckoutFolderNames(null!));

        Assert.Contains("MOBAflow", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("AGENTSflow", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("MONEYflow", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("Civitas", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("MOBAdev", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("AiSwarmX", WorkspaceIdAliases.KnownCheckoutFolderNames);
        Assert.Contains("SentiX", WorkspaceIdAliases.KnownCheckoutFolderNames);
    }

    [Fact]
    public async Task ReadSnapshotAsync_ReadsAuditingPhaseAndLastAuditMetadata()
    {
        using var fx = new TempBusFixture();
        var now = new DateTimeOffset(2026, 12, 6, 21, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        var readModel = new SqliteSwarmBusReadModel(clock);
        var nowIso = FormatIso(now);

        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT, workspace_id TEXT NOT NULL DEFAULT 'default',
              created_at_utc TEXT NOT NULL, sender TEXT NOT NULL, recipient TEXT NOT NULL,
              topic TEXT NOT NULL, body TEXT NOT NULL, pr_number INTEGER, issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal', reply_to_id INTEGER, status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT, acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT, workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL, path_pattern TEXT NOT NULL, pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL, expires_at_utc TEXT NOT NULL
            );
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL,
              lifecycle_phase TEXT NOT NULL DEFAULT 'plan',
              round_number INTEGER NOT NULL DEFAULT 1,
              sol_round_status TEXT NOT NULL DEFAULT 'pending',
              opus_round_status TEXT NOT NULL DEFAULT 'pending',
              gemini_round_status TEXT NOT NULL DEFAULT 'pending',
              last_audit_sha TEXT,
              last_audit_at_utc TEXT
            );
            INSERT INTO project_state (
              workspace_id, active_goal, updated_at_utc, updated_by,
              lifecycle_phase, round_number, sol_round_status, opus_round_status, gemini_round_status,
              last_audit_sha, last_audit_at_utc)
            VALUES (
              'agentsflow', 'System Audit #73', '{nowIso}', 'antigravity-gemini',
              'auditing', 1, 'active', 'active', 'pass',
              '591760b', '{nowIso}');
            """);

        var snapshot = await readModel.ReadSnapshotAsync(fx.DbPath, CancellationToken.None);
        Assert.Equal("ok", snapshot.Source.Status);
        var project = Assert.Single(snapshot.Projects);
        Assert.Equal("auditing", project.RoundState.LifecyclePhase);
        Assert.Equal("591760b", project.LastAuditSha);
        Assert.Equal(now, project.LastAuditAtUtc);
    }

    private static string FormatIso(DateTimeOffset value) =>
        value.ToString("O", CultureInfo.InvariantCulture);
}
