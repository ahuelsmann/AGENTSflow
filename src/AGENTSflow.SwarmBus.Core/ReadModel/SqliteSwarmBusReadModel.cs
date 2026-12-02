using System.Globalization;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Strictly read-only SQLite implementation of <see cref="ISwarmBusReadModel"/> supporting both v2.1+
/// multi-workspace schemas and legacy single-workspace schemas with per-table drift isolation.
/// </summary>
public sealed class SqliteSwarmBusReadModel(TimeProvider? timeProvider = null) : ISwarmBusReadModel
{
    private const int RecentMessageLimit = 20;
    private const int SessionLimit = 100;
    private const int ProjectLimit = 100;
    private const int SqliteBusyErrorCode = 5;
    private const int SqliteLockedErrorCode = 6;

    private const string SelectMessagesLegacySql = """
        SELECT id, created_at_utc, sender, recipient, topic, body,
               pr_number, issue_number, priority, reply_to_id, status, acked_by
        FROM messages
        ORDER BY id DESC
        LIMIT @limit
        """;

    private const string SelectMessagesWithWorkspaceSql = """
        SELECT id, created_at_utc, sender, recipient, topic, body,
               pr_number, issue_number, priority, reply_to_id, status, acked_by, workspace_id
        FROM messages
        ORDER BY id DESC
        LIMIT @limit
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
            var messages = ReadRecentMessages(connection, now);
            var locks = ReadActiveLocks(connection, now);

            var notices = new List<string>();
            var sessions = ReadSessions(connection, now, notices);
            var rawProjects = ReadProjects(connection, now, notices);
            var queuedIdeas = ReadQueuedIdeas(connection, now, notices);
            var subTasks = ReadSubTasks(connection, now, notices);
            var projects = AttachSubTasks(rawProjects, subTasks);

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
                SubTasks: subTasks));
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

    private static List<SwarmBusMessageSnapshot> ReadRecentMessages(SqliteConnection connection, DateTimeOffset now)
    {
        var hasMsgWorkspace = GetTableColumns(connection, SwarmBusReadTable.Messages).Contains("workspace_id");
        var messages = new List<SwarmBusMessageSnapshot>(RecentMessageLimit);

        using var msgCmd = connection.CreateCommand();
        if (hasMsgWorkspace)
        {
            msgCmd.CommandText = SelectMessagesWithWorkspaceSql;
        }
        else
        {
            msgCmd.CommandText = SelectMessagesLegacySql;
        }

        msgCmd.Parameters.AddWithValue("@limit", RecentMessageLimit);

        using var reader = msgCmd.ExecuteReader();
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
                WorkspaceId: hasMsgWorkspace && !reader.IsDBNull(12)
                    ? CanonicalizeOptionalWorkspaceId(reader.GetString(12))
                    : null));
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

    private static List<SwarmBusProjectSnapshot> ReadProjects(
        SqliteConnection connection,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "project_state"))
        {
            return [];
        }

        try
        {
            var cols = GetTableColumns(connection, SwarmBusReadTable.ProjectState);
            if (!cols.Contains("workspace_id") ||
                !cols.Contains("updated_at_utc") ||
                !cols.Contains("updated_by"))
            {
                notices.Add("project_state schema missing required columns.");
                return [];
            }

            var hasRounds = cols.Contains("lifecycle_phase") &&
                            cols.Contains("round_number") &&
                            cols.Contains("sol_round_status") &&
                            cols.Contains("opus_round_status") &&
                            cols.Contains("gemini_round_status");

            var candidates = new List<(SwarmBusProjectSnapshot Project, bool IsExactCanonical)>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT *
                FROM project_state
                ORDER BY workspace_id ASC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();

            var ordWorkspaceId = reader.GetOrdinal("workspace_id");
            var ordActiveGoal = TryGetOrdinal(cols, reader, "active_goal");
            var ordCurrentSlice = TryGetOrdinal(cols, reader, "current_slice");
            var ordLeadAgent = TryGetOrdinal(cols, reader, "lead_agent");
            var ordLeadLease = TryGetOrdinal(cols, reader, "lead_lease_expires_utc");
            var ordDecisions = TryGetOrdinal(cols, reader, "decisions_json");
            var ordUpdatedAt = reader.GetOrdinal("updated_at_utc");
            var ordUpdatedBy = reader.GetOrdinal("updated_by");
            var ordLifecyclePhase = hasRounds ? reader.GetOrdinal("lifecycle_phase") : -1;
            var ordRoundNumber = hasRounds ? reader.GetOrdinal("round_number") : -1;
            var ordSolStatus = hasRounds ? reader.GetOrdinal("sol_round_status") : -1;
            var ordOpusStatus = hasRounds ? reader.GetOrdinal("opus_round_status") : -1;
            var ordGeminiStatus = hasRounds ? reader.GetOrdinal("gemini_round_status") : -1;

            while (reader.Read())
            {
                var rawWorkspace = ReadString(reader, ordWorkspaceId, string.Empty);
                var workspaceId = WorkspaceIdAliases.Normalize(rawWorkspace);
                var isExactCanonical = string.Equals(rawWorkspace.Trim(), workspaceId, StringComparison.OrdinalIgnoreCase);

                var leadAgent = ReadNullableString(reader, ordLeadAgent);
                var leadLeaseExpiresUtc = ReadNullableUtc(reader, ordLeadLease);
                var isLeadActive = !string.IsNullOrWhiteSpace(leadAgent) &&
                                   leadLeaseExpiresUtc.HasValue &&
                                   leadLeaseExpiresUtc.Value > now;
                var decisions = ParseDecisionsJson(ReadNullableString(reader, ordDecisions));

                var roundNumber = ordRoundNumber >= 0 && !reader.IsDBNull(ordRoundNumber)
                    ? Convert.ToInt32(reader.GetValue(ordRoundNumber), CultureInfo.InvariantCulture)
                    : 1;

                var project = new SwarmBusProjectSnapshot(
                    WorkspaceId: workspaceId,
                    ActiveGoal: ReadNullableString(reader, ordActiveGoal),
                    CurrentSlice: ReadNullableString(reader, ordCurrentSlice),
                    LeadAgent: leadAgent,
                    LeadLeaseExpiresUtc: leadLeaseExpiresUtc,
                    IsLeadActive: isLeadActive,
                    Decisions: decisions,
                    UpdatedAtUtc: ParseUtc(ReadString(reader, ordUpdatedAt, string.Empty), now),
                    UpdatedBy: ReadString(reader, ordUpdatedBy, string.Empty),
                    RoundState: new SwarmBusRoundSnapshot(
                        LifecyclePhase: ReadString(reader, ordLifecyclePhase, "plan"),
                        RoundNumber: roundNumber,
                        SolStatus: ReadString(reader, ordSolStatus, "pending"),
                        OpusStatus: ReadString(reader, ordOpusStatus, "pending"),
                        GeminiStatus: ReadString(reader, ordGeminiStatus, "pending")),
                    SubTasks: []);

                candidates.Add((project, isExactCanonical));
            }

            return candidates
                .GroupBy(c => c.Project.WorkspaceId, StringComparer.Ordinal)
                .Select(group => group
                    .OrderByDescending(c => c.Project.UpdatedAtUtc)
                    .ThenByDescending(c => c.IsExactCanonical)
                    .First()
                    .Project)
                .OrderBy(p => p.WorkspaceId, StringComparer.Ordinal)
                .Take(ProjectLimit)
                .ToList();
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_state read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<SwarmBusIdeaSnapshot> ReadQueuedIdeas(
        SqliteConnection connection,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "project_ideas"))
        {
            return [];
        }

        try
        {
            var cols = GetTableColumns(connection, SwarmBusReadTable.ProjectIdeas);
            if (!cols.Contains("id") ||
                !cols.Contains("workspace_id") ||
                !cols.Contains("title") ||
                !cols.Contains("priority") ||
                !cols.Contains("status") ||
                !cols.Contains("created_by") ||
                !cols.Contains("created_at_utc") ||
                !cols.Contains("updated_at_utc"))
            {
                notices.Add("project_ideas schema missing required columns.");
                return [];
            }

            var list = new List<SwarmBusIdeaSnapshot>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT *
                FROM project_ideas
                WHERE status = 'queued'
                ORDER BY priority ASC, id ASC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();

            var ordId = reader.GetOrdinal("id");
            var ordWorkspaceId = reader.GetOrdinal("workspace_id");
            var ordTitle = reader.GetOrdinal("title");
            var ordDetails = TryGetOrdinal(cols, reader, "details");
            var ordPriority = reader.GetOrdinal("priority");
            var ordStatus = reader.GetOrdinal("status");
            var ordIssueNumber = TryGetOrdinal(cols, reader, "issue_number");
            var ordCreatedBy = reader.GetOrdinal("created_by");
            var ordCreatedAt = reader.GetOrdinal("created_at_utc");
            var ordUpdatedAt = reader.GetOrdinal("updated_at_utc");

            while (reader.Read())
            {
                list.Add(new SwarmBusIdeaSnapshot(
                    Id: reader.GetInt64(ordId),
                    WorkspaceId: WorkspaceIdAliases.Normalize(ReadString(reader, ordWorkspaceId, string.Empty)),
                    Title: ReadString(reader, ordTitle, string.Empty),
                    Details: ReadNullableString(reader, ordDetails),
                    Priority: reader.IsDBNull(ordPriority) ? 2 : reader.GetInt32(ordPriority),
                    Status: ReadString(reader, ordStatus, "queued"),
                    IssueNumber: ReadNullableInt32(reader, ordIssueNumber),
                    CreatedBy: ReadString(reader, ordCreatedBy, string.Empty),
                    CreatedAtUtc: ParseUtc(ReadString(reader, ordCreatedAt, string.Empty), now),
                    UpdatedAtUtc: ParseUtc(ReadString(reader, ordUpdatedAt, string.Empty), now)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_ideas read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<SwarmBusSubTaskSnapshot> ReadSubTasks(
        SqliteConnection connection,
        DateTimeOffset now,
        List<string> notices)
    {
        if (!SqliteMasterHasTable(connection, "project_subtasks"))
        {
            return [];
        }

        try
        {
            var cols = GetTableColumns(connection, SwarmBusReadTable.ProjectSubTasks);
            string[] required =
            [
                "id",
                "workspace_id",
                "title",
                "execution_mode",
                "status",
                "assigned_family",
                "risk_class",
                "updated_at_utc",
            ];
            if (required.Any(c => !cols.Contains(c)))
            {
                notices.Add("project_subtasks schema missing required columns.");
                return [];
            }

            var list = new List<SwarmBusSubTaskSnapshot>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT *
                FROM project_subtasks
                ORDER BY updated_at_utc DESC, id DESC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();

            var ordId = reader.GetOrdinal("id");
            var ordWorkspaceId = reader.GetOrdinal("workspace_id");
            var ordIssueNumber = TryGetOrdinal(cols, reader, "issue_number");
            var ordTitle = reader.GetOrdinal("title");
            var ordExecutionMode = reader.GetOrdinal("execution_mode");
            var ordStatus = reader.GetOrdinal("status");
            var ordAssignedFamily = reader.GetOrdinal("assigned_family");
            var ordAssignedModel = TryGetOrdinal(cols, reader, "assigned_model");
            var ordRole = TryGetOrdinal(cols, reader, "role");
            var ordOwnerAgent = TryGetOrdinal(cols, reader, "owner_agent");
            var ordRiskClass = reader.GetOrdinal("risk_class");
            var ordUpdatedAt = reader.GetOrdinal("updated_at_utc");

            while (reader.Read())
            {
                list.Add(new SwarmBusSubTaskSnapshot(
                    Id: reader.GetInt64(ordId),
                    WorkspaceId: WorkspaceIdAliases.Normalize(ReadString(reader, ordWorkspaceId, string.Empty)),
                    IssueNumber: ReadNullableInt32(reader, ordIssueNumber),
                    Title: ReadString(reader, ordTitle, string.Empty),
                    ExecutionMode: ReadString(reader, ordExecutionMode, "parallel"),
                    Status: ReadString(reader, ordStatus, "pending"),
                    AssignedFamily: ReadString(reader, ordAssignedFamily, "claude"),
                    AssignedModel: ReadNullableString(reader, ordAssignedModel),
                    Role: ReadNullableString(reader, ordRole),
                    OwnerAgent: ReadNullableString(reader, ordOwnerAgent),
                    RiskClass: ReadString(reader, ordRiskClass, "M"),
                    UpdatedAtUtc: ParseUtc(ReadString(reader, ordUpdatedAt, string.Empty), now)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_subtasks read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<SwarmBusProjectSnapshot> AttachSubTasks(
        List<SwarmBusProjectSnapshot> projects,
        List<SwarmBusSubTaskSnapshot> subTasks)
    {
        if (projects.Count == 0 || subTasks.Count == 0)
        {
            return projects;
        }

        var byWorkspace = subTasks
            .GroupBy(t => t.WorkspaceId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<SwarmBusSubTaskSnapshot>)g.ToList(),
                StringComparer.Ordinal);

        for (var i = 0; i < projects.Count; i++)
        {
            if (byWorkspace.TryGetValue(projects[i].WorkspaceId, out var matching))
            {
                projects[i] = projects[i] with { SubTasks = matching };
            }
        }

        return projects;
    }

    private static HashSet<string> GetTableColumns(SqliteConnection connection, SwarmBusReadTable table)
    {
        using var cmd = connection.CreateCommand();
        switch (table)
        {
            case SwarmBusReadTable.Messages:
                cmd.CommandText = "PRAGMA table_info(messages);";
                break;
            case SwarmBusReadTable.Locks:
                cmd.CommandText = "PRAGMA table_info(locks);";
                break;
            case SwarmBusReadTable.AgentSessions:
                cmd.CommandText = "PRAGMA table_info(agent_sessions);";
                break;
            case SwarmBusReadTable.ProjectState:
                cmd.CommandText = "PRAGMA table_info(project_state);";
                break;
            case SwarmBusReadTable.ProjectIdeas:
                cmd.CommandText = "PRAGMA table_info(project_ideas);";
                break;
            case SwarmBusReadTable.ProjectSubTasks:
                cmd.CommandText = "PRAGMA table_info(project_subtasks);";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(table), table, "Unsupported SwarmBus read table.");
        }

        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(1));
        }

        return cols;
    }

    private static bool SqliteMasterHasTable(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND lower(name) = lower(@name) LIMIT 1";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static int TryGetOrdinal(HashSet<string> cols, SqliteDataReader reader, string columnName) =>
        cols.Contains(columnName) ? reader.GetOrdinal(columnName) : -1;

    private static string ReadString(SqliteDataReader reader, int ordinal, string fallback) =>
        ordinal < 0 || reader.IsDBNull(ordinal) ? fallback : reader.GetString(ordinal);

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        ordinal < 0 || reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static int? ReadNullableInt32(SqliteDataReader reader, int ordinal) =>
        ordinal < 0 || reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    private static DateTimeOffset? ReadNullableUtc(SqliteDataReader reader, int ordinal) =>
        ordinal < 0 || reader.IsDBNull(ordinal) ? null : ParseNullableUtc(reader.GetString(ordinal));

    private static string? CanonicalizeOptionalWorkspaceId(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : WorkspaceIdAliases.Normalize(raw);

    private static IReadOnlyList<string> ParseDecisionsJson(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return [];
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<string?>>(rawJson);
            if (parsed is null || parsed.Count == 0)
            {
                return [];
            }

            return parsed
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!.Trim())
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static DateTimeOffset? ParseNullableUtc(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset ParseUtc(string raw, DateTimeOffset fallback)
    {
        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : fallback;
    }
}
