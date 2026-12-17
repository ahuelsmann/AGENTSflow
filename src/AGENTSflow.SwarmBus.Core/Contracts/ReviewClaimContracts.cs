namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Single-holder review lease for a <c>(workspace_id, pr_number, head_sha, role)</c> tuple.
/// </summary>
public sealed record ReviewClaim(
    long Id,
    int PrNumber,
    string HeadSha,
    string Role,
    string Agent,
    DateTimeOffset ClaimedAtUtc,
    string Status,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? CompletedAtUtc = null,
    string WorkspaceId = SwarmBusConstants.DefaultWorkspaceId,
    string? Verdict = null,
    string? ReviewerModel = null,
    string? RiskClass = null,
    bool SignOffVerified = false);

/// <summary>
/// Request payload for review claim lifecycle actions (<c>claim</c>, <c>complete</c>, <c>release</c>, <c>list</c>).
/// Supplying <paramref name="Verdict"/> (e.g. <c>pass</c>) with <paramref name="WriterFamilies"/> and
/// <paramref name="ReviewerModel"/> on <c>complete</c> enforces Hard Invariants #1 and #2 before recording a verified sign-off.
/// </summary>
public sealed record ReviewClaimRequest(
    string Action = "claim",
    string? Agent = null,
    int? PrNumber = null,
    string? HeadSha = null,
    string? Role = null,
    int? TtlMinutes = null,
    string? WorkspaceId = null,
    IReadOnlyList<string>? WriterFamilies = null,
    string? ReviewerFamily = null,
    string? ReviewerModel = null,
    string? RiskClass = null,
    string? Verdict = null);

/// <summary>
/// Result of a <c>ReviewClaim</c> operation.
/// </summary>
public sealed record ReviewClaimResult(
    bool Ok,
    string Action,
    string WorkspaceId,
    bool? Claimed = null,
    bool? Reclaimed = null,
    bool? Released = null,
    string? Reason = null,
    bool? AlreadyClaimedBySelf = null,
    string? Holder = null,
    string? PreviousHolder = null,
    string? PreviousStatus = null,
    int? PrNumber = null,
    string? HeadSha = null,
    string? Role = null,
    string? Status = null,
    ReviewClaim? Claim = null,
    IReadOnlyList<ReviewClaim>? Claims = null,
    bool? SignOffVerified = null);
