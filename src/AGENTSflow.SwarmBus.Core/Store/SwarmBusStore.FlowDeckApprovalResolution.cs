using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Optimistically resolves a FlowDeck approval card. Restricted strictly to Core C# / Dashboard HTTP endpoints;
    /// never exposed through <c>AGENTSflow.SwarmBus.Mcp</c>.
    /// </summary>
    public FlowDeckApprovalResolutionResult ResolveFlowDeckApproval(FlowDeckApprovalResolveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveFlowDeckApproval(
            request.ApprovalId,
            request.ExpectedVersion,
            request.ExpectedSubjectRef,
            request.NewStatus,
            request.ResolvedBy,
            request.Note,
            request.CommandId,
            request.Origin,
            request.PayloadHash);
    }

    public Task<FlowDeckApprovalResolutionResult> ResolveFlowDeckApprovalAsync(
        FlowDeckApprovalResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        return ResolveFlowDeckApprovalAsync(
            request.ApprovalId,
            request.ExpectedVersion,
            request.ExpectedSubjectRef,
            request.NewStatus,
            request.ResolvedBy,
            request.Note,
            request.CommandId,
            request.Origin,
            request.PayloadHash,
            cancellationToken);
    }

    /// <summary>
    /// Optimistically resolves a FlowDeck approval card with atomic version fencing, expiry enforcement,
    /// subject-ref verification, command audit logging, and a SwarmBus resolution notification.
    /// </summary>
    public FlowDeckApprovalResolutionResult ResolveFlowDeckApproval(
        string approvalId,
        int expectedVersion,
        string expectedSubjectRef,
        string newStatus,
        string resolvedBy,
        string? note,
        string commandId,
        string origin,
        string payloadHash)
    {
        var validated = ValidateApprovalResolve(
            approvalId, expectedVersion, expectedSubjectRef, newStatus, resolvedBy, note, commandId, origin, payloadHash);
        return ExecuteInImmediateTransaction(conn => ResolveApprovalInTx(conn, validated));
    }

    public Task<FlowDeckApprovalResolutionResult> ResolveFlowDeckApprovalAsync(
        string approvalId,
        int expectedVersion,
        string expectedSubjectRef,
        string newStatus,
        string resolvedBy,
        string? note,
        string commandId,
        string origin,
        string payloadHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ValidateApprovalResolve(
            approvalId, expectedVersion, expectedSubjectRef, newStatus, resolvedBy, note, commandId, origin, payloadHash);
        return ExecuteInImmediateTransactionAsync(conn => ResolveApprovalInTx(conn, validated), cancellationToken);
    }

    private static FlowDeckApprovalResolveRequest ValidateApprovalResolve(
        string approvalId,
        int expectedVersion,
        string expectedSubjectRef,
        string newStatus,
        string resolvedBy,
        string? note,
        string commandId,
        string origin,
        string payloadHash)
    {
        var cleanApprovalId = RequireNonEmpty(approvalId, "ResolveFlowDeckApproval requires non-empty \"approvalId\".", nameof(approvalId));
        var cleanSubjectRef = RequireNonEmpty(expectedSubjectRef, "ResolveFlowDeckApproval requires non-empty \"expectedSubjectRef\".", nameof(expectedSubjectRef));
        var cleanNewStatus = NormalizeFlowDeckRequiredEnum(newStatus, FlowDeckConstants.ValidApprovalResolutionDecisions, nameof(newStatus));
        var cleanCallerHash = RequireNonEmpty(payloadHash, "ResolveFlowDeckApproval requires non-empty \"payloadHash\".", nameof(payloadHash));
        var boundReplayHash = ComputeSha256Hex(
            $"{cleanApprovalId}|{expectedVersion}|{cleanSubjectRef}|{cleanNewStatus}|{cleanCallerHash}");

        return new FlowDeckApprovalResolveRequest(
            ApprovalId: cleanApprovalId,
            ExpectedVersion: expectedVersion,
            ExpectedSubjectRef: cleanSubjectRef,
            NewStatus: cleanNewStatus,
            ResolvedBy: RequireNonEmpty(resolvedBy, "ResolveFlowDeckApproval requires non-empty \"resolvedBy\".", nameof(resolvedBy)),
            Note: NormalizeOptionalText(note),
            CommandId: RequireNonEmpty(commandId, "ResolveFlowDeckApproval requires non-empty \"commandId\".", nameof(commandId)),
            Origin: RequireNonEmpty(origin, "ResolveFlowDeckApproval requires non-empty \"origin\".", nameof(origin)),
            PayloadHash: boundReplayHash);
    }

    private FlowDeckApprovalResolutionResult ResolveApprovalInTx(SqliteConnection connection, FlowDeckApprovalResolveRequest v)
    {
        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);

        var priorCmd = ReadFlowDeckCommandInTx(connection, v.CommandId);
        if (priorCmd is not null)
        {
            if (!string.Equals(priorCmd.PayloadHash, v.PayloadHash, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"FlowDeck command '{v.CommandId}' was already recorded with a different payload hash.");
            }

            var existingRow = ReadApprovalByIdInTx(connection, v.ApprovalId, now);
            if (string.Equals(priorCmd.ResultStatus, "resolved", StringComparison.Ordinal) && existingRow is not null)
            {
                return new FlowDeckApprovalResolutionResult(true, FlowDeckApprovalResolutionOutcome.Resolved, existingRow, Deduplicated: true);
            }
        }

        var current = ReadApprovalByIdInTx(connection, v.ApprovalId, now);
        if (current is null)
        {
            UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", SwarmBusConstants.DefaultWorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, "not_found", nowIso);
            return new FlowDeckApprovalResolutionResult(false, FlowDeckApprovalResolutionOutcome.NotFound, null);
        }

        if (string.Equals(current.Status, "expired", StringComparison.Ordinal) ||
            (string.Equals(current.Status, "pending", StringComparison.Ordinal) && current.ExpiresAtUtc <= now))
        {
            if (string.Equals(current.Status, "pending", StringComparison.Ordinal))
            {
                using var expireCmd = connection.CreateCommand();
                expireCmd.CommandText = """
                    UPDATE flowdeck_approvals
                    SET status = 'expired',
                        resolved_at_utc = @now,
                        resolution_note = COALESCE(resolution_note, 'Approval expired before resolution.'),
                        version = version + 1
                    WHERE id = @id AND status = 'pending'
                    """;
                expireCmd.Parameters.AddWithValue("@now", nowIso);
                expireCmd.Parameters.AddWithValue(ParamId, v.ApprovalId);
                expireCmd.ExecuteNonQuery();
                current = ReadApprovalByIdInTx(connection, v.ApprovalId, now)!;
            }

            UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", current.WorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, "expired", nowIso);
            return new FlowDeckApprovalResolutionResult(false, FlowDeckApprovalResolutionOutcome.Expired, current);
        }

        if (string.Equals(current.Status, "pending", StringComparison.Ordinal) &&
            !string.Equals(current.SubjectRef, v.ExpectedSubjectRef, StringComparison.Ordinal))
        {
            using var supersedeCmd = connection.CreateCommand();
            supersedeCmd.CommandText = """
                UPDATE flowdeck_approvals
                SET status = 'superseded',
                    resolved_at_utc = @now,
                    resolution_note = 'Subject reference mismatch during resolution.',
                    version = version + 1
                WHERE id = @id AND status = 'pending'
                """;
            supersedeCmd.Parameters.AddWithValue("@now", nowIso);
            supersedeCmd.Parameters.AddWithValue(ParamId, v.ApprovalId);
            supersedeCmd.ExecuteNonQuery();
            var superseded = ReadApprovalByIdInTx(connection, v.ApprovalId, now)!;
            UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", current.WorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, "subject_mismatch", nowIso);
            return new FlowDeckApprovalResolutionResult(false, FlowDeckApprovalResolutionOutcome.SubjectMismatch, superseded);
        }

        if (!string.Equals(current.Status, "pending", StringComparison.Ordinal))
        {
            var nonPendingOutcome = string.Equals(current.Status, "superseded", StringComparison.Ordinal) &&
                                    !string.Equals(current.SubjectRef, v.ExpectedSubjectRef, StringComparison.Ordinal)
                ? FlowDeckApprovalResolutionOutcome.SubjectMismatch
                : FlowDeckApprovalResolutionOutcome.VersionConflict;
            var statusLabel = nonPendingOutcome == FlowDeckApprovalResolutionOutcome.SubjectMismatch ? "subject_mismatch" : "version_conflict";
            UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", current.WorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, statusLabel, nowIso);
            return new FlowDeckApprovalResolutionResult(false, nonPendingOutcome, current);
        }

        using var resolveCmd = connection.CreateCommand();
        resolveCmd.CommandText = """
            UPDATE flowdeck_approvals
            SET status = @status,
                resolved_by = @by,
                resolved_at_utc = @now,
                resolution_note = @note,
                version = version + 1
            WHERE id = @id AND status = 'pending' AND version = @version;
            """;
        resolveCmd.Parameters.AddWithValue(ParamStatus, v.NewStatus);
        resolveCmd.Parameters.AddWithValue("@by", v.ResolvedBy);
        resolveCmd.Parameters.AddWithValue("@now", nowIso);
        resolveCmd.Parameters.AddWithValue("@note", (object?)v.Note ?? DBNull.Value);
        resolveCmd.Parameters.AddWithValue(ParamId, v.ApprovalId);
        resolveCmd.Parameters.AddWithValue("@version", v.ExpectedVersion);
        var updatedRows = resolveCmd.ExecuteNonQuery();

        if (updatedRows == 0)
        {
            UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", current.WorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, "version_conflict", nowIso);
            return new FlowDeckApprovalResolutionResult(false, FlowDeckApprovalResolutionOutcome.VersionConflict, ReadApprovalByIdInTx(connection, v.ApprovalId, now));
        }

        var resolvedRow = ReadApprovalByIdInTx(connection, v.ApprovalId, now)!;
        UpsertFlowDeckCommandInTx(connection, v.CommandId, "resolve_approval", current.WorkspaceId, v.ResolvedBy, v.Origin, v.PayloadHash, "resolved", nowIso);

        var msgBody = JsonSerializer.Serialize(new
        {
            approvalId = resolvedRow.Id,
            status = resolvedRow.Status,
            kind = resolvedRow.Kind,
            subjectRef = resolvedRow.SubjectRef,
            threadId = resolvedRow.ThreadId,
            turnId = resolvedRow.TurnId,
            resolvedBy = resolvedRow.ResolvedBy,
            note = resolvedRow.ResolutionNote,
            version = resolvedRow.Version,
        });
        var wakeExpiresIso = FormatUtc(now.AddSeconds(SwarmBusConstants.DefaultWakeAttemptTtlSeconds));
        var msgId = InsertMessageInTx(
            connection,
            new SendTxInput(
                WorkspaceId: resolvedRow.WorkspaceId,
                Sender: v.ResolvedBy,
                Recipient: resolvedRow.RequestedBy,
                Topic: FlowDeckConstants.ApprovalResolvedTopic,
                Body: msgBody,
                PrNumber: null,
                IssueNumber: null,
                ReplyToId: null,
                State: $"flowdeck-approval:{resolvedRow.Id}:v{resolvedRow.Version}",
                Priority: "high",
                WakeTargetMatches: false,
                HasExplicitCodexThreadId: false),
            nowIso,
            wakeExpiresIso);

        return new FlowDeckApprovalResolutionResult(true, FlowDeckApprovalResolutionOutcome.Resolved, resolvedRow, NotificationMessageId: msgId);
    }
}
