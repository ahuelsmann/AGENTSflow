namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Immutable read-only projection of a FlowDeck thread row.
/// </summary>
public sealed record FlowDeckThreadSnapshot(
    string Id,
    string WorkspaceId,
    string Title,
    int? IssueNumber,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    long LastSeq);

/// <summary>
/// Immutable read-only projection of a FlowDeck turn row.
/// </summary>
public sealed record FlowDeckTurnSnapshot(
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

/// <summary>
/// Immutable read-only projection of a FlowDeck event row for live streaming and SignalR gap-fill.
/// </summary>
public sealed record FlowDeckEventSnapshot(
    long Id,
    string ThreadId,
    string TurnId,
    long Seq,
    string Kind,
    string PayloadJson,
    bool Truncated,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Immutable read-only projection of a FlowDeck human-gate approval card with deterministic expiry evaluation.
/// </summary>
public sealed record FlowDeckApprovalSnapshot(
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

/// <summary>
/// Read-only FlowDeck snapshot containing threads, recent turns, and pending/recent approval cards.
/// </summary>
public sealed record FlowDeckReadSnapshot(
    DateTimeOffset GeneratedAtUtc,
    string WorkspaceFilter,
    IReadOnlyList<FlowDeckThreadSnapshot> Threads,
    IReadOnlyList<FlowDeckTurnSnapshot> RecentTurns,
    IReadOnlyList<FlowDeckApprovalSnapshot> Approvals,
    SwarmBusSourceHealthSnapshot Source)
{
    public static FlowDeckReadSnapshot CreateUninitialized(DateTimeOffset now, string workspaceFilter = "*") =>
        new(
            GeneratedAtUtc: now,
            WorkspaceFilter: workspaceFilter,
            Threads: [],
            RecentTurns: [],
            Approvals: [],
            Source: new SwarmBusSourceHealthSnapshot("ok", now, "Swarm bus not initialized yet."));

    public static FlowDeckReadSnapshot CreateDegraded(DateTimeOffset now, string workspaceFilter, string notice) =>
        new(
            GeneratedAtUtc: now,
            WorkspaceFilter: workspaceFilter,
            Threads: [],
            RecentTurns: [],
            Approvals: [],
            Source: new SwarmBusSourceHealthSnapshot("degraded", now, notice));
}

/// <summary>
/// Read-only gap-fill result for <c>flowdeck_events</c> strictly after a known sequence number on a thread.
/// </summary>
public sealed record FlowDeckThreadEventsSnapshot(
    DateTimeOffset GeneratedAtUtc,
    string ThreadId,
    long AfterSeq,
    long LastSeq,
    bool HasMore,
    IReadOnlyList<FlowDeckEventSnapshot> Events,
    SwarmBusSourceHealthSnapshot Source)
{
    public static FlowDeckThreadEventsSnapshot CreateUninitialized(string threadId, long afterSeq, DateTimeOffset now) =>
        new(
            GeneratedAtUtc: now,
            ThreadId: threadId,
            AfterSeq: afterSeq,
            LastSeq: 0,
            HasMore: false,
            Events: [],
            Source: new SwarmBusSourceHealthSnapshot("ok", now, "Swarm bus not initialized yet."));

    public static FlowDeckThreadEventsSnapshot CreateDegraded(string threadId, long afterSeq, DateTimeOffset now, string notice) =>
        new(
            GeneratedAtUtc: now,
            ThreadId: threadId,
            AfterSeq: afterSeq,
            LastSeq: 0,
            HasMore: false,
            Events: [],
            Source: new SwarmBusSourceHealthSnapshot("degraded", now, notice));
}
