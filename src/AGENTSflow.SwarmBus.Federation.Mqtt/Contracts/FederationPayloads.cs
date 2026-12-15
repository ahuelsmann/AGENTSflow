namespace AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;

/// <summary>
/// Metadata-only workspace project state projection mirrored over MQTT <c>state</c>.
/// </summary>
public sealed record FederationProjectStateProjection(
    string WorkspaceId,
    string? ActiveGoal,
    string? CurrentSlice,
    string LifecyclePhase,
    int RoundNumber,
    string SolRoundStatus,
    string OpusRoundStatus,
    string GeminiRoundStatus,
    string? LastAuditSha,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedBy,
    string AuthorityNodeId);

/// <summary>
/// Single active path-lock lease in a Home-Authority retained snapshot.
/// </summary>
public sealed record FederationLockEntry(
    string Agent,
    string PathPattern,
    int? PrNumber,
    DateTimeOffset ClaimedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string WorkspaceId);

/// <summary>
/// Retained read-only lock mirror snapshot published solely by the workspace Home Authority.
/// </summary>
public sealed record FederationLockSnapshot(
    string WorkspaceId,
    string AuthorityNodeId,
    long LeaseEpoch,
    DateTimeOffset MirroredAtUtc,
    IReadOnlyList<FederationLockEntry> Locks);

/// <summary>
/// Single review-claim slot in a Home-Authority retained snapshot, including ADR-0006/0007 model provenance.
/// </summary>
public sealed record FederationReviewEntry(
    int PrNumber,
    string HeadSha,
    string Role,
    string Agent,
    string Status,
    DateTimeOffset ClaimedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string WorkspaceId,
    string? ModelFamily = null,
    string? CanonicalModelId = null);

/// <summary>
/// Retained read-only review-claim mirror snapshot published solely by the workspace Home Authority.
/// </summary>
public sealed record FederationReviewSnapshot(
    string WorkspaceId,
    string AuthorityNodeId,
    long LeaseEpoch,
    DateTimeOffset MirroredAtUtc,
    IReadOnlyList<FederationReviewEntry> Claims);

/// <summary>
/// Strictly metadata-only coordination event mirrored on MQTT <c>events</c> (ADR-0007 D2 Option A).
/// Never carries free-form prompt prose, raw message bodies, secrets, or source diffs.
/// </summary>
public sealed record FederationCoordinationEvent(
    string WorkspaceId,
    string EventType,
    string? Topic = null,
    string? Status = null,
    int? IssueNumber = null,
    int? PrNumber = null,
    string? HeadSha = null,
    string? Verdict = null,
    int? RoundNumber = null,
    string? Role = null,
    string? Recipient = null);

/// <summary>
/// Online/offline presence payload published on <c>presence/{nodeId}</c> and via MQTT 5 Last Will.
/// </summary>
public sealed record FederationPresencePayload(
    string NodeId,
    string SenderIdentity,
    string Status,
    DateTimeOffset TimestampUtc,
    bool IsHomeAuthority);

/// <summary>
/// Home-Authority RPC operations executed over <c>authority/req</c> and <c>authority/resp/{nodeId}</c>.
/// </summary>
public static class FederationAuthorityOperations
{
    public const string LockClaim = "lock.claim";
    public const string LockRelease = "lock.release";
    public const string ReviewClaim = "review.claim";
    public const string ReviewComplete = "review.complete";
    public const string ReviewRelease = "review.release";
}

/// <summary>
/// RPC request payload sent by remote nodes to the workspace Home Authority.
/// </summary>
public sealed record FederationAuthorityRequest(
    string Operation,
    string WorkspaceId,
    string Agent,
    IReadOnlyList<string>? Paths = null,
    int? PrNumber = null,
    int? TtlMinutes = null,
    string? HeadSha = null,
    string? Role = null,
    long? ExpectedLeaseEpoch = null,
    string? ModelFamily = null,
    string? CanonicalModelId = null);

/// <summary>
/// RPC response payload returned by the workspace Home Authority.
/// </summary>
public sealed record FederationAuthorityResponse(
    bool Ok,
    string Operation,
    string WorkspaceId,
    long LeaseEpoch,
    string AuthorityNodeId,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    IReadOnlyList<string>? ClaimedPaths = null,
    IReadOnlyList<FederationLockConflictEntry>? Conflicts = null,
    int? RemovedCount = null,
    bool? ReviewClaimed = null,
    bool? ReviewReleased = null,
    string? ReviewStatus = null,
    string? ReviewHolder = null,
    string? ReviewReason = null);

/// <summary>
/// Lock conflict detail returned from Home-Authority claim arbitration.
/// </summary>
public sealed record FederationLockConflictEntry(
    string RequestedPath,
    string ConflictingAgent,
    string ConflictingPath,
    int? ConflictingPr,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Explicit untrusted wrapper written into local <c>SwarmBusStore</c> when ingesting foreign events.
/// </summary>
public sealed record FederationUntrustedInboundBody(
    string Origin,
    bool Authoritative,
    bool UntrustedAdvisory,
    string TeamId,
    string WorkspaceId,
    string SenderNodeId,
    string SenderIdentity,
    string MessageId,
    DateTimeOffset IssuedAtUtc,
    string? ModelFamily,
    string? CanonicalModelId,
    FederationCoordinationEvent Event);
