using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private ReviewClaimResult CompleteReviewSlot(ReviewClaimRequest request, string workspaceId)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransaction(connection => CompleteReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role));
    }

    private Task<ReviewClaimResult> CompleteReviewSlotAsync(ReviewClaimRequest request, string workspaceId, CancellationToken cancellationToken)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => CompleteReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role),
            cancellationToken);
    }

    private ReviewClaimResult ReleaseReviewSlot(ReviewClaimRequest request, string workspaceId)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransaction(connection => ReleaseReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role));
    }

    private Task<ReviewClaimResult> ReleaseReviewSlotAsync(ReviewClaimRequest request, string workspaceId, CancellationToken cancellationToken)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ReleaseReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role),
            cancellationToken);
    }

    private static (string Agent, int PrNumber, string HeadSha, string Role) ValidateHolderMutationRequest(ReviewClaimRequest request)
    {
        var agent = RequireNonEmpty(request.Agent, "bus_review_claim requires non-empty \"agent\".", nameof(request));
        var (prNumber, headSha, role) = ValidateReviewClaimTarget(request);
        return (agent, prNumber, headSha, role);
    }

    private ReviewClaimResult CompleteReviewSlotInTx(
        SqliteConnection connection,
        string workspaceId,
        string agent,
        int prNumber,
        string headSha,
        string role)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = RequireOwnedReviewClaim(connection, workspaceId, prNumber, headSha, role, agent);

        if (string.Equals(existing.Status, StatusCompleted, StringComparison.Ordinal))
        {
            return new ReviewClaimResult(
                Ok: true,
                Action: ActionComplete,
                WorkspaceId: workspaceId,
                PrNumber: prNumber,
                HeadSha: headSha,
                Role: role,
                Status: StatusCompleted,
                Claim: existing);
        }

        EnsureActiveClaimLease(existing, now, prNumber, headSha, role);

        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE review_claims
            SET status = 'completed',
                expires_at_utc = NULL,
                completed_at_utc = @completedAt
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamCompletedAt, FormatUtc(now));
        updateCmd.Parameters.AddWithValue(ParamId, existing.Id);
        updateCmd.ExecuteNonQuery();

        var updated = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role);
        return new ReviewClaimResult(
            Ok: true,
            Action: ActionComplete,
            WorkspaceId: workspaceId,
            PrNumber: prNumber,
            HeadSha: headSha,
            Role: role,
            Status: StatusCompleted,
            Claim: updated);
    }

    private ReviewClaimResult ReleaseReviewSlotInTx(
        SqliteConnection connection,
        string workspaceId,
        string agent,
        int prNumber,
        string headSha,
        string role)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = RequireOwnedReviewClaim(connection, workspaceId, prNumber, headSha, role, agent);

        if (string.Equals(existing.Status, StatusCompleted, StringComparison.Ordinal))
        {
            return new ReviewClaimResult(
                Ok: true,
                Action: ActionRelease,
                WorkspaceId: workspaceId,
                Released: false,
                Reason: "already_completed",
                PrNumber: prNumber,
                HeadSha: headSha,
                Role: role,
                Status: StatusCompleted,
                Claim: existing);
        }

        EnsureActiveClaimLease(existing, now, prNumber, headSha, role);

        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE review_claims
            SET status = 'released',
                expires_at_utc = NULL,
                completed_at_utc = NULL
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamId, existing.Id);
        updateCmd.ExecuteNonQuery();

        var updated = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role);
        return new ReviewClaimResult(
            Ok: true,
            Action: ActionRelease,
            WorkspaceId: workspaceId,
            Released: true,
            PrNumber: prNumber,
            HeadSha: headSha,
            Role: role,
            Status: StatusReleased,
            Claim: updated);
    }

    private static ReviewClaim RequireOwnedReviewClaim(
        SqliteConnection connection,
        string workspaceId,
        int prNumber,
        string headSha,
        string role,
        string agent)
    {
        var existing = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role)
            ?? throw new InvalidOperationException($"No review claim found for PR #{prNumber} ({headSha}, {role}).");

        if (!existing.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Review claim for PR #{prNumber} ({headSha}, {role}) is held by '{existing.Agent}', not '{agent}'.");
        }

        return existing;
    }

    private static void EnsureActiveClaimLease(ReviewClaim existing, DateTimeOffset now, int prNumber, string headSha, string role)
    {
        if (!string.Equals(existing.Status, StatusClaimed, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Review claim for PR #{prNumber} ({headSha}, {role}) is '{existing.Status}' and not active.");
        }

        if (!existing.ExpiresAtUtc.HasValue || existing.ExpiresAtUtc.Value <= now)
        {
            throw new InvalidOperationException($"Review claim for PR #{prNumber} ({headSha}, {role}) has expired.");
        }
    }

    private ReviewClaimResult ListReviewSlots(ReviewClaimRequest request)
    {
        var (allWorkspaces, normalizedWorkspace, headSha, role) = ValidateListReviewSlotsRequest(request);
        var claims = ExecuteRead(connection => ReadReviewClaimsList(connection, allWorkspaces, normalizedWorkspace, request.PrNumber, headSha, role));
        return new ReviewClaimResult(Ok: true, Action: ActionList, WorkspaceId: normalizedWorkspace, Claims: claims);
    }

    private async Task<ReviewClaimResult> ListReviewSlotsAsync(ReviewClaimRequest request, CancellationToken cancellationToken)
    {
        var (allWorkspaces, normalizedWorkspace, headSha, role) = ValidateListReviewSlotsRequest(request);
        var claims = await ExecuteReadAsync(
            connection => ReadReviewClaimsList(connection, allWorkspaces, normalizedWorkspace, request.PrNumber, headSha, role),
            cancellationToken).ConfigureAwait(false);
        return new ReviewClaimResult(Ok: true, Action: ActionList, WorkspaceId: normalizedWorkspace, Claims: claims);
    }

    private static (bool AllWorkspaces, string WorkspaceId, string? HeadSha, string? Role) ValidateListReviewSlotsRequest(ReviewClaimRequest request)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(request.WorkspaceId);

        if (request.PrNumber.HasValue && request.PrNumber.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_review_claim list \"pr_number\" must be a positive integer.");
        }

        var headSha = NormalizeHeadSha(request.HeadSha, required: false, nameof(request));
        var role = NormalizeOptionalReviewRole(request.Role, nameof(request));
        return (allWorkspaces, normalizedWorkspace, headSha, role);
    }

    private static List<ReviewClaim> ReadReviewClaimsList(
        SqliteConnection connection,
        bool allWorkspaces,
        string normalizedWorkspace,
        int? prNumber,
        string? headSha,
        string? role)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc
            FROM review_claims
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@prNumber IS NULL OR pr_number = @prNumber)
              AND (@headSha IS NULL OR lower(head_sha) = @headSha)
              AND (@role IS NULL OR role = @role)
            ORDER BY id DESC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, normalizedWorkspace);
        cmd.Parameters.AddWithValue(ParamPrNumber, (object?)prNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamHeadSha, (object?)headSha ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamRole, (object?)role ?? DBNull.Value);

        var results = new List<ReviewClaim>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(MapReviewClaim(reader));
        }

        return results;
    }
}
