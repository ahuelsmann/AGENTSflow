using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Wake;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private enum SendTxMode
    {
        Inserted,
        Deduplicated,
        RetryWake
    }

    private sealed record SendTxInput(
        string WorkspaceId,
        string Sender,
        string Recipient,
        string Topic,
        string Body,
        int? PrNumber,
        int? IssueNumber,
        long? ReplyToId,
        string? State,
        string Priority,
        bool WakeTargetMatches,
        bool HasExplicitCodexThreadId = false);

    private sealed record SendTxResult(
        SendTxMode Mode,
        long Id,
        DateTimeOffset CreatedAt,
        string? Body = null,
        string? WakeState = null,
        bool WakeInProgress = false,
        string? WakeLeaseToken = null,
        string? ResolvedCodexThreadId = null);

    private sealed record MatchedMessageRow(
        long Id,
        string Body,
        string Status,
        int? WakeOk,
        string? WakeState,
        DateTimeOffset? WakeAttemptExpiresAtUtc);

    private sealed record WakeResolutionContext(
        string FallbackBody,
        bool WakeTargetMatches,
        DateTimeOffset Now,
        string WakeExpiresIso);

    public SwarmSendResult SendMessage(SwarmSendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var input = BuildSendTxInput(request);
        var txResult = ExecuteInImmediateTransaction(connection => SendOrDeduplicateInTx(connection, input));
        var effectiveCodexThreadId = string.IsNullOrWhiteSpace(request.CodexThreadId)
            ? txResult.ResolvedCodexThreadId
            : request.CodexThreadId;

        return txResult.Mode switch
        {
            SendTxMode.Deduplicated => CreateDeduplicatedSendResult(txResult, input),
            SendTxMode.RetryWake when _wakeDispatcher is null => CreatePendingRetrySendResult(txResult, input),
            SendTxMode.RetryWake => RunWakeSync(txResult, input, effectiveCodexThreadId, isRetry: true),
            _ when input.WakeTargetMatches && _wakeDispatcher is not null => RunWakeSync(txResult, input, effectiveCodexThreadId, isRetry: false),
            _ => CreateInsertedSendResult(txResult, input, [], input.WakeTargetMatches ? WakeStatePending : null)
        };
    }

    public async Task<SwarmSendResult> SendMessageAsync(SwarmSendRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var input = BuildSendTxInput(request);
        var txResult = await ExecuteInImmediateTransactionAsync(
            connection => SendOrDeduplicateInTx(connection, input),
            cancellationToken).ConfigureAwait(false);
        var effectiveCodexThreadId = string.IsNullOrWhiteSpace(request.CodexThreadId)
            ? txResult.ResolvedCodexThreadId
            : request.CodexThreadId;

        return txResult.Mode switch
        {
            SendTxMode.Deduplicated => CreateDeduplicatedSendResult(txResult, input),
            SendTxMode.RetryWake => await HandleRetryWakeAsync(
                txResult,
                input,
                effectiveCodexThreadId,
                cancellationToken).ConfigureAwait(false),
            _ => await HandleInsertedMessageAsync(
                txResult,
                input,
                effectiveCodexThreadId,
                cancellationToken).ConfigureAwait(false)
        };
    }

    /// <summary>
    /// Completes an in-flight wake attempt for <paramref name="messageId"/> only if the row is still <c>'pending'</c>
    /// and its <c>wake_attempt_expires_at_utc</c> matches <paramref name="expectedLeaseExpiresAtUtc"/> (fencing token).
    /// </summary>
    public bool CompleteWakeAttempt(long messageId, bool ok, DateTimeOffset expectedLeaseExpiresAtUtc) =>
        CompleteWakeAttemptCore(messageId, ok, FormatUtc(expectedLeaseExpiresAtUtc), attempted: true, reason: null);

    private bool CompleteWakeAttemptCore(
        long messageId,
        bool ok,
        string expectedLeaseIso,
        bool attempted,
        string? reason)
    {
        return ExecuteInImmediateTransaction(connection =>
            CompleteWakeAttemptInTx(connection, messageId, ok, expectedLeaseIso, attempted, reason));
    }

    private Task<bool> CompleteWakeAttemptAsync(
        long messageId,
        bool ok,
        string expectedLeaseIso,
        CancellationToken cancellationToken,
        bool attempted = true,
        string? reason = null)
    {
        return ExecuteInImmediateTransactionAsync(
            connection => CompleteWakeAttemptInTx(connection, messageId, ok, expectedLeaseIso, attempted, reason),
            cancellationToken);
    }

    private bool CompleteWakeAttemptInTx(
        SqliteConnection connection,
        long messageId,
        bool ok,
        string expectedLeaseIso,
        bool attempted,
        string? reason)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE messages
            SET wake_state = @wakeState,
                wake_ok = @wakeOk,
                wake_attempt_expires_at_utc = NULL
            WHERE id = @id
              AND wake_state = 'pending'
              AND wake_attempt_expires_at_utc = @expectedLease
            """;
        cmd.Parameters.AddWithValue(ParamWakeState, ok ? WakeStateOk : WakeStateFailed);
        cmd.Parameters.AddWithValue(ParamWakeOk, ok ? 1 : 0);
        cmd.Parameters.AddWithValue(ParamId, messageId);
        cmd.Parameters.AddWithValue("@expectedLease", expectedLeaseIso);
        var updated = cmd.ExecuteNonQuery() > 0;
        if (!updated)
        {
            return false;
        }

        RecordWakeAttemptTelemetryInTx(connection, messageId, ok, attempted, reason);
        return true;
    }

    private void RecordWakeAttemptTelemetryInTx(
        SqliteConnection connection,
        long messageId,
        bool ok,
        bool attempted,
        string? reason)
    {
        using var wsCmd = connection.CreateCommand();
        wsCmd.CommandText = "SELECT workspace_id FROM messages WHERE id = @id LIMIT 1";
        wsCmd.Parameters.AddWithValue(ParamId, messageId);
        var rawWorkspace = wsCmd.ExecuteScalar() as string;
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(rawWorkspace);

        var now = _timeProvider.GetUtcNow();
        var record = new CodexWakeAttemptRecord(
            Ok: ok,
            Attempted: attempted,
            Reason: CodexWakeRouteResolver.SanitizeWakeReason(reason, ok),
            AtUtc: now,
            MessageId: messageId);
        var json = CodexWakeSqliteReader.SerializeAttemptMetadata(record);

        using var metaCmd = connection.CreateCommand();
        metaCmd.CommandText = """
            INSERT INTO meta (workspace_id, key, value, updated_at_utc)
            VALUES (@workspaceId, @key, @value, @updatedAt)
            ON CONFLICT(workspace_id, key) DO UPDATE SET
                value = excluded.value,
                updated_at_utc = excluded.updated_at_utc
            """;
        metaCmd.Parameters.AddWithValue(ParamWorkspaceId, normalizedWorkspace);
        metaCmd.Parameters.AddWithValue(ParamKey, CodexWakeRouteResolver.LastWakeAttemptMetaKey);
        metaCmd.Parameters.AddWithValue(ParamValue, json);
        metaCmd.Parameters.AddWithValue(ParamUpdatedAt, FormatUtc(now));
        metaCmd.ExecuteNonQuery();
    }

    private static SendTxInput BuildSendTxInput(SwarmSendRequest request)
    {
        var sender = RequireNonEmpty(request.From, "bus_send requires non-empty \"from\".", nameof(request));
        var recipient = RequireNonEmpty(request.To, "bus_send requires non-empty \"to\".", nameof(request));
        var topic = RequireNonEmpty(request.Topic, "bus_send requires non-empty \"topic\".", nameof(request));
        var body = RequireNonEmpty(request.Body, "bus_send requires non-empty \"body\".", nameof(request));

        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var state = string.IsNullOrWhiteSpace(request.State) ? null : request.State.Trim();
        var priority = NormalizePriority(request.Priority);
        var recLower = recipient.ToLowerInvariant();
        var wakeTargetMatches = request.Wake && (recLower.Contains("codex", StringComparison.Ordinal) || recLower == AllRecipient);

        return new SendTxInput(
            WorkspaceId: workspaceId,
            Sender: sender,
            Recipient: recipient,
            Topic: topic,
            Body: body,
            PrNumber: request.PrNumber,
            IssueNumber: request.IssueNumber,
            ReplyToId: request.ReplyToId,
            State: state,
            Priority: priority,
            WakeTargetMatches: wakeTargetMatches,
            HasExplicitCodexThreadId: !string.IsNullOrWhiteSpace(request.CodexThreadId));
    }

    private SwarmSendResult RunWakeSync(SendTxResult txResult, SendTxInput input, string? rawCodexThreadId, bool isRetry) =>
        isRetry
            ? Task.Run(() => HandleRetryWakeAsync(txResult, input, rawCodexThreadId, CancellationToken.None)).GetAwaiter().GetResult()
            : Task.Run(() => HandleInsertedMessageAsync(txResult, input, rawCodexThreadId, CancellationToken.None)).GetAwaiter().GetResult();

    private static SwarmSendResult CreateDeduplicatedSendResult(SendTxResult txResult, SendTxInput input) =>
        new(
            Ok: true,
            Id: txResult.Id,
            WorkspaceId: input.WorkspaceId,
            State: input.State,
            Deduplicated: true,
            WakeInProgress: txResult.WakeInProgress,
            WakeState: txResult.WakeState);

    private static SwarmSendResult CreatePendingRetrySendResult(SendTxResult txResult, SendTxInput input) =>
        new(
            Ok: true,
            Id: txResult.Id,
            WorkspaceId: input.WorkspaceId,
            State: input.State,
            Deduplicated: true,
            WakeRetried: true,
            WakeInProgress: true,
            WakeState: WakeStatePending);

    private static SwarmSendResult CreateInsertedSendResult(
        SendTxResult txResult,
        SendTxInput input,
        IReadOnlyList<SwarmWakeResult> wakeResults,
        string? wakeState) =>
        new(
            Ok: true,
            Id: txResult.Id,
            WorkspaceId: input.WorkspaceId,
            CreatedAtUtc: txResult.CreatedAt,
            From: input.Sender,
            To: input.Recipient,
            Topic: input.Topic,
            PrNumber: input.PrNumber,
            IssueNumber: input.IssueNumber,
            Priority: input.Priority,
            State: input.State,
            WakeState: wakeState,
            WakeResults: wakeResults);

    private async Task<SwarmSendResult> HandleRetryWakeAsync(
        SendTxResult txResult,
        SendTxInput input,
        string? rawCodexThreadId,
        CancellationToken cancellationToken)
    {
        if (_wakeDispatcher is null)
        {
            return CreatePendingRetrySendResult(txResult, input);
        }

        var context = BuildWakeContext(txResult.Id, input, txResult.Body ?? input.Body, rawCodexThreadId);
        var (wakeRes, fenceApplied) = await DispatchWakeAsync(context, txResult.WakeLeaseToken!, cancellationToken).ConfigureAwait(false);
        var finalState = fenceApplied ? (wakeRes.Ok ? WakeStateOk : WakeStateFailed) : WakeStatePending;

        return new SwarmSendResult(
            Ok: true,
            Id: txResult.Id,
            WorkspaceId: input.WorkspaceId,
            State: input.State,
            Deduplicated: true,
            WakeRetried: true,
            WakeState: finalState,
            WakeResults: [wakeRes]);
    }

    private async Task<SwarmSendResult> HandleInsertedMessageAsync(
        SendTxResult txResult,
        SendTxInput input,
        string? rawCodexThreadId,
        CancellationToken cancellationToken)
    {
        if (!input.WakeTargetMatches || _wakeDispatcher is null)
        {
            return CreateInsertedSendResult(txResult, input, [], input.WakeTargetMatches ? WakeStatePending : null);
        }

        var context = BuildWakeContext(txResult.Id, input, input.Body, rawCodexThreadId);
        var (wakeRes, fenceApplied) = await DispatchWakeAsync(context, txResult.WakeLeaseToken!, cancellationToken).ConfigureAwait(false);
        var finalWakeState = fenceApplied ? (wakeRes.Ok ? WakeStateOk : WakeStateFailed) : WakeStatePending;
        return CreateInsertedSendResult(txResult, input, [wakeRes], finalWakeState);
    }

    private static SwarmWakeContext BuildWakeContext(
        long messageId,
        SendTxInput input,
        string effectiveBody,
        string? rawCodexThreadId)
    {
        var codexThreadId = string.IsNullOrWhiteSpace(rawCodexThreadId) ? null : rawCodexThreadId.Trim();
        var prTag = input.PrNumber.HasValue ? $" (PR #{input.PrNumber.Value})" : string.Empty;
        var wakeMsg = $"[SwarmBus #{messageId}] {input.Sender} -> {input.Recipient}{prTag} [{input.Topic}]: {effectiveBody}";

        return new SwarmWakeContext(
            MessageId: messageId,
            WorkspaceId: input.WorkspaceId,
            Sender: input.Sender,
            Recipient: input.Recipient,
            PrNumber: input.PrNumber,
            Topic: input.Topic,
            Body: effectiveBody,
            CodexThreadId: codexThreadId,
            FormattedMessage: wakeMsg);
    }
}
