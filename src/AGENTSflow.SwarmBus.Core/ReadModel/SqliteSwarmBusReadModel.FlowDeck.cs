using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.ReadModel;

public sealed partial class SqliteSwarmBusReadModel
{
    private const int DefaultApprovalSnapshotLimit = 100;
    private const string IsoFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    public FlowDeckReadSnapshot GetFlowDeckSnapshot(
        string? workspaceFilter = null,
        int threadLimit = 25,
        int recentTurnLimit = 60) =>
        ReadFlowDeckSnapshot(DatabasePath ?? SwarmBusStore.ResolveDefaultDbPath(), workspaceFilter, threadLimit, recentTurnLimit);

    public Task<FlowDeckReadSnapshot> GetFlowDeckSnapshotAsync(
        string? databasePath,
        string? workspaceFilter = null,
        int threadLimit = 25,
        int recentTurnLimit = 60,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectivePath = string.IsNullOrWhiteSpace(databasePath) ? DatabasePath : databasePath;
        return Task.FromResult(ReadFlowDeckSnapshot(effectivePath, workspaceFilter, threadLimit, recentTurnLimit));
    }

    public FlowDeckReadSnapshot ReadFlowDeckSnapshot(
        string? databasePath,
        string? workspaceFilter = null,
        int threadLimit = 25,
        int recentTurnLimit = 60)
    {
        var now = _timeProvider.GetUtcNow();
        var (allWorkspaces, normalizedWs) = NormalizeReadWorkspaceFilter(workspaceFilter);

        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return FlowDeckReadSnapshot.CreateUninitialized(now, normalizedWs);
        }

        var safeThreadLimit = Math.Clamp(threadLimit, 1, 200);
        var safeTurnLimit = Math.Clamp(recentTurnLimit, 1, 500);

