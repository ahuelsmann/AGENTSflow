using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    public WorkQueueMutationResult QueueUpsert(WorkQueueUpsertRequest request)
    {
        var parsed = ValidateQueueUpsertRequest(request);
        var result = ExecuteInImmediateTransaction(connection => ExecuteQueueUpsertInTx(connection, parsed));
        if (result is null)
        {
            throw new ArgumentException("bus_queue upsert requires non-empty \"title\".", nameof(request));
        }

        return result;
    }

    public async Task<WorkQueueMutationResult> QueueUpsertAsync(WorkQueueUpsertRequest request, CancellationToken cancellationToken = default)
    {
        var parsed = ValidateQueueUpsertRequest(request);
        var result = await ExecuteInImmediateTransactionAsync(
            connection => ExecuteQueueUpsertInTx(connection, parsed),
            cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            throw new ArgumentException("bus_queue upsert requires non-empty \"title\".", nameof(request));
        }

        return result;
    }

    public WorkQueueNextResult QueueNext(string agent, string? workspaceId = null)
    {
        var normalizedAgent = RequireNonEmpty(agent, "bus_queue next requires non-empty \"agent\".", nameof(agent));
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return ExecuteInImmediateTransaction(connection => ExecuteQueueNextInTx(connection, normalizedAgent, normalizedWorkspace));
    }

    public Task<WorkQueueNextResult> QueueNextAsync(string agent, string? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var normalizedAgent = RequireNonEmpty(agent, "bus_queue next requires non-empty \"agent\".", nameof(agent));
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteQueueNextInTx(connection, normalizedAgent, normalizedWorkspace),
            cancellationToken);
    }

    /// <summary>
    /// Strictly resume-only: renews an active claimed lease for <paramref name="issueNumber"/> held by <paramref name="owner"/>.
    /// Returns <c>Ok = false, Resumed = false, Reason = "lease_lost"</c> when no matching active lease is held; never claims new work.
    /// </summary>
    public WorkQueueNextResult QueueResume(int issueNumber, string owner, string? workspaceId = null)
    {
        var (normalizedIssue, normalizedOwner, normalizedWorkspace) = ValidateQueueResumeArgs(issueNumber, owner, workspaceId);
        return ExecuteInImmediateTransaction(connection =>
            ExecuteQueueResumeInTx(connection, normalizedIssue, normalizedOwner, normalizedWorkspace));
    }

    /// <summary>
    /// Asynchronously renews an active claimed lease for <paramref name="issueNumber"/> held by <paramref name="owner"/> without claiming new work.
    /// </summary>
    public Task<WorkQueueNextResult> QueueResumeAsync(
        int issueNumber,
        string owner,
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var (normalizedIssue, normalizedOwner, normalizedWorkspace) = ValidateQueueResumeArgs(issueNumber, owner, workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteQueueResumeInTx(connection, normalizedIssue, normalizedOwner, normalizedWorkspace),
            cancellationToken);
    }

    public WorkQueueMutationResult QueueRelease(int issueNumber, string? agent = null, string? workspaceId = null)
    {
        var (normalizedWorkspace, normalizedAgent) = ValidateQueueReleaseArgs(issueNumber, agent, workspaceId);
        return ExecuteInImmediateTransaction(connection => ExecuteQueueReleaseInTx(connection, issueNumber, normalizedAgent, normalizedWorkspace));
    }

    public Task<WorkQueueMutationResult> QueueReleaseAsync(
        int issueNumber,
        string? agent = null,
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var (normalizedWorkspace, normalizedAgent) = ValidateQueueReleaseArgs(issueNumber, agent, workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteQueueReleaseInTx(connection, issueNumber, normalizedAgent, normalizedWorkspace),
            cancellationToken);
    }

    public WorkQueueMutationResult QueueDone(
        int issueNumber,
        string? workspaceId = null,
        string? expectedStatus = null,
        string? expectedOwner = null,
        DateTimeOffset? claimedBeforeUtc = null) =>
        QueueDone(new WorkQueueDoneRequest(
            IssueNumber: issueNumber,
            WorkspaceId: workspaceId,
            ExpectedStatus: expectedStatus,
            ExpectedOwner: expectedOwner,
            ClaimedBeforeUtc: claimedBeforeUtc));

    public WorkQueueMutationResult QueueDone(WorkQueueDoneRequest request)
    {
        var parsed = ValidateQueueDoneRequest(request);
        return ExecuteInImmediateTransaction(connection => ExecuteQueueDoneInTx(connection, parsed));
    }

    public Task<WorkQueueMutationResult> QueueDoneAsync(
        int issueNumber,
        string? workspaceId = null,
        string? expectedStatus = null,
        string? expectedOwner = null,
        DateTimeOffset? claimedBeforeUtc = null,
        CancellationToken cancellationToken = default) =>
        QueueDoneAsync(
            new WorkQueueDoneRequest(
                IssueNumber: issueNumber,
                WorkspaceId: workspaceId,
                ExpectedStatus: expectedStatus,
                ExpectedOwner: expectedOwner,
                ClaimedBeforeUtc: claimedBeforeUtc),
            cancellationToken);

    public Task<WorkQueueMutationResult> QueueDoneAsync(
        WorkQueueDoneRequest request,
        CancellationToken cancellationToken = default)
    {
        var parsed = ValidateQueueDoneRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteQueueDoneInTx(connection, parsed),
            cancellationToken);
    }

    public WorkQueueListResult QueueList(string? status = null, string? workspaceId = null)
    {
        var (normalizedWorkspace, statusFilter) = ValidateQueueListArgs(status, workspaceId);
        return ExecuteReadTransaction(connection => ReadQueueListSnapshot(connection, normalizedWorkspace, statusFilter));
    }

    public Task<WorkQueueListResult> QueueListAsync(
        string? status = null,
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var (normalizedWorkspace, statusFilter) = ValidateQueueListArgs(status, workspaceId);
        return ExecuteReadTransactionAsync(
            connection => ReadQueueListSnapshot(connection, normalizedWorkspace, statusFilter),
            cancellationToken);
    }

    public void SyncMeta(string key, string value, string? workspaceId = null)
    {
        var normalizedKey = RequireNonEmpty(key, "bus_queue sync-meta requires non-empty \"meta_key\".", nameof(key));
        ArgumentNullException.ThrowIfNull(value);
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);

        ExecuteInImmediateTransaction(connection =>
        {
            UpsertMetaInTx(connection, normalizedWorkspace, normalizedKey, value, FormatUtc(_timeProvider.GetUtcNow()));
            return 0;
        });
    }

    public Task SyncMetaAsync(string key, string value, string? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var normalizedKey = RequireNonEmpty(key, "bus_queue sync-meta requires non-empty \"meta_key\".", nameof(key));
        ArgumentNullException.ThrowIfNull(value);
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);

        return ExecuteInImmediateTransactionAsync(connection =>
        {
            UpsertMetaInTx(connection, normalizedWorkspace, normalizedKey, value, FormatUtc(_timeProvider.GetUtcNow()));
            return 0;
        }, cancellationToken);
    }

    private sealed record ParsedQueueUpsert(
        string WorkspaceId,
        int IssueNumber,
        string? Title,
        int Priority,
        string? RiskClass,
        string Status,
        bool IsTerminalWithoutTitle);

    private static ParsedQueueUpsert ValidateQueueUpsertRequest(WorkQueueUpsertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.IssueNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_queue upsert requires positive integer \"issue_number\".");
        }

        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var incomingStatus = string.IsNullOrWhiteSpace(request.Status) ? StatusQueued : request.Status.Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidQueueStatuses.Contains(incomingStatus))
        {
            throw new ArgumentException($"Invalid work_queue status '{incomingStatus}'. Expected: queued, claimed, done, removed.", nameof(request));
        }

        var rawTitle = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        var isTerminalWithoutTitle = rawTitle is null && incomingStatus is StatusDone or StatusRemoved;
        if (rawTitle is null && !isTerminalWithoutTitle)
        {
            throw new ArgumentException("bus_queue upsert requires non-empty \"title\".", nameof(request));
        }

        var priority = request.Priority ?? 2;
        var riskClass = string.IsNullOrWhiteSpace(request.RiskClass) ? null : request.RiskClass.Trim().ToUpperInvariant();
        return new ParsedQueueUpsert(workspaceId, request.IssueNumber, rawTitle, priority, riskClass, incomingStatus, isTerminalWithoutTitle);
    }

    private WorkQueueMutationResult? ExecuteQueueUpsertInTx(SqliteConnection connection, ParsedQueueUpsert parsed)
    {
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());
        CanonicalizeQueueIssueInTx(connection, parsed.WorkspaceId, parsed.IssueNumber);
        if (parsed.IsTerminalWithoutTitle)
        {
            return TryMarkDoneOrRemovedWithoutTitleInTx(connection, parsed.WorkspaceId, parsed.IssueNumber, parsed.Status, nowIso);
        }

        return UpsertQueueItemInTx(connection, parsed, nowIso);
    }

    private static WorkQueueMutationResult? TryMarkDoneOrRemovedWithoutTitleInTx(
        SqliteConnection connection,
        string workspaceId,
        int issueNumber,
        string incomingStatus,
        string nowIso)
    {
        var existing = ReadWorkQueueItem(connection, workspaceId, issueNumber);
        if (existing is null)
        {
            return null;
        }

        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE work_queue
            SET status = @status,
                claimed_by = NULL,
                claimed_at_utc = NULL,
                lease_expires_utc = NULL,
                updated_at_utc = @updatedAt
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2) AND issue_number = @issueNumber
            """;
        updateCmd.Parameters.AddWithValue(ParamStatus, incomingStatus);
        updateCmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        AddWorkspaceIdParameters(updateCmd, workspaceId);
        updateCmd.Parameters.AddWithValue(ParamIssueNumber, issueNumber);
        updateCmd.ExecuteNonQuery();

        return new WorkQueueMutationResult(
            Ok: true,
            Action: ActionUpsert,
            WorkspaceId: workspaceId,
            IssueNumber: issueNumber,
            Changed: true,
            Item: ReadWorkQueueItem(connection, workspaceId, issueNumber));
    }

    private static WorkQueueMutationResult UpsertQueueItemInTx(
        SqliteConnection connection,
        ParsedQueueUpsert parsed,
        string nowIso)
    {
        using var upsertCmd = connection.CreateCommand();
        upsertCmd.CommandText = """
            INSERT INTO work_queue (workspace_id, issue_number, title, priority, risk_class, status, updated_at_utc)
            VALUES (@workspaceId, @issueNumber, @title, @priority, @riskClass, @status, @updatedAt)
            ON CONFLICT(workspace_id, issue_number) DO UPDATE SET
                title = excluded.title,
                priority = excluded.priority,
                risk_class = excluded.risk_class,
                status = CASE
                    WHEN excluded.status IN ('done', 'removed') THEN excluded.status
                    WHEN work_queue.status = 'claimed' THEN 'claimed'
                    ELSE excluded.status
                END,
                claimed_by = CASE WHEN excluded.status IN ('done', 'removed') THEN NULL ELSE work_queue.claimed_by END,
                claimed_at_utc = CASE WHEN excluded.status IN ('done', 'removed') THEN NULL ELSE work_queue.claimed_at_utc END,
                lease_expires_utc = CASE WHEN excluded.status IN ('done', 'removed') THEN NULL ELSE work_queue.lease_expires_utc END,
                updated_at_utc = excluded.updated_at_utc
            """;
        AddWorkspaceIdParameters(upsertCmd, parsed.WorkspaceId);
        upsertCmd.Parameters.AddWithValue(ParamIssueNumber, parsed.IssueNumber);
        upsertCmd.Parameters.AddWithValue(ParamTitle, parsed.Title!);
        upsertCmd.Parameters.AddWithValue(ParamPriority, parsed.Priority);
        upsertCmd.Parameters.AddWithValue(ParamRiskClass, (object?)parsed.RiskClass ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue(ParamStatus, parsed.Status);
        upsertCmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        upsertCmd.ExecuteNonQuery();

        return new WorkQueueMutationResult(
            Ok: true,
            Action: ActionUpsert,
            WorkspaceId: parsed.WorkspaceId,
            IssueNumber: parsed.IssueNumber,
            Changed: true,
            Item: ReadWorkQueueItem(connection, parsed.WorkspaceId, parsed.IssueNumber));
    }
}
