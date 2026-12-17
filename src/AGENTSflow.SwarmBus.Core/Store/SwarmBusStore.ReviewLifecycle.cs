using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private ReviewClaimResult CompleteReviewSlot(ReviewClaimRequest request, string workspaceId)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransaction(connection =>
            CompleteReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role, request));
    }

    private Task<ReviewClaimResult> CompleteReviewSlotAsync(ReviewClaimRequest request, string workspaceId, CancellationToken cancellationToken)
    {
        var (agent, prNumber, headSha, role) = ValidateHolderMutationRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => CompleteReviewSlotInTx(connection, workspaceId, agent, prNumber, headSha, role, request),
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
        string role,
        ReviewClaimRequest request)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = RequireOwnedReviewClaim(connection, workspaceId, prNumber, headSha, role, agent, now);

        if (string.Equals(existing.Status, StatusCompleted, StringComparison.Ordinal))
        {
            return new ReviewClaimResult(
                Ok: true,
                Action: ActionComplete,
                WorkspaceId: workspaceId,
                PrNumber: prNumber,
                HeadSha: headSha,
                Role: existing.Role,
                Status: StatusCompleted,
                Claim: existing,
                SignOffVerified: existing.SignOffVerified);
        }

        EnsureActiveClaimLease(existing, now, prNumber, headSha, role);

        var (verdict, reviewerModel, riskClass, signOffVerified) = ValidateAndResolveCompletionSignOff(request);

        DeleteNonCompletedSiblingReviewClaimsInTx(connection, existing, role, headSha);

        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE review_claims
            SET role = @role,
                status = 'completed',
                expires_at_utc = NULL,
                completed_at_utc = @completedAt,
                verdict = @verdict,
                reviewer_model = @reviewerModel,
                risk_class = @riskClass,
                signoff_verified = @signoffVerified
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamRole, role);
        updateCmd.Parameters.AddWithValue(ParamCompletedAt, FormatUtc(now));
        updateCmd.Parameters.AddWithValue("@verdict", (object?)verdict ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@reviewerModel", (object?)reviewerModel ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@riskClass", (object?)riskClass ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@signoffVerified", signOffVerified ? 1 : 0);
        updateCmd.Parameters.AddWithValue(ParamId, existing.Id);
        updateCmd.ExecuteNonQuery();

        var updated = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role, now);
        return new ReviewClaimResult(
            Ok: true,
            Action: ActionComplete,
            WorkspaceId: workspaceId,
            PrNumber: prNumber,
            HeadSha: headSha,
            Role: role,
            Status: StatusCompleted,
            Claim: updated,
            SignOffVerified: signOffVerified);
    }

    private static (string? Verdict, string? ReviewerModel, string? RiskClass, bool SignOffVerified) ValidateAndResolveCompletionSignOff(
        ReviewClaimRequest request)
    {
        var hasSignOffMetadata =
            !string.IsNullOrWhiteSpace(request.Verdict) ||
            request.WriterFamilies is not null ||
            !string.IsNullOrWhiteSpace(request.ReviewerFamily) ||
            !string.IsNullOrWhiteSpace(request.ReviewerModel) ||
            !string.IsNullOrWhiteSpace(request.RiskClass);

        if (!hasSignOffMetadata)
        {
            // Lease-only completion: distinguishes finished lease from an authoritative PASS sign-off.
            return (null, null, null, false);
        }

        if (string.IsNullOrWhiteSpace(request.Verdict))
        {
            throw new ArgumentException(
                "bus_review_claim complete with sign-off metadata requires an explicit \"verdict\" (pass, approved, findings, or blocked).",
                nameof(request));
        }

        var normalizedVerdict = request.Verdict.Trim().ToLowerInvariant();
        if (normalizedVerdict is "findings" or "blocked")
        {
            if (!string.IsNullOrWhiteSpace(request.ReviewerModel) &&
                request.ReviewerModel.Contains("fable", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Prohibited model 'Claude Fable 5.2' is banned everywhere.");
            }

            return (
                normalizedVerdict,
                string.IsNullOrWhiteSpace(request.ReviewerModel) ? null : request.ReviewerModel.Trim(),
                string.IsNullOrWhiteSpace(request.RiskClass) ? null : request.RiskClass.Trim().ToUpperInvariant(),
                false);
        }

        if (normalizedVerdict is not ("pass" or "approved" or "sign-off" or "signoff"))
        {
            throw new ArgumentException(
                $"Unsupported review verdict '{request.Verdict}'. Use: pass, approved, findings, or blocked.",
                nameof(request));
        }

        var effectiveRisk = string.IsNullOrWhiteSpace(request.RiskClass) ? "M" : request.RiskClass.Trim().ToUpperInvariant();
        var check = SwarmRoleCatalog.ValidateFinalReview(
            request.WriterFamilies,
            request.ReviewerFamily,
            request.ReviewerModel,
            effectiveRisk);

        if (!check.Allowed)
        {
            throw new InvalidOperationException(check.Reason ?? "Review sign-off rejected by cross-family governance invariants.");
        }

        return (normalizedVerdict, request.ReviewerModel?.Trim(), effectiveRisk, true);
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
        var existing = RequireOwnedReviewClaim(connection, workspaceId, prNumber, headSha, role, agent, now);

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

        var updated = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role, now);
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
        string agent,
        DateTimeOffset now)
    {
        var existing = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role, now)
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
        var legacyRole = string.Equals(role, SwarmRoleCatalog.CanonicalCreativeVerificationClaimRole, StringComparison.Ordinal)
            ? SwarmRoleCatalog.LegacyCreativeVerificationClaimRole
            : role;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc,
                   verdict, reviewer_model, risk_class, signoff_verified
            FROM review_claims
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@prNumber IS NULL OR pr_number = @prNumber)
              AND (@headSha IS NULL OR lower(head_sha) = @headSha)
              AND (@role IS NULL OR role IN (@role, @legacyRole))
            ORDER BY id DESC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, normalizedWorkspace);
        cmd.Parameters.AddWithValue(ParamPrNumber, (object?)prNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamHeadSha, (object?)headSha ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamRole, (object?)role ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@legacyRole", (object?)legacyRole ?? DBNull.Value);

        var results = new List<ReviewClaim>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(MapReviewClaim(reader));
        }

        return results;
    }
}
