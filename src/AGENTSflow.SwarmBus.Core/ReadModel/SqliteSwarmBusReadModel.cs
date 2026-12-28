using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Wake;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Strictly read-only SQLite implementation of <see cref="ISwarmBusReadModel"/> supporting both v2.1+
/// multi-workspace schemas and legacy single-workspace schemas with per-table drift isolation.
/// </summary>
public sealed partial class SqliteSwarmBusReadModel(TimeProvider? timeProvider = null) : ISwarmBusReadModel
{
    private const int RecentMessageLimit = 100;
    private const int SessionLimit = 100;
    private const int ProjectLimit = 100;
    private const int SqliteBusyErrorCode = 5;
    private const int SqliteLockedErrorCode = 6;

    private const string SelectMessagesBaseColumns = """
        id, created_at_utc, sender, recipient, topic, body,
        pr_number, issue_number, priority, reply_to_id, status, acked_by
        """;

    private const string SelectLocksLegacySql = """
        SELECT id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc
        FROM locks
        ORDER BY id ASC
        """;

    private const string SelectLocksWithWorkspaceSql = """
        SELECT id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc, workspace_id
        FROM locks
        ORDER BY id ASC
        """;

    private enum SwarmBusReadTable
    {
        Messages,
        Locks,
        AgentSessions,
        ProjectState,
        ProjectIdeas,
        ProjectSubTasks,
    }

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// Optional default database path used by overloads that do not accept an explicit <c>databasePath</c>.
    /// Falls back to <see cref="Store.SwarmBusStore.ResolveDefaultDbPath"/> when omitted.
    /// </summary>
    public string? DatabasePath { get; init; }

    public Task<SwarmBusReadSnapshot> ReadSnapshotAsync(
        string? databasePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _timeProvider.GetUtcNow();

        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return Task.FromResult(SwarmBusReadSnapshot.CreateUninitialized(now));
        }

