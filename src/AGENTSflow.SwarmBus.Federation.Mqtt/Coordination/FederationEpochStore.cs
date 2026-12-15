using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Coordination;

/// <summary>
/// Persists monotonic per-workspace <c>LeaseEpoch</c> fencing tokens across Home Authority restarts.
/// </summary>
public interface IFederationEpochStore
{
    long GetCurrentEpoch(string workspaceId);

    long AllocateNextEpoch(string workspaceId, long minimumFloor);
}

/// <summary>
/// In-memory <see cref="IFederationEpochStore"/> for ephemeral or test-only coordinators.
/// </summary>
public sealed class InMemoryFederationEpochStore : IFederationEpochStore
{
    private readonly ConcurrentDictionary<string, long> _epochs = new(StringComparer.OrdinalIgnoreCase);

    public long GetCurrentEpoch(string workspaceId) =>
        _epochs.GetValueOrDefault(workspaceId, 0L);

    public long AllocateNextEpoch(string workspaceId, long minimumFloor)
    {
        var floor = Math.Max(1L, minimumFloor);
        return _epochs.AddOrUpdate(
            workspaceId,
            floor,
            (_, current) => Math.Max(current + 1L, floor));
    }
}

/// <summary>
/// Durable SQLite WAL-backed <see cref="IFederationEpochStore"/> ensuring <c>LeaseEpoch</c> tokens
/// never repeat or regress across Home Authority process restarts or clock skew.
/// </summary>
public sealed class SqliteFederationEpochStore : IFederationEpochStore
{
    private readonly string _connectionString;
    private readonly object _initLock = new();
    private bool _initialized;

    public SqliteFederationEpochStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Epoch database path must not be empty.", nameof(databasePath));
        }

        var fullPath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString();
    }

    public long GetCurrentEpoch(string workspaceId)
    {
        EnsureInitialized();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT last_epoch FROM federation_lease_epochs WHERE workspace_id = @ws LIMIT 1;";
        cmd.Parameters.AddWithValue("@ws", workspaceId);
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? 0L : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    public long AllocateNextEpoch(string workspaceId, long minimumFloor)
    {
        EnsureInitialized();
        var floor = Math.Max(1L, minimumFloor);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable);

        long current = 0;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = "SELECT last_epoch FROM federation_lease_epochs WHERE workspace_id = @ws LIMIT 1;";
            selectCmd.Parameters.AddWithValue("@ws", workspaceId);
            var existing = selectCmd.ExecuteScalar();
            if (existing is not null and not DBNull)
            {
                current = Convert.ToInt64(existing, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        var next = current > 0 ? Math.Max(current + 1L, floor) : floor;
        using (var upsertCmd = conn.CreateCommand())
        {
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO federation_lease_epochs (workspace_id, last_epoch)
                VALUES (@ws, @epoch)
                ON CONFLICT(workspace_id) DO UPDATE SET last_epoch = excluded.last_epoch;
                """;
            upsertCmd.Parameters.AddWithValue("@ws", workspaceId);
            upsertCmd.Parameters.AddWithValue("@epoch", next);
            upsertCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return next;
    }

    private void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (_initLock)
        {
            if (_initialized)
            {
                return;
            }

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS federation_lease_epochs (
                    workspace_id TEXT PRIMARY KEY COLLATE NOCASE,
                    last_epoch INTEGER NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
            _initialized = true;
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 1000;";
        pragma.ExecuteNonQuery();
        return conn;
    }
}
