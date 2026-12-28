using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Health status and optional degradation notice for a Swarm Bus read-model snapshot.
/// </summary>
public sealed record SwarmBusSourceHealthSnapshot(
    string Status,
    DateTimeOffset UpdatedAtUtc,
    string? Notice = null);

/// <summary>
/// Immutable read-only projection of a Swarm Bus message row.
/// </summary>
public sealed record SwarmBusMessageSnapshot(
    long Id,
    DateTimeOffset CreatedAtUtc,
    string Sender,
    string Recipient,
    string Topic,
    string Body,
    int? PrNumber,
    int? IssueNumber,
    string Priority,
    long? ReplyToId,
    string Status,
    string? AckedBy,
    string? WorkspaceId = null,
    DateTimeOffset? AckedAtUtc = null);

/// <summary>
/// Immutable read-only projection of an active (non-expired) Swarm Bus path lock lease.
/// </summary>
public sealed record SwarmBusLockSnapshot(
    long Id,
    string Agent,
    string PathPattern,
    int? PrNumber,
    DateTimeOffset ClaimedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? WorkspaceId = null);

/// <summary>
/// Immutable read-only projection of an agent session row with deterministic effective-state staleness evaluation.
/// </summary>
public sealed record SwarmBusSessionSnapshot(
    string WorkspaceId,
    string Agent,
    string? SessionId,
    string? Tool,
    string? Model,
    string State,
    string EffectiveState,
    string? Activity,
    int? IssueNumber,
    string? Branch,
    DateTimeOffset RegisteredAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ActivityExpiresUtc);

/// <summary>
/// Immutable read-only projection of a workspace's Tri-Family round lifecycle state.
/// </summary>
public sealed record SwarmBusRoundSnapshot(
    string LifecyclePhase,
    int RoundNumber,
    string SolStatus,
    string OpusStatus,
    string GeminiStatus);

/// <summary>
/// Immutable read-only projection of a decomposed workspace sub-task.
/// </summary>
public sealed record SwarmBusSubTaskSnapshot(
    long Id,
    string WorkspaceId,
    int? IssueNumber,
    string Title,
    string ExecutionMode,
    string Status,
    string AssignedFamily,
    string? AssignedModel,
    string? Role,
    string? OwnerAgent,
    string RiskClass,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Immutable read-only projection of shared workspace project memory, lead baton state, and attached sub-tasks.
/// </summary>
public sealed record SwarmBusProjectSnapshot(
    string WorkspaceId,
    string? ActiveGoal,
    string? CurrentSlice,
    string? LeadAgent,
    DateTimeOffset? LeadLeaseExpiresUtc,
    bool IsLeadActive,
    IReadOnlyList<string> Decisions,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedBy,
    SwarmBusRoundSnapshot RoundState,
    IReadOnlyList<SwarmBusSubTaskSnapshot> SubTasks,
    string? LastAuditSha = null,
    DateTimeOffset? LastAuditAtUtc = null);

/// <summary>
/// Immutable read-only projection of a queued workspace idea.
/// </summary>
public sealed record SwarmBusIdeaSnapshot(
    long Id,
    string WorkspaceId,
    string Title,
    string? Details,
    int Priority,
    string Status,
    int? IssueNumber,
    string CreatedBy,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Complete immutable read-only snapshot of the Swarm Bus database state at <see cref="GeneratedAtUtc"/>.
/// </summary>
public sealed record SwarmBusReadSnapshot(
    DateTimeOffset GeneratedAtUtc,
    int UnreadCount,
    int ActiveLockCount,
    IReadOnlyList<SwarmBusMessageSnapshot> RecentMessages,
    IReadOnlyList<SwarmBusLockSnapshot> ActiveLocks,
    SwarmBusSourceHealthSnapshot Source,
    IReadOnlyList<SwarmBusSessionSnapshot> Sessions,
    IReadOnlyList<SwarmBusProjectSnapshot> Projects,
    IReadOnlyList<SwarmBusIdeaSnapshot> QueuedIdeas,
    IReadOnlyList<SwarmBusSubTaskSnapshot> SubTasks,
    IReadOnlyDictionary<string, int>? UnreadCountByWorkspace = null,
    CodexWakeHealthSummary? CodexWakeHealth = null)
{
    public static SwarmBusReadSnapshot CreateUninitialized(DateTimeOffset now) =>
        new(
            GeneratedAtUtc: now,
            UnreadCount: 0,
            ActiveLockCount: 0,
            RecentMessages: [],
            ActiveLocks: [],
            Source: new SwarmBusSourceHealthSnapshot("ok", now, "Swarm bus not initialized yet."),
            Sessions: [],
            Projects: [],
            QueuedIdeas: [],
            SubTasks: [],
            CodexWakeHealth: CodexWakeHealthSummary.CreateUnknown());

    public static SwarmBusReadSnapshot CreateDegraded(DateTimeOffset now, string notice) =>
        new(
            GeneratedAtUtc: now,
            UnreadCount: 0,
            ActiveLockCount: 0,
            RecentMessages: [],
            ActiveLocks: [],
            Source: new SwarmBusSourceHealthSnapshot("degraded", now, notice),
            Sessions: [],
            Projects: [],
            QueuedIdeas: [],
            SubTasks: [],
            CodexWakeHealth: CodexWakeHealthSummary.CreateUnknown());
}
