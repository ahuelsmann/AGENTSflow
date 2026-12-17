using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static readonly (int Version, string Name, Action<SqliteConnection> Apply)[] SchemaMigrations =
    [
        (1, "core-v2-tables", ApplyCoreV2TablesMigration),
        (2, "virtual-master-and-subtasks", ApplyVirtualMasterAndSubTasksMigration),
        (3, "flowdeck-orchestration", ApplyFlowDeckSchemaMigration),
        (4, "sealed-history-and-retention-indexes", ApplySealedHistoryAndRetentionMigration),
        (5, "review-claims-signoff-audit", ApplyReviewClaimsSignOffColumnsMigration),
    ];

    /// <summary>
    /// Returns the active SQLite schema version (<c>PRAGMA user_version</c> / <c>schema_migrations</c>).
    /// </summary>
    public int GetSchemaVersion() => ExecuteRead(ReadSchemaVersionInTx);

    /// <summary>
    /// Asynchronously returns the active SQLite schema version.
    /// </summary>
    public Task<int> GetSchemaVersionAsync(CancellationToken cancellationToken = default) =>
        ExecuteReadAsync(ReadSchemaVersionInTx, cancellationToken);

    /// <summary>
    /// Returns schema version diagnostics comparing <c>PRAGMA user_version</c> and <c>schema_migrations</c>.
    /// </summary>
    public SwarmSchemaDiagnostics GetSchemaDiagnostics() => ExecuteRead(ReadSchemaDiagnosticsInTx);

    /// <summary>
    /// Asynchronously returns schema version diagnostics comparing <c>PRAGMA user_version</c> and <c>schema_migrations</c>.
    /// </summary>
    public Task<SwarmSchemaDiagnostics> GetSchemaDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        ExecuteReadAsync(ReadSchemaDiagnosticsInTx, cancellationToken);

    /// <summary>
    /// Returns the ordered list of applied schema migrations recorded in <c>schema_migrations</c>.
    /// </summary>
    public IReadOnlyList<SchemaMigrationRecord> GetAppliedMigrations() =>
        ExecuteRead(ReadAppliedMigrationRecordsInTx);

    /// <summary>
    /// Asynchronously returns the ordered list of applied schema migrations recorded in <c>schema_migrations</c>.
    /// </summary>
    public Task<IReadOnlyList<SchemaMigrationRecord>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default) =>
        ExecuteReadAsync(ReadAppliedMigrationRecordsInTx, cancellationToken);

    private static bool HasAnyUserTables(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' LIMIT 1";
        return cmd.ExecuteScalar() is not null;
    }

    private static void ApplySchemaMigrations(SqliteConnection connection, string appliedAtIso)
    {
        var existingUserVersion = ReadPragmaUserVersion(connection);
        if (existingUserVersion > SwarmBusConstants.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"SwarmBus database PRAGMA user_version ({existingUserVersion}) is newer than supported version {SwarmBusConstants.CurrentSchemaVersion}.");
        }

        EnsureSchemaMigrationsTable(connection);
        var appliedVersions = ReadAppliedMigrationVersionsInTx(connection);
        var maxRecorded = appliedVersions.Count > 0 ? appliedVersions.Max() : 0;
        if (maxRecorded > SwarmBusConstants.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"SwarmBus database schema_migrations version ({maxRecorded}) is newer than supported version {SwarmBusConstants.CurrentSchemaVersion}.");
        }

        foreach (var (version, name, apply) in SchemaMigrations)
        {
            if (appliedVersions.Contains(version))
            {
                continue;
            }

            apply(connection);
            RecordSchemaMigrationInTx(connection, version, name, appliedAtIso);
        }

        if (existingUserVersion < SwarmBusConstants.CurrentSchemaVersion)
        {
            ExecuteNonQuery(connection, $"PRAGMA user_version = {SwarmBusConstants.CurrentSchemaVersion};");
        }
    }

    private static void EnsureSchemaMigrationsTable(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
              version INTEGER PRIMARY KEY,
              name TEXT NOT NULL,
              applied_at_utc TEXT NOT NULL
            );
            """);
    }

    private static HashSet<int> ReadAppliedMigrationVersionsInTx(SqliteConnection connection)
    {
        var versions = new HashSet<int>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT version FROM schema_migrations ORDER BY version ASC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private static IReadOnlyList<SchemaMigrationRecord> ReadAppliedMigrationRecordsInTx(SqliteConnection connection)
    {
        var records = new List<SchemaMigrationRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT version, name, applied_at_utc FROM schema_migrations ORDER BY version ASC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            records.Add(new SchemaMigrationRecord(
                Version: reader.GetInt32(0),
                Name: reader.GetString(1),
                AppliedAtUtc: ParseUtcOrMin(reader.GetString(2))));
        }

        return records;
    }

    private static void RecordSchemaMigrationInTx(
        SqliteConnection connection,
        int version,
        string name,
        string appliedAtIso)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at_utc)
            VALUES (@version, @name, @appliedAt);
            """;
        cmd.Parameters.AddWithValue("@version", version);
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@appliedAt", appliedAtIso);
        cmd.ExecuteNonQuery();
    }

    private static int ReadPragmaUserVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var raw = cmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value
            ? Convert.ToInt32(raw, CultureInfo.InvariantCulture)
            : 0;
    }

    private static SwarmSchemaDiagnostics ReadSchemaDiagnosticsInTx(SqliteConnection connection)
    {
        var userVersion = ReadPragmaUserVersion(connection);
        var maxRecorded = 0;

        if (TableExists(connection, TableSchemaMigrations))
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations";
            var raw = cmd.ExecuteScalar();
            if (raw is not null && raw != DBNull.Value)
            {
                maxRecorded = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
        }

        return new SwarmSchemaDiagnostics(
            UserVersion: userVersion,
            MigrationsTableVersion: maxRecorded,
            SupportedVersion: SwarmBusConstants.CurrentSchemaVersion,
            IsConsistent: userVersion == maxRecorded);
    }

    private static void EnsureSupportedSchemaVersion(SqliteConnection connection)
    {
        var userVersion = ReadPragmaUserVersion(connection);
        if (userVersion > SwarmBusConstants.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"SwarmBus database PRAGMA user_version ({userVersion}) is newer than supported version {SwarmBusConstants.CurrentSchemaVersion}.");
        }
    }

    private static int ReadSchemaVersionInTx(SqliteConnection connection)
    {
        var diag = ReadSchemaDiagnosticsInTx(connection);
        if (diag.UserVersion > SwarmBusConstants.CurrentSchemaVersion ||
            diag.MigrationsTableVersion > SwarmBusConstants.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"SwarmBus database schema version ({Math.Max(diag.UserVersion, diag.MigrationsTableVersion)}) is newer than supported version {SwarmBusConstants.CurrentSchemaVersion}.");
        }

        if (!diag.IsConsistent)
        {
            throw new InvalidOperationException(
                $"SwarmBus schema version mismatch: PRAGMA user_version={diag.UserVersion}, schema_migrations={diag.MigrationsTableVersion}.");
        }

        return diag.UserVersion;
    }

    private static void ApplyCoreV2TablesMigration(SqliteConnection connection)
    {
        EnsureMessagesTable(connection);
        EnsureLocksTable(connection);
        EnsureReviewClaimsTable(connection);
        EnsureWorkQueueTable(connection);
        EnsureMetaTable(connection);
    }

    private static void ApplyVirtualMasterAndSubTasksMigration(SqliteConnection connection)
    {
        EnsureVirtualMasterSchema(connection);
        EnsureSubTaskSchema(connection);
    }

    private static void ApplyFlowDeckSchemaMigration(SqliteConnection connection) =>
        EnsureFlowDeckSchema(connection);

    private static void ApplySealedHistoryAndRetentionMigration(SqliteConnection connection)
    {
        // Note: trg_flowdeck_turns_sealed_terminal seals all immutable identity, routing, status, and outcome columns
        // while permitting updated_at_utc-only touches from pre-upgrade v4.6.0 processes during rolling upgrades.
        ExecuteNonQuery(connection, """
            CREATE INDEX IF NOT EXISTS idx_messages_status_created_id
              ON messages (status, created_at_utc ASC, id ASC);
            CREATE INDEX IF NOT EXISTS idx_flowdeck_turns_status_updated
              ON flowdeck_turns (status, updated_at_utc ASC, created_at_utc ASC, id ASC);

            CREATE TRIGGER IF NOT EXISTS trg_messages_sealed_payload
            BEFORE UPDATE ON messages
            FOR EACH ROW
            WHEN NEW.id IS NOT OLD.id
              OR NEW.workspace_id IS NOT OLD.workspace_id
              OR NEW.created_at_utc IS NOT OLD.created_at_utc
              OR NEW.sender IS NOT OLD.sender
              OR NEW.recipient IS NOT OLD.recipient
              OR NEW.topic IS NOT OLD.topic
              OR NEW.body IS NOT OLD.body
              OR NEW.pr_number IS NOT OLD.pr_number
              OR NEW.issue_number IS NOT OLD.issue_number
              OR NEW.priority IS NOT OLD.priority
              OR NEW.reply_to_id IS NOT OLD.reply_to_id
              OR NEW.state IS NOT OLD.state
            BEGIN
              SELECT RAISE(ABORT, 'Sealed append-only invariant violation: messages payload and routing fields are immutable.');
            END;

            DROP TRIGGER IF EXISTS trg_flowdeck_turns_sealed_terminal;
            CREATE TRIGGER trg_flowdeck_turns_sealed_terminal
            BEFORE UPDATE ON flowdeck_turns
            FOR EACH ROW
            WHEN OLD.status IN ('completed', 'failed', 'cancelled')
              AND (
                NEW.id IS NOT OLD.id
                OR NEW.thread_id IS NOT OLD.thread_id
                OR NEW.workspace_id IS NOT OLD.workspace_id
                OR NEW.seq IS NOT OLD.seq
                OR NEW.role IS NOT OLD.role
                OR NEW.agent_id IS NOT OLD.agent_id
                OR NEW.family IS NOT OLD.family
                OR NEW.model IS NOT OLD.model
                OR NEW.adapter IS NOT OLD.adapter
                OR NEW.status IS NOT OLD.status
                OR NEW.command_id IS NOT OLD.command_id
                OR NEW.worktree_slug IS NOT OLD.worktree_slug
                OR NEW.exit_code IS NOT OLD.exit_code
                OR NEW.summary_md IS NOT OLD.summary_md
                OR NEW.bus_message_id IS NOT OLD.bus_message_id
                OR NEW.created_at_utc IS NOT OLD.created_at_utc
              )
            BEGIN
              SELECT RAISE(ABORT, 'Sealed append-only invariant violation: terminal flowdeck_turns are immutable.');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_flowdeck_events_append_only
            BEFORE UPDATE ON flowdeck_events
            FOR EACH ROW
            BEGIN
              SELECT RAISE(ABORT, 'Sealed append-only invariant violation: flowdeck_events rows are immutable.');
            END;
            """);
    }

    private static void ApplyReviewClaimsSignOffColumnsMigration(SqliteConnection connection) =>
        EnsureReviewClaimsTable(connection);
}
