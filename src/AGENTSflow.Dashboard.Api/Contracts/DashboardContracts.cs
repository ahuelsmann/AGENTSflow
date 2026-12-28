namespace AGENTSflow.Dashboard.Api.Contracts;

/// <summary>
/// Uniform per-source health metadata enabling card-isolated graceful degradation.
/// </summary>
public sealed record SourceHealth(
    string Status,
    DateTimeOffset UpdatedAtUtc,
    string? Notice = null,
    bool FromCache = false);

public sealed record HealthResponse(
    string Status,
    string DotNetVersion,
    bool ReadOnly,
    string BindAddress,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyDictionary<string, SourceHealth> Sources);

public sealed record MonitorInfo(
    string Id,
    string DisplayName,
    string Role,
    string Profile,
    string Tool,
    string State,
    string? Model,
    DateTimeOffset? LastActivityUtc,
    string? RateLimitResetLabel,
    int ActiveSessionCount,
    string? AutomationStatus,
    SourceHealth Source,
    int ActiveSubAgentCount = 0,
    IReadOnlyDictionary<string, int>? ActiveSubAgentsByModel = null,
    IReadOnlyList<ActiveSubAgentInfo>? ActiveSubAgents = null,
    int RecentSubAgentCount = 0);

public sealed record SubAgentModelCount(
    string Model,
    string Profile,
    int Count);

public sealed record ActiveAgentsSummary(
    int StandingMonitorsTotal,
    int StandingMonitorsOnline,
    int StandingMonitorsBusy,
    int ActiveSubAgentsTotal,
    int TotalActiveAgents,
    IReadOnlyList<SubAgentModelCount>? SubAgentsByModel = null,
    int RecentSubAgentsTotal = 0);

public sealed record MonitorsResponse(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<MonitorInfo> Monitors,
    SourceHealth Source,
    ActiveAgentsSummary? Summary = null);

public sealed record CapabilityProfileInfo(
    string Profile,
    string Name,
    string Models,
    string Strengths);

public sealed record RoleDefinitionInfo(
    string Role,
    string Profiles,
    string Responsibility,
    string? Tier = null,
    IReadOnlyList<string>? EligibleModels = null);

public sealed record RiskClassInfo(string Code, string Name, string Areas, string RequiredDiversity);

public sealed record AgentSyncItem(
    string Tool,
    string Kind,
    string Name,
    string FileName,
    string? Description,
    string? ProfileHint,
    string SyncStatus,
    string? RepoHash,
    string? LocalHash,
    string? DriftSummary,
    string? Tier = null,
    IReadOnlyList<string>? EligibleModels = null);

public sealed record SkillInfo(string Name, string Description, string SourceRepo, string RelativePath);

public sealed record GovernanceResponse(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<CapabilityProfileInfo> Profiles,
    IReadOnlyList<RoleDefinitionInfo> Roles,
    IReadOnlyList<RiskClassInfo> RiskClasses,
    IReadOnlyList<AgentSyncItem> Agents,
    IReadOnlyList<SkillInfo> Skills,
    int SyncedCount,
    int DriftCount,
    int MissingCount,
    SourceHealth Source);

public sealed record DiffLineInfo(
    string Kind,
    int? TargetLineNumber,
    int? ActualLineNumber,
    string Text);

public sealed record RuleDiffResponse(
    string Tool,
    string Kind,
    string FileName,
    string SyncStatus,
    string? TargetHash,
    string? ActualHash,
    int AddedLines,
    int RemovedLines,
    bool Truncated,
    IReadOnlyList<DiffLineInfo> Lines);

public sealed record ConfigDocItem(
    string Scope,
    string RelativePath,
    string FileName,
    string Group,
    string Repository,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);

public sealed record ConfigDocsCatalogResponse(
    DateTimeOffset GeneratedAtUtc,
    string Scope,
    string Repository,
    IReadOnlyList<ConfigDocItem> Files,
    SourceHealth Source,
    IReadOnlyList<string>? AvailableScopes = null);

public sealed record ConfigDocContentResponse(
    string Scope,
    string RelativePath,
    string FileName,
    string Group,
    string Repository,
    long SizeBytes,
    int LineCount,
    DateTimeOffset LastModifiedUtc,
    bool Truncated,
    string Content);

public sealed record TaskParticipantInfo(
    string Agent,
    string Tool,
    string Role,
    string Profile,
    string Model,
    string Status,
    string EvidenceSource);

public sealed record LinkedIssueInfo(
    int Number,
    string? Title,
    string Url,
    string? State);

public sealed record LinkedPullRequestRef(
    int Number,
    string Title,
    string Url,
    string StateLabel,
    bool IsMerged);

public sealed record ActiveIssueInfo(
    int Number,
    string ItemKind,
    string Title,
    string Url,
    string GitHubState,
    string KanbanStatus,
    string? Priority,
    string? Area,
    string? IssueType,
    string? RiskClass,
    string? Writer,
    IReadOnlyList<string> LockedAreas,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<LinkedPullRequestRef> LinkedPullRequests,
    IReadOnlyList<LinkedIssueInfo> LinkedIssues,
    IReadOnlyList<TaskParticipantInfo> Participants,
    string? BoardDriftReason,
    string? WorkspaceId = null,
    string? ProjectDisplayName = null,
    IReadOnlyList<ActiveSubAgentInfo>? ActiveSubAgents = null,
    IssueReviewFindingsSummary? ReviewFindings = null);

