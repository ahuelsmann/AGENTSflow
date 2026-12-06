using System.Globalization;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.ReadModel;

public sealed partial class SqliteSwarmBusReadModel
{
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
            var ordLastAuditSha = TryGetOrdinal(cols, reader, "last_audit_sha");
            var ordLastAuditAtUtc = TryGetOrdinal(cols, reader, "last_audit_at_utc");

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
                    SubTasks: [],
                    LastAuditSha: ReadNullableString(reader, ordLastAuditSha),
                    LastAuditAtUtc: ReadNullableUtc(reader, ordLastAuditAtUtc));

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
