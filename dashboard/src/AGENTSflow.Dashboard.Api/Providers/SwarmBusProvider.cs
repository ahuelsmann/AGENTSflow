using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Strictly read-only reader for the cross-tool AGENTSflow Swarm Bus SQLite database
/// (%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db with fallback to legacy swarm-bus.db).
/// </summary>
public class SwarmBusProvider
{
    private const int RecentMessageLimit = 20;

    public virtual Task<SwarmBusResponse> GetSwarmBusAsync(ResolvedDashboardPaths paths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;

        var dbPath = paths.SwarmBusDbPath;
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return Task.FromResult(new SwarmBusResponse(
                GeneratedAtUtc: now,
                UnreadCount: 0,
                ActiveLockCount: 0,
                RecentMessages: [],
                ActiveLocks: [],
                Source: new SourceHealth("ok", now, "Swarm bus not initialized yet."),
                Sessions: [],
                Projects: [],
                QueuedIdeas: []));
        }

        try
        {
            using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);

            var unreadCount = 0;
            using (var unreadCmd = connection.CreateCommand())
            {
                unreadCmd.CommandText = "SELECT COUNT(*) FROM messages WHERE status = 'unread'";
                var raw = unreadCmd.ExecuteScalar();
                if (raw is not null && raw != DBNull.Value)
                {
                    unreadCount = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                }
            }

            var hasMsgWorkspace = TableHasColumn(connection, "messages", "workspace_id");
            var messages = new List<SwarmBusMessageInfo>(RecentMessageLimit);
            using (var msgCmd = connection.CreateCommand())
            {
                var workspaceSelect = hasMsgWorkspace ? ", workspace_id" : string.Empty;
                msgCmd.CommandText = $"""
                    SELECT id, created_at_utc, sender, recipient, topic, body,
                           pr_number, issue_number, priority, reply_to_id, status, acked_by{workspaceSelect}
                    FROM messages
                    ORDER BY id DESC
                    LIMIT @limit
                    """;
                msgCmd.Parameters.AddWithValue("@limit", RecentMessageLimit);

                using var reader = msgCmd.ExecuteReader();
                while (reader.Read())
                {
                    var createdAt = ParseUtc(reader.IsDBNull(1) ? string.Empty : reader.GetString(1), now);
                    messages.Add(new SwarmBusMessageInfo(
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
                        WorkspaceId: hasMsgWorkspace && !reader.IsDBNull(12) ? reader.GetString(12) : null));
                }
            }

            var hasLockWorkspace = TableHasColumn(connection, "locks", "workspace_id");
            var locks = new List<SwarmBusLockInfo>();
            using (var lockCmd = connection.CreateCommand())
            {
                var workspaceSelect = hasLockWorkspace ? ", workspace_id" : string.Empty;
                lockCmd.CommandText = $"""
                    SELECT id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc{workspaceSelect}
                    FROM locks
                    ORDER BY id ASC
                    """;
                using var reader = lockCmd.ExecuteReader();
                while (reader.Read())
                {
                    var expiresAt = ParseUtc(reader.IsDBNull(5) ? string.Empty : reader.GetString(5), DateTimeOffset.MinValue);
                    if (expiresAt <= now)
                    {
                        continue;
                    }

                    var claimedAt = ParseUtc(reader.IsDBNull(4) ? string.Empty : reader.GetString(4), now);
                    locks.Add(new SwarmBusLockInfo(
                        Id: reader.GetInt64(0),
                        Agent: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        PathPattern: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        PrNumber: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                        ClaimedAtUtc: claimedAt,
                        ExpiresAtUtc: expiresAt,
                        WorkspaceId: hasLockWorkspace && !reader.IsDBNull(6) ? reader.GetString(6) : null));
                }
            }

            var notices = new List<string>();
            var sessions = ReadSessions(connection, now, notices);
            var projects = ReadProjects(connection, now, notices);
            var queuedIdeas = ReadQueuedIdeas(connection, now, notices);
            var subTasks = ReadSubTasks(connection, now, notices);

            var source = notices.Count > 0
                ? new SourceHealth("degraded", now, string.Join(" | ", notices))
                : new SourceHealth("ok", now);

            return Task.FromResult(new SwarmBusResponse(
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
        catch (SqliteException ex) when (SqliteReadOnlyHelper.IsBusyOrLocked(ex))
        {
            return Task.FromResult(new SwarmBusResponse(
                GeneratedAtUtc: now,
                UnreadCount: 0,
                ActiveLockCount: 0,
                RecentMessages: [],
                ActiveLocks: [],
                Source: new SourceHealth("degraded", now, $"Swarm bus SQLite busy: {ex.Message}"),
                Sessions: [],
                Projects: [],
                QueuedIdeas: []));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new SwarmBusResponse(
                GeneratedAtUtc: now,
                UnreadCount: 0,
                ActiveLockCount: 0,
                RecentMessages: [],
                ActiveLocks: [],
                Source: new SourceHealth("degraded", now, $"Swarm bus read failed: {ex.Message}"),
                Sessions: [],
                Projects: [],
                QueuedIdeas: []));
        }
    }