public sealed record PullRequestInfo(
    int Number,
    string Title,
    string Url,
    string Branch,
    string State,
    string StateLabel,
    bool IsDraft,
    bool AutoMergeEnabled,
    string MergeState,
    string CiStatus,
    string SonarStatus,
    string RiskClass,
    IReadOnlyList<string> LockedAreas,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? MergedAtUtc,
    string? ProjectStatus,
    IReadOnlyList<TaskParticipantInfo> Participants,
    IReadOnlyList<LinkedIssueInfo> LinkedIssues,
    IReadOnlyList<string> MergeBlockReasons,
    string? WorkspaceId = null,
    string? ProjectDisplayName = null);

public sealed record WorkflowRunInfo(
    long DatabaseId,
    string Repository,
    string WorkflowName,
    string DisplayTitle,
    string HeadBranch,
    string Status,
    string? Conclusion,
    string Url,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? WorkspaceId = null,
    string? ProjectDisplayName = null,
    long? WorkflowId = null);

public sealed record WorkspaceBoardLink(
    string WorkspaceId,
    string DisplayName,
    string Url,
    bool Available);

public sealed record WorkspaceOptionInfo(
    string Id,
    string DisplayName,
    string Repository,
    string? ProjectBoardUrl,
    int CodeWipLimit);

public sealed record KanbanDriftFinding(
    string WorkspaceId,
    int IssueNumber,
    string BranchName,
    string WorktreeName,
    string? CurrentKanbanStatus,
    string Reason,
    string? BoardUrl,
    string? ProjectDisplayName = null);

public sealed record PipelineResponse(
    DateTimeOffset GeneratedAtUtc,
    string Repository,
    IReadOnlyList<PullRequestInfo> PullRequests,
    IReadOnlyList<PullRequestInfo> RecentlyMerged,
    IReadOnlyList<ActiveIssueInfo> ActiveIssues,
    bool ProjectBoardAvailable,
    string? ProjectBoardNotice,
    string? ProjectBoardUrl,
    SourceHealth Source,
    IReadOnlyList<WorkflowRunInfo>? WorkflowRuns = null,
    SourceHealth? WorkflowRunsSource = null,
    IReadOnlyList<WorkspaceBoardLink>? ProjectBoards = null,
    MultiModelCatchSummary? ReviewFindingsSummary = null,
    IReadOnlyList<IssueReviewFindingsSummary>? ReviewedIssues = null,
    IReadOnlyList<KanbanDriftFinding>? KanbanDrift = null,
    int KanbanDriftCount = 0);

/// <summary>
/// Cross-family review finding attributed to a frontier AI model family for a specific repository issue.
/// </summary>
public sealed record ReviewFindingInfo(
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
    string Source);

/// <summary>
/// Aggregated cross-family review findings attached to a single repository issue.
/// </summary>
public sealed record IssueReviewFindingsSummary(
    string Repo,
    int IssueNumber,
    string? IssueTitle,
    string? WorkspaceId,
    int TotalCount,
    int HighCount,
    int MediumCount,
    int LowCount,
    int NitCount,
    int FixedCount,
    int OpenCount,
    IReadOnlyList<string> ModelFamilies,
    IReadOnlyList<ReviewFindingInfo> Findings);

/// <summary>
/// Per-model catch counts demonstrating unique value contributed across model families.
/// </summary>
public sealed record ModelCatchSummary(
    string ModelFamily,
    int TotalFindings,
    int HighCount,
    int MediumCount,
    int LowCount,
    int NitCount,
    int FixedCount,
    int OpenCount,
    int IssuesReviewed);

/// <summary>
/// Cross-issue multi-model catch summary exposed on pipeline and review-findings responses.
/// </summary>
public sealed record MultiModelCatchSummary(
    int TotalFindings,
    int FixedCount,
    int OpenCount,
    int ReviewedIssueCount,
    IReadOnlyList<ModelCatchSummary> ByModel);

public sealed record ReviewFindingsResponse(
    DateTimeOffset GeneratedAtUtc,
    MultiModelCatchSummary Summary,
    IReadOnlyList<IssueReviewFindingsSummary> Issues,
    SourceHealth Source);

public sealed record ToolSessionHygiene(
    string Tool,
    string MonitorName,
    int TargetCount,
    int ActualCount,
    string Status,
    string? Notice);

public sealed record WorktreeInfo(
    string FolderName,
    string Branch,
    string HeadShort,
    bool IsMain,
    string Status,
    int? LinkedPrNumber,
    bool IsDirty = false,
    string? WorkspaceId = null,
    string? ProjectDisplayName = null,
    bool IsStatusUnknown = false);

public sealed record BranchHygieneInfo(
    string Repository,
    string Name,
    string Scope,
    string Status,
    bool UpstreamGone,
    int? LinkedPrNumber,
    string? WorkspaceId = null,
    string? ProjectDisplayName = null);

public sealed record HygieneResponse(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<ToolSessionHygiene> Sessions,
    IReadOnlyList<WorktreeInfo> Worktrees,
    int StaleWorktreeCount,
    SourceHealth Source,
    IReadOnlyList<BranchHygieneInfo>? Branches = null,
    int StaleLocalBranchCount = 0,
    int StaleRemoteBranchCount = 0,
    DateTimeOffset? RepoHygieneGeneratedAtUtc = null,
    IReadOnlyList<KanbanDriftFinding>? KanbanDrift = null,
    int KanbanDriftCount = 0);
