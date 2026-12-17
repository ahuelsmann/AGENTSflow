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

        var existing = ReadReviewClaim(connection, workspaceId, prNumber, headSha, role, now);
        if (existing is null)
        {
            return InsertNewReviewClaimInTx(connection, workspaceId, prNumber, headSha, role, agent, claimedAtIso, expiresAtIso, now);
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

        return ReclaimReviewSlotInTx(connection, existing, workspaceId, headSha, role, agent, claimedAtIso, expiresAtIso, now);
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
        string expiresAtIso,
        DateTimeOffset now)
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
            Claim: ReadReviewClaim(connection, workspaceId, prNumber, headSha, role, now));
    }

    private static ReviewClaimResult ReclaimReviewSlotInTx(
        SqliteConnection connection,
        ReviewClaim existing,
        string workspaceId,
        string headSha,
        string canonicalRole,
        string agent,
        string claimedAtIso,
        string expiresAtIso,
        DateTimeOffset now)
    {
        var normalizedRole = SwarmRoleCatalog.NormalizeReviewClaimRole(canonicalRole);
        DeleteNonCompletedSiblingReviewClaimsInTx(connection, existing, normalizedRole, headSha);

        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE review_claims
            SET head_sha = @headSha,
                role = @role,
                agent = @agent,
                status = 'claimed',
                claimed_at_utc = @claimedAt,
                expires_at_utc = @expiresAt,
                completed_at_utc = NULL,
                verdict = NULL,
                reviewer_model = NULL,
                risk_class = NULL,
                signoff_verified = 0
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        updateCmd.Parameters.AddWithValue(ParamRole, normalizedRole);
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
            Role: normalizedRole,
            Status: StatusClaimed,
            Claim: ReadReviewClaim(connection, workspaceId, existing.PrNumber, headSha, normalizedRole, now));
    }

    private static ReviewClaim? ReadReviewClaim(SqliteConnection connection, string workspaceId, int prNumber, string headSha, string role, DateTimeOffset now)
    {
        var canonicalRole = SwarmRoleCatalog.NormalizeReviewClaimRole(role);
        var legacyRole = string.Equals(canonicalRole, SwarmRoleCatalog.CanonicalCreativeVerificationClaimRole, StringComparison.Ordinal)
            ? SwarmRoleCatalog.LegacyCreativeVerificationClaimRole
            : canonicalRole;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc,
                   verdict, reviewer_model, risk_class, signoff_verified
            FROM review_claims
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND pr_number = @prNumber
              AND lower(head_sha) = @headSha
              AND role IN (@role, @legacyRole)
            ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END,
                     CASE WHEN role = @role THEN 0 ELSE 1 END,
                     id DESC
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamPrNumber, prNumber);
        cmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        cmd.Parameters.AddWithValue(ParamRole, canonicalRole);
        cmd.Parameters.AddWithValue("@legacyRole", legacyRole);

        var matches = new List<ReviewClaim>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            matches.Add(MapReviewClaim(reader));
        }

        if (matches.Count == 0)
        {
            return null;
        }

        // Completed or active claims across any workspace/role alias MUST take precedence
        // over expired or released rows before preferring canonical workspace spelling/role.
        return matches
            .OrderBy(c => string.Equals(c.Status, StatusCompleted, StringComparison.Ordinal)
                ? 0
                : IsActiveReviewClaim(c, now)
                    ? 1
                    : string.Equals(c.Status, StatusClaimed, StringComparison.Ordinal)
                        ? 2
                        : 3)
            .ThenBy(c => string.Equals(c.WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .First();
    }

    private static void DeleteNonCompletedSiblingReviewClaimsInTx(
        SqliteConnection connection,
        ReviewClaim existing,
        string normalizedCanonicalRole,
        string headSha)
    {
        var legacyRole = string.Equals(normalizedCanonicalRole, SwarmRoleCatalog.CanonicalCreativeVerificationClaimRole, StringComparison.Ordinal)
            ? SwarmRoleCatalog.LegacyCreativeVerificationClaimRole
            : normalizedCanonicalRole;

        using var dedupeCmd = connection.CreateCommand();
        dedupeCmd.CommandText = """
            DELETE FROM review_claims
            WHERE workspace_id = @workspaceId
              AND pr_number = @prNumber
              AND lower(head_sha) = @headSha
              AND role IN (@role, @legacyRole)
              AND id <> @id
              AND status <> 'completed'
            """;
        dedupeCmd.Parameters.AddWithValue(ParamWorkspaceId, existing.WorkspaceId);
        dedupeCmd.Parameters.AddWithValue(ParamPrNumber, existing.PrNumber);
        dedupeCmd.Parameters.AddWithValue(ParamHeadSha, headSha);
        dedupeCmd.Parameters.AddWithValue(ParamRole, normalizedCanonicalRole);
        dedupeCmd.Parameters.AddWithValue("@legacyRole", legacyRole);
        dedupeCmd.Parameters.AddWithValue(ParamId, existing.Id);
        dedupeCmd.ExecuteNonQuery();
    }

    private static ReviewClaim MapReviewClaim(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            PrNumber: reader.GetInt32(2),
            HeadSha: reader.GetString(3).ToLowerInvariant(),
            Role: SwarmRoleCatalog.NormalizeReviewClaimRole(reader.GetString(4)),
            Agent: reader.GetString(5),
            ClaimedAtUtc: ParseUtcOrMin(reader.GetString(6)),
            Status: GetStringOrDefault(reader, 7, StatusClaimed),
            ExpiresAtUtc: GetNullableUtc(reader, 8),
            CompletedAtUtc: GetNullableUtc(reader, 9),
            WorkspaceId: GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId),
            Verdict: reader.FieldCount > 10 && !reader.IsDBNull(10) ? reader.GetString(10) : null,
            ReviewerModel: reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetString(11) : null,
            RiskClass: reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null,
            SignOffVerified: reader.FieldCount > 13 && !reader.IsDBNull(13) && reader.GetInt64(13) != 0);
}
