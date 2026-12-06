using System.Text.Json;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static void EnsureVirtualMasterSchema(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS agent_sessions (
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
            CREATE TABLE IF NOT EXISTS project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS project_ideas (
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
            CREATE INDEX IF NOT EXISTS idx_project_ideas_ws_status
              ON project_ideas (workspace_id, status, priority, id);
            """);

        EnsureTableColumns(connection, TableProjectState,
        [
            ("lifecycle_phase", "ALTER TABLE project_state ADD COLUMN lifecycle_phase TEXT NOT NULL DEFAULT 'plan';"),
            ("round_number", "ALTER TABLE project_state ADD COLUMN round_number INTEGER NOT NULL DEFAULT 1;"),
            ("sol_round_status", "ALTER TABLE project_state ADD COLUMN sol_round_status TEXT NOT NULL DEFAULT 'pending';"),
            ("opus_round_status", "ALTER TABLE project_state ADD COLUMN opus_round_status TEXT NOT NULL DEFAULT 'pending';"),
            ("gemini_round_status", "ALTER TABLE project_state ADD COLUMN gemini_round_status TEXT NOT NULL DEFAULT 'pending';"),
            ("last_audit_sha", "ALTER TABLE project_state ADD COLUMN last_audit_sha TEXT;"),
            ("last_audit_at_utc", "ALTER TABLE project_state ADD COLUMN last_audit_at_utc TEXT;")
        ]);
    }

    private static readonly string[] ValidLifecyclePhases = ["plan", "implement", "review", "auditing", "done"];
    private static readonly string[] ValidRoundStatuses = ["pending", "active", "pass", "findings"];

    private sealed record RoundFields(
        string Phase,
        int Round,
        string Sol,
        string Opus,
        string Gemini,
        string? LastAuditSha,
        DateTimeOffset? LastAuditAtUtc);

    private static string? NormalizeOptionalEnum(string? raw, string[] allowed, string label)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        if (!allowed.Contains(normalized))
        {
            throw new ArgumentException(
                $"Invalid {label} '{raw}'. Expected one of: {string.Join(", ", allowed)}.");
        }

        return normalized;
    }

    private static string? NormalizeOptionalCommitSha(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length is < 7 or > 40 || !trimmed.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException(
                $"Invalid last_audit_sha '{raw}'. Expected 7..40 hexadecimal characters.");
        }

        return trimmed.ToLowerInvariant();
    }

    private static void ValidateRoundFields(
        string? phase, int? round, string? sol, string? opus, string? gemini, string? lastAuditSha)
    {
        _ = NormalizeOptionalEnum(phase, ValidLifecyclePhases, "lifecycle_phase");
        _ = NormalizeOptionalEnum(sol, ValidRoundStatuses, "sol_status");
        _ = NormalizeOptionalEnum(opus, ValidRoundStatuses, "opus_status");
        _ = NormalizeOptionalEnum(gemini, ValidRoundStatuses, "gemini_status");
        _ = NormalizeOptionalCommitSha(lastAuditSha);
        if (round is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(round), "round_number must be >= 1.");
        }
    }

    private static RoundFields MergeRoundFields(
        ProjectStateRecord? existing,
        string? phase,
        int? round,
        string? sol,
        string? opus,
        string? gemini,
        string? lastAuditSha,
        DateTimeOffset? lastAuditAtUtc,
        DateTimeOffset now)
    {
        var normalizedPhase = NormalizeOptionalEnum(phase, ValidLifecyclePhases, "lifecycle_phase");
        var nextPhase = normalizedPhase ?? existing?.LifecyclePhase ?? "plan";
        var enteringAudit = string.Equals(normalizedPhase, "auditing", StringComparison.Ordinal) &&
                            !string.Equals(existing?.LifecyclePhase, "auditing", StringComparison.OrdinalIgnoreCase);

        var defaultSol = enteringAudit ? "pending" : existing?.SolRoundStatus ?? "pending";
        var defaultOpus = enteringAudit ? "pending" : existing?.OpusRoundStatus ?? "pending";
        var defaultGemini = enteringAudit ? "pending" : existing?.GeminiRoundStatus ?? "pending";

        var normalizedAuditSha = NormalizeOptionalCommitSha(lastAuditSha);
        return new RoundFields(
            nextPhase,
            round ?? existing?.RoundNumber ?? 1,
            NormalizeOptionalEnum(sol, ValidRoundStatuses, "sol_status") ?? defaultSol,
            NormalizeOptionalEnum(opus, ValidRoundStatuses, "opus_status") ?? defaultOpus,
            NormalizeOptionalEnum(gemini, ValidRoundStatuses, "gemini_status") ?? defaultGemini,
            normalizedAuditSha ?? existing?.LastAuditSha,
            lastAuditAtUtc ?? (normalizedAuditSha is not null ? now : existing?.LastAuditAtUtc));
    }

    private static string? ResolveRegisteredCodexThreadIdInTx(
        SqliteConnection connection,
        string workspaceId,
        string recipient,
        DateTimeOffset now)
    {
        var isBroadcast = string.Equals(recipient, AllRecipient, StringComparison.OrdinalIgnoreCase);
        var minUpdatedAtUtc = now.AddHours(-SwarmBusConstants.DefaultSessionRegistrationMaxAgeHours);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT session_id, updated_at_utc
            FROM agent_sessions
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND (lower(agent) = lower(@recipient) OR (@isBroadcast = 1 AND lower(agent) = 'codex'))
              AND session_id IS NOT NULL
              AND trim(session_id) <> ''
            ORDER BY updated_at_utc DESC
            LIMIT 1
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamRecipient, recipient);
        cmd.Parameters.AddWithValue("@isBroadcast", isBroadcast ? 1 : 0);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var sessionId = GetNullableString(reader, 0);
        var updatedAtUtc = GetNullableUtc(reader, 1);
        if (string.IsNullOrWhiteSpace(sessionId) || !updatedAtUtc.HasValue || updatedAtUtc.Value <= minUpdatedAtUtc)
        {
            return null;
        }

        return sessionId.Trim();
    }

    private static void UpsertProjectStateRowInTx(
        SqliteConnection connection,
        string workspaceId,
        string? activeGoal,
        string? currentSlice,
        string? leadAgent,
        string? leadLeaseExpiresIso,
        IReadOnlyList<string> decisions,
        string updatedAtIso,
        string updatedBy,
        RoundFields round)
    {
        var decisionsJson = JsonSerializer.Serialize(decisions);

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project_state (
                workspace_id, active_goal, current_slice, lead_agent,
                lead_lease_expires_utc, decisions_json, updated_at_utc, updated_by,
                lifecycle_phase, round_number, sol_round_status, opus_round_status, gemini_round_status,
                last_audit_sha, last_audit_at_utc)
            VALUES (
                @workspaceId, @activeGoal, @currentSlice, @leadAgent,
                @leadLeaseExpires, @decisionsJson, @updatedAt, @updatedBy,
                @phase, @round, @sol, @opus, @gemini,
                @lastAuditSha, @lastAuditAtUtc)
            ON CONFLICT(workspace_id) DO UPDATE SET
                active_goal = excluded.active_goal,
                current_slice = excluded.current_slice,
                lead_agent = excluded.lead_agent,
                lead_lease_expires_utc = excluded.lead_lease_expires_utc,
                decisions_json = excluded.decisions_json,
                updated_at_utc = excluded.updated_at_utc,
                updated_by = excluded.updated_by,
                lifecycle_phase = excluded.lifecycle_phase,
                round_number = excluded.round_number,
                sol_round_status = excluded.sol_round_status,
                opus_round_status = excluded.opus_round_status,
                gemini_round_status = excluded.gemini_round_status,
                last_audit_sha = excluded.last_audit_sha,
                last_audit_at_utc = excluded.last_audit_at_utc
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue("@activeGoal", (object?)activeGoal ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@currentSlice", (object?)currentSlice ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@leadAgent", (object?)leadAgent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@leadLeaseExpires", (object?)leadLeaseExpiresIso ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@decisionsJson", decisionsJson);
        cmd.Parameters.AddWithValue(ParamUpdatedAt, updatedAtIso);
        cmd.Parameters.AddWithValue("@updatedBy", updatedBy);
        cmd.Parameters.AddWithValue("@phase", round.Phase);
        cmd.Parameters.AddWithValue("@round", round.Round);
        cmd.Parameters.AddWithValue("@sol", round.Sol);
        cmd.Parameters.AddWithValue("@opus", round.Opus);
        cmd.Parameters.AddWithValue("@gemini", round.Gemini);
        cmd.Parameters.AddWithValue("@lastAuditSha", (object?)round.LastAuditSha ?? DBNull.Value);
        cmd.Parameters.AddWithValue(
            "@lastAuditAtUtc",
            round.LastAuditAtUtc is DateTimeOffset auditAt ? FormatUtc(auditAt) : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static ProjectStateRecord? ReadSingleProjectStateInTx(
        SqliteConnection connection,
        string workspaceId,
        DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT workspace_id, active_goal, current_slice, lead_agent,
                   lead_lease_expires_utc, decisions_json, updated_at_utc, updated_by,
                   lifecycle_phase, round_number, sol_round_status, opus_round_status, gemini_round_status,
                   last_audit_sha, last_audit_at_utc
            FROM project_state
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
            ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END
            LIMIT 1
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapProjectState(reader, now) : null;
    }

    private static List<ProjectStateRecord> ReadProjectStatesInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT workspace_id, active_goal, current_slice, lead_agent,
                   lead_lease_expires_utc, decisions_json, updated_at_utc, updated_by,
                   lifecycle_phase, round_number, sol_round_status, opus_round_status, gemini_round_status,
                   last_audit_sha, last_audit_at_utc
            FROM project_state
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
            ORDER BY workspace_id ASC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);

        var rows = new List<ProjectStateRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(MapProjectState(reader, now));
        }

        return rows;
    }

    private static ProjectStateRecord MapProjectState(SqliteDataReader reader, DateTimeOffset now)
    {
        var leadAgent = GetNullableString(reader, 3);
        var leadLeaseExpiresUtc = GetNullableUtc(reader, 4);
        var isLeadActive = !string.IsNullOrWhiteSpace(leadAgent) &&
                           leadLeaseExpiresUtc.HasValue &&
                           leadLeaseExpiresUtc.Value > now;
        var decisions = DeserializeDecisions(GetNullableString(reader, 5));

        return new ProjectStateRecord(
            WorkspaceId: reader.GetString(0),
            ActiveGoal: GetNullableString(reader, 1),
            CurrentSlice: GetNullableString(reader, 2),
            LeadAgent: leadAgent,
            LeadLeaseExpiresUtc: leadLeaseExpiresUtc,
            IsLeadActive: isLeadActive,
            Decisions: decisions,
            UpdatedAtUtc: ParseUtcOrMin(reader.GetString(6)),
            UpdatedBy: reader.GetString(7),
            LifecyclePhase: GetStringOrDefault(reader, 8, "plan"),
            RoundNumber: reader.IsDBNull(9) ? 1 : reader.GetInt32(9),
            SolRoundStatus: GetStringOrDefault(reader, 10, "pending"),
            OpusRoundStatus: GetStringOrDefault(reader, 11, "pending"),
            GeminiRoundStatus: GetStringOrDefault(reader, 12, "pending"),
            LastAuditSha: GetNullableString(reader, 13),
            LastAuditAtUtc: GetNullableUtc(reader, 14));
    }

    private static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<string> AppendDecision(IReadOnlyList<string>? existing, string? rawDecision)
    {
        var list = existing is null ? new List<string>() : new List<string>(existing);
        var trimmed = NormalizeOptionalText(rawDecision);
        if (trimmed is null)
        {
            return CapDecisions(list);
        }

        if (list.Count == 0 || !string.Equals(list[^1], trimmed, StringComparison.Ordinal))
        {
            list.Add(trimmed);
        }

        return CapDecisions(list);
    }

    private static List<string> NormalizeDecisionsList(IReadOnlyList<string> rawDecisions)
    {
        var list = new List<string>(rawDecisions.Count);
        foreach (var item in rawDecisions)
        {
            var trimmed = NormalizeOptionalText(item);
            if (trimmed is not null)
            {
                list.Add(trimmed);
            }
        }

        return CapDecisions(list);
    }

    private static List<string> CapDecisions(List<string> list)
    {
        if (list.Count <= SwarmBusConstants.MaxProjectDecisions)
        {
            return list;
        }

        return list.GetRange(list.Count - SwarmBusConstants.MaxProjectDecisions, SwarmBusConstants.MaxProjectDecisions);
    }

    private static IReadOnlyList<string> DeserializeDecisions(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return [];
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<string>>(rawJson);
            return parsed is null ? [] : NormalizeDecisionsList(parsed);
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
