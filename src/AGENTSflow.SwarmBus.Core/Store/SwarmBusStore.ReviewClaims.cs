using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    public ReviewClaimResult ReviewClaim(ReviewClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var action = string.IsNullOrWhiteSpace(request.Action) ? ActionClaim : request.Action.Trim().ToLowerInvariant();
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        return action switch
        {
            ActionClaim => ClaimReviewSlot(request, workspaceId),
            ActionComplete => CompleteReviewSlot(request, workspaceId),
            ActionRelease => ReleaseReviewSlot(request, workspaceId),
            ActionList => ListReviewSlots(request),
            _ => throw new ArgumentException($"Unsupported bus_review_claim action '{action}'. Use: claim, complete, release, list.", nameof(request))
        };
    }

    public Task<ReviewClaimResult> ReviewClaimAsync(ReviewClaimRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var action = string.IsNullOrWhiteSpace(request.Action) ? ActionClaim : request.Action.Trim().ToLowerInvariant();
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        return action switch
        {
            ActionClaim => ClaimReviewSlotAsync(request, workspaceId, cancellationToken),
            ActionComplete => CompleteReviewSlotAsync(request, workspaceId, cancellationToken),
            ActionRelease => ReleaseReviewSlotAsync(request, workspaceId, cancellationToken),
            ActionList => ListReviewSlotsAsync(request, cancellationToken),
            _ => throw new ArgumentException($"Unsupported bus_review_claim action '{action}'. Use: claim, complete, release, list.", nameof(request))
        };
    }

    private ReviewClaimResult ClaimReviewSlot(ReviewClaimRequest request, string workspaceId)
    {
        var (agent, prNumber, headSha, role, ttlMinutes) = ValidateClaimReviewSlotRequest(request);
        return ExecuteInImmediateTransaction(connection => ClaimReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role, ttlMinutes));
    }

    private Task<ReviewClaimResult> ClaimReviewSlotAsync(ReviewClaimRequest request, string workspaceId, CancellationToken cancellationToken)
    {
        var (agent, prNumber, headSha, role, ttlMinutes) = ValidateClaimReviewSlotRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ClaimReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role, ttlMinutes),
            cancellationToken);
    }

    private static (string Agent, int PrNumber, string HeadSha, string Role, int TtlMinutes) ValidateClaimReviewSlotRequest(ReviewClaimRequest request)
    {
        var agent = RequireNonEmpty(request.Agent, "bus_review_claim claim requires non-empty \"agent\".", nameof(request));
        var (prNumber, headSha, role) = ValidateReviewClaimTarget(request);
        var rawTtl = request.TtlMinutes ?? SwarmBusConstants.DefaultReviewClaimTtlMinutes;
        var ttlMinutes = Math.Clamp(rawTtl, SwarmBusConstants.MinReviewClaimTtlMinutes, SwarmBusConstants.MaxReviewClaimTtlMinutes);
        return (agent, prNumber, headSha, role, ttlMinutes);
    }

    private ReviewClaimResult ClaimReviewSlotInTx(
        SqliteConnection connection,
        string workspaceId,
        string agent,
        int prNumber,
        string headSha,
        string role,
        int ttlMinutes)
    {
        var now = _timeProvider.GetUtcNow();
        var claimedAtIso = FormatUtc(now);
        var expiresAtIso = FormatUtc(now.AddMinutes(ttlMinutes));

        var existing = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role);
        if (existing is null)
        {
            return InsertNewReviewClaimInTx(connection, workspaceId, prNumber, headSha, role, agent, claimedAtIso, expiresAtIso);
        }

        if (string.Equals(existing.Status, StatusCompleted, StringComparison.Ordinal))
        {
            return CreateBlockedReviewClaimResult(existing, workspaceId, "already_completed", StatusCompleted, alreadyClaimedBySelf: null);
        }

        if (IsActiveReviewClaim(existing, now))
        {
            return CreateBlockedReviewClaimResult(
                existing,
                workspaceId,
                "already_claimed",
                StatusClaimed,
                alreadyClaimedBySelf: existing.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase));
        }

        return ReclaimReviewSlotInTx(connection, existing, workspaceId, headSha, agent, claimedAtIso, expiresAtIso);
    }

    private static bool IsActiveReviewClaim(ReviewClaim existing, DateTimeOffset now) =>
        string.Equals(existing.Status, StatusClaimed, StringComparison.Ordinal) &&
        existing.ExpiresAtUtc.HasValue &&
        existing.ExpiresAtUtc.Value > now;

    private static ReviewClaimResult CreateBlockedReviewClaimResult(
        ReviewClaim existing,
        string workspaceId,
        string reason,
        string status,
        bool? alreadyClaimedBySelf) =>
        new(
            Ok: true,
            Action: ActionClaim,
            WorkspaceId: workspaceId,
            Claimed: false,
            Reason: reason,
            AlreadyClaimedBySelf: alreadyClaimedBySelf,
            Holder: existing.Agent,
            PrNumber: existing.PrNumber,
            HeadSha: existing.HeadSha,
            Role: existing.Role,
            Status: status,
            Claim: existing);

    private static ReviewClaimResult InsertNewReviewClaimInTx(
        SqliteConnection connection,
        string workspaceId,
        int prNumber,
        string headSha,
        string role,
        string agent,
        string claimedAtIso,
        string expiresAtIso)
    {
        using var insertCmd = connection.CreateCommand();
        insertCmd.CommandText = """
            INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc)
            VALUES (@workspaceId, @prNumber, @headSha, @role, @agent, @claimedAt, 'claimed', @expiresAt, NULL)
            """;
        AddWorkspaceIdParameters(insertCmd, workspaceId);
        insertCmd.Parameters.AddWithValue(ParamPrNumber, prNumber);
        insertCmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        insertCmd.Parameters.AddWithValue(ParamRole, role);
        insertCmd.Parameters.AddWithValue(ParamAgent, agent);
        insertCmd.Parameters.AddWithValue(ParamClaimedAt, claimedAtIso);
        insertCmd.Parameters.AddWithValue(ParamExpiresAt, expiresAtIso);
        insertCmd.ExecuteNonQuery();

        return new ReviewClaimResult(
            Ok: true,
            Action: ActionClaim,
            WorkspaceId: workspaceId,
            Claimed: true,
            Reclaimed: false,
            PrNumber: prNumber,
            HeadSha: headSha,
            Role: role,
            Status: StatusClaimed,
            Claim: ReadReviewClaim(connection, workspaceId, prNumber, headSha, role));
    }

    private static ReviewClaimResult ReclaimReviewSlotInTx(
        SqliteConnection connection,
        ReviewClaim existing,
        string workspaceId,
        string headSha,
        string agent,
        string claimedAtIso,
        string expiresAtIso)
    {
        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE review_claims
            SET head_sha = @headSha,
                agent = @agent,
                status = 'claimed',
                claimed_at_utc = @claimedAt,
                expires_at_utc = @expiresAt,
                completed_at_utc = NULL
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        updateCmd.Parameters.AddWithValue(ParamAgent, agent);
        updateCmd.Parameters.AddWithValue(ParamClaimedAt, claimedAtIso);
        updateCmd.Parameters.AddWithValue(ParamExpiresAt, expiresAtIso);
        updateCmd.Parameters.AddWithValue(ParamId, existing.Id);
        updateCmd.ExecuteNonQuery();

        return new ReviewClaimResult(
            Ok: true,
            Action: ActionClaim,
            WorkspaceId: workspaceId,
            Claimed: true,
            Reclaimed: true,
            PreviousHolder: existing.Agent,
            PreviousStatus: existing.Status,
            PrNumber: existing.PrNumber,
            HeadSha: headSha,
            Role: existing.Role,
            Status: StatusClaimed,
            Claim: ReadReviewClaim(connection, workspaceId, existing.PrNumber, headSha, existing.Role));
    }

    private static ReviewClaim? ReadReviewClaim(SqliteConnection connection, string workspaceId, int prNumber, string headSha, string role)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc
            FROM review_claims
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND pr_number = @prNumber
              AND lower(head_sha) = @headSha
              AND role = @role
            ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END
            LIMIT 1
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamPrNumber, prNumber);
        cmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        cmd.Parameters.AddWithValue(ParamRole, role);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapReviewClaim(reader) : null;
    }

    private static ReviewClaim MapReviewClaim(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            PrNumber: reader.GetInt32(2),
            HeadSha: reader.GetString(3).ToLowerInvariant(),
            Role: reader.GetString(4),
            Agent: reader.GetString(5),
            ClaimedAtUtc: ParseUtcOrMin(reader.GetString(6)),
            Status: GetStringOrDefault(reader, 7, StatusClaimed),
            ExpiresAtUtc: GetNullableUtc(reader, 8),
            CompletedAtUtc: GetNullableUtc(reader, 9),
            WorkspaceId: GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId));
}
