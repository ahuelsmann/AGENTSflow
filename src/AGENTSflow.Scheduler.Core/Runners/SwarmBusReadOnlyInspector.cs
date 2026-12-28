using System.Globalization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Wake;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.Runners;

/// <summary>
/// Strictly read-only (<see cref="SqliteOpenMode.ReadOnly"/>) SQLite inspector for SwarmBus diagnostics,
/// dry-run retention estimation, Communication-Stau detection, and <c>bus status</c> queries.
/// Never runs migrations, enables WAL, or prunes expired rows.
/// </summary>
public static class SwarmBusReadOnlyInspector
{
    public static SwarmSchemaDiagnostics ReadSchemaDiagnostics(string databasePath)
    {
        using var connection = OpenReadOnlyConnection(databasePath);

        var userVersion = ReadUserVersion(connection);
        var migrationsVersion = 0;
        if (TableExists(connection, "schema_migrations"))
        {
            using var maxCmd = connection.CreateCommand();
            maxCmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
            var raw = maxCmd.ExecuteScalar();
            if (raw is not null && raw != DBNull.Value)
            {
                migrationsVersion = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
        }

        return new SwarmSchemaDiagnostics(
            UserVersion: userVersion,
            MigrationsTableVersion: migrationsVersion,
            SupportedVersion: SwarmBusConstants.CurrentSchemaVersion,
            IsConsistent: userVersion == migrationsVersion && userVersion <= SwarmBusConstants.CurrentSchemaVersion);
    }

    public static (long MessageBytes, long FlowDeckBytes) ReadPayloadByteTotals(string databasePath)
    {
        using var connection = OpenReadOnlyConnection(databasePath);

        long msgBytes = 0;
        if (TableExists(connection, "messages"))
        {
            using var msgCmd = connection.CreateCommand();
            msgCmd.CommandText = """
                SELECT COALESCE(SUM(
                    COALESCE(LENGTH(CAST(sender AS BLOB)), 0) +
                    COALESCE(LENGTH(CAST(recipient AS BLOB)), 0) +
                    COALESCE(LENGTH(CAST(topic AS BLOB)), 0) +
                    COALESCE(LENGTH(CAST(body AS BLOB)), 0) +
                    COALESCE(LENGTH(CAST(state AS BLOB)), 0)
                ), 0) FROM messages;
                """;
            var raw = msgCmd.ExecuteScalar();
            if (raw is not null && raw != DBNull.Value)
            {
                msgBytes = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }
        }

        long fdBytes = 0;
        if (TableExists(connection, "flowdeck_events"))
        {
            using var evCmd = connection.CreateCommand();
            evCmd.CommandText = "SELECT COALESCE(SUM(COALESCE(LENGTH(CAST(payload_json AS BLOB)), 0)), 0) FROM flowdeck_events;";
            var raw = evCmd.ExecuteScalar();
            if (raw is not null && raw != DBNull.Value)
            {
                fdBytes += Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }
        }

        if (TableExists(connection, "flowdeck_turns"))
        {
            using var turnCmd = connection.CreateCommand();
            turnCmd.CommandText = "SELECT COALESCE(SUM(COALESCE(LENGTH(CAST(summary_md AS BLOB)), 0)), 0) FROM flowdeck_turns;";
            var raw = turnCmd.ExecuteScalar();
            if (raw is not null && raw != DBNull.Value)
            {
                fdBytes += Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            }
        }

        return (msgBytes, fdBytes);
    }

    public static (int TotalStale, IReadOnlyList<StaleUnreadRecipientSummary> Breakdown) ReadStaleUnreadBacklog(
        string databasePath,
        DateTimeOffset now,
        int thresholdHours)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return (0, []);
        }

        var cutoff = now - TimeSpan.FromHours(Math.Max(1, thresholdHours));
        using var connection = OpenReadOnlyConnection(databasePath);

        if (!TableExists(connection, "messages"))
        {
            return (0, []);
        }

        var hasWorkspaceId = HasMessagesColumn(connection, "workspace_id");
        using var cmd = connection.CreateCommand();
        if (hasWorkspaceId)
        {
            cmd.CommandText = "SELECT workspace_id, recipient, topic, created_at_utc FROM messages WHERE status = 'unread' ORDER BY id ASC;";
        }
        else
        {
            cmd.CommandText = "SELECT 'default' AS workspace_id, recipient, topic, created_at_utc FROM messages WHERE status = 'unread' ORDER BY id ASC;";
        }

