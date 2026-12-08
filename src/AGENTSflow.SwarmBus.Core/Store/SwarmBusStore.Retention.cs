using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const int AutoVacuumIncrementalMode = 2;
    private const int RetentionBatchSize = 200;

    private const string MessagePayloadBytesSql = """
        COALESCE(LENGTH(CAST(sender AS BLOB)), 0) +
        COALESCE(LENGTH(CAST(recipient AS BLOB)), 0) +
        COALESCE(LENGTH(CAST(topic AS BLOB)), 0) +
        COALESCE(LENGTH(CAST(body AS BLOB)), 0) +
        COALESCE(LENGTH(CAST(state AS BLOB)), 0)
        """;

    private sealed record RetentionPlanBatch(
        List<long> MessageIds,
        long PlannedMessageBytes,
        List<long> EventIds,
        List<string> TurnIds,
        long PlannedFlowDeckBytes,
        long TotalMessageBytes,
        long TotalFlowDeckBytes);

    /// <summary>
    /// Deterministically prunes oldest acknowledged <c>messages</c> and oldest terminal <c>flowdeck_turns</c> /
    /// <c>flowdeck_events</c> in bounded write batches to stay within configured UTF-8 payload byte budgets, while
    /// strictly preserving unread messages, active locks, open approvals, and <c>project_state</c>.
    /// </summary>
    public SwarmRetentionReport PruneToByteBudget(
        long? messagesMaxBytes = null,
        long? flowDeckHistoryMaxBytes = null,
        bool? incrementalVacuum = null)
    {
        var (msgBudget, fdBudget, runVacuum) = ResolveRetentionInvocation(
            messagesMaxBytes,
            flowDeckHistoryMaxBytes,
            incrementalVacuum);

        EnsureInitialized();
        var (msgs, events, turns, remMsg, remFd) = RunRetentionBatchesSync(msgBudget, fdBudget);
        var (vacuumRan, vacuumStatus) = RunMaintenanceVacuumSync(runVacuum, msgs + events + turns > 0);
        return CreateRetentionReport(msgs, turns, events, remMsg, remFd, msgBudget, fdBudget, vacuumRan, vacuumStatus);
    }

    /// <summary>
    /// Asynchronously prunes oldest acknowledged <c>messages</c> and oldest terminal <c>flowdeck_turns</c> /
    /// <c>flowdeck_events</c> in bounded write batches to stay within configured UTF-8 payload byte budgets.
    /// </summary>
    public async Task<SwarmRetentionReport> PruneToByteBudgetAsync(
        long? messagesMaxBytes = null,
        long? flowDeckHistoryMaxBytes = null,
        bool? incrementalVacuum = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (msgBudget, fdBudget, runVacuum) = ResolveRetentionInvocation(
            messagesMaxBytes,
            flowDeckHistoryMaxBytes,
            incrementalVacuum);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var (msgs, events, turns, remMsg, remFd) = await RunRetentionBatchesAsync(msgBudget, fdBudget, cancellationToken)
            .ConfigureAwait(false);
        var (vacuumRan, vacuumStatus) = await RunMaintenanceVacuumAsync(runVacuum, msgs + events + turns > 0, cancellationToken)
            .ConfigureAwait(false);
        return CreateRetentionReport(msgs, turns, events, remMsg, remFd, msgBudget, fdBudget, vacuumRan, vacuumStatus);
    }

    private (long MessagesMaxBytes, long FlowDeckHistoryMaxBytes, bool RunIncrementalVacuum) ResolveRetentionInvocation(
        long? messagesMaxBytes,
        long? flowDeckHistoryMaxBytes,
        bool? incrementalVacuum)
    {
        if (messagesMaxBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(messagesMaxBytes), "Messages byte budget cannot be negative.");
        }

        if (flowDeckHistoryMaxBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(flowDeckHistoryMaxBytes),
                "FlowDeck history byte budget cannot be negative.");
        }

        return (
            messagesMaxBytes ?? _messagesMaxBytes,
            flowDeckHistoryMaxBytes ?? _flowDeckHistoryMaxBytes,
            incrementalVacuum ?? _enableIncrementalVacuum);
    }

    private (int Messages, int Events, int Turns, long RemMsg, long RemFd) RunRetentionBatchesSync(long msgBudget, long fdBudget)
    {
        int totalMessages = 0, totalEvents = 0, totalTurns = 0;
        while (true)
        {
            var plan = ExecuteReadTransaction(conn => PlanRetentionBatchInTx(conn, msgBudget, fdBudget));
            if (IsPlanEmpty(plan))
            {
                return (totalMessages, totalEvents, totalTurns, plan.TotalMessageBytes, plan.TotalFlowDeckBytes);
            }

            var (deletedMsgs, deletedEvents, deletedTurns) = ExecuteInImmediateTransaction(conn => DeletePlannedBatchInTx(conn, plan));
            totalMessages += deletedMsgs;
            totalEvents += deletedEvents;
            totalTurns += deletedTurns;
            if (IsRetentionComplete(plan, deletedMsgs, deletedEvents, deletedTurns, msgBudget, fdBudget))
            {
                var (remMsg, remFd) = ExecuteReadTransaction(ReadRetentionTotalsInTx);
                return (totalMessages, totalEvents, totalTurns, remMsg, remFd);
            }
        }
    }

    private async Task<(int Messages, int Events, int Turns, long RemMsg, long RemFd)> RunRetentionBatchesAsync(
        long msgBudget, long fdBudget, CancellationToken cancellationToken)
    {
        int totalMessages = 0, totalEvents = 0, totalTurns = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plan = await ExecuteReadTransactionAsync(conn => PlanRetentionBatchInTx(conn, msgBudget, fdBudget), cancellationToken)
                .ConfigureAwait(false);
            if (IsPlanEmpty(plan))
            {
                return (totalMessages, totalEvents, totalTurns, plan.TotalMessageBytes, plan.TotalFlowDeckBytes);
            }

            var (deletedMsgs, deletedEvents, deletedTurns) = await ExecuteInImmediateTransactionAsync(
                conn => DeletePlannedBatchInTx(conn, plan), cancellationToken).ConfigureAwait(false);
            totalMessages += deletedMsgs;
            totalEvents += deletedEvents;
            totalTurns += deletedTurns;
            if (IsRetentionComplete(plan, deletedMsgs, deletedEvents, deletedTurns, msgBudget, fdBudget))
            {
                var (remMsg, remFd) = await ExecuteReadTransactionAsync(ReadRetentionTotalsInTx, cancellationToken).ConfigureAwait(false);
                return (totalMessages, totalEvents, totalTurns, remMsg, remFd);
            }
        }
    }

    private static bool IsPlanEmpty(RetentionPlanBatch plan) =>
        plan.MessageIds.Count == 0 && plan.EventIds.Count == 0 && plan.TurnIds.Count == 0;

    private static bool IsRetentionComplete(
        RetentionPlanBatch plan, int deletedMsgs, int deletedEvents, int deletedTurns, long msgBudget, long fdBudget) =>
        (deletedMsgs == 0 && deletedEvents == 0 && deletedTurns == 0) ||
        (plan.TotalMessageBytes - plan.PlannedMessageBytes <= msgBudget &&
         plan.TotalFlowDeckBytes - plan.PlannedFlowDeckBytes <= fdBudget);

    private static SwarmRetentionReport CreateRetentionReport(
        int msgs, int turns, int events, long remMsg, long remFd,
        long msgBudget, long fdBudget, bool vacuumRan, string vacuumStatus) =>
        new(msgs, turns, events, remMsg, remFd, msgBudget, fdBudget, vacuumRan, true, vacuumStatus);

    private static (long MessageBytes, long FlowDeckBytes) ReadRetentionTotalsInTx(SqliteConnection connection) =>
        (ReadTotalMessagePayloadBytesInTx(connection), ReadTotalFlowDeckPayloadBytesInTx(connection));

    private static RetentionPlanBatch PlanRetentionBatchInTx(
        SqliteConnection connection,
        long messagesMaxBytes,
        long flowDeckHistoryMaxBytes)
    {
        var totalMsgBytes = ReadTotalMessagePayloadBytesInTx(connection);
        var (msgIds, plannedMsgBytes) = PlanAckedMessageBatchInTx(connection, totalMsgBytes, messagesMaxBytes, RetentionBatchSize);

        var totalFdBytes = ReadTotalFlowDeckPayloadBytesInTx(connection);
        var (eventIds, turnIds, plannedFdBytes) = PlanFlowDeckBatchInTx(
            connection,
            totalFdBytes,
            flowDeckHistoryMaxBytes,
            RetentionBatchSize);

        return new RetentionPlanBatch(msgIds, plannedMsgBytes, eventIds, turnIds, plannedFdBytes, totalMsgBytes, totalFdBytes);
    }

    private static (List<long> Ids, long PlannedBytes) PlanAckedMessageBatchInTx(
        SqliteConnection connection,
        long totalBytes,
        long maxBytes,
        int batchLimit)
    {
        if (totalBytes <= maxBytes)
        {
            return ([], 0L);
        }

        var ids = new List<long>();
        var projectedBytes = totalBytes;
        var plannedBytes = 0L;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT id, ({MessagePayloadBytesSql}) AS payload_bytes
            FROM messages
            WHERE status = 'acked'
            ORDER BY created_at_utc ASC, id ASC
            LIMIT @batchLimit
            """;
        cmd.Parameters.AddWithValue("@batchLimit", batchLimit);
        using var reader = cmd.ExecuteReader();
        while (projectedBytes > maxBytes && reader.Read())
        {
            var bytes = reader.GetInt64(1);
            ids.Add(reader.GetInt64(0));
            projectedBytes -= bytes;
            plannedBytes += bytes;
        }

        return (ids, plannedBytes);
    }

    private static (List<long> EventIds, List<string> TurnIds, long PlannedBytes) PlanFlowDeckBatchInTx(
        SqliteConnection connection,
        long totalBytes,
        long maxBytes,
        int batchLimit)
    {
        if (totalBytes <= maxBytes)
        {
            return ([], [], 0L);
        }

        var eventIds = new List<long>();
        var turnIds = new List<string>();
        var projectedBytes = totalBytes;
        var plannedBytes = 0L;

        using (var eventsCmd = connection.CreateCommand())
        {
            eventsCmd.CommandText = """
                SELECT e.id, COALESCE(LENGTH(CAST(e.payload_json AS BLOB)), 0) AS payload_bytes
                FROM flowdeck_events e
                LEFT JOIN flowdeck_turns t ON t.id = e.turn_id
                WHERE (t.id IS NULL OR t.status IN ('completed', 'failed', 'cancelled'))
                  AND NOT EXISTS (
                    SELECT 1 FROM flowdeck_approvals a
                    WHERE a.status = 'pending' AND a.turn_id = e.turn_id
                  )
                ORDER BY e.created_at_utc ASC, e.id ASC
                LIMIT @batchLimit
                """;
            eventsCmd.Parameters.AddWithValue("@batchLimit", batchLimit);
            using var reader = eventsCmd.ExecuteReader();
            while (projectedBytes > maxBytes && reader.Read())
            {
                var bytes = reader.GetInt64(1);
                eventIds.Add(reader.GetInt64(0));
                projectedBytes -= bytes;
                plannedBytes += bytes;
            }
        }

        var remainingCapacity = batchLimit - eventIds.Count;
        if (projectedBytes > maxBytes && remainingCapacity > 0)
        {
            using var turnsCmd = connection.CreateCommand();
            turnsCmd.CommandText = """
                SELECT t.id, COALESCE(LENGTH(CAST(t.summary_md AS BLOB)), 0) AS payload_bytes
                FROM flowdeck_turns t
                WHERE t.status IN ('completed', 'failed', 'cancelled')
                  AND (
                    NOT EXISTS (SELECT 1 FROM flowdeck_events e WHERE e.turn_id = t.id)
                    OR NOT EXISTS (
                      SELECT 1 FROM flowdeck_events e
                      WHERE e.turn_id = t.id AND e.id > @maxPlannedEventId
                    )
                  )
                  AND NOT EXISTS (
                    SELECT 1 FROM flowdeck_approvals a
                    WHERE a.status = 'pending' AND a.turn_id = t.id
                  )
                ORDER BY t.updated_at_utc ASC, t.created_at_utc ASC, t.id ASC
                LIMIT @batchLimit
                """;
            turnsCmd.Parameters.AddWithValue("@maxPlannedEventId", eventIds.Count > 0 ? eventIds[^1] : 0L);
            turnsCmd.Parameters.AddWithValue("@batchLimit", remainingCapacity);
            using var reader = turnsCmd.ExecuteReader();
            while (projectedBytes > maxBytes && reader.Read())
            {
                var bytes = reader.GetInt64(1);
                turnIds.Add(reader.GetString(0));
                projectedBytes -= bytes;
                plannedBytes += bytes;
            }
        }

        return (eventIds, turnIds, plannedBytes);
    }

    private static (int Messages, int Events, int Turns) DeletePlannedBatchInTx(
        SqliteConnection connection,
        RetentionPlanBatch plan)
    {
        var deletedMessages = DeleteInt64RowsInTx(connection, plan.MessageIds, isMessagesTable: true);
        var deletedEvents = DeleteInt64RowsInTx(connection, plan.EventIds, isMessagesTable: false);
        var deletedTurns = DeleteFlowDeckTurnsByIdsInTx(connection, plan.TurnIds);
        return (deletedMessages, deletedEvents, deletedTurns);
    }

    private (bool Ran, string Status) RunMaintenanceVacuumSync(bool runIncrementalVacuum, bool hadDeletions)
    {
        if (!runIncrementalVacuum || !hadDeletions)
        {
            return (false, runIncrementalVacuum ? "skipped_no_deletions" : "skipped_disabled");
        }

        try
        {
            return ExecuteWithBusyRetry(TryRunIncrementalVacuumOnNewConnection);
        }
        catch (SqliteException ex)
        {
            return MapVacuumSqliteFailure(ex);
        }
    }

    private async Task<(bool Ran, string Status)> RunMaintenanceVacuumAsync(
        bool runIncrementalVacuum,
        bool hadDeletions,
        CancellationToken cancellationToken)
    {
        if (!runIncrementalVacuum || !hadDeletions)
        {
            return (false, runIncrementalVacuum ? "skipped_no_deletions" : "skipped_disabled");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return (false, "skipped_cancelled");
        }

        try
        {
            return await ExecuteWithBusyRetryAsync(
                _ => Task.FromResult(TryRunIncrementalVacuumOnNewConnection()),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return (false, "skipped_cancelled");
        }
        catch (SqliteException ex)
        {
            return MapVacuumSqliteFailure(ex);
        }
    }

    private static (bool Ran, string Status) MapVacuumSqliteFailure(SqliteException ex) =>
        (false, IsBusyOrLocked(ex) ? "skipped_busy" : $"skipped_error:{ex.SqliteErrorCode}");

    private (bool Ran, string Status) TryRunIncrementalVacuumOnNewConnection()
    {
        using var connection = OpenConnectionCore();
        using var checkCmd = connection.CreateCommand();
        checkCmd.CommandText = "PRAGMA auto_vacuum;";
        var modeRaw = checkCmd.ExecuteScalar();
        var mode = modeRaw is not null && modeRaw != DBNull.Value
            ? Convert.ToInt32(modeRaw, CultureInfo.InvariantCulture)
            : 0;
        if (mode != AutoVacuumIncrementalMode)
        {
            return (false, "skipped_unsupported_auto_vacuum");
        }

        ExecuteNonQuery(connection, "PRAGMA incremental_vacuum;");
        return (true, "completed");
    }

    private static long ReadTotalMessagePayloadBytesInTx(SqliteConnection connection) =>
        ReadScalarInt64(connection, $"SELECT COALESCE(SUM({MessagePayloadBytesSql}), 0) FROM messages");

    private static long ReadTotalFlowDeckPayloadBytesInTx(SqliteConnection connection) =>
        ReadScalarInt64(connection, """
            SELECT
              (SELECT COALESCE(SUM(COALESCE(LENGTH(CAST(payload_json AS BLOB)), 0)), 0) FROM flowdeck_events) +
              (SELECT COALESCE(SUM(COALESCE(LENGTH(CAST(summary_md AS BLOB)), 0)), 0) FROM flowdeck_turns)
            """);

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Private retention helper invoked strictly with constant internal SQL expressions.")]
    private static long ReadScalarInt64(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var raw = cmd.ExecuteScalar();
        return raw is not null && raw != DBNull.Value ? Convert.ToInt64(raw, CultureInfo.InvariantCulture) : 0L;
    }

    private static int DeleteInt64RowsInTx(SqliteConnection connection, IReadOnlyList<long> ids, bool isMessagesTable)
    {
        if (ids.Count == 0) { return 0; }
        using var cmd = connection.CreateCommand();
        if (isMessagesTable)
        {
            cmd.CommandText = "DELETE FROM messages WHERE id = @id AND status = 'acked'";
        }
        else
        {
            cmd.CommandText = """
                DELETE FROM flowdeck_events
                WHERE id = @id
                  AND NOT EXISTS (
                    SELECT 1 FROM flowdeck_approvals a
                    WHERE a.status = 'pending' AND a.turn_id = flowdeck_events.turn_id
                  )
                """;
        }
        var param = cmd.Parameters.Add(ParamId, SqliteType.Integer);
        var deleted = 0;
        foreach (var id in ids) { param.Value = id; deleted += cmd.ExecuteNonQuery(); }
        return deleted;
    }

    private static int DeleteFlowDeckTurnsByIdsInTx(SqliteConnection connection, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) { return 0; }
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            DELETE FROM flowdeck_turns
            WHERE id = @id
              AND status IN ('completed', 'failed', 'cancelled')
              AND NOT EXISTS (SELECT 1 FROM flowdeck_events e WHERE e.turn_id = flowdeck_turns.id)
              AND NOT EXISTS (SELECT 1 FROM flowdeck_approvals a WHERE a.status = 'pending' AND a.turn_id = flowdeck_turns.id)
            """;
        var param = cmd.Parameters.Add(ParamId, SqliteType.Text);
        var deleted = 0;
        foreach (var id in ids) { param.Value = id; deleted += cmd.ExecuteNonQuery(); }
        return deleted;
    }
}
