using System.Globalization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.Runners;

/// <summary>
/// Executes or simulates #77's <see cref="SwarmBusStore.PruneToByteBudgetAsync"/> retention maintenance
/// and optional stale unread backlog acknowledgement (<c>--ack-stale-hours</c>).
/// </summary>
public sealed class SwarmBusMaintenanceRunner
{
    private const string MaintenanceAckAgent = "agentsflow-maintenance";
    private const int SqliteBusyErrorCode = 5;
    private const int SqliteLockedErrorCode = 6;

    private readonly TimeProvider _timeProvider;
    private readonly Func<string?, SwarmBusStore>? _storeFactory;

    public SwarmBusMaintenanceRunner(
        TimeProvider? timeProvider = null,
        Func<string?, SwarmBusStore>? storeFactory = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _storeFactory = storeFactory;
    }

    public Task<MaintenanceRunReport> RunAsync(
        string? swarmBusDbPath,
        bool dryRun,
        CancellationToken cancellationToken) =>
        RunAsync(swarmBusDbPath, dryRun, ackStaleHours: null, includeHighPriority: false, cancellationToken);

    public async Task<MaintenanceRunReport> RunAsync(
        string? swarmBusDbPath = null,
        bool dryRun = false,
        int? ackStaleHours = null,
        bool includeHighPriority = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ackStaleHours is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ackStaleHours), "Stale acknowledgement hours must be positive.");
        }

        var executedAt = _timeProvider.GetUtcNow();
        var resolvedPath = string.IsNullOrWhiteSpace(swarmBusDbPath)
            ? SwarmBusStore.ResolveDefaultDbPath()
            : Path.GetFullPath(swarmBusDbPath);

        var dbExists = File.Exists(resolvedPath);
        if (dryRun && !dbExists && _storeFactory is null)
        {
            return new MaintenanceRunReport(
                ExecutedAtUtc: executedAt,
                DryRun: true,
                DatabasePath: resolvedPath,
                DatabaseExists: false,
                PrunedMessages: 0,
                PrunedTurns: 0,
                PrunedEvents: 0,
                RemainingMessageBytes: 0,
                RemainingFlowDeckBytes: 0,
                MessagesMaxBytes: 0,
                FlowDeckHistoryMaxBytes: 0,
                IncrementalVacuumRan: false,
                VacuumStatus: "skipped_dry_run_no_db",
                SchemaVersion: 0,
                SchemaConsistent: true,
                Ok: true,
                AckStaleHours: ackStaleHours);
        }

        try
        {
            if (dryRun)
            {
                var dryDiag = SwarmBusReadOnlyInspector.ReadSchemaDiagnostics(resolvedPath);
                var (remMsgBytes, remFdBytes) = SwarmBusReadOnlyInspector.ReadPayloadByteTotals(resolvedPath);
                var candidateCount = ackStaleHours.HasValue
                    ? CountStaleUnreadCandidatesReadOnly(resolvedPath, executedAt, ackStaleHours.Value, includeHighPriority)
                    : 0;

                return new MaintenanceRunReport(
                    ExecutedAtUtc: executedAt,
                    DryRun: true,
                    DatabasePath: resolvedPath,
                    DatabaseExists: File.Exists(resolvedPath),
                    PrunedMessages: 0,
                    PrunedTurns: 0,
                    PrunedEvents: 0,
                    RemainingMessageBytes: remMsgBytes,
                    RemainingFlowDeckBytes: remFdBytes,
                    MessagesMaxBytes: SwarmBusConstants.DefaultMessagesMaxBytes,
                    FlowDeckHistoryMaxBytes: SwarmBusConstants.DefaultFlowDeckHistoryMaxBytes,
                    IncrementalVacuumRan: false,
                    VacuumStatus: "skipped_dry_run",
                    SchemaVersion: dryDiag.UserVersion,
                    SchemaConsistent: dryDiag.IsConsistent,
                    Ok: dryDiag.IsConsistent,
                    StaleMessagesCandidateCount: candidateCount,
                    StaleMessagesAcked: 0,
                    AckStaleHours: ackStaleHours);
            }

            var store = _storeFactory is not null
                ? _storeFactory(resolvedPath)
                : new SwarmBusStore(resolvedPath, new SwarmBusStoreOptions { TimeProvider = _timeProvider });

            var effectivePath = store.DatabasePath;
            await store.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

            var candidateCountLive = 0;
            var ackedCount = 0;
            if (ackStaleHours.HasValue)
            {
                (candidateCountLive, ackedCount) = AckStaleUnreadAtomically(
                    effectivePath,
                    executedAt,
                    ackStaleHours.Value,
                    includeHighPriority);
            }

            var retention = await store.PruneToByteBudgetAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var diagnostics = await store.GetSchemaDiagnosticsAsync(cancellationToken)
                .ConfigureAwait(false);

            return new MaintenanceRunReport(
                ExecutedAtUtc: executedAt,
                DryRun: false,
                DatabasePath: effectivePath,
                DatabaseExists: File.Exists(effectivePath),
                PrunedMessages: retention.PrunedMessages,
                PrunedTurns: retention.PrunedTurns,
                PrunedEvents: retention.PrunedEvents,
                RemainingMessageBytes: retention.RemainingMessageBytes,
                RemainingFlowDeckBytes: retention.RemainingFlowDeckBytes,
                MessagesMaxBytes: retention.MessagesMaxBytes,
                FlowDeckHistoryMaxBytes: retention.FlowDeckHistoryMaxBytes,
                IncrementalVacuumRan: retention.IncrementalVacuumRan,
                VacuumStatus: retention.VacuumStatus,
                SchemaVersion: diagnostics.UserVersion,
                SchemaConsistent: diagnostics.IsConsistent,
                Ok: retention.Ok && diagnostics.IsConsistent,
                StaleMessagesCandidateCount: candidateCountLive,
                StaleMessagesAcked: ackedCount,
                AckStaleHours: ackStaleHours);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new MaintenanceRunReport(
                ExecutedAtUtc: executedAt,
                DryRun: dryRun,
                DatabasePath: resolvedPath,
                DatabaseExists: dbExists,
                PrunedMessages: 0,
                PrunedTurns: 0,
                PrunedEvents: 0,
                RemainingMessageBytes: 0,
                RemainingFlowDeckBytes: 0,
                MessagesMaxBytes: 0,
                FlowDeckHistoryMaxBytes: 0,
                IncrementalVacuumRan: false,
                VacuumStatus: "error",
                SchemaVersion: 0,
                SchemaConsistent: false,
                Ok: false,
                Error: ex.Message,
                AckStaleHours: ackStaleHours);
        }
    }

    private static int CountStaleUnreadCandidatesReadOnly(
        string databasePath,
        DateTimeOffset now,
        int ackStaleHours,
        bool includeHighPriority)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return 0;
        }

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var connection = new SqliteConnection(connStr);
        connection.Open();
        return CollectEligibleStaleIds(connection, now, ackStaleHours, includeHighPriority).Count;
    }

    private static (int CandidateCount, int AckedCount) AckStaleUnreadAtomically(
        string databasePath,
        DateTimeOffset now,
        int ackStaleHours,
        bool includeHighPriority)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var connection = new SqliteConnection(connStr);
                connection.Open();

                using var beginCmd = connection.CreateCommand();
                beginCmd.CommandText = "BEGIN IMMEDIATE;";
                beginCmd.ExecuteNonQuery();

                try
                {
                    var eligibleIds = CollectEligibleStaleIds(connection, now, ackStaleHours, includeHighPriority);
                    var acked = 0;
                    if (eligibleIds.Count > 0)
                    {
                        var ackedIso = now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                        using var updateCmd = connection.CreateCommand();
                        updateCmd.CommandText = """
                            UPDATE messages
                            SET status = 'acked', acked_by = @agent, acked_at_utc = @ackedAt
                            WHERE id = @id AND status = 'unread';
                            """;
                        updateCmd.Parameters.AddWithValue("@agent", MaintenanceAckAgent);
                        updateCmd.Parameters.AddWithValue("@ackedAt", ackedIso);
                        var idParam = updateCmd.Parameters.Add("@id", SqliteType.Integer);

                        foreach (var id in eligibleIds)
                        {
                            idParam.Value = id;
                            acked += updateCmd.ExecuteNonQuery();
                        }
                    }

                    using var commitCmd = connection.CreateCommand();
                    commitCmd.CommandText = "COMMIT;";
                    commitCmd.ExecuteNonQuery();
                    return (eligibleIds.Count, acked);
                }
                catch
                {
                    using var rollbackCmd = connection.CreateCommand();
                    rollbackCmd.CommandText = "ROLLBACK;";
                    rollbackCmd.ExecuteNonQuery();
                    throw;
                }
            }
            catch (SqliteException ex) when ((ex.SqliteErrorCode == SqliteBusyErrorCode || ex.SqliteErrorCode == SqliteLockedErrorCode) && attempt < 4)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }

        return (0, 0);
    }

    private static List<long> CollectEligibleStaleIds(
        SqliteConnection connection,
        DateTimeOffset now,
        int ackStaleHours,
        bool includeHighPriority)
    {
        using var existsCmd = connection.CreateCommand();
        existsCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'messages' LIMIT 1;";
        if (existsCmd.ExecuteScalar() is null)
        {
            return [];
        }

        var cutoff = now - TimeSpan.FromHours(ackStaleHours);
        var ids = new List<long>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, created_at_utc, priority FROM messages WHERE status = 'unread' ORDER BY id ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var priority = reader.IsDBNull(2) ? "normal" : reader.GetString(2).Trim().ToLowerInvariant();
            if (!includeHighPriority && priority is "high" or "urgent")
            {
                continue;
            }

            var rawCreated = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (DateTimeOffset.TryParse(
                    rawCreated,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var createdAtUtc) &&
                createdAtUtc < cutoff)
            {
                ids.Add(reader.GetInt64(0));
            }
        }

        return ids;
    }
}