        try
        {
            using var connection = OpenReadOnly(databasePath);

            var unreadCount = ReadUnreadCount(connection);
            var unreadCountByWorkspace = ReadUnreadCountsByWorkspace(connection, unreadCount);
            var messages = ReadRecentMessages(connection, now);
            var locks = ReadActiveLocks(connection, now);

            var notices = new List<string>();
            var sessions = ReadSessions(connection, now, notices);
            var rawProjects = ReadProjects(connection, now, notices);
            var queuedIdeas = ReadQueuedIdeas(connection, now, notices);
            var subTasks = ReadSubTasks(connection, now, notices);
            var projects = AttachSubTasks(rawProjects, subTasks);
            var codexWakeHealth = ReadCodexWakeHealth(connection, sessions, projects, now, notices);

            var source = notices.Count > 0
                ? new SwarmBusSourceHealthSnapshot("degraded", now, string.Join(" | ", notices))
                : new SwarmBusSourceHealthSnapshot("ok", now);

            return Task.FromResult(new SwarmBusReadSnapshot(
                GeneratedAtUtc: now,
                UnreadCount: unreadCount,
                ActiveLockCount: locks.Count,
                RecentMessages: messages,
                ActiveLocks: locks,
                Source: source,
                Sessions: sessions,
                Projects: projects,
                QueuedIdeas: queuedIdeas,
                SubTasks: subTasks,
                UnreadCountByWorkspace: unreadCountByWorkspace,
                CodexWakeHealth: codexWakeHealth));
        }
        catch (SqliteException ex) when (IsBusyOrLocked(ex))
        {
            return Task.FromResult(SwarmBusReadSnapshot.CreateDegraded(
                now,
                $"Swarm bus SQLite busy: {ex.Message}"));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(SwarmBusReadSnapshot.CreateDegraded(
                now,
                $"Swarm bus read failed: {ex.Message}"));
        }
    }

    private static SqliteConnection OpenReadOnly(string databasePath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static bool IsBusyOrLocked(SqliteException ex) =>
        ex.SqliteErrorCode is SqliteBusyErrorCode or SqliteLockedErrorCode;

    private static int ReadUnreadCount(SqliteConnection connection)
    {
        using var unreadCmd = connection.CreateCommand();
        unreadCmd.CommandText = "SELECT COUNT(*) FROM messages WHERE status = 'unread'";
        var raw = unreadCmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value
            ? Convert.ToInt32(raw, CultureInfo.InvariantCulture)
            : 0;
    }

    private static Dictionary<string, int> ReadUnreadCountsByWorkspace(SqliteConnection connection, int unreadCount)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!GetTableColumns(connection, SwarmBusReadTable.Messages).Contains("workspace_id"))
        {
            if (unreadCount > 0)
            {
                counts["default"] = unreadCount;
            }
            return counts;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT workspace_id, COUNT(*) FROM messages WHERE status = 'unread' GROUP BY workspace_id";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var rawWs = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var normalizedWs = string.IsNullOrWhiteSpace(rawWs) ? "default" : WorkspaceIdAliases.Normalize(rawWs);
            var count = reader.IsDBNull(1) ? 0 : Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
            if (count > 0)
            {
                counts[normalizedWs] = counts.GetValueOrDefault(normalizedWs) + count;
            }
        }

        return counts;
    }

    private static List<SwarmBusMessageSnapshot> ReadRecentMessages(SqliteConnection connection, DateTimeOffset now)
    {
        var cols = GetTableColumns(connection, SwarmBusReadTable.Messages);
        var hasMsgWorkspace = cols.Contains("workspace_id");
        var hasAckedAtUtc = cols.Contains("acked_at_utc");
        var messages = new List<SwarmBusMessageSnapshot>(RecentMessageLimit);

        var columns = SelectMessagesBaseColumns;
        if (hasMsgWorkspace)
        {
            columns += ", workspace_id";
        }

        if (hasAckedAtUtc)
        {
            columns += ", acked_at_utc";
        }

        using var msgCmd = connection.CreateCommand();
        msgCmd.CommandText = $"SELECT {columns} FROM messages ORDER BY id DESC LIMIT @limit";
        msgCmd.Parameters.AddWithValue("@limit", RecentMessageLimit);

        using var reader = msgCmd.ExecuteReader();
        var ordWorkspace = hasMsgWorkspace ? reader.GetOrdinal("workspace_id") : -1;
        var ordAckedAt = hasAckedAtUtc ? reader.GetOrdinal("acked_at_utc") : -1;

        while (reader.Read())
        {
            var createdAt = ParseUtc(reader.IsDBNull(1) ? string.Empty : reader.GetString(1), now);
            messages.Add(new SwarmBusMessageSnapshot(
                Id: reader.GetInt64(0),
                CreatedAtUtc: createdAt,
                Sender: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                Recipient: reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                Topic: reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                Body: reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                PrNumber: reader.IsDBNull(6) ? null : reader.GetInt32(6),
                IssueNumber: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                Priority: reader.IsDBNull(8) ? "normal" : reader.GetString(8),
                ReplyToId: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                Status: reader.IsDBNull(10) ? "unread" : reader.GetString(10),
                AckedBy: reader.IsDBNull(11) ? null : reader.GetString(11),
                WorkspaceId: ordWorkspace >= 0 && !reader.IsDBNull(ordWorkspace)
                    ? CanonicalizeOptionalWorkspaceId(reader.GetString(ordWorkspace))
                    : null,
                AckedAtUtc: ReadNullableUtc(reader, ordAckedAt)));
        }

        return messages;
    }

    private static List<SwarmBusLockSnapshot> ReadActiveLocks(SqliteConnection connection, DateTimeOffset now)
    {
        var hasLockWorkspace = GetTableColumns(connection, SwarmBusReadTable.Locks).Contains("workspace_id");
        var locks = new List<SwarmBusLockSnapshot>();

        using var lockCmd = connection.CreateCommand();
        if (hasLockWorkspace)
        {
            lockCmd.CommandText = SelectLocksWithWorkspaceSql;
        }
        else
        {
            lockCmd.CommandText = SelectLocksLegacySql;
        }

        using var reader = lockCmd.ExecuteReader();
        while (reader.Read())
        {
            var expiresAt = ParseUtc(reader.IsDBNull(5) ? string.Empty : reader.GetString(5), DateTimeOffset.MinValue);
            if (expiresAt <= now)
            {
                continue;
            }

            var claimedAt = ParseUtc(reader.IsDBNull(4) ? string.Empty : reader.GetString(4), now);
            locks.Add(new SwarmBusLockSnapshot(
                Id: reader.GetInt64(0),
                Agent: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                PathPattern: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                PrNumber: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                ClaimedAtUtc: claimedAt,
                ExpiresAtUtc: expiresAt,
                WorkspaceId: hasLockWorkspace && !reader.IsDBNull(6)
                    ? CanonicalizeOptionalWorkspaceId(reader.GetString(6))
                    : null));
        }

        return locks;
    }

    private static List<SwarmBusSessionSnapshot> ReadSessions(
        SqliteConnection connection,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "agent_sessions"))
        {
            return [];
        }

        try
        {
            var cols = GetTableColumns(connection, SwarmBusReadTable.AgentSessions);
            if (!cols.Contains("workspace_id") ||
                !cols.Contains("agent") ||
                !cols.Contains("state") ||
                !cols.Contains("registered_at_utc") ||
                !cols.Contains("updated_at_utc"))
            {
                notices.Add("agent_sessions schema missing required columns.");
                return [];
            }

            var candidates = new List<(SwarmBusSessionSnapshot Session, bool IsExactCanonical)>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT *
                FROM agent_sessions
                ORDER BY workspace_id ASC, updated_at_utc DESC, agent ASC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();

            var ordWorkspaceId = reader.GetOrdinal("workspace_id");
            var ordAgent = reader.GetOrdinal("agent");
            var ordSessionId = TryGetOrdinal(cols, reader, "session_id");
            var ordTool = TryGetOrdinal(cols, reader, "tool");
            var ordModel = TryGetOrdinal(cols, reader, "model");
            var ordState = reader.GetOrdinal("state");
            var ordActivity = TryGetOrdinal(cols, reader, "activity");
            var ordIssueNumber = TryGetOrdinal(cols, reader, "issue_number");
            var ordBranch = TryGetOrdinal(cols, reader, "branch");
            var ordRegisteredAt = reader.GetOrdinal("registered_at_utc");
            var ordUpdatedAt = reader.GetOrdinal("updated_at_utc");
            var ordActivityExpires = TryGetOrdinal(cols, reader, "activity_expires_utc");

            while (reader.Read())
            {
                var rawWorkspace = ReadString(reader, ordWorkspaceId, string.Empty);
                var workspaceId = WorkspaceIdAliases.Normalize(rawWorkspace);
                var isExactCanonical = string.Equals(rawWorkspace.Trim(), workspaceId, StringComparison.OrdinalIgnoreCase);

                var state = ReadString(reader, ordState, "idle");
                if (string.IsNullOrWhiteSpace(state))
                {
                    state = "idle";
                }

                var activityExpiresUtc = ReadNullableUtc(reader, ordActivityExpires);
                var effectiveState = !state.Equals("idle", StringComparison.OrdinalIgnoreCase) &&
                                     (!activityExpiresUtc.HasValue || activityExpiresUtc.Value <= now)
                    ? "idle"
                    : state;

                var session = new SwarmBusSessionSnapshot(
                    WorkspaceId: workspaceId,
                    Agent: ReadString(reader, ordAgent, string.Empty),
                    SessionId: ReadNullableString(reader, ordSessionId),
                    Tool: ReadNullableString(reader, ordTool),
                    Model: ReadNullableString(reader, ordModel),
                    State: state,
                    EffectiveState: effectiveState,
                    Activity: ReadNullableString(reader, ordActivity),
                    IssueNumber: ReadNullableInt32(reader, ordIssueNumber),
                    Branch: ReadNullableString(reader, ordBranch),
                    RegisteredAtUtc: ParseUtc(ReadString(reader, ordRegisteredAt, string.Empty), now),
                    UpdatedAtUtc: ParseUtc(ReadString(reader, ordUpdatedAt, string.Empty), now),
                    ActivityExpiresUtc: activityExpiresUtc);

                candidates.Add((session, isExactCanonical));
            }

            return candidates
                .GroupBy(c => (c.Session.WorkspaceId, AgentKey: c.Session.Agent.Trim().ToUpperInvariant()))
                .Select(group => group
                    .OrderByDescending(c => c.Session.UpdatedAtUtc)
                    .ThenByDescending(c => c.IsExactCanonical)
                    .First()
                    .Session)
                .OrderBy(s => s.WorkspaceId, StringComparer.Ordinal)
                .ThenByDescending(s => s.UpdatedAtUtc)
                .ThenBy(s => s.Agent, StringComparer.Ordinal)
                .Take(SessionLimit)
                .ToList();
        }
        catch (SqliteException ex)
        {
            notices.Add($"agent_sessions read degraded: {ex.Message}");
            return [];
        }
    }

    private static CodexWakeHealthSummary ReadCodexWakeHealth(
        SqliteConnection connection,
        IReadOnlyList<SwarmBusSessionSnapshot> sessions,
        IReadOnlyList<SwarmBusProjectSnapshot> projects,
        DateTimeOffset now,
        List<string> notices)
    {
        try
        {
            var sessionCandidates = sessions
                .Select(static s => new CodexWakeSessionCandidate(
                    s.WorkspaceId,
                    s.Agent,
                    s.SessionId,
                    s.Tool,
                    s.UpdatedAtUtc))
                .ToList();

            var lastWakeAttempts = CodexWakeSqliteReader.ReadLastWakeAttemptsByWorkspace(
                connection,
                allWorkspaces: true,
                workspaceId: null,
                now);

            var workspaceIds = sessionCandidates.Select(static s => s.WorkspaceId)
                .Concat(projects.Select(static p => p.WorkspaceId))
                .Concat(lastWakeAttempts.Keys);

            return CodexWakeRouteResolver.EvaluateSummary(
                workspaceIds,
                sessionCandidates,
                lastWakeAttempts,
                now);
        }
        catch (SqliteException ex)
        {
            notices.Add($"codex_wake_health read degraded: {ex.Message}");
            return CodexWakeHealthSummary.CreateUnknown();
        }
    }
}
