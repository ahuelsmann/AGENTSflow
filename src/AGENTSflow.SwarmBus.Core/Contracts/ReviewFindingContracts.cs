namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Persisted cross-family review finding record stored in the SwarmBus JSONL review ledger.
/// </summary>
public sealed record ReviewFindingRecord(
    string Id,
    string Repo,
    int IssueNumber,
    string ModelFamily,
    string Role,
    string Severity,
    string Category,
    string Summary,
    string Status,
    int Round,
    DateTimeOffset TimestampUtc,
    string WorkspaceId = SwarmBusConstants.DefaultWorkspaceId);

/// <summary>
/// Request payload for <c>bus_review_finding</c> (<c>record</c>, <c>mark-fixed</c>, <c>list</c>).
/// </summary>
public sealed record ReviewFindingRequest(
    string Action = "record",
    string? Id = null,
    string? Repo = null,
    int? IssueNumber = null,
    string? ModelFamily = null,
    string? Role = null,
    string? Severity = null,
    string? Category = null,
    string? Summary = null,
    string? Status = null,
    int? Round = null,
    string? WorkspaceId = null);

/// <summary>
/// Result payload returned by <c>bus_review_finding</c>.
/// </summary>
public sealed record ReviewFindingResult(
    bool Ok,
    string Action,
    string WorkspaceId,
    ReviewFindingRecord? Finding = null,
    IReadOnlyList<ReviewFindingRecord>? Findings = null,
    string? Reason = null);
