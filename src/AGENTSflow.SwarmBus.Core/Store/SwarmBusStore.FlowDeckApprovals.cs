using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const string FlowDeckApprovalColumns =
        "id, workspace_id, thread_id, turn_id, kind, requested_by, title, subject_ref, summary_md, payload_json, status, resolved_by, resolved_at_utc, resolution_note, created_at_utc, expires_at_utc, version";

    public FlowDeckApprovalRequestResult RequestFlowDeckApproval(FlowDeckApprovalCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateApprovalCreate(request);
        return ExecuteInImmediateTransaction(conn => RequestApprovalInTx(conn, validated));
    }

    public Task<FlowDeckApprovalRequestResult> RequestFlowDeckApprovalAsync(
        FlowDeckApprovalCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateApprovalCreate(request);
        return ExecuteInImmediateTransactionAsync(conn => RequestApprovalInTx(conn, validated), cancellationToken);
    }

    public FlowDeckApprovalRecord? GetFlowDeckApproval(string approvalId)
    {
        var id = RequireNonEmpty(approvalId, "FlowDeck requires non-empty \"approvalId\".", nameof(approvalId));
        return ExecuteRead(conn => ReadApprovalByIdInTx(conn, id, _timeProvider.GetUtcNow()));
    }

    public Task<FlowDeckApprovalRecord?> GetFlowDeckApprovalAsync(
        string approvalId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireNonEmpty(approvalId, "FlowDeck requires non-empty \"approvalId\".", nameof(approvalId));
        return ExecuteReadAsync(conn => ReadApprovalByIdInTx(conn, id, _timeProvider.GetUtcNow()), cancellationToken);
    }

    public FlowDeckApprovalListResult ListFlowDeckApprovals(
        string? workspaceId = null,
        string? threadId = null,
        string? status = null,
        int limit = 50)
    {
        var (allWs, normalizedWs) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeFlowDeckOptionalEnum(status, FlowDeckConstants.ValidApprovalStatuses, "status");
        var normalizedThread = NormalizeOptionalText(threadId);
        var safeLimit = Math.Clamp(limit, 1, 200);
        var items = ExecuteReadTransaction(conn =>
            ReadApprovalsInTx(conn, allWs, normalizedWs, normalizedThread, statusFilter, safeLimit, _timeProvider.GetUtcNow()));
        return new FlowDeckApprovalListResult(true, normalizedWs, items);
    }

    public async Task<FlowDeckApprovalListResult> ListFlowDeckApprovalsAsync(
        string? workspaceId = null,
        string? threadId = null,
        string? status = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (allWs, normalizedWs) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeFlowDeckOptionalEnum(status, FlowDeckConstants.ValidApprovalStatuses, "status");
        var normalizedThread = NormalizeOptionalText(threadId);
        var safeLimit = Math.Clamp(limit, 1, 200);
        var items = await ExecuteReadTransactionAsync(
            conn => ReadApprovalsInTx(conn, allWs, normalizedWs, normalizedThread, statusFilter, safeLimit, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
        return new FlowDeckApprovalListResult(true, normalizedWs, items);
    }

    private sealed record ValidatedApprovalCreate(
        string Id,
        string WorkspaceId,
        string? ThreadId,
        string? TurnId,
        string Kind,
        string RequestedBy,
        string Title,
        string SubjectRef,
        string SummaryMd,
        string PayloadJson,
        TimeSpan Ttl);

    private static ValidatedApprovalCreate ValidateApprovalCreate(FlowDeckApprovalCreateRequest req)
    {
        var id = string.IsNullOrWhiteSpace(req.ApprovalId) ? $"fd-appr-{Guid.NewGuid():N}" : req.ApprovalId.Trim();
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(req.WorkspaceId);
        var kind = NormalizeFlowDeckRequiredEnum(req.Kind, FlowDeckConstants.ValidApprovalKinds, "kind");
        var requestedBy = RequireNonEmpty(req.RequestedBy, "RequestFlowDeckApproval requires non-empty \"requestedBy\".", nameof(req));
        var title = RequireNonEmpty(req.Title, "RequestFlowDeckApproval requires non-empty \"title\".", nameof(req));
        var subjectRef = RequireNonEmpty(req.SubjectRef, "RequestFlowDeckApproval requires non-empty \"subjectRef\".", nameof(req));
        var (payloadJson, _) = TruncateFlowDeckPayloadUtf8(req.PayloadJson);
        var ttl = req.TimeToLive.HasValue
            ? (req.TimeToLive.Value > TimeSpan.Zero
                ? req.TimeToLive.Value
                : throw new ArgumentOutOfRangeException(nameof(req), "Approval TimeToLive must be positive."))
            : TimeSpan.FromMinutes(Math.Clamp(
                req.TtlMinutes ?? FlowDeckConstants.DefaultApprovalTtlMinutes,
                FlowDeckConstants.MinApprovalTtlMinutes,
                FlowDeckConstants.MaxApprovalTtlMinutes));

        return new ValidatedApprovalCreate(
            id,
            workspaceId,
            NormalizeOptionalText(req.ThreadId),
            NormalizeOptionalText(req.TurnId),
            kind,
            requestedBy,
            title,
            subjectRef,
            req.SummaryMd?.Trim() ?? string.Empty,
            payloadJson,
            ttl);
    }

    private FlowDeckApprovalRequestResult RequestApprovalInTx(SqliteConnection connection, ValidatedApprovalCreate v)
    {
        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);
        var expiresIso = FormatUtc(now.Add(v.Ttl));

        using (var expireStale = connection.CreateCommand())
        {
            expireStale.CommandText = """
                UPDATE flowdeck_approvals
                SET status = 'expired', resolved_at_utc = @now, version = version + 1
                WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
                  AND status = 'pending'
                  AND expires_at_utc <= @now
                """;
            AddWorkspaceIdParameters(expireStale, v.WorkspaceId);
            expireStale.Parameters.AddWithValue("@now", nowIso);
            expireStale.ExecuteNonQuery();
        }

        var supersededIds = new List<string>();
        using (var findOlder = connection.CreateCommand())
        {
            findOlder.CommandText = """
                SELECT id
                FROM flowdeck_approvals
                WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
                  AND ((@threadId IS NULL AND thread_id IS NULL) OR thread_id = @threadId)
                  AND kind = @kind
                  AND status = 'pending'
                  AND subject_ref <> @subjectRef
                """;
            AddWorkspaceIdParameters(findOlder, v.WorkspaceId);
            findOlder.Parameters.AddWithValue("@threadId", (object?)v.ThreadId ?? DBNull.Value);
            findOlder.Parameters.AddWithValue("@kind", v.Kind);
            findOlder.Parameters.AddWithValue("@subjectRef", v.SubjectRef);
            using var reader = findOlder.ExecuteReader();
            while (reader.Read())
            {
                supersededIds.Add(reader.GetString(0));
            }
        }

        if (supersededIds.Count > 0)
        {
            using var supersedeCmd = connection.CreateCommand();
            supersedeCmd.CommandText = """
                UPDATE flowdeck_approvals
                SET status = 'superseded',
                    resolved_at_utc = @now,
                    resolution_note = 'Superseded by newer approval subject_ref.',
                    version = version + 1
                WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
                  AND ((@threadId IS NULL AND thread_id IS NULL) OR thread_id = @threadId)
                  AND kind = @kind
                  AND status = 'pending'
                  AND subject_ref <> @subjectRef
                """;
            AddWorkspaceIdParameters(supersedeCmd, v.WorkspaceId);
            supersedeCmd.Parameters.AddWithValue("@now", nowIso);
            supersedeCmd.Parameters.AddWithValue("@threadId", (object?)v.ThreadId ?? DBNull.Value);
            supersedeCmd.Parameters.AddWithValue("@kind", v.Kind);
            supersedeCmd.Parameters.AddWithValue("@subjectRef", v.SubjectRef);
            supersedeCmd.ExecuteNonQuery();
        }

        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO flowdeck_approvals (
                    id, workspace_id, thread_id, turn_id, kind, requested_by, title, subject_ref,
                    summary_md, payload_json, status, resolved_by, resolved_at_utc, resolution_note,
                    created_at_utc, expires_at_utc, version)
                VALUES (
                    @id, @workspaceId, @threadId, @turnId, @kind, @requestedBy, @title, @subjectRef,
                    @summaryMd, @payloadJson, 'pending', NULL, NULL, NULL,
                    @createdAt, @expiresAt, 1)
                """;
            insert.Parameters.AddWithValue(ParamId, v.Id);
            insert.Parameters.AddWithValue(ParamWorkspaceId, v.WorkspaceId);
            insert.Parameters.AddWithValue("@threadId", (object?)v.ThreadId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@turnId", (object?)v.TurnId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@kind", v.Kind);
            insert.Parameters.AddWithValue("@requestedBy", v.RequestedBy);
            insert.Parameters.AddWithValue(ParamTitle, v.Title);
            insert.Parameters.AddWithValue("@subjectRef", v.SubjectRef);
            insert.Parameters.AddWithValue("@summaryMd", v.SummaryMd);
            insert.Parameters.AddWithValue("@payloadJson", v.PayloadJson);
            insert.Parameters.AddWithValue(ParamCreatedAt, nowIso);
            insert.Parameters.AddWithValue(ParamExpiresAt, expiresIso);
            insert.ExecuteNonQuery();
        }

        return new FlowDeckApprovalRequestResult(true, ReadApprovalByIdInTx(connection, v.Id, now)!, supersededIds);
    }

    private static FlowDeckApprovalRecord? ReadApprovalByIdInTx(SqliteConnection connection, string id, DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {FlowDeckApprovalColumns} FROM flowdeck_approvals WHERE id = @id LIMIT 1";
        cmd.Parameters.AddWithValue(ParamId, id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapFlowDeckApproval(reader, now) : null;
    }

    private static List<FlowDeckApprovalRecord> ReadApprovalsInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        string? threadId,
        string? statusFilter,
        int limit,
        DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {FlowDeckApprovalColumns}
            FROM flowdeck_approvals
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@threadId IS NULL OR thread_id = @threadId)
              AND (@status IS NULL OR status = @status)
            ORDER BY created_at_utc DESC, id DESC
            LIMIT @limit
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue("@threadId", (object?)threadId ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamStatus, (object?)statusFilter ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamLimit, limit);

        var list = new List<FlowDeckApprovalRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(MapFlowDeckApproval(reader, now));
        }

        return list;
    }

    private static FlowDeckApprovalRecord MapFlowDeckApproval(SqliteDataReader r, DateTimeOffset now)
    {
        var rawStatus = r.GetString(10);
        var expiresAt = ParseUtcOrMin(r.GetString(15));
        var effectiveStatus = string.Equals(rawStatus, "pending", StringComparison.OrdinalIgnoreCase) && expiresAt <= now
            ? "expired"
            : rawStatus;

        return new FlowDeckApprovalRecord(
            Id: r.GetString(0),
            WorkspaceId: r.GetString(1),
            ThreadId: GetNullableString(r, 2),
            TurnId: GetNullableString(r, 3),
            Kind: r.GetString(4),
            RequestedBy: r.GetString(5),
            Title: r.GetString(6),
            SubjectRef: r.GetString(7),
            SummaryMd: r.GetString(8),
            PayloadJson: r.GetString(9),
            Status: rawStatus,
            EffectiveStatus: effectiveStatus,
            ResolvedBy: GetNullableString(r, 11),
            ResolvedAtUtc: GetNullableUtc(r, 12),
            ResolutionNote: GetNullableString(r, 13),
            CreatedAtUtc: ParseUtcOrMin(r.GetString(14)),
            ExpiresAtUtc: expiresAt,
            Version: r.GetInt32(16));
    }
}
