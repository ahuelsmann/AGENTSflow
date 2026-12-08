using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    public FlowDeckEventAppendResult AppendFlowDeckEvent(FlowDeckEventAppendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var threadId = RequireNonEmpty(request.ThreadId, "AppendFlowDeckEvent requires non-empty \"threadId\".", nameof(request));
        var turnId = RequireNonEmpty(request.TurnId, "AppendFlowDeckEvent requires non-empty \"turnId\".", nameof(request));
        var kind = NormalizeFlowDeckRequiredEnum(request.Kind, FlowDeckConstants.ValidEventKinds, "kind");
        var (payloadJson, truncated) = TruncateFlowDeckPayloadUtf8(request.PayloadJson);
        return ExecuteInImmediateTransaction(conn => AppendEventInTx(conn, threadId, turnId, kind, payloadJson, truncated));
    }

    public Task<FlowDeckEventAppendResult> AppendFlowDeckEventAsync(
        FlowDeckEventAppendRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var threadId = RequireNonEmpty(request.ThreadId, "AppendFlowDeckEvent requires non-empty \"threadId\".", nameof(request));
        var turnId = RequireNonEmpty(request.TurnId, "AppendFlowDeckEvent requires non-empty \"turnId\".", nameof(request));
        var kind = NormalizeFlowDeckRequiredEnum(request.Kind, FlowDeckConstants.ValidEventKinds, "kind");
        var (payloadJson, truncated) = TruncateFlowDeckPayloadUtf8(request.PayloadJson);
        return ExecuteInImmediateTransactionAsync(
            conn => AppendEventInTx(conn, threadId, turnId, kind, payloadJson, truncated),
            cancellationToken);
    }

    public FlowDeckPruneResult PruneExpiredFlowDeckEvents(
        TimeSpan? retentionWindow = null,
        int? maxEventsPerThread = null)
    {
        var window = retentionWindow ?? TimeSpan.FromDays(FlowDeckConstants.DefaultEventRetentionDays);
        if (window < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionWindow), "Retention window cannot be negative.");
        }

        return ExecuteInImmediateTransaction(conn => PruneEventsInTx(conn, window, maxEventsPerThread));
    }

    public Task<FlowDeckPruneResult> PruneExpiredFlowDeckEventsAsync(
        TimeSpan? retentionWindow = null,
        int? maxEventsPerThread = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = retentionWindow ?? TimeSpan.FromDays(FlowDeckConstants.DefaultEventRetentionDays);
        if (window < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionWindow), "Retention window cannot be negative.");
        }

        return ExecuteInImmediateTransactionAsync(conn => PruneEventsInTx(conn, window, maxEventsPerThread), cancellationToken);
    }

    private FlowDeckEventAppendResult AppendEventInTx(
        SqliteConnection connection,
        string threadId,
        string turnId,
        string kind,
        string payloadJson,
        bool truncated)
    {
        var turn = ReadTurnByIdInTx(connection, turnId)
            ?? throw new InvalidOperationException($"FlowDeck turn '{turnId}' does not exist.");
        if (!string.Equals(turn.ThreadId, threadId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"FlowDeck turn '{turnId}' belongs to thread '{turn.ThreadId}', not '{threadId}'.");
        }

        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);
        var seq = IncrementThreadSeqInTx(connection, threadId, nowIso);

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO flowdeck_events (thread_id, turn_id, seq, kind, payload_json, truncated, created_at_utc)
            VALUES (@threadId, @turnId, @seq, @kind, @payloadJson, @truncated, @createdAt);
            UPDATE flowdeck_turns
            SET updated_at_utc = @createdAt
            WHERE id = @turnId AND status NOT IN ('completed', 'failed', 'cancelled');
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("@threadId", threadId);
        insert.Parameters.AddWithValue("@turnId", turnId);
        insert.Parameters.AddWithValue("@seq", seq);
        insert.Parameters.AddWithValue("@kind", kind);
        insert.Parameters.AddWithValue("@payloadJson", payloadJson);
        insert.Parameters.AddWithValue("@truncated", truncated ? 1 : 0);
        insert.Parameters.AddWithValue(ParamCreatedAt, nowIso);
        var eventId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);

        return new FlowDeckEventAppendResult(
            true,
            new FlowDeckEventRecord(eventId, threadId, turnId, seq, kind, payloadJson, truncated, now));
    }

    private FlowDeckPruneResult PruneEventsInTx(SqliteConnection connection, TimeSpan window, int? maxEventsPerThread)
    {
        var cutoff = _timeProvider.GetUtcNow() - window;
        var cutoffIso = FormatUtc(cutoff);

        using var deleteExpired = connection.CreateCommand();
        deleteExpired.CommandText = "DELETE FROM flowdeck_events WHERE created_at_utc < @cutoff";
        deleteExpired.Parameters.AddWithValue("@cutoff", cutoffIso);
        var deleted = deleteExpired.ExecuteNonQuery();

        if (maxEventsPerThread is > 0)
        {
            using var trimCmd = connection.CreateCommand();
            trimCmd.CommandText = """
                DELETE FROM flowdeck_events
                WHERE id IN (
                    SELECT e.id
                    FROM flowdeck_events e
                    WHERE (
                        SELECT COUNT(*)
                        FROM flowdeck_events newer
                        WHERE newer.thread_id = e.thread_id AND newer.seq > e.seq
                    ) >= @maxPerThread
                )
                """;
            trimCmd.Parameters.AddWithValue("@maxPerThread", maxEventsPerThread.Value);
            deleted += trimCmd.ExecuteNonQuery();
        }

        return new FlowDeckPruneResult(true, deleted, cutoff);
    }

    private static long IncrementThreadSeqInTx(SqliteConnection connection, string threadId, string nowIso)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE flowdeck_threads
            SET last_seq = last_seq + 1, updated_at_utc = @updatedAt
            WHERE id = @id;
            SELECT last_seq FROM flowdeck_threads WHERE id = @id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        cmd.Parameters.AddWithValue(ParamId, threadId);
        var raw = cmd.ExecuteScalar()
            ?? throw new InvalidOperationException($"FlowDeck thread '{threadId}' does not exist.");
        return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
    }
}
