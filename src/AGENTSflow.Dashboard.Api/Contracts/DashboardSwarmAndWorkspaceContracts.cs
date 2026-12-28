using AGENTSflow.Scheduler.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Contracts;

/// <summary>
/// Live correlated subagent metadata surfaced on monitor cards and Kanban issue cards.
/// </summary>
public sealed record ActiveSubAgentInfo(
    string ConversationId,
    string ShortId,
    string Model,
    string Profile,
    string Role,
    string Status,
    string? WorkspaceId = null,
    int? IssueNumber = null,
    string EvidenceSource = "Antigravity");

public sealed record SwarmBusMessageInfo(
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

public sealed record SwarmBusLockInfo(
    long Id,
    string Agent,
    string PathPattern,
    int? PrNumber,
    DateTimeOffset ClaimedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? WorkspaceId = null);

public sealed record SwarmBusSessionInfo(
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
    DateTimeOffset? ActivityExpiresUtc,
    bool HasSessionId = false);

public sealed record SwarmBusProjectStateInfo(
    string WorkspaceId,
    string? ActiveGoal,
    string? CurrentSlice,
    string? LeadAgent,
    DateTimeOffset? LeadLeaseExpiresUtc,
    bool IsLeadActive,
    IReadOnlyList<string> Decisions,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedBy,
    TriFamilyRoundInfo? RoundState = null,
    string? LastAuditSha = null,
    DateTimeOffset? LastAuditAtUtc = null);

/// <summary>
/// Iterative Tri-Family lifecycle round: phase (plan/implement/review/auditing/done), round number and
/// per-family (Sol/Opus/Gemini) round status (pending/active/pass/findings).
/// </summary>
public sealed record TriFamilyRoundInfo(
    string LifecyclePhase,
    int RoundNumber,
    string SolStatus,
    string OpusStatus,
    string GeminiStatus);

public sealed record SwarmBusIdeaInfo(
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

public sealed record ProjectSubTaskInfo(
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

public sealed record TriFamilyCoverageInfo(
    bool OpenAi,
    bool Claude,
    bool Gemini,
    string RiskClass);

/// <summary>
/// Workspace-scoped read-only Codex wake reachability status for Dashboard display.
/// Strictly redacted: never exposes raw thread IDs, credentials, or message bodies.
/// </summary>
public sealed record CodexWakeWorkspaceHealthInfo(
    string WorkspaceId,
    string Status,
    string Reason,
    string RouteSource,
    bool HasStandingCodexSession,
    bool HasResolvableRoute,
    bool RouteExpired,
    DateTimeOffset? SessionUpdatedAtUtc = null,
    DateTimeOffset? LastWakeAttemptAtUtc = null,
    bool? LastWakeOk = null,
    string? LastDispatchFailureCode = null,
    string? Guidance = null);

/// <summary>
/// Aggregated Codex wake reachability summary for Dashboard display.
/// </summary>
public sealed record CodexWakeHealthInfo(
    string Status,
    string Reason,
    int UnhealthyWorkspaceCount,
    IReadOnlyList<CodexWakeWorkspaceHealthInfo> Workspaces);

public sealed record SwarmBusResponse(
    DateTimeOffset GeneratedAtUtc,
    int UnreadCount,
    int ActiveLockCount,
    IReadOnlyList<SwarmBusMessageInfo> RecentMessages,
    IReadOnlyList<SwarmBusLockInfo> ActiveLocks,
    SourceHealth Source,
    IReadOnlyList<SwarmBusSessionInfo>? Sessions = null,
    IReadOnlyList<SwarmBusProjectStateInfo>? Projects = null,
    IReadOnlyList<SwarmBusIdeaInfo>? QueuedIdeas = null,
    IReadOnlyList<ProjectSubTaskInfo>? SubTasks = null,
    IReadOnlyDictionary<string, int>? UnreadCountByWorkspace = null,
    IReadOnlyList<StuckHandoffAlert>? StuckHandoffs = null,
    CodexWakeHealthInfo? CodexWakeHealth = null);

public sealed record VirtualMasterSeatInfo(
    string SeatId,
    string Tool,
    string Profile,
    string DisplayName,
    string Model,
    string EffectiveState,
    bool IsLead,
    string? Activity,
    int? IssueNumber,
    string? Branch,
    int ActiveLockCount,
    DateTimeOffset? LastUpdatedUtc);

public sealed record WorkspaceProjectPodInfo(
    string WorkspaceId,
    string DisplayName,
    string GitHubRepository,
    bool RepoAvailable,
    string? HeadShort,
    string? HeadSubject,
    DateTimeOffset? HeadCommittedAtUtc,
    string? ActiveGoal,
    string? CurrentSlice,
    string? LeadAgent,
    bool IsLeadActive,
    IReadOnlyList<string> Decisions,
    IReadOnlyList<VirtualMasterSeatInfo> Seats,
    IReadOnlyList<WorktreeInfo> ActiveWorktrees,
    int ActiveLockCount,
    int QueuedIdeaCount,
    IReadOnlyList<SwarmBusIdeaInfo> QueuedIdeas,
    int Commits24hCount = 0,
    string? StatusNotice = null,
    IReadOnlyList<ProjectSubTaskInfo>? ActiveSubTasks = null,
    TriFamilyCoverageInfo? FamilyCoverage = null,
    TriFamilyRoundInfo? RoundState = null,
    string? LastAuditSha = null,
    DateTimeOffset? LastAuditAtUtc = null,
    int? CommitsSinceLastAudit = null,
    bool AuditDue = false,
    IReadOnlyList<KanbanDriftFinding>? KanbanDrift = null,
    int KanbanDriftCount = 0);

public sealed record ShippedCommitInfo(
    string WorkspaceId,
    string ProjectName,
    string GitHubRepository,
    string CommitSha,
    string ShortSha,
    string Subject,
    DateTimeOffset CommittedAtUtc,
    string CommitUrl);

public sealed record MultiWorkspaceSummary(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<WorkspaceProjectPodInfo> Projects,
    IReadOnlyList<ShippedCommitInfo> RecentShipped24h,
    int TotalCommits24h,
    int ActiveWorkspaces24h,
    IReadOnlyList<SwarmBusMessageInfo> CrossProjectMessages,
    SourceHealth Source);

public sealed record KanbanSyncWarningInfo(
    string WorkspaceId,
    string GitHubRepository,
    string Code,
    string Message,
    int? InProgressCount = null,
    int? WipThreshold = null);

public sealed record KanbanWorkspaceSyncStatusInfo(
    string WorkspaceId,
    string DisplayName,
    string GitHubRepository,
    bool Ok,
    int UpdatedCount,
    int InProgressCount,
    string? Error = null);

public sealed record KanbanSyncStatusInfo(
    DateTimeOffset LastSyncAtUtc,
    bool Ok,
    bool DryRun,
    int UpdatedCount,
    int AddedCount,
    int WarningCount,
    IReadOnlyList<KanbanSyncWarningInfo> Warnings,
    IReadOnlyList<KanbanWorkspaceSyncStatusInfo> Workspaces);

public sealed record BuildFreshnessInfo(
    string Status,
    string? BuildCommitShort = null,
    string? MainCommitShort = null,
    int? CommitsBehind = null,
    DateTimeOffset? CheckedAtUtc = null,
    DateTimeOffset? MainFetchedAtUtc = null);

public sealed record DashboardSnapshot(
    DateTimeOffset GeneratedAtUtc,
    bool ReadOnly,
    string BindAddress,
    string OverallStatus,
    int WarningCount,
    MonitorsResponse Monitors,
    GovernanceResponse Governance,
    PipelineResponse Pipeline,
    HygieneResponse Hygiene,
    string? ChangelogVersion = null,
    SwarmBusResponse? SwarmBus = null,
    MultiWorkspaceSummary? MultiWorkspace = null,
    string SelectedWorkspaceId = "mobaflow",
    IReadOnlyList<WorkspaceOptionInfo>? AvailableWorkspaces = null,
    KanbanSyncStatusInfo? KanbanSync = null,
    BuildFreshnessInfo? BuildFreshness = null,
    IReadOnlyList<TeamPersonaConfig>? TeamPersonas = null,
    IReadOnlyList<OnDemandSpecialistStatus>? OnDemandSpecialists = null,
    IReadOnlyList<string>? PausedWorkspaces = null)
{
    public IReadOnlyList<TeamPersonaConfig> TeamPersonas { get; init; } = TeamPersonas ?? [];
    public IReadOnlyList<OnDemandSpecialistStatus> OnDemandSpecialists { get; init; } = OnDemandSpecialists ?? [];
    public IReadOnlyList<string> PausedWorkspaces { get; init; } = PausedWorkspaces ?? [];
}