        try
        {
            using var connection = OpenReadOnly(databasePath);
            var notices = new List<string>();

            var threads = ReadFlowDeckThreads(connection, allWorkspaces, normalizedWs, safeThreadLimit, now, notices);
            var turns = ReadFlowDeckTurns(connection, allWorkspaces, normalizedWs, safeTurnLimit, now, notices);
            var approvals = ReadFlowDeckApprovals(connection, allWorkspaces, normalizedWs, DefaultApprovalSnapshotLimit, now, notices);

            var source = notices.Count > 0
                ? new SwarmBusSourceHealthSnapshot("degraded", now, string.Join(" | ", notices))
                : new SwarmBusSourceHealthSnapshot("ok", now);

            return new FlowDeckReadSnapshot(now, normalizedWs, threads, turns, approvals, source);
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            return FlowDeckReadSnapshot.CreateDegraded(now, normalizedWs, $"FlowDeck SQLite busy: {ex.Message}");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return FlowDeckReadSnapshot.CreateDegraded(now, normalizedWs, $"FlowDeck read failed: {ex.Message}");
        }
    }

    public FlowDeckThreadEventsSnapshot GetFlowDeckThreadEvents(
        string threadId,
        long afterSeq = 0,
        int limit = 200) =>
        GetFlowDeckThreadEvents(DatabasePath ?? SwarmBusStore.ResolveDefaultDbPath(), threadId, afterSeq, limit);

    public Task<FlowDeckThreadEventsSnapshot> GetFlowDeckThreadEventsAsync(
        string? databasePath,
        string threadId,
        long afterSeq = 0,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectivePath = string.IsNullOrWhiteSpace(databasePath) ? DatabasePath : databasePath;
        return Task.FromResult(GetFlowDeckThreadEvents(effectivePath, threadId, afterSeq, limit));
    }

    public FlowDeckThreadEventsSnapshot GetFlowDeckThreadEvents(
        string? databasePath,
        string threadId,
        long afterSeq = 0,
        int limit = 200)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            throw new ArgumentException("GetFlowDeckThreadEvents requires non-empty \"threadId\".", nameof(threadId));
        }

        var normalizedThreadId = threadId.Trim();
        var safeAfterSeq = Math.Max(0, afterSeq);
        var safeLimit = Math.Clamp(limit, 1, 1000);
        var now = _timeProvider.GetUtcNow();

        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return FlowDeckThreadEventsSnapshot.CreateUninitialized(normalizedThreadId, safeAfterSeq, now);
        }

        try
        {
            using var connection = OpenReadOnly(databasePath);
            if (!SqliteMasterHasTable(connection, "flowdeck_events"))
            {
                return new FlowDeckThreadEventsSnapshot(
                    now,
                    normalizedThreadId,
                    safeAfterSeq,
                    LastSeq: 0,
                    HasMore: false,
                    Events: [],
                    Source: new SwarmBusSourceHealthSnapshot("ok", now));
            }

            var lastSeq = ReadThreadLastSeq(connection, normalizedThreadId);
            var events = new List<FlowDeckEventSnapshot>();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, thread_id, turn_id, seq, kind, payload_json, truncated, created_at_utc
                FROM flowdeck_events
                WHERE thread_id = @threadId AND seq > @afterSeq
                ORDER BY seq ASC, id ASC
                LIMIT @limitPlusOne
                """;
            cmd.Parameters.AddWithValue("@threadId", normalizedThreadId);
            cmd.Parameters.AddWithValue("@afterSeq", safeAfterSeq);
            cmd.Parameters.AddWithValue("@limitPlusOne", safeLimit + 1);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                events.Add(new FlowDeckEventSnapshot(
                    Id: reader.GetInt64(0),
                    ThreadId: reader.GetString(1),
                    TurnId: reader.GetString(2),
                    Seq: reader.GetInt64(3),
                    Kind: reader.GetString(4),
                    PayloadJson: reader.GetString(5),
                    Truncated: reader.GetInt32(6) != 0,
                    CreatedAtUtc: ParseUtc(reader.GetString(7), now)));
            }

            var hasMore = events.Count > safeLimit;
            if (hasMore)
            {
                events.RemoveAt(events.Count - 1);
            }

            if (events.Count > 0 && events[^1].Seq > lastSeq)
            {
                lastSeq = events[^1].Seq;
            }

            return new FlowDeckThreadEventsSnapshot(
                now,
                normalizedThreadId,
                safeAfterSeq,
                lastSeq,
                hasMore,
                events,
                new SwarmBusSourceHealthSnapshot("ok", now));
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            return FlowDeckThreadEventsSnapshot.CreateDegraded(normalizedThreadId, safeAfterSeq, now, $"FlowDeck SQLite busy: {ex.Message}");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return FlowDeckThreadEventsSnapshot.CreateDegraded(normalizedThreadId, safeAfterSeq, now, $"FlowDeck events read failed: {ex.Message}");
        }
    }

    private static List<FlowDeckThreadSnapshot> ReadFlowDeckThreads(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        int limit,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "flowdeck_threads"))
        {
            return [];
        }

        try
        {
            var list = new List<FlowDeckThreadSnapshot>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, workspace_id, title, issue_number, status, created_at_utc, updated_at_utc, last_seq
                FROM flowdeck_threads
                WHERE (@allWorkspaces = 1 OR workspace_id IN (@ws0, @ws1, @ws2))
                ORDER BY updated_at_utc DESC, id ASC
                LIMIT @limit
                """;
            BindReadWorkspaceFilter(cmd, allWorkspaces, workspaceId);
            cmd.Parameters.AddWithValue("@limit", limit);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new FlowDeckThreadSnapshot(
                    Id: r.GetString(0),
                    WorkspaceId: WorkspaceIdAliases.Normalize(r.GetString(1)),
                    Title: r.GetString(2),
                    IssueNumber: r.IsDBNull(3) ? null : r.GetInt32(3),
                    Status: r.GetString(4),
                    CreatedAtUtc: ParseUtc(r.GetString(5), now),
                    UpdatedAtUtc: ParseUtc(r.GetString(6), now),
                    LastSeq: r.GetInt64(7)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"flowdeck_threads read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<FlowDeckTurnSnapshot> ReadFlowDeckTurns(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        int limit,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "flowdeck_turns"))
        {
            return [];
        }

        try
        {
            var list = new List<FlowDeckTurnSnapshot>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, thread_id, workspace_id, seq, role, agent_id, family, model, adapter, status,
                       command_id, worktree_slug, exit_code, summary_md, bus_message_id, created_at_utc, updated_at_utc
                FROM flowdeck_turns
                WHERE (@allWorkspaces = 1 OR workspace_id IN (@ws0, @ws1, @ws2))
                ORDER BY updated_at_utc DESC, seq DESC
                LIMIT @limit
                """;
            BindReadWorkspaceFilter(cmd, allWorkspaces, workspaceId);
            cmd.Parameters.AddWithValue("@limit", limit);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new FlowDeckTurnSnapshot(
                    Id: r.GetString(0),
                    ThreadId: r.GetString(1),
                    WorkspaceId: WorkspaceIdAliases.Normalize(r.GetString(2)),
                    Seq: r.GetInt64(3),
                    Role: r.GetString(4),
                    AgentId: r.GetString(5),
                    Family: r.IsDBNull(6) ? null : r.GetString(6),
                    Model: r.IsDBNull(7) ? null : r.GetString(7),
                    Adapter: r.IsDBNull(8) ? null : r.GetString(8),
                    Status: r.GetString(9),
                    CommandId: r.IsDBNull(10) ? null : r.GetString(10),
                    WorktreeSlug: r.IsDBNull(11) ? null : r.GetString(11),
                    ExitCode: r.IsDBNull(12) ? null : r.GetInt32(12),
                    SummaryMd: r.IsDBNull(13) ? string.Empty : r.GetString(13),
                    BusMessageId: r.IsDBNull(14) ? null : r.GetInt64(14),
                    CreatedAtUtc: ParseUtc(r.GetString(15), now),
                    UpdatedAtUtc: ParseUtc(r.GetString(16), now)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"flowdeck_turns read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<FlowDeckApprovalSnapshot> ReadFlowDeckApprovals(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        int limit,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "flowdeck_approvals"))
        {
            return [];
        }

        try
        {
            var nowIso = now.ToUniversalTime().ToString(IsoFormat, CultureInfo.InvariantCulture);
            var list = new List<FlowDeckApprovalSnapshot>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, workspace_id, thread_id, turn_id, kind, requested_by, title, subject_ref,
                       summary_md, payload_json, status, resolved_by, resolved_at_utc, resolution_note,
                       created_at_utc, expires_at_utc, version
                FROM flowdeck_approvals
                WHERE (@allWorkspaces = 1 OR workspace_id IN (@ws0, @ws1, @ws2))
                ORDER BY CASE WHEN status = 'pending' AND expires_at_utc > @nowIso THEN 0 ELSE 1 END ASC,
                         created_at_utc DESC,
                         id DESC
                LIMIT @limit
                """;
            BindReadWorkspaceFilter(cmd, allWorkspaces, workspaceId);
            cmd.Parameters.AddWithValue("@nowIso", nowIso);
            cmd.Parameters.AddWithValue("@limit", limit);

            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var rawStatus = r.GetString(10);
                var expiresAt = ParseUtc(r.GetString(15), DateTimeOffset.MinValue);
                var effectiveStatus = string.Equals(rawStatus, "pending", StringComparison.OrdinalIgnoreCase) && expiresAt <= now
                    ? "expired"
                    : rawStatus;

                list.Add(new FlowDeckApprovalSnapshot(
                    Id: r.GetString(0),
                    WorkspaceId: WorkspaceIdAliases.Normalize(r.GetString(1)),
                    ThreadId: r.IsDBNull(2) ? null : r.GetString(2),
                    TurnId: r.IsDBNull(3) ? null : r.GetString(3),
                    Kind: r.GetString(4),
                    RequestedBy: r.GetString(5),
                    Title: r.GetString(6),
                    SubjectRef: r.GetString(7),
                    SummaryMd: r.GetString(8),
                    PayloadJson: r.GetString(9),
                    Status: rawStatus,
                    EffectiveStatus: effectiveStatus,
                    ResolvedBy: r.IsDBNull(11) ? null : r.GetString(11),
                    ResolvedAtUtc: r.IsDBNull(12) ? null : ParseNullableUtc(r.GetString(12)),
                    ResolutionNote: r.IsDBNull(13) ? null : r.GetString(13),
                    CreatedAtUtc: ParseUtc(r.GetString(14), now),
                    ExpiresAtUtc: expiresAt,
                    Version: r.GetInt32(16)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"flowdeck_approvals read degraded: {ex.Message}");
            return [];
        }
    }

    private static long ReadThreadLastSeq(SqliteConnection connection, string threadId)
    {
        if (!SqliteMasterHasTable(connection, "flowdeck_threads"))
        {
            return 0;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT last_seq FROM flowdeck_threads WHERE id = @id LIMIT 1";
        cmd.Parameters.AddWithValue("@id", threadId);
        var raw = cmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value ? Convert.ToInt64(raw, CultureInfo.InvariantCulture) : 0;
    }

    private static (bool AllWorkspaces, string NormalizedWorkspace) NormalizeReadWorkspaceFilter(string? workspaceFilter)
    {
        if (string.IsNullOrWhiteSpace(workspaceFilter) || string.Equals(workspaceFilter.Trim(), "*", StringComparison.Ordinal))
        {
            return (true, "*");
        }

        return (false, WorkspaceIdAliases.Normalize(workspaceFilter));
    }

    private static void BindReadWorkspaceFilter(SqliteCommand command, bool allWorkspaces, string normalizedWorkspace)
    {
        command.Parameters.AddWithValue("@allWorkspaces", allWorkspaces ? 1 : 0);
        if (allWorkspaces)
        {
            command.Parameters.AddWithValue("@ws0", "*");
            command.Parameters.AddWithValue("@ws1", "*");
            command.Parameters.AddWithValue("@ws2", "*");
            return;
        }

        var aliases = WorkspaceIdAliases.GetAliasGroup(normalizedWorkspace).ToArray();
        command.Parameters.AddWithValue("@ws0", normalizedWorkspace);
        command.Parameters.AddWithValue("@ws1", aliases.Length > 1 ? aliases[1] : normalizedWorkspace);
        command.Parameters.AddWithValue("@ws2", aliases.Length > 2 ? aliases[2] : normalizedWorkspace);
    }
}
