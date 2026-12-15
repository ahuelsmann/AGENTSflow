namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Shared constants and canonical ProjectV2 status names for automated Kanban board synchronization (#92).
/// </summary>
public static class KanbanSyncConstants
{
    public const string StatusInbox = "Inbox";
    public const string StatusPlanned = "Planned";
    public const string StatusReady = "Ready";
    public const string StatusInProgress = "In progress";
    public const string StatusInReview = "In review";
    public const string StatusDone = "Done";

    public const int DefaultWipWarningThreshold = 3;
    public const string MetaKeyLastKanbanSync = "routine_last_kanban_sync";

    public const string WarningCodeWipLimitExceeded = "WIP_LIMIT_EXCEEDED";
    public const string WarningCodeBoardUnavailable = "BOARD_UNAVAILABLE";
    public const string WarningCodeWorkspaceError = "WORKSPACE_SYNC_ERROR";
}

/// <summary>
/// Workspace-to-GitHub-ProjectV2 mapping read from <c>swarm.config.json</c> or host options.
/// </summary>
public sealed record KanbanWorkspaceConfig(
    string WorkspaceId,
    string DisplayName,
    string RepoPath,
    string GitHubRepository,
    string GitHubProjectOwner,
    int GitHubProjectNumber,
    int CodeWipLimit = KanbanSyncConstants.DefaultWipWarningThreshold);

/// <summary>
/// GitHub Projects v2 field and single-select option IDs discovered via GraphQL.
/// </summary>
public sealed record KanbanBoardFieldSchema(
    string ProjectId,
    string StatusFieldId,
    IReadOnlyDictionary<string, string> StatusOptionIdsByName,
    string? WriterFieldId = null,
    string? LockedAreasFieldId = null,
    string? ReviewFieldId = null,
    bool ReviewIsSingleSelect = false,
    IReadOnlyDictionary<string, string>? ReviewOptionIdsByName = null);

/// <summary>
/// Current state of an issue item on a GitHub Projects v2 board.
/// </summary>
public sealed record KanbanBoardItemState(
    string ItemId,
    int IssueNumber,
    string? ContentNodeId,
    string Title,
    string GitHubState,
    string? KanbanStatus,
    string? Writer = null,
    string? LockedAreas = null,
    string? Review = null,
    DateTimeOffset? UpdatedAtUtc = null,
    string? RepositoryNameWithOwner = null);

/// <summary>
/// Snapshot of a GitHub Projects v2 board's schema and active/non-done items.
/// </summary>
public sealed record KanbanBoardSnapshot(
    KanbanBoardFieldSchema Schema,
    IReadOnlyList<KanbanBoardItemState> Items);

/// <summary>
/// GitHub repository issue metadata used when adding missing issues or checking closed/Done status.
/// </summary>
public sealed record KanbanGitHubIssueInfo(
    int Number,
    string NodeId,
    string Title,
    string State,
    KanbanBoardItemState? ExistingBoardItem = null);

/// <summary>
/// Aggregated SwarmBus and Git lifecycle signals for a single GitHub issue within a workspace.
/// </summary>
public sealed record SwarmBusIssueSignal(
    int IssueNumber,
    bool HasActiveLock,
    string? ActiveWriter,
    IReadOnlyList<string> LockedAreas,
    bool HasActiveReviewClaim,
    string? ActiveReviewInfo,
    bool IsDelivered,
    bool LocksReleasedWithoutDelivery,
    bool IsIssueClosedOnGitHub = false,
    string? GitHubIssueNodeId = null,
    DateTimeOffset? DeliveredAtUtc = null,
    string? DeliveryWriter = null,
    DateTimeOffset? ActiveStartedAtUtc = null);

/// <summary>
/// Deterministic planned mutation (or no-op) for a single board item.
/// </summary>
public sealed record KanbanPlannedChange(
    string WorkspaceId,
    int IssueNumber,
    bool NeedsAddToBoard,
    string? ItemId,
    string? IssueNodeId,
    string? PreviousStatus,
    string? TargetStatus,
    string? PreviousWriter,
    string? TargetWriter,
    string? PreviousLockedAreas,
    string? TargetLockedAreas,
    string? PreviousReview,
    string? TargetReview,
    string Reason,
    bool HasMutation,
    bool StatusChanged = false,
    bool WriterChanged = false,
    bool LockedAreasChanged = false,
    bool ReviewChanged = false,
    bool ProtectedMaintainerOverride = false);

/// <summary>
/// Structured sync warning such as WIP &gt; 3 per repository or board access issues.
/// </summary>
public sealed record KanbanSyncWarning(
    string WorkspaceId,
    string GitHubRepository,
    string Code,
    string Message,
    int? InProgressCount = null,
    int? WipThreshold = null);

/// <summary>
/// Output of <see cref="KanbanSyncRuleEngine.PlanWorkspaceSync"/>.
/// </summary>
public sealed record KanbanSyncPlan(
    IReadOnlyList<KanbanPlannedChange> Changes,
    IReadOnlyList<KanbanSyncWarning> Warnings,
    int InProgressCountAfterPlan,
    int SkippedMaintainerOverrideCount);

/// <summary>
/// Execution result for a single workspace during a Kanban sync pass.
/// </summary>
public sealed record KanbanWorkspaceSyncResult(
    string WorkspaceId,
    string DisplayName,
    string GitHubRepository,
    int GitHubProjectNumber,
    bool Ok,
    int EvaluatedIssues,
    int AddedToBoardCount,
    int UpdatedCount,
    int SkippedMaintainerOverrideCount,
    int InProgressCount,
    IReadOnlyList<KanbanPlannedChange> AppliedChanges,
    IReadOnlyList<KanbanSyncWarning> Warnings,
    string? Error = null);

/// <summary>
/// Full report returned by <see cref="KanbanAutoSyncRunner.RunAsync"/> and the <c>kanban-sync</c> CLI command.
/// </summary>
public sealed record KanbanSyncRunReport(
    DateTimeOffset ExecutedAtUtc,
    bool DryRun,
    bool Ok,
    int TotalUpdatedCount,
    int TotalAddedCount,
    int WarningCount,
    IReadOnlyList<KanbanSyncWarning> Warnings,
    IReadOnlyList<KanbanWorkspaceSyncResult> Workspaces,
    string? Error = null);

/// <summary>
/// Compact per-workspace status persisted for Dashboard visibility.
/// </summary>
public sealed record KanbanWorkspaceSyncStatus(
    string WorkspaceId,
    string DisplayName,
    string GitHubRepository,
    bool Ok,
    int UpdatedCount,
    int InProgressCount,
    string? Error = null);

public sealed record KanbanSyncAppliedChangeSummary(
    string WorkspaceId,
    int IssueNumber,
    string? PreviousStatus,
    string? TargetStatus,
    string Reason);

/// <summary>
/// Lightweight persisted last-sync summary stored in SwarmBus <c>meta</c> and read by the Dashboard.
/// </summary>
public sealed record KanbanSyncLastSummary(
    DateTimeOffset LastSyncAtUtc,
    bool Ok,
    bool DryRun,
    int UpdatedCount,
    int AddedCount,
    int WarningCount,
    IReadOnlyList<KanbanSyncWarning> Warnings,
    IReadOnlyList<KanbanWorkspaceSyncStatus> Workspaces,
    IReadOnlyList<KanbanSyncAppliedChangeSummary>? RecentChanges = null);
