using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class KanbanSyncRuleEngineTests
{
    private static readonly KanbanWorkspaceConfig SampleWorkspace = new(
        WorkspaceId: "agentsflow",
        DisplayName: "AGENTSflow",
        RepoPath: "/tmp/agentsflow",
        GitHubRepository: "example/AGENTSflow",
        GitHubProjectOwner: "example",
        GitHubProjectNumber: 5,
        CodeWipLimit: 3);

    private static KanbanBoardFieldSchema CreateSchema(bool includeReviewField = true) => new(
        ProjectId: "PVT_1",
        StatusFieldId: "FLD_STATUS",
        StatusOptionIdsByName: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Inbox"] = "OPT_INBOX",
            ["Planned"] = "OPT_PLANNED",
            ["Ready"] = "OPT_READY",
            ["In progress"] = "OPT_PROG",
            ["In review"] = "OPT_REV",
            ["Done"] = "OPT_DONE",
        },
        WriterFieldId: "FLD_WRITER",
        LockedAreasFieldId: "FLD_LOCKED",
        ReviewFieldId: includeReviewField ? "FLD_REVIEW" : null,
        ReviewIsSingleSelect: false);

    [Fact]
    public void ActiveWorkLock_TransitionsToInProgress_WithWriterAndLockedAreas()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("ITEM_1", 92, "ISSUE_92", "Auto-sync", "OPEN", "Ready"),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [92] = new SwarmBusIssueSignal(
                IssueNumber: 92,
                HasActiveLock: true,
                ActiveWriter: "codex-p2",
                LockedAreas: ["src/AGENTSflow.Scheduler.Core/**", "src/AGENTSflow.Cli/**"],
                HasActiveReviewClaim: false,
                ActiveReviewInfo: null,
                IsDelivered: false,
                LocksReleasedWithoutDelivery: false),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.HasMutation);
        Assert.True(change.StatusChanged);
        Assert.Equal("Ready", change.PreviousStatus);
        Assert.Equal("In progress", change.TargetStatus);
        Assert.Equal("codex-p2", change.TargetWriter);
        Assert.Equal("src/AGENTSflow.Scheduler.Core/**, src/AGENTSflow.Cli/**", change.TargetLockedAreas);
        Assert.Equal(1, plan.InProgressCountAfterPlan);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void ActiveReviewClaim_KeepsInProgress_AndPopulatesReviewField()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(includeReviewField: true),
            [
                new KanbanBoardItemState("ITEM_2", 42, "ISSUE_42", "Review test", "OPEN", "In progress", Writer: "claude-opus"),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [42] = new SwarmBusIssueSignal(
                IssueNumber: 42,
                HasActiveLock: false,
                ActiveWriter: null,
                LockedAreas: [],
                HasActiveReviewClaim: true,
                ActiveReviewInfo: "companion:codex",
                IsDelivered: false,
                LocksReleasedWithoutDelivery: false),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.HasMutation);
        Assert.False(change.StatusChanged);
        Assert.Equal("In progress", change.TargetStatus);
        Assert.True(change.ReviewChanged);
        Assert.Equal("companion:codex", change.TargetReview);
    }

    [Fact]
    public void DeliveredOpenIssue_TransitionsFromPlannedOrInProgress_ToInReview_AndClearsLockedAreas()
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("ITEM_578", 578, "ISSUE_578", "Stale planned", "OPEN", "Planned", Writer: null, LockedAreas: null, UpdatedAtUtc: now.AddHours(-2)),
                new KanbanBoardItemState("ITEM_92", 92, "ISSUE_92", "Active slice", "OPEN", "In progress", Writer: "codex", LockedAreas: "src/Core/**", UpdatedAtUtc: now.AddHours(-1)),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [578] = new SwarmBusIssueSignal(578, false, null, [], false, null, IsDelivered: true, false, DeliveredAtUtc: now, DeliveryWriter: "claude-opus"),
            [92] = new SwarmBusIssueSignal(92, false, null, [], false, null, IsDelivered: true, false, DeliveredAtUtc: now, DeliveryWriter: "codex"),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        Assert.Equal(2, plan.Changes.Count);

        var c92 = plan.Changes.Single(c => c.IssueNumber == 92);
        Assert.Equal("In review", c92.TargetStatus);
        Assert.Equal(string.Empty, c92.TargetLockedAreas);
        Assert.Equal("codex", c92.TargetWriter);

        var c578 = plan.Changes.Single(c => c.IssueNumber == 578);
        Assert.Equal("In review", c578.TargetStatus);
        Assert.Equal("claude-opus", c578.TargetWriter);
    }

    [Fact]
    public void ClosedGitHubIssue_TransitionsToDone_AndClearsLockedAreas()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("ITEM_10", 10, "ISSUE_10", "Shipped", "CLOSED", "In review", Writer: "codex", LockedAreas: "src/**"),
            ]);

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, new Dictionary<int, SwarmBusIssueSignal>());

        var change = Assert.Single(plan.Changes);
        Assert.True(change.HasMutation);
        Assert.Equal("Done", change.TargetStatus);
        Assert.Equal(string.Empty, change.TargetLockedAreas);
    }

    [Fact]
    public void LocksReleasedWithoutDelivery_MovesInProgressBackToReady_AndClearsMetadata()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("ITEM_77", 77, "ISSUE_77", "Paused work", "OPEN", "In progress", Writer: "gemini", LockedAreas: "docs/**"),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [77] = new SwarmBusIssueSignal(77, false, null, [], false, null, IsDelivered: false, LocksReleasedWithoutDelivery: true),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.HasMutation);
        Assert.Equal("Ready", change.TargetStatus);
        Assert.Equal(string.Empty, change.TargetWriter);
        Assert.Equal(string.Empty, change.TargetLockedAreas);
    }

    [Fact]
    public void Idempotent_WhenBoardAlreadyMatchesTargetState_ProducesZeroMutations()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("ITEM_1", 1, "ISSUE_1", "Working", "OPEN", "In progress", Writer: "codex", LockedAreas: "src/**", Review: "companion:opus"),
                new KanbanBoardItemState("ITEM_2", 2, "ISSUE_2", "Review", "OPEN", "In review", Writer: "claude", LockedAreas: null),
                new KanbanBoardItemState("ITEM_3", 3, "ISSUE_3", "Closed", "CLOSED", "Done", Writer: "codex", LockedAreas: null),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [1] = new SwarmBusIssueSignal(1, true, "codex", ["src/**"], true, "companion:opus", false, false),
            [2] = new SwarmBusIssueSignal(2, false, null, [], false, null, true, false),
            [3] = new SwarmBusIssueSignal(3, false, null, [], false, null, false, false, IsIssueClosedOnGitHub: true),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        Assert.All(plan.Changes, c => Assert.False(c.HasMutation));
    }

    [Fact]
    public void MaintainerOverrideProtection_PreservesManualReady_UnlessActiveLockOrClosed()
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                // Maintainer moved back to Ready AFTER an older delivery
                new KanbanBoardItemState("ITEM_50", 50, "ISSUE_50", "Manual Ready", "OPEN", "Ready", UpdatedAtUtc: now),
                // Maintainer set Ready with review claim but NO active lock
                new KanbanBoardItemState("ITEM_51", 51, "ISSUE_51", "Trigger Ready", "OPEN", "Ready", UpdatedAtUtc: now),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [50] = new SwarmBusIssueSignal(50, false, null, [], false, null, IsDelivered: true, false, DeliveredAtUtc: now.AddMinutes(-30)),
            [51] = new SwarmBusIssueSignal(51, false, null, [], HasActiveReviewClaim: true, "companion:codex", false, true),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        Assert.Equal(2, plan.SkippedMaintainerOverrideCount);
        Assert.All(plan.Changes, c =>
        {
            Assert.False(c.HasMutation);
            Assert.Equal("Ready", c.TargetStatus);
            Assert.True(c.ProtectedMaintainerOverride);
        });
    }

    [Fact]
    public void MissingIssueOnBoard_IsAutoAddedWithTargetStatus()
    {
        var board = new KanbanBoardSnapshot(CreateSchema(), []);
        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [99] = new SwarmBusIssueSignal(99, true, "codex", ["src/New/**"], false, null, false, false),
        };
        var knownIssues = new Dictionary<int, KanbanGitHubIssueInfo>
        {
            [99] = new KanbanGitHubIssueInfo(99, "ISSUE_NODE_99", "New feature", "OPEN"),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals, knownIssues);

        var change = Assert.Single(plan.Changes);
        Assert.True(change.HasMutation);
        Assert.True(change.NeedsAddToBoard);
        Assert.Equal("ISSUE_NODE_99", change.IssueNodeId);
        Assert.Equal("In progress", change.TargetStatus);
        Assert.Equal("codex", change.TargetWriter);
    }

    [Fact]
    public void WipGuard_EmitsWarning_WhenInProgressExceedsThreePerRepo()
    {
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                new KanbanBoardItemState("I1", 1, "N1", "One", "OPEN", "In progress"),
                new KanbanBoardItemState("I2", 2, "N2", "Two", "OPEN", "In progress"),
                new KanbanBoardItemState("I3", 3, "N3", "Three", "OPEN", "In progress"),
                new KanbanBoardItemState("I4", 4, "N4", "Four", "OPEN", "Ready"),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [4] = new SwarmBusIssueSignal(4, true, "codex", ["src/Four/**"], false, null, false, false),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        Assert.Equal(4, plan.InProgressCountAfterPlan);
        var warning = Assert.Single(plan.Warnings);
        Assert.Equal(KanbanSyncConstants.WarningCodeWipLimitExceeded, warning.Code);
        Assert.Equal(4, warning.InProgressCount);
        Assert.Equal(3, warning.WipThreshold);
    }

    [Fact]
    public void CrossRepoCollisionAndNewerManualReady_AreHandledSafely()
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var board = new KanbanBoardSnapshot(
            CreateSchema(),
            [
                // Foreign repository item with same issue number #92 on shared board
                new KanbanBoardItemState("ITEM_FOREIGN", 92, "NODE_F", "Other repo #92", "OPEN", "Ready", UpdatedAtUtc: now.AddHours(-2), RepositoryNameWithOwner: "other/Repo"),
                // Target repo item #92 manually set to Ready AFTER lock started
                new KanbanBoardItemState("ITEM_TARGET", 92, "NODE_T", "Target #92", "OPEN", "Ready", UpdatedAtUtc: now, RepositoryNameWithOwner: "example/AGENTSflow"),
            ]);

        var signals = new Dictionary<int, SwarmBusIssueSignal>
        {
            [92] = new SwarmBusIssueSignal(92, true, "codex", ["src/**"], false, null, false, false, ActiveStartedAtUtc: now.AddMinutes(-10)),
        };

        var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(SampleWorkspace, board, signals);

        var change = Assert.Single(plan.Changes);
        Assert.Equal("ITEM_TARGET", change.ItemId);
        Assert.False(change.HasMutation);
        Assert.Equal("Ready", change.TargetStatus);
        Assert.True(change.ProtectedMaintainerOverride);
    }

    [Fact]
    public async Task KanbanAutoSyncRunner_ReadRecentMainCommits_PassesNoOptionalLocks()
    {
        using var fx = new TempSchedulerFixture();
        var store = new SwarmBusStore(fx.DbPath);
        store.EnsureInitialized();

        var seenGitArgs = new List<IReadOnlyList<string>>();
        var processRunner = new FakeProcessRunner((fileName, args) =>
        {
            if (fileName == "git")
            {
                seenGitArgs.Add(args);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var runner = new KanbanAutoSyncRunner(new MinimalKanbanClient(), processRunner);
        var ws = SampleWorkspace with { RepoPath = fx.RootPath };
        await runner.RunAsync([ws], fx.DbPath, dryRun: true);

        Assert.NotEmpty(seenGitArgs);
        Assert.All(seenGitArgs, static args =>
        {
            Assert.True(args.Count >= 7);
            Assert.Equal("--no-optional-locks", args[0]);
            Assert.Equal("-c", args[1]);
            Assert.Equal("core.fsmonitor=false", args[2]);
            Assert.Equal("-c", args[3]);
            Assert.Equal("core.hooksPath=", args[4]);
            Assert.Equal("-C", args[5]);
        });
    }

    private sealed class MinimalKanbanClient : IGitHubKanbanClient
    {
        public Task<KanbanBoardSnapshot?> GetBoardSnapshotAsync(string projectOwner, int projectNumber, CancellationToken cancellationToken = default) =>
            Task.FromResult<KanbanBoardSnapshot?>(new KanbanBoardSnapshot(CreateSchema(), []));

        public Task<KanbanGitHubIssueInfo?> GetIssueAsync(string gitHubRepository, int issueNumber, int projectNumber, string? projectId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<KanbanGitHubIssueInfo?>(null);

        public Task<string?> AddIssueToBoardAsync(string projectId, string issueNodeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task UpdateItemFieldsAsync(string projectId, string itemId, KanbanBoardFieldSchema schema, KanbanPlannedChange change, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyDictionary<int, int>> GetPrToIssueMapAsync(string gitHubRepository, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, int>>(new Dictionary<int, int>());
    }
}
