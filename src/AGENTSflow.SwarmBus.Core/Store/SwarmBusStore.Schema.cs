using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static string NormalizeMessageStatus(string? rawStatus)
    {
        var candidate = rawStatus?.Trim().ToLowerInvariant();
        return candidate is StatusUnread or StatusAcked ? candidate : StatusUnread;
    }

    private static string? NormalizeLegacyWakeState(string? rawWakeState, int? wakeOk)
    {
        var candidate = rawWakeState?.Trim().ToLowerInvariant();
        if (candidate is WakeStatePending or WakeStateOk or WakeStateFailed)
        {
            return candidate;
        }

        return wakeOk switch
        {
            1 => WakeStateOk,
            0 => WakeStateFailed,
            _ => null
        };
    }

    private static string NormalizeLegacyReviewClaimStatus(string? rawStatus)
    {
        var candidate = rawStatus?.Trim().ToLowerInvariant();
        return candidate is StatusClaimed or StatusCompleted or StatusReleased
            ? candidate
            : StatusReleased;
    }

    private static string NormalizeLegacyWorkQueueStatus(string? rawStatus)
    {
        var candidate = rawStatus?.Trim().ToLowerInvariant();
        return candidate switch
        {
            StatusQueued or StatusClaimed or StatusDone or StatusRemoved => candidate,
            "completed" or "closed" => StatusDone,
            "deleted" or "cancelled" => StatusRemoved,
            _ => StatusQueued
        };
    }

    private void MigrateAndCreateSchema(SqliteConnection connection) =>
        ApplySchemaMigrations(connection, FormatUtc(_timeProvider.GetUtcNow()));

    private static void EnsureMessagesTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS messages (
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
              wake_state TEXT CHECK(wake_state IN ('pending','ok','failed')),
              wake_attempt_expires_at_utc TEXT
            );
            """);

        EnsureTableColumns(connection, TableMessages, [
            (ColWorkspaceId, "ALTER TABLE messages ADD COLUMN workspace_id TEXT NOT NULL DEFAULT 'default';"),
            ("state", "ALTER TABLE messages ADD COLUMN state TEXT;"),
            ("wake_ok", "ALTER TABLE messages ADD COLUMN wake_ok INTEGER;"),
            ("wake_state", "ALTER TABLE messages ADD COLUMN wake_state TEXT;"),
            ("wake_attempt_expires_at_utc", "ALTER TABLE messages ADD COLUMN wake_attempt_expires_at_utc TEXT;")
        ]);

        ExecuteNonQuery(connection, """
            CREATE INDEX IF NOT EXISTS idx_messages_recipient_status
              ON messages (recipient, status, id DESC);
            CREATE INDEX IF NOT EXISTS idx_messages_workspace_recipient_status
              ON messages (workspace_id, recipient, status, id DESC);
            """);
    }

    private static void EnsureLocksTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL,
              UNIQUE(workspace_id, path_pattern)
            );
            """);

        EnsureTableColumns(connection, TableLocks, [
            (ColWorkspaceId, "ALTER TABLE locks ADD COLUMN workspace_id TEXT NOT NULL DEFAULT 'default';")
        ]);

        ExecuteNonQuery(connection, """
            CREATE INDEX IF NOT EXISTS idx_locks_expires
              ON locks (expires_at_utc);
            CREATE INDEX IF NOT EXISTS idx_locks_workspace
              ON locks (workspace_id, expires_at_utc);
            """);
    }

    private static void EnsureReviewClaimsTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS review_claims (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              pr_number INTEGER NOT NULL,
              head_sha TEXT NOT NULL,
              role TEXT NOT NULL,
              agent TEXT NOT NULL,
              claimed_at_utc TEXT NOT NULL,
              status TEXT NOT NULL DEFAULT 'claimed' CHECK(status IN ('claimed','completed','released')),
              expires_at_utc TEXT,
              completed_at_utc TEXT,
              verdict TEXT,
              reviewer_model TEXT,
              risk_class TEXT,
              signoff_verified INTEGER NOT NULL DEFAULT 0,
              UNIQUE(workspace_id, pr_number, head_sha, role)
            );
            """);

        EnsureTableColumns(connection, TableReviewClaims, [
            (ColWorkspaceId, "ALTER TABLE review_claims ADD COLUMN workspace_id TEXT NOT NULL DEFAULT 'default';"),
            (ColStatus, "ALTER TABLE review_claims ADD COLUMN status TEXT NOT NULL DEFAULT 'claimed';"),
            ("expires_at_utc", "ALTER TABLE review_claims ADD COLUMN expires_at_utc TEXT;"),
            ("completed_at_utc", "ALTER TABLE review_claims ADD COLUMN completed_at_utc TEXT;"),
            ("verdict", "ALTER TABLE review_claims ADD COLUMN verdict TEXT;"),
            ("reviewer_model", "ALTER TABLE review_claims ADD COLUMN reviewer_model TEXT;"),
            ("risk_class", "ALTER TABLE review_claims ADD COLUMN risk_class TEXT;"),
            ("signoff_verified", "ALTER TABLE review_claims ADD COLUMN signoff_verified INTEGER NOT NULL DEFAULT 0;")
        ]);
    }

    private static void EnsureWorkQueueTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS work_queue (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              issue_number INTEGER NOT NULL,
              title TEXT NOT NULL,
              priority INTEGER NOT NULL,
              risk_class TEXT,
              status TEXT NOT NULL CHECK(status IN ('queued','claimed','done','removed')),
              claimed_by TEXT,
              claimed_at_utc TEXT,
              lease_expires_utc TEXT,
              updated_at_utc TEXT NOT NULL,
              UNIQUE(workspace_id, issue_number)
            );
            """);

        EnsureTableColumns(connection, TableWorkQueue, [
            (ColWorkspaceId, "ALTER TABLE work_queue ADD COLUMN workspace_id TEXT NOT NULL DEFAULT 'default';")
        ]);

        ExecuteNonQuery(connection, """
            CREATE INDEX IF NOT EXISTS idx_work_queue_status_priority
              ON work_queue (workspace_id, status, priority ASC, id ASC);
            """);
    }

    private static void EnsureMetaTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS meta (
              workspace_id TEXT NOT NULL DEFAULT 'default',
              key TEXT NOT NULL,
              value TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL,
              PRIMARY KEY (workspace_id, key)
            );
            """);

        EnsureTableColumns(connection, TableMeta, [
            (ColWorkspaceId, "ALTER TABLE meta ADD COLUMN workspace_id TEXT NOT NULL DEFAULT 'default';")
        ]);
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
            case TableMessages:
                cmd.CommandText = "PRAGMA table_info(messages);";
                break;
            case TableLocks:
                cmd.CommandText = "PRAGMA table_info(locks);";
                break;
            case TableReviewClaims:
                cmd.CommandText = "PRAGMA table_info(review_claims);";
                break;
            case TableWorkQueue:
                cmd.CommandText = "PRAGMA table_info(work_queue);";
                break;
            case TableMeta:
                cmd.CommandText = "PRAGMA table_info(meta);";
                break;
            case TableAgentSessions:
                cmd.CommandText = "PRAGMA table_info(agent_sessions);";
                break;
            case TableProjectState:
                cmd.CommandText = "PRAGMA table_info(project_state);";
                break;
            case TableProjectIdeas:
                cmd.CommandText = "PRAGMA table_info(project_ideas);";
                break;
            case TableFlowDeckThreads:
                cmd.CommandText = "PRAGMA table_info(flowdeck_threads);";
                break;
            case TableFlowDeckTurns:
                cmd.CommandText = "PRAGMA table_info(flowdeck_turns);";
                break;
            case TableFlowDeckEvents:
                cmd.CommandText = "PRAGMA table_info(flowdeck_events);";
                break;
            case TableFlowDeckApprovals:
                cmd.CommandText = "PRAGMA table_info(flowdeck_approvals);";
                break;
            case TableFlowDeckCommands:
                cmd.CommandText = "PRAGMA table_info(flowdeck_commands);";
                break;
            case TableSchemaMigrations:
                cmd.CommandText = "PRAGMA table_info(schema_migrations);";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(tableName), $"Unsupported SwarmBus table '{tableName}'.");
        }

        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cols.Add(reader.GetString(1));
        }

        return cols;
    }

    private static void EnsureTableColumns(SqliteConnection connection, string tableName, (string Name, string AlterSql)[] columnDefs)
    {
        var existingCols = GetTableColumns(connection, tableName);
        foreach (var (colName, alterSql) in columnDefs)
        {
            if (!existingCols.Contains(colName))
            {
                ExecuteNonQuery(connection, alterSql);
            }
        }
    }
}
