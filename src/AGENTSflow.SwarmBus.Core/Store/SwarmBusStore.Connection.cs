using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Explicitly ensures the SQLite database directory exists, WAL mode is active, and v2 tables/columns are initialized.
    /// </summary>
    public void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        _initGate.Wait();
        try
        {
            if (_initialized)
            {
                return;
            }

            EnsureDirectoryExists();
            ExecuteWithBusyRetry(() =>
            {
                InitializeDatabaseOnConnection();
                return 0;
            });

            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    /// <summary>
    /// Asynchronously ensures the SQLite database directory exists, WAL mode is active, and v2 tables/columns are initialized.
    /// </summary>
    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            EnsureDirectoryExists();
            await ExecuteWithBusyRetryAsync(_ =>
            {
                InitializeDatabaseOnConnection();
                return Task.FromResult(0);
            }, cancellationToken).ConfigureAwait(false);

            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private void EnsureDirectoryExists()
    {
        var directory = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private void InitializeDatabaseOnConnection()
    {
        using var connection = OpenConnectionCore();
        if (!HasAnyUserTables(connection))
        {
            ExecuteNonQuery(connection, "PRAGMA auto_vacuum = INCREMENTAL;");
        }

        ExecuteNonQuery(connection, "PRAGMA journal_mode = WAL;");

        RunInImmediateTransactionCore(connection, () =>
        {
            MigrateAndCreateSchema(connection);
            return 0;
        });
    }

    private T ExecuteRead<T>(Func<SqliteConnection, T> action)
    {
        EnsureInitialized();
        return ExecuteWithBusyRetry(() =>
        {
            using var connection = OpenConnectionCore();
            return action(connection);
        });
    }

    private async Task<T> ExecuteReadAsync<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteWithBusyRetryAsync(_ =>
        {
            using var connection = OpenConnectionCore();
            return Task.FromResult(action(connection));
        }, cancellationToken).ConfigureAwait(false);
    }

    private T ExecuteReadTransaction<T>(Func<SqliteConnection, T> action)
    {
        EnsureInitialized();
        return ExecuteWithBusyRetry(() =>
        {
            using var connection = OpenConnectionCore();
            return RunInReadTransactionCore(connection, () => action(connection));
        });
    }

    private async Task<T> ExecuteReadTransactionAsync<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteWithBusyRetryAsync(_ =>
        {
            using var connection = OpenConnectionCore();
            return Task.FromResult(RunInReadTransactionCore(connection, () => action(connection)));
        }, cancellationToken).ConfigureAwait(false);
    }

    private T ExecuteInImmediateTransaction<T>(Func<SqliteConnection, T> action)
    {
        EnsureInitialized();
        return ExecuteWithBusyRetry(() =>
        {
            using var connection = OpenConnectionCore();
            return RunInImmediateTransactionCore(connection, () =>
            {
                EnsureSupportedSchemaVersion(connection);
                return action(connection);
            });
        });
    }

    private async Task<T> ExecuteInImmediateTransactionAsync<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteWithBusyRetryAsync(_ =>
        {
            using var connection = OpenConnectionCore();
            return Task.FromResult(RunInImmediateTransactionCore(connection, () =>
            {
                EnsureSupportedSchemaVersion(connection);
                return action(connection);
            }));
        }, cancellationToken).ConfigureAwait(false);
    }

    private SqliteConnection OpenConnectionCore()
    {
        ThrowIfProtectedLegacyPath(_dbPath);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            // CRITICAL: always set busy_timeout FIRST before any WAL or write pragma.
            ExecuteNonQuery(connection, "PRAGMA busy_timeout = 1000;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static T RunInReadTransactionCore<T>(SqliteConnection connection, Func<T> action)
    {
        ExecuteNonQuery(connection, "BEGIN;");
        try
        {
            var result = action();
            ExecuteNonQuery(connection, "COMMIT;");
            return result;
        }
        catch
        {
            TryRollback(connection);
            throw;
        }
    }

    private static T RunInImmediateTransactionCore<T>(SqliteConnection connection, Func<T> action)
    {
        ExecuteNonQuery(connection, "BEGIN IMMEDIATE;");
        try
        {
            var result = action();
            ExecuteNonQuery(connection, "COMMIT;");
            return result;
        }
        catch
        {
            TryRollback(connection);
            throw;
        }
    }

    private static void TryRollback(SqliteConnection connection)
    {
        try
        {
            ExecuteNonQuery(connection, "ROLLBACK;");
        }
        catch
        {
            // Ignore rollback error if transaction is already closed.
        }
    }

    private T ExecuteWithBusyRetry<T>(Func<T> operation)
    {
        for (var attempt = 0; attempt <= _maxBusyRetries; attempt++)
        {
            try
            {
                return operation();
            }
            catch (SqliteException ex) when (IsBusyOrLocked(ex) && attempt < _maxBusyRetries)
            {
                Thread.Sleep(ComputeRetryDelayMs(attempt));
            }
        }

        throw new InvalidOperationException("Busy retry loop terminated unexpectedly.");
    }

    private async Task<T> ExecuteWithBusyRetryAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt <= _maxBusyRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await operation(cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (IsBusyOrLocked(ex) && attempt < _maxBusyRetries)
            {
                await Task.Delay(ComputeRetryDelayMs(attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Async busy retry loop terminated unexpectedly.");
    }

    private static int ComputeRetryDelayMs(int attempt)
    {
        var baseDelayMs = Math.Min(250, 15 * Math.Pow(1.5, attempt));
        var jitterMs = Random.Shared.Next(1, 25);
        return (int)baseDelayMs + jitterMs;
    }

    private static bool IsBusyOrLocked(SqliteException ex) =>
        ex.SqliteErrorCode is SqliteBusyErrorCode or SqliteLockedErrorCode;

    private static void ExecuteNonQuery(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
