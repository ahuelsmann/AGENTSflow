using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private SendTxResult SendOrDeduplicateInTx(SqliteConnection connection, SendTxInput input)
    {
        var now = _timeProvider.GetUtcNow();
        var createdAtIso = FormatUtc(now);
        var wakeExpiresIso = FormatUtc(now.AddSeconds(SwarmBusConstants.DefaultWakeAttemptTtlSeconds));

        AutoAckParentMessageInTx(connection, input, createdAtIso);

        var resolvedCodexThreadId = input.WakeTargetMatches && !input.HasExplicitCodexThreadId
            ? ResolveRegisteredCodexThreadIdInTx(connection, input.WorkspaceId, input.Recipient, now)
            : null;

        if (input.State is not null)
        {
            var dedup = TryDeduplicateLatestMessageInTx(connection, input, now, wakeExpiresIso);
            if (dedup is not null)
            {
                return dedup.Mode == SendTxMode.RetryWake
                    ? dedup with { ResolvedCodexThreadId = resolvedCodexThreadId }
                    : dedup;
            }
        }

        if (input.Sender.Equals("watchdog", StringComparison.OrdinalIgnoreCase) && input.PrNumber.HasValue)
        {
            SupersedeWatchdogAlertsInTx(connection, input.WorkspaceId, input.PrNumber.Value, createdAtIso);
        }

        var id = InsertMessageInTx(connection, input, createdAtIso, wakeExpiresIso);
        return new SendTxResult(
            SendTxMode.Inserted,
            id,
            now,
            WakeLeaseToken: input.WakeTargetMatches ? wakeExpiresIso : null,
            ResolvedCodexThreadId: resolvedCodexThreadId);
    }

    private static SendTxResult? TryDeduplicateLatestMessageInTx(
        SqliteConnection connection,
        SendTxInput input,
        DateTimeOffset now,
        string wakeExpiresIso)
    {
        using var latestCmd = connection.CreateCommand();
        latestCmd.CommandText = """
            SELECT id, body, status, state, wake_ok, wake_state, wake_attempt_expires_at_utc
            FROM messages
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND lower(sender) = lower(@sender)
              AND lower(recipient) = lower(@recipient)
              AND topic = @topic
              AND COALESCE(pr_number, -1) = COALESCE(@prNumber, -1)
              AND COALESCE(issue_number, -1) = COALESCE(@issueNumber, -1)
            ORDER BY id DESC
            LIMIT 1
            """;
        AddWorkspaceIdParameters(latestCmd, input.WorkspaceId);
        latestCmd.Parameters.AddWithValue(ParamSender, input.Sender);
        latestCmd.Parameters.AddWithValue(ParamRecipient, input.Recipient);
        latestCmd.Parameters.AddWithValue(ParamTopic, input.Topic);
        latestCmd.Parameters.AddWithValue(ParamPrNumber, (object?)input.PrNumber ?? DBNull.Value);
        latestCmd.Parameters.AddWithValue(ParamIssueNumber, (object?)input.IssueNumber ?? DBNull.Value);

        using var reader = latestCmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var latestState = GetNullableString(reader, 3);
        if (!string.Equals(latestState, input.State, StringComparison.Ordinal))
        {
            return null;
        }

        var matched = new MatchedMessageRow(
            Id: reader.GetInt64(0),
            Body: GetStringOrDefault(reader, 1, input.Body),
            Status: GetStringOrDefault(reader, 2, StatusUnread),
            WakeOk: GetNullableInt32(reader, 4),
            WakeState: GetNullableString(reader, 5),
            WakeAttemptExpiresAtUtc: GetNullableUtc(reader, 6));
        reader.Close();

        return ResolveMatchedStateRow(
            connection,
            matched,
            new WakeResolutionContext(input.Body, input.WakeTargetMatches, now, wakeExpiresIso));
    }

    private static void SupersedeWatchdogAlertsInTx(
        SqliteConnection connection,
        string workspaceId,
        int prNumber,
        string createdAtIso)
    {
        using var supersedeCmd = connection.CreateCommand();
        supersedeCmd.CommandText = """
            UPDATE messages
            SET status = 'acked', acked_by = 'auto-superseded', acked_at_utc = @ackedAt
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND lower(sender) = 'watchdog'
              AND pr_number = @prNumber
              AND status = 'unread'
            """;
        supersedeCmd.Parameters.AddWithValue(ParamAckedAt, createdAtIso);
        AddWorkspaceIdParameters(supersedeCmd, workspaceId);
        supersedeCmd.Parameters.AddWithValue(ParamPrNumber, prNumber);
        supersedeCmd.ExecuteNonQuery();
    }

    private static void AutoAckParentMessageInTx(
        SqliteConnection connection,
        SendTxInput input,
        string createdAtIso)
    {
        if (!input.ReplyToId.HasValue)
        {
            return;
        }

        using var autoAckCmd = connection.CreateCommand();
        autoAckCmd.CommandText = """
            UPDATE messages
            SET status = 'acked',
                acked_by = @sender,
                acked_at_utc = @ackedAt
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND id = @replyToId
              AND status = 'unread'
              AND (lower(recipient) = lower(@sender) OR lower(recipient) = 'all')
            """;
        autoAckCmd.Parameters.AddWithValue(ParamSender, input.Sender);
        autoAckCmd.Parameters.AddWithValue(ParamAckedAt, createdAtIso);
        AddWorkspaceIdParameters(autoAckCmd, input.WorkspaceId);
        autoAckCmd.Parameters.AddWithValue(ParamReplyToId, input.ReplyToId.Value);
        autoAckCmd.ExecuteNonQuery();
    }

    private static long InsertMessageInTx(
        SqliteConnection connection,
        SendTxInput input,
        string createdAtIso,
        string wakeExpiresIso)
    {
        var isHeadless = SwarmBusConstants.HeadlessRecipients.Contains(input.Recipient);
        var initialStatus = isHeadless ? StatusAcked : StatusUnread;
        var initialAckedBy = isHeadless ? "auto-headless" : null;
        var initialAckedAt = isHeadless ? createdAtIso : null;
        int? initialWakeOk = input.WakeTargetMatches ? 0 : null;
        var initialWakeState = input.WakeTargetMatches ? WakeStatePending : null;
        var initialWakeExpires = input.WakeTargetMatches ? wakeExpiresIso : null;

        using var insertCmd = connection.CreateCommand();
        insertCmd.CommandText = """
            INSERT INTO messages (
                workspace_id, created_at_utc, sender, recipient, topic, body,
                pr_number, issue_number, priority, reply_to_id, status,
                acked_by, acked_at_utc, state, wake_ok, wake_state, wake_attempt_expires_at_utc)
            VALUES (
                @workspaceId, @createdAt, @sender, @recipient, @topic, @body,
                @prNumber, @issueNumber, @priority, @replyToId, @status,
                @ackedBy, @ackedAt, @state, @wakeOk, @wakeState, @wakeExpires);
            SELECT last_insert_rowid();
            """;
        AddWorkspaceIdParameters(insertCmd, input.WorkspaceId);
        insertCmd.Parameters.AddWithValue(ParamCreatedAt, createdAtIso);
        insertCmd.Parameters.AddWithValue(ParamSender, input.Sender);
        insertCmd.Parameters.AddWithValue(ParamRecipient, input.Recipient);
        insertCmd.Parameters.AddWithValue(ParamTopic, input.Topic);
        insertCmd.Parameters.AddWithValue(ParamBody, input.Body);
        insertCmd.Parameters.AddWithValue(ParamPrNumber, (object?)input.PrNumber ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamIssueNumber, (object?)input.IssueNumber ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamPriority, input.Priority);
        insertCmd.Parameters.AddWithValue(ParamReplyToId, (object?)input.ReplyToId ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamStatus, initialStatus);
        insertCmd.Parameters.AddWithValue(ParamAckedBy, (object?)initialAckedBy ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamAckedAt, (object?)initialAckedAt ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamState, (object?)input.State ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamWakeOk, (object?)initialWakeOk ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamWakeState, (object?)initialWakeState ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(ParamWakeExpires, (object?)initialWakeExpires ?? DBNull.Value);

        return Convert.ToInt64(insertCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static SendTxResult ResolveMatchedStateRow(
        SqliteConnection connection,
        MatchedMessageRow latest,
        WakeResolutionContext ctx)
    {
        if (!ctx.WakeTargetMatches)
        {
            return new SendTxResult(SendTxMode.Deduplicated, latest.Id, ctx.Now, WakeState: latest.WakeState);
        }

        var curWakeState = NormalizeWakeState(latest.WakeState, latest.WakeOk);
        if (string.Equals(curWakeState, WakeStateOk, StringComparison.Ordinal))
        {
            return new SendTxResult(SendTxMode.Deduplicated, latest.Id, ctx.Now, WakeState: WakeStateOk);
        }

        var hasUnexpiredPending = string.Equals(curWakeState, WakeStatePending, StringComparison.Ordinal) &&
                                  latest.WakeAttemptExpiresAtUtc.HasValue &&
                                  latest.WakeAttemptExpiresAtUtc.Value > ctx.Now;
        if (hasUnexpiredPending)
        {
            return new SendTxResult(SendTxMode.Deduplicated, latest.Id, ctx.Now, WakeState: WakeStatePending, WakeInProgress: true);
        }

        if (string.Equals(latest.Status, StatusUnread, StringComparison.Ordinal))
        {
            ReserveWakeRetryInTx(connection, latest.Id, ctx.WakeExpiresIso);
            return new SendTxResult(
                SendTxMode.RetryWake,
                latest.Id,
                ctx.Now,
                Body: string.IsNullOrWhiteSpace(latest.Body) ? ctx.FallbackBody : latest.Body,
                WakeLeaseToken: ctx.WakeExpiresIso);
        }

        return new SendTxResult(SendTxMode.Deduplicated, latest.Id, ctx.Now, WakeState: curWakeState);
    }

    private static string? NormalizeWakeState(string? wakeState, int? wakeOk)
    {
        if (!string.IsNullOrEmpty(wakeState))
        {
            return wakeState;
        }

        return wakeOk switch
        {
            1 => WakeStateOk,
            0 => WakeStateFailed,
            _ => null
        };
    }

    private static void ReserveWakeRetryInTx(SqliteConnection connection, long messageId, string wakeExpiresIso)
    {
        using var reserveCmd = connection.CreateCommand();
        reserveCmd.CommandText = """
            UPDATE messages
            SET wake_state = 'pending',
                wake_attempt_expires_at_utc = @wakeExpires,
                wake_ok = 0
            WHERE id = @id
            """;
        reserveCmd.Parameters.AddWithValue(ParamWakeExpires, wakeExpiresIso);
        reserveCmd.Parameters.AddWithValue(ParamId, messageId);
        reserveCmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Invokes the configured wake dispatcher bounded by <see cref="SwarmBusStoreOptions.WakeDispatchTimeout"/>.
    /// Uses <see cref="Task.WaitAsync(CancellationToken)"/> so a non-cooperative dispatcher cannot block indefinitely.
    /// </summary>
    private async Task<(SwarmWakeResult Result, bool FenceApplied)> DispatchWakeAsync(
        SwarmWakeContext context,
        string expectedLeaseIso,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_wakeDispatchTimeout);

        SwarmWakeResult wakeRes;
        try
        {
            wakeRes = await _wakeDispatcher!(context, timeoutCts.Token)
                .WaitAsync(timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await CompleteWakeAttemptAsync(
                context.MessageId,
                ok: false,
                expectedLeaseIso,
                CancellationToken.None,
                attempted: true,
                reason: "dispatch_error").ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            wakeRes = new SwarmWakeResult(
                Attempted: true,
                Ok: false,
                Target: context.Recipient,
                ThreadId: context.CodexThreadId,
                Reason: "timeout",
                Error: $"Wake dispatch timed out after {_wakeDispatchTimeout.TotalSeconds:0.##}s.");
        }
        catch (Exception ex)
        {
            wakeRes = new SwarmWakeResult(
                Attempted: true,
                Ok: false,
                Target: context.Recipient,
                ThreadId: context.CodexThreadId,
                Reason: "dispatch_error",
                Error: ex.Message);
        }

        var fenceApplied = await CompleteWakeAttemptAsync(
            context.MessageId,
            wakeRes.Ok,
            expectedLeaseIso,
            cancellationToken,
            attempted: wakeRes.Attempted,
            reason: wakeRes.Reason).ConfigureAwait(false);
        if (!fenceApplied)
        {
            wakeRes = new SwarmWakeResult(
                Attempted: true,
                Ok: false,
                Target: context.Recipient,
                ThreadId: context.CodexThreadId,
                Reason: "stale_lease_fenced",
                Error: "Wake lease expired or was superseded before completion.");
        }

        return (wakeRes, fenceApplied);
    }
}