        var groups = new Dictionary<(string WorkspaceId, string Recipient), (int Count, DateTimeOffset Oldest, string? SampleTopic)>();
        var totalStale = 0;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var rawCreated = reader.IsDBNull(3) ? null : reader.GetString(3);
            if (!DateTimeOffset.TryParse(
                    rawCreated,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var createdAtUtc) ||
                createdAtUtc >= cutoff)
            {
                continue;
            }

            totalStale++;
            var workspaceId = reader.IsDBNull(0) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(0);
            var recipient = reader.IsDBNull(1) ? "unknown" : reader.GetString(1);
            var topic = reader.IsDBNull(2) ? null : reader.GetString(2);
            var key = (workspaceId.ToLowerInvariant(), recipient.ToLowerInvariant());

            if (groups.TryGetValue(key, out var existing))
            {
                var oldest = createdAtUtc < existing.Oldest ? createdAtUtc : existing.Oldest;
                groups[key] = (existing.Count + 1, oldest, existing.SampleTopic ?? topic);
            }
            else
            {
                groups[key] = (1, createdAtUtc, topic);
            }
        }

        var breakdown = groups
            .Select(static kvp => new StaleUnreadRecipientSummary(
                WorkspaceId: kvp.Key.WorkspaceId,
                Recipient: kvp.Key.Recipient,
                Count: kvp.Value.Count,
                OldestCreatedAtUtc: kvp.Value.Oldest,
                SampleTopic: kvp.Value.SampleTopic))
            .OrderByDescending(static g => g.Count)
            .ThenBy(static g => g.OldestCreatedAtUtc)
            .ToList();

        return (totalStale, breakdown);
    }

    public static (SwarmSchemaDiagnostics Diagnostics, SwarmBusStatusSnapshot Snapshot) ReadBusStatus(
        string databasePath,
        DateTimeOffset now,
        string? workspaceId,
        int limit)
    {
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var allWorkspaces = string.Equals(workspaceId?.Trim(), "*", StringComparison.Ordinal) ||
                            string.IsNullOrWhiteSpace(workspaceId);
        var normalizedWorkspace = allWorkspaces ? "*" : PathPatternMatcher.NormalizeWorkspaceId(workspaceId);

        var diagnostics = ReadSchemaDiagnostics(databasePath);
        using var connection = OpenReadOnlyConnection(databasePath);

        var unreadByRecipient = new List<RecipientUnreadCount>();
        var totalUnread = 0;
        if (TableExists(connection, "messages"))
        {
            var hasWorkspace = HasMessagesColumn(connection, "workspace_id");
            using var cmd = connection.CreateCommand();
            if (hasWorkspace)
            {
                cmd.CommandText = """
                    SELECT recipient, COUNT(*)
                    FROM messages
                    WHERE status = 'unread'
                      AND (@allWs = 1 OR workspace_id = @ws)
                    GROUP BY recipient
                    ORDER BY COUNT(*) DESC, recipient ASC;
                    """;
                cmd.Parameters.AddWithValue("@allWs", allWorkspaces ? 1 : 0);
                cmd.Parameters.AddWithValue("@ws", normalizedWorkspace);
            }
            else
            {
                cmd.CommandText = """
                    SELECT recipient, COUNT(*)
                    FROM messages
                    WHERE status = 'unread'
                    GROUP BY recipient
                    ORDER BY COUNT(*) DESC, recipient ASC;
                    """;
            }

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var count = reader.GetInt32(1);
                totalUnread += count;
                unreadByRecipient.Add(new RecipientUnreadCount(reader.GetString(0), count));
            }
        }

        var activeLocks = ReadActiveLocksReadOnly(connection, now, allWorkspaces, normalizedWorkspace);
        var recentMessages = ReadRecentMessagesReadOnly(connection, allWorkspaces, normalizedWorkspace, clampedLimit);
        var queuedIdeas = ReadQueuedIdeaCountReadOnly(connection, allWorkspaces, normalizedWorkspace);
        var codexWakeHealth = CodexWakeSqliteReader.ReadCodexWakeHealthSummary(connection, allWorkspaces, normalizedWorkspace, now);

        var snapshot = new SwarmBusStatusSnapshot(
            GeneratedAtUtc: now,
            WorkspaceId: normalizedWorkspace,
            TotalUnread: totalUnread,
            UnreadByRecipient: unreadByRecipient,
            ActiveLocks: activeLocks,
            RecentMessages: recentMessages,
            QueuedIdeaCount: queuedIdeas,
            SchemaVersion: diagnostics.UserVersion,
            CodexWakeHealth: codexWakeHealth);

        return (diagnostics, snapshot);
    }

    private static List<PathLockLease> ReadActiveLocksReadOnly(
        SqliteConnection connection,
        DateTimeOffset now,
        bool allWorkspaces,
        string workspaceId)
    {
        var locks = new List<PathLockLease>();
        if (!TableExists(connection, "locks"))
        {
            return locks;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc
            FROM locks
            WHERE (@allWs = 1 OR workspace_id = @ws)
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("@allWs", allWorkspaces ? 1 : 0);
        cmd.Parameters.AddWithValue("@ws", workspaceId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var claimedAt = ParseUtcOrMin(reader.IsDBNull(5) ? null : reader.GetString(5));
            var expiresAt = ParseUtcOrMin(reader.IsDBNull(6) ? null : reader.GetString(6));
            if (expiresAt <= now)
            {
                continue;
            }

            locks.Add(new PathLockLease(
                Id: reader.GetInt64(0),
                Agent: reader.GetString(2),
                PathPattern: reader.GetString(3),
                PrNumber: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                ClaimedAtUtc: claimedAt,
                ExpiresAtUtc: expiresAt,
                WorkspaceId: reader.IsDBNull(1) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(1)));
        }

        return locks;
    }

    private static List<SwarmMessageEnvelope> ReadRecentMessagesReadOnly(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        int limit)
    {
        var messages = new List<SwarmMessageEnvelope>();
        if (!TableExists(connection, "messages"))
        {
            return messages;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, created_at_utc, sender, recipient, topic, body, pr_number, issue_number, priority, status
            FROM messages
            WHERE (@allWs = 1 OR workspace_id = @ws)
            ORDER BY id DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@allWs", allWorkspaces ? 1 : 0);
        cmd.Parameters.AddWithValue("@ws", workspaceId);
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            messages.Add(new SwarmMessageEnvelope(
                Id: reader.GetInt64(0),
                CreatedAtUtc: ParseUtcOrMin(reader.IsDBNull(2) ? null : reader.GetString(2)),
                Sender: reader.GetString(3),
                Recipient: reader.GetString(4),
                Topic: reader.GetString(5),
                Body: reader.GetString(6),
                PrNumber: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                IssueNumber: reader.IsDBNull(8) ? null : reader.GetInt32(8),
                Priority: reader.IsDBNull(9) ? "normal" : reader.GetString(9),
                Status: reader.IsDBNull(10) ? "unread" : reader.GetString(10),
                WorkspaceId: reader.IsDBNull(1) ? SwarmBusConstants.DefaultWorkspaceId : reader.GetString(1)));
        }

        return messages;
    }

    private static int ReadQueuedIdeaCountReadOnly(SqliteConnection connection, bool allWorkspaces, string workspaceId)
    {
        if (!TableExists(connection, "project_ideas"))
        {
            return 0;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM project_ideas
            WHERE status = 'queued'
              AND (@allWs = 1 OR workspace_id = @ws);
            """;
        cmd.Parameters.AddWithValue("@allWs", allWorkspaces ? 1 : 0);
        cmd.Parameters.AddWithValue("@ws", workspaceId);
        var raw = cmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value ? Convert.ToInt32(raw, CultureInfo.InvariantCulture) : 0;
    }

    public static string? TryReadMetaValue(
        string? databasePath,
        string key,
        string workspaceId = SwarmBusConstants.DefaultWorkspaceId)
    {
        if (string.IsNullOrWhiteSpace(databasePath) ||
            string.IsNullOrWhiteSpace(key) ||
            !File.Exists(databasePath))
        {
            return null;
        }

        try
        {
            using var connection = OpenReadOnlyConnection(databasePath);
            if (!TableExists(connection, "meta"))
            {
                return null;
            }

            var normalizedWs = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT value
                FROM meta
                WHERE workspace_id = @ws AND key = @key
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("@ws", normalizedWs);
            cmd.Parameters.AddWithValue("@key", key.Trim());
            var raw = cmd.ExecuteScalar();
            return raw is string text ? text : null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SqliteConnection OpenReadOnlyConnection(string databasePath)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        var connection = new SqliteConnection(connStr);
        connection.Open();
        return connection;
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var raw = cmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value ? Convert.ToInt32(raw, CultureInfo.InvariantCulture) : 0;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1;";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool HasMessagesColumn(SqliteConnection connection, string columnName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(messages);";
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

    private static DateTimeOffset ParseUtcOrMin(string? raw) =>
        DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : DateTimeOffset.MinValue;
}
