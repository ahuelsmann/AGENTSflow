using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private WorkQueueNextResult ExecuteQueueNextInTx(SqliteConnection connection, string normalizedAgent, string normalizedWorkspace)
    {
        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);
        var leaseExpiresIso = FormatUtc(now.AddHours(SwarmBusConstants.DefaultQueueLeaseHours));

        CanonicalizeQueueWorkspaceInTx(connection, normalizedWorkspace);
        var resumed = TryResumeOwnClaimInTx(connection, normalizedWorkspace, normalizedAgent, now, nowIso, leaseExpiresIso);
        if (resumed is not null)
        {
            return resumed;
        }

        var (baseCodeWip, activeClaimedCodeCount, effectiveCodeWip) = ComputeEffectiveCodeWipInTx(connection, normalizedWorkspace, now);
        var restrictToLowRisk = effectiveCodeWip >= SwarmBusConstants.CodeWipClaimLimit;
        var candidate = SelectNextCandidate(connection, normalizedWorkspace, now, restrictToLowRisk);

        if (candidate is null)
        {
            return new WorkQueueNextResult(
                Ok: true,
                WorkspaceId: normalizedWorkspace,
                Resumed: false,
                CodeWip: baseCodeWip,
                ActiveClaimedCodeCount: activeClaimedCodeCount,
                EffectiveCodeWip: effectiveCodeWip,
                Item: null,
                Reason: restrictToLowRisk
                    ? $"effective_code_wip ({effectiveCodeWip}) >= {SwarmBusConstants.CodeWipClaimLimit} and no eligible L-class work item is queued."
                    : "No queued or expired-lease work items available.");
        }

        var claimed = ClaimQueueItemInTx(connection, candidate.Id, normalizedAgent, nowIso, leaseExpiresIso);
        return new WorkQueueNextResult(
            Ok: true,
            WorkspaceId: normalizedWorkspace,
            Resumed: false,
            CodeWip: baseCodeWip,
            ActiveClaimedCodeCount: activeClaimedCodeCount,
            EffectiveCodeWip: effectiveCodeWip,
            Item: claimed);
    }

    private static (int IssueNumber, string Owner, string WorkspaceId) ValidateQueueResumeArgs(
        int issueNumber,
        string owner,
        string? workspaceId)
    {
        if (issueNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(issueNumber), "bus_queue resume requires positive integer \"issue_number\".");
        }

        var normalizedOwner = RequireNonEmpty(owner, "bus_queue resume requires non-empty \"owner\".", nameof(owner));
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return (issueNumber, normalizedOwner, normalizedWorkspace);
    }

    private WorkQueueNextResult ExecuteQueueResumeInTx(
        SqliteConnection connection,
        int issueNumber,
        string normalizedOwner,
        string normalizedWorkspace)
    {
        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);
        var leaseExpiresIso = FormatUtc(now.AddHours(SwarmBusConstants.DefaultQueueLeaseHours));

        CanonicalizeQueueIssueInTx(connection, normalizedWorkspace, issueNumber);
        long? matchedId = null;
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = """
                SELECT id
                FROM work_queue
                WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
                  AND issue_number = @issueNumber
                  AND status = 'claimed'
                  AND lower(claimed_by) = lower(@owner)
                  AND lease_expires_utc > @nowIso
                LIMIT 1
                """;
            AddWorkspaceIdParameters(selectCmd, normalizedWorkspace);
            selectCmd.Parameters.AddWithValue(ParamIssueNumber, issueNumber);
            selectCmd.Parameters.AddWithValue("@owner", normalizedOwner);
            selectCmd.Parameters.AddWithValue("@nowIso", nowIso);
            var scalar = selectCmd.ExecuteScalar();
            if (scalar is not null && scalar != DBNull.Value)
            {
                matchedId = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            }
        }

        if (matchedId.HasValue)
        {
            using var updateCmd = connection.CreateCommand();
            updateCmd.CommandText = """
                UPDATE work_queue
                SET lease_expires_utc = @leaseExpires, updated_at_utc = @updatedAt
                WHERE id = @id
                  AND status = 'claimed'
                  AND lower(claimed_by) = lower(@owner)
                  AND lease_expires_utc > @nowIso
                """;
            updateCmd.Parameters.AddWithValue(ParamLeaseExpires, leaseExpiresIso);
            updateCmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
            updateCmd.Parameters.AddWithValue(ParamId, matchedId.Value);
            updateCmd.Parameters.AddWithValue("@owner", normalizedOwner);
            updateCmd.Parameters.AddWithValue("@nowIso", nowIso);

            if (updateCmd.ExecuteNonQuery() > 0)
            {
                return new WorkQueueNextResult(
                    Ok: true,
                    WorkspaceId: normalizedWorkspace,
                    Resumed: true,
                    CodeWip: 0,
                    ActiveClaimedCodeCount: 0,
                    EffectiveCodeWip: 0,
                    Item: ReadWorkQueueItemById(connection, matchedId.Value));
            }
        }

        return new WorkQueueNextResult(
            Ok: false,
            WorkspaceId: normalizedWorkspace,
            Resumed: false,
            CodeWip: 0,
            ActiveClaimedCodeCount: 0,
            EffectiveCodeWip: 0,
            Item: null,
            Reason: "lease_lost");
    }

    private static (string WorkspaceId, string? Agent) ValidateQueueReleaseArgs(int issueNumber, string? agent, string? workspaceId)
    {
        if (issueNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(issueNumber), "bus_queue release requires positive integer \"issue_number\".");
        }

        return (PathPatternMatcher.NormalizeWorkspaceId(workspaceId), string.IsNullOrWhiteSpace(agent) ? null : agent.Trim());
    }

    private WorkQueueMutationResult ExecuteQueueReleaseInTx(
        SqliteConnection connection,
        int issueNumber,
        string? normalizedAgent,
        string normalizedWorkspace)
    {
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE work_queue
            SET status = 'queued', claimed_by = NULL, claimed_at_utc = NULL, lease_expires_utc = NULL, updated_at_utc = @updatedAt
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND issue_number = @issueNumber
              AND status = 'claimed'
              AND (@agent IS NULL OR lower(claimed_by) = lower(@agent))
            """;
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        AddWorkspaceIdParameters(cmd, normalizedWorkspace);
        cmd.Parameters.AddWithValue(ParamIssueNumber, issueNumber);
        cmd.Parameters.AddWithValue(ParamAgent, (object?)normalizedAgent ?? DBNull.Value);

        var changed = cmd.ExecuteNonQuery() > 0;
        return new WorkQueueMutationResult(
            Ok: true,
            Action: ActionRelease,
            WorkspaceId: normalizedWorkspace,
            IssueNumber: issueNumber,
            Changed: changed,
            Item: ReadWorkQueueItem(connection, normalizedWorkspace, issueNumber));
    }

    private static WorkQueueNextResult? TryResumeOwnClaimInTx(
        SqliteConnection connection,
        string workspaceId,
        string normalizedAgent,
        DateTimeOffset now,
        string nowIso,
        string leaseExpiresIso)
    {
        var ownActive = ReadWorkQueueItems(connection, workspaceId, StatusClaimed)
            .Where(item => string.Equals(item.ClaimedBy, normalizedAgent, StringComparison.OrdinalIgnoreCase) &&
                           item.LeaseExpiresUtc.HasValue &&
                           item.LeaseExpiresUtc.Value > now)
            .OrderBy(item => item.Priority)
            .ThenBy(item => item.Id)
            .FirstOrDefault();

        if (ownActive is null)
        {
            return null;
        }

        using var renewCmd = connection.CreateCommand();
        renewCmd.CommandText = """
            UPDATE work_queue
            SET lease_expires_utc = @leaseExpires, updated_at_utc = @updatedAt
            WHERE id = @id
            """;
        renewCmd.Parameters.AddWithValue(ParamLeaseExpires, leaseExpiresIso);
        renewCmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        renewCmd.Parameters.AddWithValue(ParamId, ownActive.Id);
        renewCmd.ExecuteNonQuery();

        return new WorkQueueNextResult(
            Ok: true,
            WorkspaceId: workspaceId,
            Resumed: true,
            CodeWip: 0,
            ActiveClaimedCodeCount: 0,
            EffectiveCodeWip: 0,
            Item: ReadWorkQueueItemById(connection, ownActive.Id));
    }

    private static (int BaseCodeWip, int ActiveClaimedCodeCount, int EffectiveCodeWip) ComputeEffectiveCodeWipInTx(
        SqliteConnection connection,
        string workspaceId,
        DateTimeOffset now)
    {
        var baseCodeWip = ReadMetaInt(connection, workspaceId, CodeWipMetaKey);
        var activeClaimedCodeCount = ReadWorkQueueItems(connection, workspaceId, StatusClaimed)
            .Count(item => IsUnexpired(item.LeaseExpiresUtc, now) && !IsLowRisk(item.RiskClass));

        return (baseCodeWip, activeClaimedCodeCount, baseCodeWip + activeClaimedCodeCount);
    }

    private static WorkQueueItem? SelectNextCandidate(
        SqliteConnection connection,
        string workspaceId,
        DateTimeOffset now,
        bool restrictToLowRisk)
    {
        return ReadWorkQueueItems(connection, workspaceId, statusFilter: null)
            .Where(item => IsQueueEligible(item, now) && (!restrictToLowRisk || IsLowRisk(item.RiskClass)))
            .OrderBy(item => item.Priority)
            .ThenBy(item => item.Id)
            .FirstOrDefault();
    }

    private static bool IsQueueEligible(WorkQueueItem item, DateTimeOffset now) =>
        string.Equals(item.Status, StatusQueued, StringComparison.Ordinal) ||
        (string.Equals(item.Status, StatusClaimed, StringComparison.Ordinal) &&
         item.LeaseExpiresUtc.HasValue &&
         item.LeaseExpiresUtc.Value <= now);

    private static bool IsUnexpired(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        !expiresAt.HasValue || expiresAt.Value > now;

    private static bool IsLowRisk(string? riskClass) =>
        string.Equals(riskClass?.Trim(), "L", StringComparison.OrdinalIgnoreCase);

    private static WorkQueueItem? ClaimQueueItemInTx(
        SqliteConnection connection,
        long itemId,
        string agent,
        string nowIso,
        string leaseExpiresIso)
    {
        using var claimCmd = connection.CreateCommand();
        claimCmd.CommandText = """
            UPDATE work_queue
            SET status = 'claimed',
                claimed_by = @agent,
                claimed_at_utc = @claimedAt,
                lease_expires_utc = @leaseExpires,
                updated_at_utc = @updatedAt
            WHERE id = @id
            """;
        claimCmd.Parameters.AddWithValue(ParamAgent, agent);
        claimCmd.Parameters.AddWithValue(ParamClaimedAt, nowIso);
        claimCmd.Parameters.AddWithValue(ParamLeaseExpires, leaseExpiresIso);
        claimCmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        claimCmd.Parameters.AddWithValue(ParamId, itemId);
        claimCmd.ExecuteNonQuery();

        return ReadWorkQueueItemById(connection, itemId);
    }
}
