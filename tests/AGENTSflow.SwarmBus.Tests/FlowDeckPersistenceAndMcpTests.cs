using System.Reflection;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Mcp;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class FlowDeckPersistenceAndMcpTests
{
    [Fact]
    public void EnsureFlowDeckSchema_OnExistingV22Database_IsAdditiveAndIdempotent()
    {
        using var fx = new TempBusFixture();
        SeedRawV22DatabaseWithoutFlowDeck(fx.DbPath);

        var store = fx.CreateStore();
        store.EnsureFlowDeckSchema();
        store.EnsureFlowDeckSchema(); // Idempotent second invocation

        using var conn = OpenRawReadOnly(fx.DbPath);
        string[] expectedTables =
        [
            "flowdeck_threads",
            "flowdeck_turns",
            "flowdeck_events",
            "flowdeck_approvals",
            "flowdeck_commands",
        ];

        foreach (var table in expectedTables)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
            cmd.Parameters.AddWithValue("@name", table);
            Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
        }

        using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'idx_flowdeck_events_thread_seq'";
            Assert.Equal(1L, (long)idxCmd.ExecuteScalar()!);
        }

        // Pre-existing v2.2 message row remains intact
        var inbox = store.GetInbox("codex", unreadOnly: true, limit: 10, workspaceId: "agentsflow");
        Assert.Single(inbox.Messages);
        Assert.Equal("pre-flowdeck-v22", inbox.Messages[0].Topic);
    }

    [Fact]
    public void FlowDeckSchema_EnforcesAllSqliteCheckConstraints()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        store.EnsureFlowDeckSchema();

        const string nowIso = "2026-12-02T18:00:00.000Z";

        // Invalid flowdeck_threads.status
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO flowdeck_threads (id, workspace_id, title, status, created_at_utc, updated_at_utc, last_seq)
            VALUES ('thr-bad', 'agentsflow', 'Bad Thread', 'closed', '{nowIso}', '{nowIso}', 0);
            """));

        // Valid thread for downstream turn/event checks
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO flowdeck_threads (id, workspace_id, title, status, created_at_utc, updated_at_utc, last_seq)
            VALUES ('thr-ok', 'agentsflow', 'Valid Thread', 'open', '{nowIso}', '{nowIso}', 1);
            """);

        // Invalid flowdeck_turns.role
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO flowdeck_turns (id, thread_id, workspace_id, seq, role, agent_id, status, created_at_utc, updated_at_utc)
            VALUES ('turn-bad-role', 'thr-ok', 'agentsflow', 1, 'moderator', 'codex', 'running', '{nowIso}', '{nowIso}');
            """));

        // Invalid flowdeck_turns.status
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO flowdeck_turns (id, thread_id, workspace_id, seq, role, agent_id, status, created_at_utc, updated_at_utc)
            VALUES ('turn-bad-status', 'thr-ok', 'agentsflow', 1, 'agent', 'codex', 'paused', '{nowIso}', '{nowIso}');
            """));

        // Invalid flowdeck_events.kind
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $$"""
            INSERT INTO flowdeck_events (thread_id, turn_id, seq, kind, payload_json, truncated, created_at_utc)
            VALUES ('thr-ok', 'turn-ok', 2, 'heartbeat', '{}', 0, '{{nowIso}}');
            """));

        // Invalid flowdeck_approvals.kind
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $$"""
            INSERT INTO flowdeck_approvals (
                id, workspace_id, kind, requested_by, title, subject_ref, summary_md, payload_json, status, created_at_utc, expires_at_utc, version)
            VALUES (
                'appr-bad-kind', 'agentsflow', 'self_merge', 'codex', 'Bad', 'ref-1', 'Summary', '{}', 'pending', '{{nowIso}}', '{{nowIso}}', 1);
            """));

        // Invalid flowdeck_approvals.status
        Assert.Throws<SqliteException>(() => TempBusFixture.ExecuteRawSql(fx.DbPath, $$"""
            INSERT INTO flowdeck_approvals (
                id, workspace_id, kind, requested_by, title, subject_ref, summary_md, payload_json, status, created_at_utc, expires_at_utc, version)
            VALUES (
                'appr-bad-status', 'agentsflow', 'plan_approval', 'codex', 'Bad', 'ref-1', 'Summary', '{}', 'cancelled', '{{nowIso}}', '{{nowIso}}', 1);
            """));
    }

    [Fact]
    public void StartTurnIdempotency_MonotonicEvents_PayloadTruncation_AndRetentionPruneWork()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        var threadRes = store.CreateOrEnsureFlowDeckThread(new FlowDeckThreadEnsureRequest(
            Title: "Issue #70 Slice 3 Core Persistence",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-70",
            IssueNumber: 70));
        Assert.True(threadRes.Created);
        Assert.Equal(0L, threadRes.Thread.LastSeq);

        // Duplicate ensure is idempotent
        var ensuredAgain = store.CreateOrEnsureFlowDeckThread(new FlowDeckThreadEnsureRequest(
            Title: "Issue #70 Slice 3 Core Persistence",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-70"));
        Assert.False(ensuredAgain.Created);

        // Start turn with command_id, then retry exact same command_id -> idempotent no-op!
        var turn1 = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-70",
            AgentId: "codex",
            Role: "agent",
            TurnId: "turn-70-1",
            CommandId: "cmd-70-start-1",
            Family: "openai",
            Model: "GPT-6.2 Sol",
            WorktreeSlug: "70-slice3-core-persistence"));
        Assert.True(turn1.Ok);
        Assert.False(turn1.Deduplicated);
        Assert.Equal(1L, turn1.Turn!.Seq);

        var turnDup = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-70",
            AgentId: "codex",
            Role: "agent",
            TurnId: "turn-70-different-id",
            CommandId: "cmd-70-start-1"));
        Assert.True(turnDup.Ok);
        Assert.True(turnDup.Deduplicated);
        Assert.Equal("turn-70-1", turnDup.Turn!.Id);
        Assert.Equal(1L, turnDup.Turn.Seq);
        Assert.Equal(1L, store.GetFlowDeckThread("thr-70")!.LastSeq);

        // Cross-thread or cross-workspace reuse of an existing command_id is rejected
        Assert.Throws<InvalidOperationException>(() => store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-other",
            AgentId: "codex",
            CommandId: "cmd-70-start-1")));
        Assert.Throws<InvalidOperationException>(() => store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-70",
            WorkspaceId: "unrelated-workspace",
            AgentId: "codex",
            CommandId: "cmd-70-start-1")));

        // Normal <= 64 KiB event at t0
        var ev1 = store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
            ThreadId: "thr-70",
            TurnId: "turn-70-1",
            Kind: "status",
            PayloadJson: """{"phase":"building","progress":0.5}"""));
        Assert.False(ev1.Event.Truncated);
        Assert.Equal(2L, ev1.Event.Seq);

        // Advance clock 10 days and append an oversized > 64 KiB multi-byte UTF-8 event
        clock.Advance(TimeSpan.FromDays(10));
        var hugeText = string.Concat(Enumerable.Repeat("🚀FlowDeck-UTF8-Boundary-", 4000)); // > 100 KiB UTF-8
        var hugePayload = JsonSerializer.Serialize(new { delta = hugeText });
        Assert.True(Encoding.UTF8.GetByteCount(hugePayload) > FlowDeckConstants.MaxEventPayloadUtf8Bytes);

        var ev2 = store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
            ThreadId: "thr-70",
            TurnId: "turn-70-1",
            Kind: "text_delta",
            PayloadJson: hugePayload));
        Assert.True(ev2.Event.Truncated);
        Assert.Equal(3L, ev2.Event.Seq);
        Assert.True(Encoding.UTF8.GetByteCount(ev2.Event.PayloadJson) <= FlowDeckConstants.MaxEventPayloadUtf8Bytes);
        using (var truncatedDoc = JsonDocument.Parse(ev2.Event.PayloadJson))
        {
            Assert.True(truncatedDoc.RootElement.GetProperty("truncated").GetBoolean());
            Assert.True(truncatedDoc.RootElement.GetProperty("originalBytes").GetInt32() > FlowDeckConstants.MaxEventPayloadUtf8Bytes);
        }

        var completed = store.CompleteFlowDeckTurn(new FlowDeckTurnCompleteRequest(
            TurnId: "turn-70-1",
            Status: "completed",
            ExitCode: 0,
            SummaryMd: "Slice 3 green."));
        Assert.True(completed.Ok);
        Assert.Equal("completed", completed.Turn!.Status);
        Assert.Equal(0, completed.Turn.ExitCode);

        // Prune events older than 7 days -> ev1 (10 days old) is pruned, ev2 (0 days old) survives
        var pruneRes = store.PruneExpiredFlowDeckEvents(TimeSpan.FromDays(7));
        Assert.True(pruneRes.Ok);
        Assert.Equal(1, pruneRes.DeletedEvents);

        var readModel = new SqliteSwarmBusReadModel(clock) { DatabasePath = fx.DbPath };
        var remainingEvents = readModel.GetFlowDeckThreadEvents("thr-70", afterSeq: 0, limit: 50);
        var singleSurvivor = Assert.Single(remainingEvents.Events);
        Assert.Equal(3L, singleSurvivor.Seq);
        Assert.True(singleSurvivor.Truncated);
    }

    [Fact]
    public async Task ResolveFlowDeckApproval_ConcurrentRace_AllowsExactlyOneWinnerAndReturnsVersionConflictForLosers()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock, MaxBusyRetries = 10 });

        var created = store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "claude-opus",
            Title: "Approve Slice 3 SQLite Schema",
            SubjectRef: "plan-sha-v1",
            SummaryMd: "Create 5 additive FlowDeck tables.",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-race",
            ApprovalId: "appr-race-1",
            TtlMinutes: 60));
        Assert.Equal("pending", created.Approval.Status);
        Assert.Equal(1, created.Approval.Version);

        using var startGate = new ManualResetEventSlim(false);
        var callerCount = 8;
        var tasks = Enumerable.Range(0, callerCount).Select(i => Task.Run(async () =>
        {
            startGate.Wait();
            return await store.ResolveFlowDeckApprovalAsync(
                approvalId: "appr-race-1",
                expectedVersion: 1,
                expectedSubjectRef: "plan-sha-v1",
                newStatus: i % 2 == 0 ? "approved" : "rejected",
                resolvedBy: $"operator-{i}",
                note: $"Concurrent decision {i}",
                commandId: $"cmd-resolve-race-{i}",
                origin: "dashboard-http",
                payloadHash: $"hash-{i}");
        })).ToArray();

        startGate.Set();
        var results = await Task.WhenAll(tasks);

        var winners = results.Where(r => r.Outcome == FlowDeckApprovalResolutionOutcome.Resolved).ToList();
        var conflicts = results.Where(r => r.Outcome == FlowDeckApprovalResolutionOutcome.VersionConflict).ToList();

        var winner = Assert.Single(winners);
        Assert.Equal(callerCount - 1, conflicts.Count);
        Assert.True(winner.Ok);
        Assert.Equal(2, winner.Approval!.Version);
        Assert.NotNull(winner.NotificationMessageId);

        // Verify exact 1 unread SwarmBus notification message on topic "flowdeck-approval-resolved"
        var inbox = store.GetInbox("claude-opus", unreadOnly: true, limit: 20, workspaceId: "agentsflow");
        var notification = Assert.Single(inbox.Messages);
        Assert.Equal(FlowDeckConstants.ApprovalResolvedTopic, notification.Topic);
        Assert.Contains("appr-race-1", notification.Body, StringComparison.Ordinal);

        // Retrying the winning commandId is an idempotent deduplicated hit
        var winnerIndex = Array.IndexOf(results, winner);
        var replay = await store.ResolveFlowDeckApprovalAsync(
            approvalId: "appr-race-1",
            expectedVersion: 1,
            expectedSubjectRef: "plan-sha-v1",
            newStatus: winnerIndex % 2 == 0 ? "approved" : "rejected",
            resolvedBy: $"operator-{winnerIndex}",
            note: $"Concurrent decision {winnerIndex}",
            commandId: $"cmd-resolve-race-{winnerIndex}",
            origin: "dashboard-http",
            payloadHash: $"hash-{winnerIndex}");
        Assert.True(replay.Ok);
        Assert.True(replay.Deduplicated);
        Assert.Equal(FlowDeckApprovalResolutionOutcome.Resolved, replay.Outcome);

        // Replaying the same commandId against a DIFFERENT approvalId (even with identical caller payloadHash) is rejected
        store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "claude-opus",
            Title: "Second Approval Card",
            SubjectRef: "plan-sha-v1",
            SummaryMd: "Distinct approval card.",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-race",
            ApprovalId: "appr-race-other",
            TtlMinutes: 60));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ResolveFlowDeckApprovalAsync(
            approvalId: "appr-race-other",
            expectedVersion: 1,
            expectedSubjectRef: "plan-sha-v1",
            newStatus: winnerIndex % 2 == 0 ? "approved" : "rejected",
            resolvedBy: $"operator-{winnerIndex}",
            note: $"Concurrent decision {winnerIndex}",
            commandId: $"cmd-resolve-race-{winnerIndex}",
            origin: "dashboard-http",
            payloadHash: $"hash-{winnerIndex}"));
        Assert.Equal("pending", store.GetFlowDeckApproval("appr-race-other")!.Status);
    }

    [Fact]
    public void Approvals_SupersedeOlderSubjectRef_AndEnforceExpiryAndSubjectMismatchGuards()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        // 1. Request v1 approval, then supersede with a new subject_ref on same (workspace_id, thread_id, kind)
        var first = store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "codex",
            Title: "Plan v1",
            SubjectRef: "sha-plan-v1",
            SummaryMd: "First draft",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-sup",
            ApprovalId: "appr-v1",
            TtlMinutes: 30));

        var second = store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "codex",
            Title: "Plan v2",
            SubjectRef: "sha-plan-v2",
            SummaryMd: "Revised draft",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-sup",
            ApprovalId: "appr-v2",
            TtlMinutes: 30));

        Assert.Equal(["appr-v1"], second.SupersededApprovalIds);
        var reloadedFirst = store.GetFlowDeckApproval(first.Approval.Id)!;
        Assert.Equal("superseded", reloadedFirst.Status);
        Assert.Equal(2, reloadedFirst.Version);

        // 2. Mismatched subject_ref on appr-v2 marks it superseded and returns SubjectMismatch
        var mismatch = store.ResolveFlowDeckApproval(
            approvalId: "appr-v2",
            expectedVersion: 1,
            expectedSubjectRef: "sha-wrong-stale",
            newStatus: "approved",
            resolvedBy: "human-operator",
            note: "Approving stale view",
            commandId: "cmd-mismatch-1",
            origin: "dashboard-http",
            payloadHash: "hash-mismatch-1");
        Assert.False(mismatch.Ok);
        Assert.Equal(FlowDeckApprovalResolutionOutcome.SubjectMismatch, mismatch.Outcome);
        Assert.Equal("superseded", mismatch.Approval!.Status);

        // 3. Expired approval returns Expired
        store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "escalation",
            RequestedBy: "antigravity-gemini",
            Title: "Short-lived escalation",
            SubjectRef: "esc-ref-1",
            SummaryMd: "Need decision within 5m",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-exp",
            ApprovalId: "appr-exp",
            TtlMinutes: 5));

        clock.Advance(TimeSpan.FromMinutes(6));

        var expired = store.ResolveFlowDeckApproval(
            approvalId: "appr-exp",
            expectedVersion: 1,
            expectedSubjectRef: "esc-ref-1",
            newStatus: "approved",
            resolvedBy: "human-operator",
            note: "Too late",
            commandId: "cmd-expired-1",
            origin: "dashboard-http",
            payloadHash: "hash-expired-1");
        Assert.False(expired.Ok);
        Assert.Equal(FlowDeckApprovalResolutionOutcome.Expired, expired.Outcome);
        Assert.Equal("expired", expired.Approval!.Status);
    }

    [Fact]
    public async Task SqliteSwarmBusReadModel_HandlesUnmigratedReadOnlyDb_PopulatedSnapshot_AndAfterSeqGapFill()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero));
        SeedRawV22DatabaseWithoutFlowDeck(fx.DbPath);

        ISwarmBusReadModel readModel = new SqliteSwarmBusReadModel(clock) { DatabasePath = fx.DbPath };

        // 1. Unmigrated read-only v2.2 DB returns empty collections gracefully without creating flowdeck_* tables
        var emptySnap = readModel.GetFlowDeckSnapshot("agentsflow");
        Assert.Equal("ok", emptySnap.Source.Status);
        Assert.Empty(emptySnap.Threads);
        Assert.Empty(emptySnap.RecentTurns);
        Assert.Empty(emptySnap.Approvals);

        var emptyEvents = readModel.GetFlowDeckThreadEvents("thr-missing", afterSeq: 0, limit: 50);
        Assert.Equal("ok", emptyEvents.Source.Status);
        Assert.Empty(emptyEvents.Events);
        Assert.False(emptyEvents.HasMore);

        // Confirm read-only access did NOT create flowdeck_threads
        using (var conn = OpenRawReadOnly(fx.DbPath))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name LIKE 'flowdeck_%'";
            Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
        }

        // 2. Migrate & populate via SwarmBusStore, then query via ISwarmBusReadModel
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });
        store.CreateOrEnsureFlowDeckThread(new FlowDeckThreadEnsureRequest(
            Title: "ReadModel Gap-Fill Thread",
            WorkspaceId: "mobadev", // Legacy alias -> should canonicalize to 'agentsflow'
            ThreadId: "thr-gap",
            IssueNumber: 70));

        var turn = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-gap",
            AgentId: "codex",
            TurnId: "turn-gap-1")).Turn!;

        for (var i = 1; i <= 5; i++)
        {
            store.AppendFlowDeckEvent(new FlowDeckEventAppendRequest(
                ThreadId: "thr-gap",
                TurnId: turn.Id,
                Kind: "tool_call",
                PayloadJson: JsonSerializer.Serialize(new { step = i })));
        }

        store.RequestFlowDeckApproval(new FlowDeckApprovalCreateRequest(
            Kind: "permission_request",
            RequestedBy: "codex",
            Title: "Run migration check",
            SubjectRef: "perm-1",
            SummaryMd: "Verify read model",
            WorkspaceId: "agentsflow",
            ThreadId: "thr-gap",
            TurnId: turn.Id,
            ApprovalId: "appr-gap-1",
            TtlMinutes: 10));

        var populated = await readModel.GetFlowDeckSnapshotAsync(fx.DbPath, "agentsflow", threadLimit: 10, recentTurnLimit: 10);
        Assert.Equal("ok", populated.Source.Status);
        var threadSnap = Assert.Single(populated.Threads);
        Assert.Equal("agentsflow", threadSnap.WorkspaceId);
        Assert.Equal(6L, threadSnap.LastSeq); // 1 turn + 5 events
        Assert.Single(populated.RecentTurns);
        var apprSnap = Assert.Single(populated.Approvals);
        Assert.Equal("pending", apprSnap.EffectiveStatus);

        // Gap-fill pagination: events have seq 2, 3, 4, 5, 6. Request afterSeq: 2, limit: 2 -> returns seq 3, 4 with HasMore = true
        var page1 = await readModel.GetFlowDeckThreadEventsAsync(fx.DbPath, "thr-gap", afterSeq: 2, limit: 2);
        Assert.True(page1.HasMore);
        Assert.Equal(6L, page1.LastSeq);
        Assert.Equal([3L, 4L], page1.Events.Select(e => e.Seq).ToArray());

        // Next page afterSeq: 4, limit: 5 -> returns seq 5, 6 with HasMore = false
        var page2 = readModel.GetFlowDeckThreadEvents("thr-gap", afterSeq: 4, limit: 5);
        Assert.False(page2.HasMore);
        Assert.Equal([5L, 6L], page2.Events.Select(e => e.Seq).ToArray());

        // Advance past approval TTL -> read-only EffectiveStatus projects 'expired' while DB remains 'pending'
        clock.Advance(TimeSpan.FromMinutes(15));
        var afterExpiry = readModel.GetFlowDeckSnapshot("agentsflow");
        var expiredAppr = Assert.Single(afterExpiry.Approvals);
        Assert.Equal("pending", expiredAppr.Status);
        Assert.Equal("expired", expiredAppr.EffectiveStatus);
    }

    [Fact]
    public async Task McpFlowDeckTools_SupportEventAppendAndApprovalRequest_AndEnforceNoSelfApprovalSecurityInvariant()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        // 1. Verify catalog registers flowdeck_event_append & flowdeck_approval_request ONLY (zero resolve tools)
        var catalog = SwarmBusToolCatalog.BuildToolDefinitions();
        var toolNames = catalog
            .Select(node => node!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("flowdeck_event_append", toolNames);
        Assert.Contains("flowdeck_approval_request", toolNames);
        Assert.DoesNotContain(toolNames, n => n.Contains("resolve", StringComparison.OrdinalIgnoreCase) || n.Contains("approve", StringComparison.OrdinalIgnoreCase));

        // 2. Execute flowdeck_event_append via dispatcher
        using (var appendArgs = JsonDocument.Parse("""
            {
              "workspace_id": "agentsflow",
              "thread_id": "thr-mcp-1",
              "thread_title": "MCP Live Stream",
              "agent": "codex",
              "command_id": "cmd-mcp-turn-1",
              "kind": "diff",
              "payload": { "file": "SwarmBusStore.FlowDeckSchema.cs", "added": 120 },
              "turn_status": "completed",
              "exit_code": 0,
              "summary_md": "Appended diff and completed turn."
            }
            """))
        {
            var (payload, isError) = await SwarmBusToolDispatcher.ExecuteAsync(
                store,
                "flowdeck_event_append",
                appendArgs.RootElement,
                CancellationToken.None);
            Assert.False(isError);

            using var resDoc = JsonDocument.Parse(JsonSerializer.Serialize(payload, SwarmBusToolDispatcher.CompactJsonOptions));
            Assert.True(resDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("completed", resDoc.RootElement.GetProperty("turn").GetProperty("status").GetString());
            Assert.Equal("diff", resDoc.RootElement.GetProperty("event").GetProperty("kind").GetString());
        }

        // Reject role='human' spoofing over MCP (both new turn creation and existing human turn injection/completion)
        using (var spoofArgs = JsonDocument.Parse("""
            {
              "thread_id": "thr-mcp-1",
              "agent": "codex",
              "role": "human",
              "kind": "text_delta",
              "payload": { "text": "spoofed" }
            }
            """))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_event_append", spoofArgs.RootElement, CancellationToken.None));
        }

        var humanTurn = store.StartFlowDeckTurn(new FlowDeckTurnStartRequest(
            ThreadId: "thr-mcp-1",
            AgentId: "human-operator",
            Role: "human",
            TurnId: "turn-human-1",
            CommandId: "cmd-human-turn-1")).Turn!;
        var seqBeforeTamper = store.GetFlowDeckThread("thr-mcp-1")!.LastSeq;

        using (var injectHumanTurnArgs = JsonDocument.Parse("""
            {
              "thread_id": "thr-mcp-1",
              "turn_id": "turn-human-1",
              "kind": "text_delta",
              "payload": { "text": "injected into human turn" }
            }
            """))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_event_append", injectHumanTurnArgs.RootElement, CancellationToken.None));
        }

        using (var completeHumanTurnArgs = JsonDocument.Parse("""
            {
              "thread_id": "thr-mcp-1",
              "turn_id": "turn-human-1",
              "kind": "status",
              "turn_status": "completed",
              "summary_md": "agent tried to close human turn"
            }
            """))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_event_append", completeHumanTurnArgs.RootElement, CancellationToken.None));
        }

        using (var replayHumanCmdArgs = JsonDocument.Parse("""
            {
              "thread_id": "thr-mcp-1",
              "agent": "codex",
              "command_id": "cmd-human-turn-1",
              "kind": "text_delta",
              "payload": { "text": "replayed human command_id" }
            }
            """))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_event_append", replayHumanCmdArgs.RootElement, CancellationToken.None));
        }

        using (var cliHumanOut = new StringWriter())
        using (var cliHumanErr = new StringWriter())
        {
            var cliTamperExit = await CliRunner.RunAsync(
                store,
                ["flowdeck-event-append", "--thread-id", "thr-mcp-1", "--turn-id", "turn-human-1", "--kind", "text_delta", "--turn-status", "completed"],
                cliHumanOut,
                cliHumanErr,
                CancellationToken.None);
            Assert.Equal(1, cliTamperExit);
        }

        Assert.Equal("running", store.GetFlowDeckTurn(humanTurn.Id)!.Status);
        Assert.Equal(seqBeforeTamper, store.GetFlowDeckThread("thr-mcp-1")!.LastSeq);

        // 3. Execute flowdeck_approval_request (action='request' and action='status')
        string approvalId;
        using (var reqArgs = JsonDocument.Parse("""
            {
              "action": "request",
              "workspace_id": "agentsflow",
              "thread_id": "thr-mcp-1",
              "kind": "round_breaker",
              "requested_by": "claude-opus",
              "title": "Round 4 escalation",
              "subject_ref": "round-4-sha",
              "summary_md": "Requesting human tie-breaker."
            }
            """))
        {
            var (payload, isError) = await SwarmBusToolDispatcher.ExecuteAsync(
                store,
                "flowdeck_approval_request",
                reqArgs.RootElement,
                CancellationToken.None);
            Assert.False(isError);
            var typed = Assert.IsType<FlowDeckApprovalRequestResult>(payload);
            approvalId = typed.Approval.Id;
            Assert.Equal("pending", typed.Approval.Status);
        }

        using (var statusArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { action = "status", approval_id = approvalId })))
        {
            var (payload, isError) = await SwarmBusToolDispatcher.ExecuteAsync(
                store,
                "flowdeck_approval_request",
                statusArgs.RootElement,
                CancellationToken.None);
            Assert.False(isError);
            using var statusDoc = JsonDocument.Parse(JsonSerializer.Serialize(payload, SwarmBusToolDispatcher.CompactJsonOptions));
            Assert.Equal("pending", statusDoc.RootElement.GetProperty("approval").GetProperty("status").GetString());
        }

        // 4. SECURITY INVARIANT: MCP dispatcher and CLI reject every self-approval / resolve attempt
        foreach (var forbiddenAction in new[] { "approve", "reject", "resolve" })
        {
            using var forbiddenArgs = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                action = forbiddenAction,
                approval_id = approvalId
            }));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_approval_request", forbiddenArgs.RootElement, CancellationToken.None));
        }

        await Assert.ThrowsAsync<ArgumentException>(() =>
            SwarmBusToolDispatcher.ExecuteAsync(store, "flowdeck_approval_resolve", default, CancellationToken.None));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var cliExit = await CliRunner.RunAsync(
            store,
            ["flowdeck-approval-resolve", "--approval-id", approvalId, "--status", "approved"],
            stdout,
            stderr,
            CancellationToken.None);
        Assert.Equal(1, cliExit);
        Assert.Equal("pending", store.GetFlowDeckApproval(approvalId)!.Status);

        // 5. Bytecode-level proof: zero methods in AGENTSflow.SwarmBus.Mcp reference ResolveFlowDeckApproval*
        AssertMcpAssemblyContainsZeroCallsToApprovalResolution();
    }

    private static void AssertMcpAssemblyContainsZeroCallsToApprovalResolution()
    {
        var mcpAssembly = typeof(SwarmBusToolCatalog).Assembly;
        var forbiddenTokens = typeof(SwarmBusStore)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.Name.Contains("ResolveFlowDeckApproval", StringComparison.Ordinal))
            .ToHashSet();

        Assert.NotEmpty(forbiddenTokens);

        foreach (var type in mcpAssembly.GetTypes())
        {
            const BindingFlags allFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(allFlags))
            {
                InspectMethodIlForForbiddenCalls(mcpAssembly.ManifestModule, type, method, forbiddenTokens);
            }
        }
    }

    private static void InspectMethodIlForForbiddenCalls(
        Module module,
        Type declaringType,
        MethodBase method,
        HashSet<MethodInfo> forbiddenTargets)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null || il.Length < 5)
        {
            return;
        }

        var genericTypeArgs = declaringType.IsGenericType ? declaringType.GetGenericArguments() : Type.EmptyTypes;
        var genericMethodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : Type.EmptyTypes;

        for (var i = 0; i <= il.Length - 5; i++)
        {
            // Call (0x28), Callvirt (0x6F), Ldftn (0xFE 0x06)
            if (il[i] is not (0x28 or 0x6F))
            {
                continue;
            }

            var metadataToken = BitConverter.ToInt32(il, i + 1);
            // MethodDef (0x06), MemberRef (0x0A), MethodSpec (0x2B)
            var table = (metadataToken >> 24) & 0xFF;
            if (table is not (0x06 or 0x0A or 0x2B))
            {
                continue;
            }

            try
            {
                if (module.ResolveMethod(metadataToken, genericTypeArgs, genericMethodArgs) is MethodInfo resolved &&
                    forbiddenTargets.Contains(resolved))
                {
                    Assert.Fail($"SECURITY VIOLATION: '{declaringType.FullName}.{method.Name}' references '{resolved.Name}'.");
                }
            }
            catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or MissingMethodException or TypeLoadException)
            {
                // Unrelated IL data byte matching 0x28/0x6F inside an operand literal.
            }
        }
    }

    private static void SeedRawV22DatabaseWithoutFlowDeck(string dbPath)
    {
        TempBusFixture.ExecuteRawSql(dbPath, """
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
              acked_at_utc TEXT,
              state TEXT,
              wake_ok INTEGER,
              wake_state TEXT,
              wake_attempt_expires_at_utc TEXT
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
            VALUES ('agentsflow', '2026-12-02T09:00:00.000Z', 'claude-opus', 'codex', 'pre-flowdeck-v22', 'Existing v2.2 row', 'unread');
            """);
    }

    private static SqliteConnection OpenRawReadOnly(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }
}
