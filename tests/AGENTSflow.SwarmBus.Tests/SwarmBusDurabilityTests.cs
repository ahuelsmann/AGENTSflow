using System.Globalization;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Mcp;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

[Collection("EnvVarTests")]
public sealed class SwarmBusDurabilityTests
{
    [Fact]
    public async Task SchemaMigrations_UpgradeLegacyV1AndV2DatabasesCleanlyAndIdempotently()
    {
        using var fx = new TempBusFixture();
        var v2DbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        var legacyCreatedIso = "2026-11-20T08:00:00.000Z";
        var futureIso = "2099-11-20T08:00:00.000Z";

        // Simulate a legacy v1/v2 swarm-bus-v2.db without schema_migrations, wake_state, flowdeck_*, or last_audit_sha.
        TempBusFixture.ExecuteRawSql(v2DbPath, $"""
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
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL,
              UNIQUE(workspace_id, path_pattern)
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
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, priority, status)
            VALUES ('{legacyCreatedIso}', 'codex', 'claude-opus', 'legacy-topic', 'Preserved legacy message', 'high', 'unread');
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('agentsflow', 'codex', 'src/Core', 77, '{legacyCreatedIso}', '{futureIso}');
            INSERT INTO project_state (workspace_id, active_goal, current_slice, decisions_json, updated_at_utc, updated_by)
            VALUES ('agentsflow', 'Ship #77', 'Migrations', '["Keep zero downtime"]', '{legacyCreatedIso}', 'codex');
            """);

        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var store1 = new SwarmBusStore(v2DbPath, new SwarmBusStoreOptions { TimeProvider = clock });

        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, store1.SchemaVersion);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, await store1.GetSchemaVersionAsync());

        var diag = await store1.GetSchemaDiagnosticsAsync();
        Assert.True(diag.IsConsistent);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, diag.UserVersion);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, diag.MigrationsTableVersion);

        var migrations = await store1.GetAppliedMigrationsAsync();
        Assert.Equal([1, 2, 3, 4, 5], migrations.Select(m => m.Version).ToArray());

        var status = await store1.GetStatusAsync(limit: 10, workspaceId: "agentsflow");
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, status.SchemaVersion);

        // Pre-existing data preserved across upgrade
        var unreadDefault = store1.GetInbox("claude-opus", unreadOnly: true, workspaceId: "default");
        var legacyMsg = Assert.Single(unreadDefault.Messages);
        Assert.Equal("Preserved legacy message", legacyMsg.Body);

        var activeLock = Assert.Single(store1.ListLocks("agentsflow"));
        Assert.Equal("src/Core", activeLock.PathPattern);

        // Expanded columns (last_audit_sha, lifecycle_phase) work immediately once auditing enters and 3-family audit PASS is verified
        store1.UpdateProjectState(new ProjectStateUpdateRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            LifecyclePhase: "auditing"));
        var syncRes = store1.UpdateProjectState(new ProjectStateUpdateRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            LifecyclePhase: "done",
            SolStatus: "pass",
            OpusStatus: "pass",
            GeminiStatus: "pass",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5",
            GeminiModel: "gemini-4-carbon-medium",
            LastAuditSha: "0123456789abcdef0123456789abcdef01234567"));
        Assert.True(syncRes.Ok);
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", syncRes.ProjectState!.LastAuditSha);

        // Second initialization at later time is completely idempotent (migration timestamps unchanged)
        clock.Advance(TimeSpan.FromHours(2));
        var store2 = new SwarmBusStore(v2DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, store2.GetSchemaVersion());
        var migrationsAfter = store2.GetAppliedMigrations();
        Assert.Equal(migrations.Select(m => m.AppliedAtUtc), migrationsAfter.Select(m => m.AppliedAtUtc));

        using var conn = OpenRawConnection(v2DbPath);
        using var pragmaCmd = conn.CreateCommand();
        pragmaCmd.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)SwarmBusConstants.CurrentSchemaVersion, Convert.ToInt64(pragmaCmd.ExecuteScalar(), CultureInfo.InvariantCulture));

        // Legacy DB created with auto_vacuum=NONE prunes rows cleanly and reports skipped_unsupported_auto_vacuum
        var legacyPrune = store2.PruneToByteBudget(messagesMaxBytes: 0, flowDeckHistoryMaxBytes: 0);
        Assert.False(legacyPrune.IncrementalVacuumRan);
        Assert.Equal("skipped_no_deletions", legacyPrune.VacuumStatus);

        var legacyAck = store2.SendMessage(new SwarmSendRequest("codex", "claude-opus", "drop", "acked-on-legacy"));
        store2.AckMessage(legacyAck.Id, "claude-opus");
        var legacyPrunedWithDrop = store2.PruneToByteBudget(messagesMaxBytes: 0);
        Assert.Equal(1, legacyPrunedWithDrop.PrunedMessages);
        Assert.False(legacyPrunedWithDrop.IncrementalVacuumRan);
        Assert.Equal("skipped_unsupported_auto_vacuum", legacyPrunedWithDrop.VacuumStatus);
    }

    [Fact]
    public void SchemaMigrations_FailClosedWhenDatabaseVersionExceedsSupportedOrMarkersDisagree()
    {
        using var fx = new TempBusFixture();
        var newerDbPath = Path.Combine(fx.RootPath, "newer-v2.db");
        TempBusFixture.ExecuteRawSql(newerDbPath, "PRAGMA user_version = 99;");

        var newerStore = new SwarmBusStore(newerDbPath);
        Assert.Throws<InvalidOperationException>(() => newerStore.EnsureInitialized());

        var mismatchDbPath = Path.Combine(fx.RootPath, "mismatch-v2.db");
        var validStore = new SwarmBusStore(mismatchDbPath);
        validStore.EnsureInitialized();
        TempBusFixture.ExecuteRawSql(mismatchDbPath, "PRAGMA user_version = 2;");

        var reopened = new SwarmBusStore(mismatchDbPath);
        var diag = reopened.GetSchemaDiagnostics();
        Assert.True(diag.IsConsistent); // Re-applying missing check bumped user_version back to 5

        TempBusFixture.ExecuteRawSql(mismatchDbPath, "PRAGMA user_version = 2;");
        Assert.Throws<InvalidOperationException>(() => reopened.GetSchemaVersion());

        // Rolling upgrade guard: if an external newer binary advances BOTH markers after this store initialized,
        // subsequent writes & reads on this already-initialized store must fail closed.
        TempBusFixture.ExecuteRawSql(mismatchDbPath, """
            PRAGMA user_version = 6;
            INSERT INTO schema_migrations (version, name, applied_at_utc)
            VALUES (6, 'future-migration', '2026-12-08T13:00:00.000Z');
            """);
        Assert.Throws<InvalidOperationException>(() => reopened.SendMessage(new SwarmSendRequest(
            "codex", "claude-opus", "blocked", "must-fail-closed")));
        Assert.Throws<InvalidOperationException>(() => reopened.GetSchemaVersion());
    }

    [Fact]
    public async Task PruneToByteBudget_PrunesOldestAckedAndTerminalHistoryWhilePreservingProtectedState()
    {
        using var fx = new TempBusFixture();
        var v2DbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));

        var origMsgEnv = Environment.GetEnvironmentVariable(SwarmBusConstants.MessagesMaxBytesEnvVar);
        var origFdEnv = Environment.GetEnvironmentVariable(SwarmBusConstants.FlowDeckMaxBytesEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(SwarmBusConstants.MessagesMaxBytesEnvVar, "400");
            Environment.SetEnvironmentVariable(SwarmBusConstants.FlowDeckMaxBytesEnvVar, "500");

            var store = new SwarmBusStore(v2DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
            Assert.Equal(400L, store.MessagesMaxBytes);
            Assert.Equal(500L, store.FlowDeckHistoryMaxBytes);

            // 1. Seed unread high-priority message (oldest, MUST NEVER be pruned) + 3 acked messages
            var unreadHigh = store.SendMessage(new SwarmSendRequest(
                From: "codex",
                To: "claude-opus",
                Topic: "urgent-alert",
                Body: new string('U', 180),
                Priority: "high",
                WorkspaceId: "agentsflow"));

            clock.Advance(TimeSpan.FromMinutes(1));
            var ackedOldest = store.SendMessage(new SwarmSendRequest(
                From: "codex",
                To: "claude-opus",
                Topic: "old-1",
                Body: new string('A', 150),
                WorkspaceId: "agentsflow"));
            store.AckMessage(ackedOldest.Id, "claude-opus");

            clock.Advance(TimeSpan.FromMinutes(1));
            var ackedMiddle = store.SendMessage(new SwarmSendRequest(
                From: "codex",
                To: "claude-opus",
                Topic: "old-2",
                Body: new string('B', 150),
                WorkspaceId: "agentsflow"));
            store.AckMessage(ackedMiddle.Id, "claude-opus");

            clock.Advance(TimeSpan.FromMinutes(1));
            var ackedNewest = store.SendMessage(new SwarmSendRequest(
                From: "codex",
                To: "claude-opus",
                Topic: "new-3",
                Body: new string('C', 80),
                WorkspaceId: "agentsflow"));
            store.AckMessage(ackedNewest.Id, "claude-opus");

            // 2. Active lock + project_state with last_audit_sha (MUST NEVER be pruned)
            var lockRes = store.ClaimLocks(new LockClaimRequest(
                Agent: "codex",
                Paths: ["src/AGENTSflow.SwarmBus.Core"],
                WorkspaceId: "agentsflow"));
            Assert.True(lockRes.Ok);

            store.UpdateProjectState(new ProjectStateUpdateRequest(
                WorkspaceId: "agentsflow",
                Agent: "codex",
                LifecyclePhase: "auditing"));
            store.UpdateProjectState(new ProjectStateUpdateRequest(
                WorkspaceId: "agentsflow",
                Agent: "codex",
                ActiveGoal: "Keep durable state",
                LifecyclePhase: "done",
                SolStatus: "pass",
                OpusStatus: "pass",
                GeminiStatus: "pass",
                SolModel: "gpt-6.2-sol",
                OpusModel: "claude-opus-5-5",
                GeminiModel: "gemini-4-carbon-medium",
                LastAuditSha: "abcdef0123456789abcdef0123456789abcdef01"));

            // 3. FlowDeck history: 2 unreferenced terminal turns + 1 terminal turn tied to pending approval + 1 running turn
            store.CreateOrEnsureFlowDeckThread(new FlowDeckThreadEnsureRequest(
                Title: "Durability Retention Thread",
                WorkspaceId: "agentsflow",
                ThreadId: "thr-ret-1"));

            var t1 = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
                ThreadId: "thr-ret-1",
                AgentId: "codex",
                TurnId: "turn-ret-1",
                SummaryMd: new string('1', 220))).Turn!;
            store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
                "thr-ret-1",
                t1.Id,
                "text_delta",
                JsonSerializer.Serialize(new { text = new string('e', 220) })));
            store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(t1.Id, "completed"));

            clock.Advance(TimeSpan.FromMinutes(1));
            var t2 = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
                ThreadId: "thr-ret-1",
                AgentId: "codex",
                TurnId: "turn-ret-2",
                SummaryMd: new string('2', 220))).Turn!;
            store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
                "thr-ret-1",
                t2.Id,
                "text_delta",
                JsonSerializer.Serialize(new { text = new string('f', 220) })));
            store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(t2.Id, "failed"));

            clock.Advance(TimeSpan.FromMinutes(1));
            var tPendingAppr = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
                ThreadId: "thr-ret-1",
                AgentId: "claude-opus",
                TurnId: "turn-ret-appr",
                SummaryMd: new string('P', 120))).Turn!;
            store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
                "thr-ret-1",
                tPendingAppr.Id,
                "status",
                """{"awaiting":"approval"}"""));
            store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(tPendingAppr.Id, "completed"));
            store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
                Kind: "plan_approval",
                RequestedBy: "claude-opus",
                Title: "Pending Approval Must Protect Turn",
                SubjectRef: "subj-77",
                SummaryMd: "Do not prune",
                WorkspaceId: "agentsflow",
                ThreadId: "thr-ret-1",
                TurnId: tPendingAppr.Id,
                ApprovalId: "appr-ret-open"));

            clock.Advance(TimeSpan.FromMinutes(1));
            var tRunning = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
                ThreadId: "thr-ret-1",
                AgentId: "gemini",
                TurnId: "turn-ret-running",
                Status: "running",
                SummaryMd: new string('R', 120))).Turn!;
            store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
                "thr-ret-1",
                tRunning.Id,
                "text_delta",
                """{"live":true}"""));

            // Invoke retention via --cli prune (reads env budgets!)
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = await CliRunner.RunAsync(store, ["prune"], stdout, stderr, CancellationToken.None);
            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, stderr.ToString());

            using var cliDoc = JsonDocument.Parse(stdout.ToString());
            var root = cliDoc.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean());
            Assert.True(root.GetProperty("prunedMessages").GetInt32() >= 2);
            Assert.True(root.GetProperty("prunedEvents").GetInt32() >= 2);
            Assert.True(root.GetProperty("prunedTurns").GetInt32() >= 1);
            Assert.True(root.GetProperty("remainingMessageBytes").GetInt64() <= 400L);
            Assert.True(root.GetProperty("remainingFlowDeckBytes").GetInt64() <= 500L);
            Assert.True(root.GetProperty("incrementalVacuumRan").GetBoolean());

            // Verify oldest acked messages were pruned while unread high-priority & newest acked (if within budget) remain
            var allMessages = store.GetInbox("claude-opus", unreadOnly: false, limit: 50, workspaceId: "agentsflow").Messages;
            Assert.Contains(allMessages, m => m.Id == unreadHigh.Id && m.Status == "unread" && m.Priority == "high");
            Assert.DoesNotContain(allMessages, m => m.Id == ackedOldest.Id);

            // Verify active lock, project_state/last_audit_sha, open approval, approval-linked turn, and running turn remain intact
            Assert.Single(store.ListLocks("agentsflow"));
            var synced = store.GetProjectSync(workspaceId: "agentsflow").ProjectState!;
            Assert.Equal("abcdef0123456789abcdef0123456789abcdef01", synced.LastAuditSha);
            Assert.NotNull(store.GetFlowDeckApproval("appr-ret-open"));
            Assert.NotNull(store.GetFlowDeckTurn(tPendingAppr.Id));
            Assert.NotNull(store.GetFlowDeckTurn(tRunning.Id));
            Assert.Null(store.GetFlowDeckTurn(t1.Id));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SwarmBusConstants.MessagesMaxBytesEnvVar, origMsgEnv);
            Environment.SetEnvironmentVariable(SwarmBusConstants.FlowDeckMaxBytesEnvVar, origFdEnv);
        }
    }

    [Fact]
    public async Task PruneToByteBudget_MeasuresMultiByteUtf8Accurately_BatchesLargeBacklogs_AndPreservesUnread()
    {
        using var fx = new TempBusFixture();
        var v2DbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        var store = new SwarmBusStore(v2DbPath, new SwarmBusStoreOptions
        {
            MessagesMaxBytes = 0,
            FlowDeckHistoryMaxBytes = 0,
        });

        var emojiBody = string.Concat(Enumerable.Repeat("🚀", 20)); // 80 UTF-8 bytes, 40 UTF-16 chars
        Assert.Equal(80, Encoding.UTF8.GetByteCount(emojiBody));
        var expectedSingleMsgBytes = Encoding.UTF8.GetByteCount("codex") +
                                     Encoding.UTF8.GetByteCount("claude-opus") +
                                     Encoding.UTF8.GetByteCount("keep") +
                                     Encoding.UTF8.GetByteCount(emojiBody);

        // Budget sits between UTF-16 char count (2*40+28=108 < 150) and UTF-8 byte count (2*98=196 > 150)
        var unread = store.SendMessage(new SwarmSendRequest("codex", "claude-opus", "keep", emojiBody, Priority: "high"));
        var acked = store.SendMessage(new SwarmSendRequest("codex", "claude-opus", "drop", emojiBody));
        store.AckMessage(acked.Id, "claude-opus");

        var boundaryReport = await store.PruneToByteBudgetAsync(messagesMaxBytes: 150);
        Assert.Equal(1, boundaryReport.PrunedMessages);
        Assert.Equal(expectedSingleMsgBytes, boundaryReport.RemainingMessageBytes);
        Assert.True(boundaryReport.IncrementalVacuumRan);
        Assert.Equal("completed", boundaryReport.VacuumStatus);

        var remaining = Assert.Single(store.GetInbox("claude-opus", unreadOnly: false).Messages);
        Assert.Equal(unread.Id, remaining.Id);

        // Verify batched pruning across >200 rows (225 acked messages)
        for (var i = 0; i < 225; i++)
        {
            var msg = store.SendMessage(new SwarmSendRequest("codex", "claude-opus", "batch", $"payload-{i:D3}-abcdefghij"));
            store.AckMessage(msg.Id, "claude-opus");
        }

        var batchReport = await store.PruneToByteBudgetAsync(messagesMaxBytes: 0);
        Assert.Equal(225, batchReport.PrunedMessages);
        Assert.Equal(expectedSingleMsgBytes, batchReport.RemainingMessageBytes);
    }

    [Fact]
    public void SealedAppendOnlyInvariants_RejectPayloadAndTerminalTurnMutations_WhileAllowingAckAndRetentionDelete()
    {
        using var fx = new TempBusFixture();
        var v2DbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var wakeStore = new SwarmBusStore(v2DbPath, new SwarmBusStoreOptions { TimeProvider = clock });

        var sent = wakeStore.SendMessage(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "sealed-topic",
            Body: "Original immutable body",
            Wake: true,
            WorkspaceId: "agentsflow"));

        // Legitimate wake-state and status/read transitions succeed under trg_messages_sealed_payload
        var leaseExpires = clock.GetUtcNow().AddSeconds(SwarmBusConstants.DefaultWakeAttemptTtlSeconds);
        Assert.True(wakeStore.CompleteWakeAttempt(sent.Id, ok: true, leaseExpires));

        var acked = wakeStore.AckMessage(sent.Id, "codex");
        Assert.True(acked.Ok);
        var store = wakeStore;

        // In-place mutation of message payload/sender/topic/created_at_utc is blocked by SQLite trigger
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithId(
            v2DbPath,
            "UPDATE messages SET body = 'tampered' WHERE id = @id",
            sent.Id));
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithId(
            v2DbPath,
            "UPDATE messages SET sender = 'spoofed' WHERE id = @id",
            sent.Id));
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithId(
            v2DbPath,
            "UPDATE messages SET topic = 'tampered-topic' WHERE id = @id",
            sent.Id));
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithId(
            v2DbPath,
            "UPDATE messages SET created_at_utc = '2020-01-01T00:00:00.000Z' WHERE id = @id",
            sent.Id));

        // Finalized flowdeck_turns and flowdeck_events cannot be mutated in-place
        store.CreateOrEnsureFlowDeckThread(new FlowDeckThreadEnsureRequest(
            Title: "Sealed FlowDeck Thread",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-sealed"));

        var turn = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-sealed",
            AgentId: "codex",
            TurnId: "turn-sealed-1")).Turn!;
        var appended = store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
            "thr-sealed",
            turn.Id,
            "status",
            """{"step":1}"""));

        // Event row is sealed append-only
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithId(
            v2DbPath,
            "UPDATE flowdeck_events SET payload_json = '{\"step\":999}' WHERE id = @id",
            appended.Event.Id));

        // Complete turn -> terminal status ('completed')
        var completed = store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(
            TurnId: turn.Id,
            Status: "completed",
            SummaryMd: "Final summary"));
        Assert.True(completed.Ok);

        // Store guard rejects re-completing / mutating terminal turn
        Assert.Throws<InvalidOperationException>(() => store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(
            TurnId: turn.Id,
            Status: "failed",
            SummaryMd: "Rewritten summary")));

        // Raw SQLite UPDATE on terminal turn payload/status is rejected by trigger
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithTextId(
            v2DbPath,
            "UPDATE flowdeck_turns SET summary_md = 'tampered' WHERE id = @id",
            turn.Id));
        Assert.Throws<SqliteException>(() => ExecuteRawSqlWithTextId(
            v2DbPath,
            "UPDATE flowdeck_turns SET status = 'running' WHERE id = @id",
            turn.Id));

        // Mixed-version rolling upgrade compatibility: pre-upgrade v4.6.0 updated_at_utc-only touch succeeds
        ExecuteRawSqlWithTextId(
            v2DbPath,
            "UPDATE flowdeck_turns SET updated_at_utc = '2026-12-08T12:05:00.000Z' WHERE id = @id",
            turn.Id);

        // Retention DELETE still succeeds cleanly on sealed acked messages & terminal turns/events
        var retention = store.PruneToByteBudget(messagesMaxBytes: 0, flowDeckHistoryMaxBytes: 0);
        Assert.Equal(1, retention.PrunedMessages);
        Assert.Equal(1, retention.PrunedEvents);
        Assert.Equal(1, retention.PrunedTurns);
    }

    private static SqliteConnection OpenRawConnection(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test helper invoked strictly with constant SQL literals.")]
    private static void ExecuteRawSqlWithId(string dbPath, string sql, long id)
    {
        using var conn = OpenRawConnection(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test helper invoked strictly with constant SQL literals.")]
    private static void ExecuteRawSqlWithTextId(string dbPath, string sql, string id)
    {
        using var conn = OpenRawConnection(dbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }
}
