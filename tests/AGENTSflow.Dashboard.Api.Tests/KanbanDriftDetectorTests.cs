using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class KanbanDriftDetectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static ActiveIssueInfo CreateIssue(
        int number,
        string kanbanStatus,
        string? workspaceId = "agentsflow",
        string itemKind = "Issue") =>
        new(
            Number: number,
            ItemKind: itemKind,
            Title: $"Issue #{number}",
            Url: $"https://github.com/org/repo/issues/{number}",
            GitHubState: "OPEN",
            KanbanStatus: kanbanStatus,
            Priority: null,
            Area: null,
            IssueType: null,
            RiskClass: "M",
            Writer: null,
            LockedAreas: [],
            UpdatedAtUtc: Now,
            LinkedPullRequests: [],
            LinkedIssues: [],
            Participants: [],
            BoardDriftReason: null,
            WorkspaceId: workspaceId,
            ProjectDisplayName: workspaceId);

    private static PipelineResponse CreatePipeline(
        IReadOnlyList<ActiveIssueInfo> activeIssues,
        bool boardAvailable = true,
        string? boardUrl = "https://github.com/users/example/projects/2",
        IReadOnlyList<WorkspaceBoardLink>? projectBoards = null) =>
        new(
            GeneratedAtUtc: Now,
            Repository: "example/repo",
            PullRequests: [],
            RecentlyMerged: [],
            ActiveIssues: activeIssues,
            ProjectBoardAvailable: boardAvailable,
            ProjectBoardNotice: null,
            ProjectBoardUrl: boardUrl,
            Source: new SourceHealth("ok", Now),
            ProjectBoards: projectBoards);

    private static WorktreeInfo CreateWorktree(
        string branch,
        string folderName,
        string status = "active",
        bool isMain = false,
        bool isStatusUnknown = false,
        string? workspaceId = "agentsflow",
        string? projectDisplayName = "AGENTSflow") =>
        new(
            FolderName: folderName,
            Branch: branch,
            HeadShort: "abc12345",
            IsMain: isMain,
            Status: status,
            LinkedPrNumber: null,
            IsDirty: false,
            WorkspaceId: workspaceId,
            ProjectDisplayName: projectDisplayName,
            IsStatusUnknown: isStatusUnknown);

    [Theory]
    [InlineData("feat/issue-90-dashboard-polish", "feat-issue-90-dashboard-polish", 90)]
    [InlineData("perf/issue-94-fast-cache", "perf-issue-94-fast-cache", 94)]
    [InlineData("fix/issue-109-null-guard", "fix-issue-109-null-guard", 109)]
    [InlineData("ci/issue-98-linux-runner", "ci-issue-98-linux-runner", 98)]
    [InlineData("feat/599-audio-engine", "feat-599-audio-engine", 599)]
    [InlineData("custom/topic", "wt-issue-42-fallback", 42)]
    [InlineData("main", "repo (main)", null)]
    [InlineData("(detached)", "feat-issue-77-detached", null)]
    [InlineData("claude/review-from-start", "review-checkout", null)]
    [InlineData("chore/cleanup-scripts", "cleanup-scripts", null)]
    public void ExtractIssueNumber_HandlesSupportedPatternsAndIgnoresNonIssueBranches(
        string branch,
        string folder,
        int? expected)
    {
        Assert.Equal(expected, KanbanDriftDetector.ExtractIssueNumber(branch, folder));
    }

    [Fact]
    public void Detect_FlagsActiveLocalIssueWorktreeMissingFromKanbanBoard()
    {
        var worktrees = new[]
        {
            CreateWorktree("feat/issue-103-kanban-drift", "feat-issue-103-kanban-drift")
        };
        var pipeline = CreatePipeline(activeIssues: []);

        var findings = KanbanDriftDetector.Detect(worktrees, pipeline, defaultWorkspaceId: "agentsflow");

        var finding = Assert.Single(findings);
        Assert.Equal("agentsflow", finding.WorkspaceId);
        Assert.Equal(103, finding.IssueNumber);
        Assert.Equal("feat/issue-103-kanban-drift", finding.BranchName);
        Assert.Equal("feat-issue-103-kanban-drift", finding.WorktreeName);
        Assert.Null(finding.CurrentKanbanStatus);
        Assert.Contains("Missing", finding.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://github.com/users/example/projects/2", finding.BoardUrl);
    }

    [Theory]
    [InlineData("Ready")]
    [InlineData("Planned")]
    [InlineData("Backlog")]
    public void Detect_FlagsActiveLocalIssueWorktreeStillInNonActiveKanbanColumn(string kanbanStatus)
    {
        var worktrees = new[]
        {
            CreateWorktree("perf/issue-94-cache", "perf-issue-94-cache")
        };
        var pipeline = CreatePipeline(activeIssues: [CreateIssue(94, kanbanStatus)]);

        var findings = KanbanDriftDetector.Detect(worktrees, pipeline, defaultWorkspaceId: "agentsflow");

        var finding = Assert.Single(findings);
        Assert.Equal(94, finding.IssueNumber);
        Assert.Equal(kanbanStatus, finding.CurrentKanbanStatus);
        Assert.Contains(kanbanStatus, finding.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("In progress")]
    [InlineData("In review")]
    public void Detect_ProducesNoDriftWhenIssueIsSyncedOnKanban(string kanbanStatus)
    {
        var worktrees = new[]
        {
            CreateWorktree("fix/issue-109-guard", "fix-issue-109-guard")
        };
        var pipeline = CreatePipeline(activeIssues: [CreateIssue(109, kanbanStatus)]);

        var findings = KanbanDriftDetector.Detect(worktrees, pipeline, defaultWorkspaceId: "agentsflow");

        Assert.Empty(findings);
    }

    [Fact]
    public void Detect_ZeroFalsePositivesForMergedNewPrunedMainAndBoardUnavailable()
    {
        var worktrees = new[]
        {
            CreateWorktree("main", "repo (main)", status: "main", isMain: true),
            CreateWorktree("feat/issue-90-merged", "feat-issue-90-merged", status: "stale"),
            CreateWorktree("feat/issue-91-zero-commits", "feat-issue-91-zero-commits", status: "new"),
            CreateWorktree("ci/issue-98-pruned", "ci-issue-98-pruned", status: "active", isStatusUnknown: true)
        };
        var pipeline = CreatePipeline(activeIssues: []);

        var findings = KanbanDriftDetector.Detect(worktrees, pipeline, defaultWorkspaceId: "agentsflow");
        Assert.Empty(findings);

        // Active issue worktree must NOT be flagged when the Kanban board could not be loaded.
        var activeWorktrees = new[]
        {
            CreateWorktree("feat/599-offline-board", "feat-599-offline-board", status: "active")
        };
        var unavailableBoardPipeline = CreatePipeline(activeIssues: [], boardAvailable: false);
        Assert.Empty(KanbanDriftDetector.Detect(activeWorktrees, unavailableBoardPipeline, defaultWorkspaceId: "agentsflow"));
    }

    [Fact]
    public void Attach_PopulatesPipelineHygieneAndMultiWorkspacePodsPerWorkspace()
    {
        var boards = new[]
        {
            new WorkspaceBoardLink("ws-alpha", "Alpha", "https://github.com/users/example/projects/1", Available: true),
            new WorkspaceBoardLink("ws-beta", "Beta", "https://github.com/users/example/projects/2", Available: true)
        };
        var pipeline = CreatePipeline(
            activeIssues:
            [
                CreateIssue(10, "In review", workspaceId: "ws-alpha"),
                CreateIssue(20, "Ready", workspaceId: "ws-beta")
            ],
            boardAvailable: true,
            boardUrl: null,
            projectBoards: boards);

        var worktrees = new[]
        {
            CreateWorktree("feat/issue-10-synced", "feat-issue-10-synced", workspaceId: "ws-alpha", projectDisplayName: "Alpha"),
            CreateWorktree("feat/issue-20-ready", "feat-issue-20-ready", workspaceId: "ws-beta", projectDisplayName: "Beta"),
            CreateWorktree("fix/issue-21-missing", "fix-issue-21-missing", workspaceId: "ws-beta", projectDisplayName: "Beta")
        };

        var hygiene = new HygieneResponse(
            GeneratedAtUtc: Now,
            Sessions: [],
            Worktrees: worktrees,
            StaleWorktreeCount: 0,
            Source: new SourceHealth("ok", Now));

        var multiWorkspace = new MultiWorkspaceSummary(
            GeneratedAtUtc: Now,
            Projects:
            [
                CreatePod("ws-alpha", "Alpha"),
                CreatePod("ws-beta", "Beta")
            ],
            RecentShipped24h: [],
            TotalCommits24h: 0,
            ActiveWorkspaces24h: 0,
            CrossProjectMessages: [],
            Source: new SourceHealth("ok", Now));

        var (updatedPipeline, updatedHygiene, updatedMulti) = KanbanDriftDetector.Attach(
            pipeline, hygiene, multiWorkspace, defaultWorkspaceId: "ws-alpha");

        Assert.Equal(2, updatedPipeline.KanbanDriftCount);
        Assert.Equal(2, updatedHygiene.KanbanDriftCount);
        Assert.Equal(2, updatedPipeline.KanbanDrift!.Count);
        Assert.Equal(2, updatedHygiene.KanbanDrift!.Count);

        var alphaPod = Assert.Single(updatedMulti!.Projects, p => p.WorkspaceId == "ws-alpha");
        var betaPod = Assert.Single(updatedMulti.Projects, p => p.WorkspaceId == "ws-beta");
        Assert.Equal(0, alphaPod.KanbanDriftCount);
        Assert.Empty(alphaPod.KanbanDrift!);
        Assert.Equal(2, betaPod.KanbanDriftCount);
        Assert.Equal([20, 21], betaPod.KanbanDrift!.Select(f => f.IssueNumber).ToArray());
    }

    private static WorkspaceProjectPodInfo CreatePod(string workspaceId, string displayName) =>
        new(
            WorkspaceId: workspaceId,
            DisplayName: displayName,
            GitHubRepository: $"example/{workspaceId}",
            RepoAvailable: true,
            HeadShort: "abc1234",
            HeadSubject: "chore: init",
            HeadCommittedAtUtc: Now,
            ActiveGoal: null,
            CurrentSlice: null,
            LeadAgent: null,
            IsLeadActive: false,
            Decisions: [],
            Seats: [],
            ActiveWorktrees: [],
            ActiveLockCount: 0,
            QueuedIdeaCount: 0,
            QueuedIdeas: []);
}