    private static List<SwarmBusSessionInfo> ReadSessions(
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
            var cols = GetTableColumns(connection, "agent_sessions");
            if (!cols.Contains("workspace_id") ||
                !cols.Contains("agent") ||
                !cols.Contains("state") ||
                !cols.Contains("registered_at_utc") ||
                !cols.Contains("updated_at_utc"))
            {
                notices.Add("agent_sessions schema missing required columns.");
                return [];
            }

            var hasSessionId = cols.Contains("session_id");
            var hasTool = cols.Contains("tool");
            var hasModel = cols.Contains("model");
            var hasActivity = cols.Contains("activity");
            var hasIssueNumber = cols.Contains("issue_number");
            var hasBranch = cols.Contains("branch");
            var hasActivityExpires = cols.Contains("activity_expires_utc");

            var list = new List<SwarmBusSessionInfo>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT workspace_id,
                       agent,
                       {(hasSessionId ? "session_id" : "NULL")},
                       {(hasTool ? "tool" : "NULL")},
                       {(hasModel ? "model" : "NULL")},
                       state,
                       {(hasActivity ? "activity" : "NULL")},
                       {(hasIssueNumber ? "issue_number" : "NULL")},
                       {(hasBranch ? "branch" : "NULL")},
                       registered_at_utc,
                       updated_at_utc,
                       {(hasActivityExpires ? "activity_expires_utc" : "NULL")}
                FROM agent_sessions
                ORDER BY workspace_id ASC, updated_at_utc DESC, agent ASC
                LIMIT 100
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var state = reader.IsDBNull(5) ? "idle" : reader.GetString(5);
                if (string.IsNullOrWhiteSpace(state))
                {
                    state = "idle";
                }

                var activityExpiresUtc = reader.IsDBNull(11)
                    ? (DateTimeOffset?)null
                    : ParseNullableUtc(reader.GetString(11));

                var effectiveState = !state.Equals("idle", StringComparison.OrdinalIgnoreCase) &&
                                     (!activityExpiresUtc.HasValue || activityExpiresUtc.Value <= now)
                    ? "idle"
                    : state;

                list.Add(new SwarmBusSessionInfo(
                    WorkspaceId: reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    Agent: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    SessionId: reader.IsDBNull(2) ? null : reader.GetString(2),
                    Tool: reader.IsDBNull(3) ? null : reader.GetString(3),
                    Model: reader.IsDBNull(4) ? null : reader.GetString(4),
                    State: state,
                    EffectiveState: effectiveState,
                    Activity: reader.IsDBNull(6) ? null : reader.GetString(6),
                    IssueNumber: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    Branch: reader.IsDBNull(8) ? null : reader.GetString(8),
                    RegisteredAtUtc: ParseUtc(reader.IsDBNull(9) ? string.Empty : reader.GetString(9), now),
                    UpdatedAtUtc: ParseUtc(reader.IsDBNull(10) ? string.Empty : reader.GetString(10), now),
                    ActivityExpiresUtc: activityExpiresUtc));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"agent_sessions read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<SwarmBusProjectStateInfo> ReadProjects(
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
            var cols = GetTableColumns(connection, "project_state");
            if (!cols.Contains("workspace_id") ||
                !cols.Contains("updated_at_utc") ||
                !cols.Contains("updated_by"))
            {
                notices.Add("project_state schema missing required columns.");
                return [];
            }

            var hasActiveGoal = cols.Contains("active_goal");
            var hasCurrentSlice = cols.Contains("current_slice");
            var hasLeadAgent = cols.Contains("lead_agent");
            var hasLeadLease = cols.Contains("lead_lease_expires_utc");
            var hasDecisionsJson = cols.Contains("decisions_json");
            var hasRounds = cols.Contains("lifecycle_phase") &&
                            cols.Contains("round_number") &&
                            cols.Contains("sol_round_status") &&
                            cols.Contains("opus_round_status") &&
                            cols.Contains("gemini_round_status");

            var list = new List<SwarmBusProjectStateInfo>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT workspace_id,
                       {(hasActiveGoal ? "active_goal" : "NULL")},
                       {(hasCurrentSlice ? "current_slice" : "NULL")},
                       {(hasLeadAgent ? "lead_agent" : "NULL")},
                       {(hasLeadLease ? "lead_lease_expires_utc" : "NULL")},
                       {(hasDecisionsJson ? "decisions_json" : "'[]'")},
                       updated_at_utc,
                       updated_by,
                       {(hasRounds ? "lifecycle_phase" : "'plan'")},
                       {(hasRounds ? "round_number" : "1")},
                       {(hasRounds ? "sol_round_status" : "'pending'")},
                       {(hasRounds ? "opus_round_status" : "'pending'")},
                       {(hasRounds ? "gemini_round_status" : "'pending'")}
                FROM project_state
                ORDER BY workspace_id ASC
                LIMIT 100
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var leadAgent = reader.IsDBNull(3) ? null : reader.GetString(3);
                var leadLeaseExpiresUtc = reader.IsDBNull(4)
                    ? (DateTimeOffset?)null
                    : ParseNullableUtc(reader.GetString(4));
                var isLeadActive = !string.IsNullOrWhiteSpace(leadAgent) &&
                                   leadLeaseExpiresUtc.HasValue &&
                                   leadLeaseExpiresUtc.Value > now;
                var decisions = ParseDecisionsJson(reader.IsDBNull(5) ? null : reader.GetString(5));

                list.Add(new SwarmBusProjectStateInfo(
                    WorkspaceId: reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    ActiveGoal: reader.IsDBNull(1) ? null : reader.GetString(1),
                    CurrentSlice: reader.IsDBNull(2) ? null : reader.GetString(2),
                    LeadAgent: leadAgent,
                    LeadLeaseExpiresUtc: leadLeaseExpiresUtc,
                    IsLeadActive: isLeadActive,
                    Decisions: decisions,
                    UpdatedAtUtc: ParseUtc(reader.IsDBNull(6) ? string.Empty : reader.GetString(6), now),
                    UpdatedBy: reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    RoundState: new TriFamilyRoundInfo(
                        LifecyclePhase: reader.IsDBNull(8) ? "plan" : reader.GetString(8),
                        RoundNumber: reader.IsDBNull(9) ? 1 : Convert.ToInt32(reader.GetValue(9), System.Globalization.CultureInfo.InvariantCulture),
                        SolStatus: reader.IsDBNull(10) ? "pending" : reader.GetString(10),
                        OpusStatus: reader.IsDBNull(11) ? "pending" : reader.GetString(11),
                        GeminiStatus: reader.IsDBNull(12) ? "pending" : reader.GetString(12))));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_state read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<SwarmBusIdeaInfo> ReadQueuedIdeas(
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
            var cols = GetTableColumns(connection, "project_ideas");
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

            var hasDetails = cols.Contains("details");
            var hasIssueNumber = cols.Contains("issue_number");

            var list = new List<SwarmBusIdeaInfo>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT id,
                       workspace_id,
                       title,
                       {(hasDetails ? "details" : "NULL")},
                       priority,
                       status,
                       {(hasIssueNumber ? "issue_number" : "NULL")},
                       created_by,
                       created_at_utc,
                       updated_at_utc
                FROM project_ideas
                WHERE status = 'queued'
                ORDER BY priority ASC, id ASC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SwarmBusIdeaInfo(
                    Id: reader.GetInt64(0),
                    WorkspaceId: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    Title: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Details: reader.IsDBNull(3) ? null : reader.GetString(3),
                    Priority: reader.IsDBNull(4) ? 2 : reader.GetInt32(4),
                    Status: reader.IsDBNull(5) ? "queued" : reader.GetString(5),
                    IssueNumber: reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    CreatedBy: reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    CreatedAtUtc: ParseUtc(reader.IsDBNull(8) ? string.Empty : reader.GetString(8), now),
                    UpdatedAtUtc: ParseUtc(reader.IsDBNull(9) ? string.Empty : reader.GetString(9), now)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_ideas read degraded: {ex.Message}");
            return [];
        }
    }

    private static List<ProjectSubTaskInfo> ReadSubTasks(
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
            var cols = GetTableColumns(connection, "project_subtasks");
            string[] required = ["id", "workspace_id", "title", "execution_mode", "status", "assigned_family", "risk_class", "updated_at_utc"];
            if (required.Any(c => !cols.Contains(c)))
            {
                notices.Add("project_subtasks schema missing required columns.");
                return [];
            }

            string Opt(string col) => cols.Contains(col) ? col : "NULL";

            var list = new List<ProjectSubTaskInfo>();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT id, workspace_id, {Opt("issue_number")}, title, execution_mode, status,
                       assigned_family, {Opt("assigned_model")}, {Opt("role")}, {Opt("owner_agent")},
                       risk_class, updated_at_utc
                FROM project_subtasks
                ORDER BY updated_at_utc DESC, id DESC
                LIMIT 200
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string Str(int i, string fallback = "") => reader.IsDBNull(i) ? fallback : reader.GetString(i);
                string? NStr(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                list.Add(new ProjectSubTaskInfo(
                    Id: reader.GetInt64(0),
                    WorkspaceId: Str(1),
                    IssueNumber: reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    Title: Str(3),
                    ExecutionMode: Str(4, "parallel"),
                    Status: Str(5, "pending"),
                    AssignedFamily: Str(6, "claude"),
                    AssignedModel: NStr(7),
                    Role: NStr(8),
                    OwnerAgent: NStr(9),
                    RiskClass: Str(10, "M"),
                    UpdatedAtUtc: ParseUtc(Str(11), now)));
            }

            return list;
        }
        catch (SqliteException ex)
        {
            notices.Add($"project_subtasks read degraded: {ex.Message}");
            return [];
        }
    }

    private static HashSet<string> GetTableColumns(SqliteConnection connection, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(1));
        }

        return cols;
    }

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

    private static bool SqliteMasterHasTable(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND lower(name) = lower(@name) LIMIT 1";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool TableHasColumn(SqliteConnection connection, string tableName, string columnName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
