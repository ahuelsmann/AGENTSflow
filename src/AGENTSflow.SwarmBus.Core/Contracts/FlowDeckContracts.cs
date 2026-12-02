namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Canonical constants and allowed state sets for FlowDeck threads, turns, events, approvals, and command audits.
/// </summary>
public static class FlowDeckConstants
{
    public const int MaxEventPayloadUtf8Bytes = 64 * 1024;
    public const int DefaultApprovalTtlMinutes = 120;
    public const int MinApprovalTtlMinutes = 1;
    public const int MaxApprovalTtlMinutes = 10_080;
    public const int DefaultEventRetentionDays = 14;
    public const string ApprovalResolvedTopic = "flowdeck-approval-resolved";

    public static readonly IReadOnlySet<string> ValidThreadStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "open",
        "archived",
    };

    public static readonly IReadOnlySet<string> ValidTurnRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "human",
        "orchestrator",
        "agent",
        "system",
    };

    public static readonly IReadOnlySet<string> ValidTurnStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "queued",
        "running",
        "completed",
        "failed",
        "cancelled",
    };

    public static readonly IReadOnlySet<string> ValidTerminalTurnStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "completed",
        "failed",
        "cancelled",
    };

    public static readonly IReadOnlySet<string> ValidEventKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "text_delta",
        "tool_call",
        "tool_result",
        "diff",
        "status",
        "error",
    };

    public static readonly IReadOnlySet<string> ValidApprovalKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "plan_approval",
        "escalation",
        "permission_request",
        "round_breaker",
    };

    public static readonly IReadOnlySet<string> ValidApprovalStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "pending",
        "approved",
        "rejected",
        "expired",
        "superseded",
    };

    public static readonly IReadOnlySet<string> ValidApprovalResolutionDecisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "approved",
        "rejected",
    };
}

/// <summary>
/// Outcome of an optimistic-concurrency FlowDeck approval resolution attempt.
/// </summary>
public enum FlowDeckApprovalResolutionOutcome
{
    Resolved = 0,
    NotFound = 1,
    Expired = 2,
    SubjectMismatch = 3,
    VersionConflict = 4,
}

public sealed record FlowDeckThreadRecord(
    string Id,
    string WorkspaceId,
    string Title,
    int? IssueNumber,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    long LastSeq);

public sealed record FlowDeckThreadEnsureRequest(
    string Title,
    string? WorkspaceId = null,
    string? ThreadId = null,
    int? IssueNumber = null,
    string? Status = null);

public sealed record FlowDeckThreadMutationResult(
    bool Ok,
    bool Created,
    FlowDeckThreadRecord Thread);

public sealed record FlowDeckTurnRecord(
    string Id,
    string ThreadId,
    string WorkspaceId,
    long Seq,
    string Role,
    string AgentId,
    string? Family,
    string? Model,
    string? Adapter,
    string Status,
    string? CommandId,
    string? WorktreeSlug,
    int? ExitCode,
    string SummaryMd,
    long? BusMessageId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record FlowDeckTurnStartRequest(
    string ThreadId,
    string AgentId,
    string Role = "agent",
    string? WorkspaceId = null,
    string? TurnId = null,
    string? CommandId = null,
    string? Family = null,
    string? Model = null,
    string? Adapter = null,
    string Status = "running",
    string? WorktreeSlug = null,
    string? SummaryMd = null,
    long? BusMessageId = null,
    string? ThreadTitle = null,
    string? Origin = null,
    string? PayloadHash = null);

public sealed record FlowDeckTurnCompleteRequest(
    string TurnId,
    string Status = "completed",
    int? ExitCode = null,
    string? SummaryMd = null,
    long? BusMessageId = null,
    string? WorktreeSlug = null);

public sealed record FlowDeckTurnMutationResult(
    bool Ok,
    bool Deduplicated,
    FlowDeckTurnRecord? Turn,
    string? Reason = null);

public sealed record FlowDeckEventRecord(
    long Id,
    string ThreadId,
    string TurnId,
    long Seq,
    string Kind,
    string PayloadJson,
    bool Truncated,
    DateTimeOffset CreatedAtUtc);

public sealed record FlowDeckEventAppendRequest(
    string ThreadId,
    string TurnId,
    string Kind,
    string? PayloadJson = null);

public sealed record FlowDeckEventAppendResult(
    bool Ok,
    FlowDeckEventRecord Event);

public sealed record FlowDeckPruneResult(
    bool Ok,
    int DeletedEvents,
    DateTimeOffset CutoffUtc);

public sealed record FlowDeckApprovalRecord(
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
    string Status,
    string EffectiveStatus,
    string? ResolvedBy,
    DateTimeOffset? ResolvedAtUtc,
    string? ResolutionNote,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    int Version);

public sealed record FlowDeckApprovalCreateRequest(
    string Kind,
    string RequestedBy,
    string Title,
    string SubjectRef,
    string SummaryMd,
    string? WorkspaceId = null,
    string? ThreadId = null,
    string? TurnId = null,
    string? ApprovalId = null,
    string? PayloadJson = null,
    int? TtlMinutes = null,
    TimeSpan? TimeToLive = null);

public sealed record FlowDeckApprovalRequestResult(
    bool Ok,
    FlowDeckApprovalRecord Approval,
    IReadOnlyList<string> SupersededApprovalIds);

public sealed record FlowDeckApprovalResolveRequest(
    string ApprovalId,
    int ExpectedVersion,
    string ExpectedSubjectRef,
    string NewStatus,
    string ResolvedBy,
    string? Note,
    string CommandId,
    string Origin,
    string PayloadHash);

public sealed record FlowDeckApprovalResolutionResult(
    bool Ok,
    FlowDeckApprovalResolutionOutcome Outcome,
    FlowDeckApprovalRecord? Approval,
    bool Deduplicated = false,
    long? NotificationMessageId = null);

public sealed record FlowDeckApprovalListResult(
    bool Ok,
    string WorkspaceId,
    IReadOnlyList<FlowDeckApprovalRecord> Approvals);

public sealed record FlowDeckCommandRecord(
    string CommandId,
    string CommandKind,
    string WorkspaceId,
    string Actor,
    string Origin,
    string PayloadHash,
    string ResultStatus,
    DateTimeOffset CreatedAtUtc);
