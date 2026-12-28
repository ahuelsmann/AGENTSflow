using System.Globalization;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Wake;

/// <summary>
/// Strictly read-only SQLite helper that gathers per-workspace Codex wake attempt telemetry
/// from <c>meta</c> (primary) with fallback to <c>messages</c> wake columns, shared across
/// <c>bus_status</c>, <see cref="ReadModel.SqliteSwarmBusReadModel"/>, and read-only CLI inspectors.
/// </summary>
public static class CodexWakeSqliteReader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const string SelectMetaWithWorkspaceAndUpdatedSql =
        "SELECT workspace_id, value, updated_at_utc FROM meta WHERE key = @key";

    private const string SelectMetaWithWorkspaceOnlySql =
        "SELECT workspace_id, value, NULL FROM meta WHERE key = @key";

    private const string SelectMetaLegacyWithUpdatedSql =
        "SELECT 'default', value, updated_at_utc FROM meta WHERE key = @key";

    private const string SelectMetaLegacyOnlySql =
        "SELECT 'default', value, NULL FROM meta WHERE key = @key";

    private const string SelectMessagesV2FullWakeSql = """
        SELECT id, workspace_id, created_at_utc, wake_state, wake_ok
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND (wake_state IN ('ok', 'failed') OR wake_ok IN (0, 1))
        ORDER BY id DESC
        LIMIT 250
        """;

    private const string SelectMessagesV2WakeStateOnlySql = """
        SELECT id, workspace_id, created_at_utc, wake_state, NULL
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND wake_state IN ('ok', 'failed')
        ORDER BY id DESC
        LIMIT 250
        """;

    private const string SelectMessagesV2WakeOkOnlySql = """
        SELECT id, workspace_id, created_at_utc, NULL, wake_ok
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND wake_ok IN (0, 1)
        ORDER BY id DESC
        LIMIT 250
        """;

    private const string SelectMessagesLegacyFullWakeSql = """
        SELECT id, 'default', created_at_utc, wake_state, wake_ok
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND (wake_state IN ('ok', 'failed') OR wake_ok IN (0, 1))
        ORDER BY id DESC
        LIMIT 250
        """;

    private const string SelectMessagesLegacyWakeStateOnlySql = """
        SELECT id, 'default', created_at_utc, wake_state, NULL
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND wake_state IN ('ok', 'failed')
        ORDER BY id DESC
        LIMIT 250
        """;

    private const string SelectMessagesLegacyWakeOkOnlySql = """
        SELECT id, 'default', created_at_utc, NULL, wake_ok
        FROM messages
        WHERE (lower(recipient) LIKE '%codex%' OR lower(recipient) = 'all')
          AND wake_ok IN (0, 1)
        ORDER BY id DESC
        LIMIT 250
        """;

    public static string SerializeAttemptMetadata(CodexWakeAttemptRecord record)
    {
        var sanitized = new PersistedWakeAttempt(
            Ok: record.Ok,
            Attempted: record.Attempted,
            Reason: CodexWakeRouteResolver.SanitizeWakeReason(record.Reason, record.Ok),
            AtUtc: record.AtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            MessageId: record.MessageId);
        return JsonSerializer.Serialize(sanitized, SerializerOptions);
    }

    public static CodexWakeAttemptRecord? TryDeserializeAttemptMetadata(string? rawJson, DateTimeOffset fallbackAtUtc)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<PersistedWakeAttempt>(rawJson, SerializerOptions);
            if (parsed is null)
            {
                return null;
            }

            return new CodexWakeAttemptRecord(
                Ok: parsed.Ok,
                Attempted: parsed.Attempted,
                Reason: CodexWakeRouteResolver.SanitizeWakeReason(parsed.Reason, parsed.Ok),
                AtUtc: ParseUtcOrDefault(parsed.AtUtc, fallbackAtUtc),
                MessageId: parsed.MessageId);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static CodexWakeHealthSummary ReadCodexWakeHealthSummary(
        SqliteConnection connection,
        bool allWorkspaces,
        string normalizedWorkspace,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var sessions = new List<CodexWakeSessionCandidate>();
        if (TableExists(connection, "agent_sessions"))
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT workspace_id, agent, session_id, tool, updated_at_utc
                FROM agent_sessions
                ORDER BY workspace_id ASC, updated_at_utc DESC
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var ws = WorkspaceIdAliases.Normalize(reader.IsDBNull(0) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(0));
                if (!allWorkspaces && !string.Equals(ws, normalizedWorkspace, StringComparison.Ordinal))
                {
                    continue;
                }

                sessions.Add(new CodexWakeSessionCandidate(
                    WorkspaceId: ws,
                    Agent: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    SessionId: reader.IsDBNull(2) ? null : reader.GetString(2),
                    Tool: reader.IsDBNull(3) ? null : reader.GetString(3),
                    UpdatedAtUtc: reader.IsDBNull(4) ? DateTimeOffset.MinValue : ParseUtcOrDefault(reader.GetString(4), DateTimeOffset.MinValue)));
            }
        }

        var lastWakeAttempts = ReadLastWakeAttemptsByWorkspace(
            connection,
            allWorkspaces,
            allWorkspaces ? null : normalizedWorkspace,
            now);

        IEnumerable<string> workspaceIds = allWorkspaces
            ? sessions.Select(static s => s.WorkspaceId).Concat(lastWakeAttempts.Keys)
            : [normalizedWorkspace];

        return CodexWakeRouteResolver.EvaluateSummary(workspaceIds, sessions, lastWakeAttempts, now);
    }

    public static IReadOnlyDictionary<string, CodexWakeAttemptRecord> ReadLastWakeAttemptsByWorkspace(
        SqliteConnection connection,
        bool allWorkspaces,
        string? workspaceId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var normalizedFilter = allWorkspaces || string.IsNullOrWhiteSpace(workspaceId)
            ? null
            : WorkspaceIdAliases.Normalize(workspaceId);
        var attempts = new Dictionary<string, CodexWakeAttemptRecord>(StringComparer.Ordinal);

        ReadFromMetaTable(connection, normalizedFilter, now, attempts);
        ReadFallbackFromMessagesTable(connection, normalizedFilter, now, attempts);

        return attempts;
    }

    private static void ReadFromMetaTable(
        SqliteConnection connection,
        string? normalizedWorkspaceFilter,
        DateTimeOffset now,
        Dictionary<string, CodexWakeAttemptRecord> attempts)
    {
        if (!TableExists(connection, "meta"))
        {
            return;
        }

        var cols = GetTableColumns(connection, "meta");
        if (!cols.Contains("key") || !cols.Contains("value"))
        {
            return;
        }

        var hasWorkspace = cols.Contains("workspace_id");
        var hasUpdatedAt = cols.Contains("updated_at_utc");

        using var cmd = connection.CreateCommand();
        if (hasWorkspace && hasUpdatedAt)
        {
            cmd.CommandText = SelectMetaWithWorkspaceAndUpdatedSql;
        }
        else if (hasWorkspace)
        {
            cmd.CommandText = SelectMetaWithWorkspaceOnlySql;
        }
        else if (hasUpdatedAt)
        {
            cmd.CommandText = SelectMetaLegacyWithUpdatedSql;
        }
        else
        {
            cmd.CommandText = SelectMetaLegacyOnlySql;
        }

        cmd.Parameters.AddWithValue("@key", CodexWakeRouteResolver.LastWakeAttemptMetaKey);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var rawWs = reader.IsDBNull(0) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(0);
            var normalizedWs = WorkspaceIdAliases.Normalize(rawWs);
            if (normalizedWorkspaceFilter is not null &&
                !string.Equals(normalizedWs, normalizedWorkspaceFilter, StringComparison.Ordinal))
            {
                continue;
            }

            var rawValue = reader.IsDBNull(1) ? null : reader.GetString(1);
            var fallbackAt = reader.IsDBNull(2) ? now : ParseUtcOrDefault(reader.GetString(2), now);
            var parsed = TryDeserializeAttemptMetadata(rawValue, fallbackAt);
            if (parsed is null)
            {
                continue;
            }

            if (!attempts.TryGetValue(normalizedWs, out var existing) || parsed.AtUtc >= existing.AtUtc)
            {
                attempts[normalizedWs] = parsed;
            }
        }
    }

    private static void ReadFallbackFromMessagesTable(
        SqliteConnection connection,
        string? normalizedWorkspaceFilter,
        DateTimeOffset now,
        Dictionary<string, CodexWakeAttemptRecord> attempts)
    {
        if (!TableExists(connection, "messages"))
        {
            return;
        }

        var cols = GetTableColumns(connection, "messages");
        var hasWakeState = cols.Contains("wake_state");
        var hasWakeOk = cols.Contains("wake_ok");
        if (!hasWakeState && !hasWakeOk)
        {
            return;
        }

        var hasWorkspace = cols.Contains("workspace_id");

        using var cmd = connection.CreateCommand();
        if (hasWorkspace)
        {
            if (hasWakeState && hasWakeOk)
            {
                cmd.CommandText = SelectMessagesV2FullWakeSql;
            }
            else if (hasWakeState)
            {
                cmd.CommandText = SelectMessagesV2WakeStateOnlySql;
            }
            else
            {
                cmd.CommandText = SelectMessagesV2WakeOkOnlySql;
            }
        }
        else if (hasWakeState && hasWakeOk)
        {
            cmd.CommandText = SelectMessagesLegacyFullWakeSql;
        }
        else if (hasWakeState)
        {
            cmd.CommandText = SelectMessagesLegacyWakeStateOnlySql;
        }
        else
        {
            cmd.CommandText = SelectMessagesLegacyWakeOkOnlySql;
        }

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            var rawWs = reader.IsDBNull(1) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(1);
            var normalizedWs = WorkspaceIdAliases.Normalize(rawWs);
            if (normalizedWorkspaceFilter is not null &&
                !string.Equals(normalizedWs, normalizedWorkspaceFilter, StringComparison.Ordinal))
            {
                continue;
            }

            var createdAt = reader.IsDBNull(2) ? now : ParseUtcOrDefault(reader.GetString(2), now);
            var wakeState = reader.IsDBNull(3) ? null : reader.GetString(3)?.Trim().ToLowerInvariant();
            var wakeOk = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4);

            bool? resolvedOk = wakeState switch
            {
                "ok" => true,
                "failed" => false,
                "pending" => null,
                _ => wakeOk switch
                {
                    1 => true,
                    0 => false,
                    _ => null
                }
            };

            if (!resolvedOk.HasValue)
            {
                continue;
            }

            if (attempts.TryGetValue(normalizedWs, out var existing))
            {
                // Preserve richer meta telemetry unless a strictly newer message row exists without meta update.
                if (!existing.MessageId.HasValue || id <= existing.MessageId.Value)
                {
                    continue;
                }
            }

            attempts[normalizedWs] = new CodexWakeAttemptRecord(
                Ok: resolvedOk.Value,
                Attempted: true,
                Reason: resolvedOk.Value ? "ok" : "dispatch_error",
                AtUtc: createdAt,
                MessageId: id);
        }
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static HashSet<string> GetTableColumns(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        switch (tableName)
        {
            case "meta":
                cmd.CommandText = "PRAGMA table_info(meta);";
                break;
            case "messages":
                cmd.CommandText = "PRAGMA table_info(messages);";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(tableName), $"Unsupported table '{tableName}'.");
        }

        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(1));
        }

        return cols;
    }

    private static DateTimeOffset ParseUtcOrDefault(string? raw, DateTimeOffset fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : fallback;
    }

    private sealed record PersistedWakeAttempt(
        bool Ok,
        bool Attempted,
        string Reason,
        string AtUtc,
        long? MessageId);
}
