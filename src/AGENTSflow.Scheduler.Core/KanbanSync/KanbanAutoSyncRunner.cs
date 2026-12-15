using System.Globalization;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Orchestrates idempotent SwarmBus-to-GitHub-ProjectV2 synchronization across all configured workspaces (#92).
/// Supports <c>--dry-run</c>, missing-issue auto-add, deterministic mutation logging, and WIP &gt; 3 warnings.
/// </summary>
public sealed partial class KanbanAutoSyncRunner
{
    private readonly IGitHubKanbanClient _kanbanClient;
    private readonly IProcessRunner _processRunner;
    private readonly TimeProvider _timeProvider;

    public KanbanAutoSyncRunner(
        IGitHubKanbanClient? kanbanClient = null,
        IProcessRunner? processRunner = null,
        TimeProvider? timeProvider = null)
    {
        _processRunner = processRunner ?? SystemProcessRunner.Shared;
        _kanbanClient = kanbanClient ?? new GhCliKanbanClient(_processRunner);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<KanbanSyncRunReport> RunAsync(
        IReadOnlyList<KanbanWorkspaceConfig>? workspaces = null,
        string? swarmBusDbPath = null,
        bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var resolvedDbPath = string.IsNullOrWhiteSpace(swarmBusDbPath)
            ? SwarmBusStore.ResolveDefaultDbPath()
            : Path.GetFullPath(swarmBusDbPath);

        var targetWorkspaces = workspaces is { Count: > 0 }
            ? workspaces
            : KanbanWorkspaceDiscovery.DiscoverWorkspaces();

        if (targetWorkspaces.Count == 0)
        {
            return new KanbanSyncRunReport(
                ExecutedAtUtc: now,
                DryRun: dryRun,
                Ok: true,
                TotalUpdatedCount: 0,
                TotalAddedCount: 0,
                WarningCount: 0,
                Warnings: [],
                Workspaces: []);
        }

        var results = new List<KanbanWorkspaceSyncResult>(targetWorkspaces.Count);
        var allWarnings = new List<KanbanSyncWarning>();

        foreach (var ws in targetWorkspaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var wsResult = await SyncWorkspaceAsync(ws, resolvedDbPath, dryRun, now, cancellationToken)
                .ConfigureAwait(false);
            results.Add(wsResult);
            allWarnings.AddRange(wsResult.Warnings);
        }

        var totalUpdated = results.Sum(static r => r.UpdatedCount);
        var totalAdded = results.Sum(static r => r.AddedToBoardCount);
        var allOk = results.All(static r => r.Ok);

        return new KanbanSyncRunReport(
            ExecutedAtUtc: now,
            DryRun: dryRun,
            Ok: allOk,
            TotalUpdatedCount: totalUpdated,
            TotalAddedCount: totalAdded,
            WarningCount: allWarnings.Count,
            Warnings: allWarnings,
            Workspaces: results,
            Error: allOk ? null : string.Join("; ", results.Where(r => !r.Ok && r.Error is not null).Select(r => $"{r.WorkspaceId}: {r.Error}")));
    }

    private async Task<KanbanWorkspaceSyncResult> SyncWorkspaceAsync(
        KanbanWorkspaceConfig ws,
        string dbPath,
        bool dryRun,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            var board = await _kanbanClient.GetBoardSnapshotAsync(ws.GitHubProjectOwner, ws.GitHubProjectNumber, cancellationToken)
                .ConfigureAwait(false);
            if (board is null)
            {
                var warn = new KanbanSyncWarning(
                    ws.WorkspaceId,
                    ws.GitHubRepository,
                    KanbanSyncConstants.WarningCodeBoardUnavailable,
                    $"Could not read GitHub Project #{ws.GitHubProjectNumber} for '{ws.GitHubProjectOwner}'.");
                return new KanbanWorkspaceSyncResult(
                    ws.WorkspaceId, ws.DisplayName, ws.GitHubRepository, ws.GitHubProjectNumber,
                    Ok: false, EvaluatedIssues: 0, AddedToBoardCount: 0, UpdatedCount: 0,
                    SkippedMaintainerOverrideCount: 0, InProgressCount: 0,
                    AppliedChanges: [], Warnings: [warn], Error: warn.Message);
            }

            var prToIssueMap = await _kanbanClient.GetPrToIssueMapAsync(ws.GitHubRepository, cancellationToken)
                .ConfigureAwait(false);

            var repoBoardItems = board.Items
                .Where(i => string.IsNullOrWhiteSpace(i.RepositoryNameWithOwner) ||
                            string.Equals(i.RepositoryNameWithOwner, ws.GitHubRepository, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var boardInProgressWithLocks = repoBoardItems
                .Where(static i =>
                    string.Equals(i.KanbanStatus, KanbanSyncConstants.StatusInProgress, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(i.LockedAreas))
                .Select(static i => i.IssueNumber)
                .ToHashSet();

            var recentMainCommits = await ReadRecentMainCommitsAsync(ws.RepoPath, cancellationToken).ConfigureAwait(false);
            var signals = SwarmBusKanbanSignalReader.ReadWorkspaceSignals(
                dbPath,
                ws.WorkspaceId,
                now,
                prToIssueMap,
                boardInProgressWithLocks,
                recentMainCommits);

            var boardIssueNumbers = repoBoardItems.Select(static i => i.IssueNumber).ToHashSet();
            var knownMissingIssues = new Dictionary<int, KanbanGitHubIssueInfo>();
            foreach (var issueNum in signals.Keys)
            {
                if (boardIssueNumbers.Contains(issueNum))
                {
                    continue;
                }

                var info = await _kanbanClient.GetIssueAsync(
                    ws.GitHubRepository,
                    issueNum,
                    ws.GitHubProjectNumber,
                    board.Schema.ProjectId,
                    cancellationToken).ConfigureAwait(false);
                if (info is not null)
                {
                    knownMissingIssues[issueNum] = info;
                }
            }

            var plan = KanbanSyncRuleEngine.PlanWorkspaceSync(ws, board, signals, knownMissingIssues);
            var mutatedChanges = plan.Changes.Where(static c => c.HasMutation).ToList();

            var addedCount = 0;
            var updatedCount = 0;
            var workspaceOk = true;
            var applied = new List<KanbanPlannedChange>(mutatedChanges.Count);
            var warnings = new List<KanbanSyncWarning>(plan.Warnings);

            foreach (var change in mutatedChanges)
            {
                if (dryRun)
                {
                    if (change.NeedsAddToBoard) addedCount++;
                    updatedCount++;
                    applied.Add(change);
                    continue;
                }

                var itemId = change.ItemId;
                var effectiveChange = change;
                if (change.NeedsAddToBoard && !string.IsNullOrWhiteSpace(change.IssueNodeId))
                {
                    var preAddIssue = await _kanbanClient.GetIssueAsync(
                        ws.GitHubRepository, change.IssueNumber, ws.GitHubProjectNumber, board.Schema.ProjectId, cancellationToken)
                        .ConfigureAwait(false);
                    if (preAddIssue is null)
                    {
                        workspaceOk = false;
                        warnings.Add(new KanbanSyncWarning(
                            ws.WorkspaceId,
                            ws.GitHubRepository,
                            KanbanSyncConstants.WarningCodeWorkspaceError,
                            $"Skipped issue #{change.IssueNumber}: unable to verify board membership before adding."));
                        continue;
                    }

                    if (preAddIssue.ExistingBoardItem is { } existingItem)
                    {
                        var isReopenedDone =
                            string.Equals(existingItem.KanbanStatus, KanbanSyncConstants.StatusDone, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(preAddIssue.State, "CLOSED", StringComparison.OrdinalIgnoreCase) &&
                            change.TargetStatus is KanbanSyncConstants.StatusInProgress or KanbanSyncConstants.StatusInReview;
                        if (!isReopenedDone)
                        {
                            // Maintainer or another process concurrently added/updated this item; let next cycle re-plan cleanly.
                            continue;
                        }

                        itemId = existingItem.ItemId;
                        effectiveChange = change with
                        {
                            NeedsAddToBoard = false,
                            ItemId = existingItem.ItemId,
                            PreviousStatus = existingItem.KanbanStatus,
                            PreviousWriter = existingItem.Writer,
                            PreviousLockedAreas = existingItem.LockedAreas,
                            PreviousReview = existingItem.Review,
                        };
                    }
                    else
                    {
                        itemId = await _kanbanClient.AddIssueToBoardAsync(board.Schema.ProjectId, change.IssueNodeId, cancellationToken)
                            .ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(itemId))
                        {
                            workspaceOk = false;
                            warnings.Add(new KanbanSyncWarning(
                                ws.WorkspaceId,
                                ws.GitHubRepository,
                                KanbanSyncConstants.WarningCodeWorkspaceError,
                                $"Failed to add issue #{change.IssueNumber} to Project #{ws.GitHubProjectNumber}."));
                            continue;
                        }

                        addedCount++;
                        var postAddIssue = await _kanbanClient.GetIssueAsync(
                            ws.GitHubRepository, change.IssueNumber, ws.GitHubProjectNumber, board.Schema.ProjectId, cancellationToken)
                            .ConfigureAwait(false);
                        if (postAddIssue?.ExistingBoardItem is not { } addedBoardItem ||
                            !string.IsNullOrWhiteSpace(addedBoardItem.KanbanStatus) ||
                            !IsIssueStateConsistentWithTarget(postAddIssue.State, effectiveChange.TargetStatus))
                        {
                            // Maintainer concurrently added/configured status or closed/reopened issue during add.
                            continue;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(itemId))
                {
                    continue;
                }

                // Re-verify fresh board state before any status transition on an existing item so concurrent maintainer edits win.
                if (!change.NeedsAddToBoard && effectiveChange.StatusChanged)
                {
                    var latestIssue = await _kanbanClient.GetIssueAsync(
                        ws.GitHubRepository, change.IssueNumber, ws.GitHubProjectNumber, board.Schema.ProjectId, cancellationToken)
                        .ConfigureAwait(false);
                    if (latestIssue?.ExistingBoardItem is not { } latestBoardItem)
                    {
                        workspaceOk = false;
                        warnings.Add(new KanbanSyncWarning(
                            ws.WorkspaceId,
                            ws.GitHubRepository,
                            KanbanSyncConstants.WarningCodeWorkspaceError,
                            $"Skipped status change for issue #{change.IssueNumber}: unable to re-verify latest board state."));
                        continue;
                    }

                    var initialItem = repoBoardItems.FirstOrDefault(i => i.IssueNumber == change.IssueNumber)
                        ?? knownMissingIssues.GetValueOrDefault(change.IssueNumber)?.ExistingBoardItem;
                    if (latestBoardItem.UpdatedAtUtc != initialItem?.UpdatedAtUtc ||
                        !string.Equals(latestBoardItem.KanbanStatus, initialItem?.KanbanStatus, StringComparison.OrdinalIgnoreCase) ||
                        !IsIssueStateConsistentWithTarget(latestIssue.State, effectiveChange.TargetStatus))
                    {
                        continue;
                    }
                }

                try
                {
                    await _kanbanClient.UpdateItemFieldsAsync(board.Schema.ProjectId, itemId, board.Schema, effectiveChange, cancellationToken)
                        .ConfigureAwait(false);
                    updatedCount++;
                    applied.Add(effectiveChange with { ItemId = itemId });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    workspaceOk = false;
                    warnings.Add(new KanbanSyncWarning(
                        ws.WorkspaceId,
                        ws.GitHubRepository,
                        KanbanSyncConstants.WarningCodeWorkspaceError,
                        $"Failed updating issue #{change.IssueNumber}: {ex.Message}"));
                    if (effectiveChange.StatusChanged)
                    {
                        var partial = await _kanbanClient.GetIssueAsync(
                            ws.GitHubRepository, change.IssueNumber, ws.GitHubProjectNumber, board.Schema.ProjectId, cancellationToken)
                            .ConfigureAwait(false);
                        var isStatusCommitted = partial?.ExistingBoardItem is { } partialBoard
                            ? string.Equals(partialBoard.KanbanStatus, effectiveChange.TargetStatus, StringComparison.OrdinalIgnoreCase)
                            : string.Equals(effectiveChange.TargetStatus, KanbanSyncConstants.StatusInProgress, StringComparison.OrdinalIgnoreCase);
                        if (isStatusCommitted)
                        {
                            applied.Add(effectiveChange with
                            {
                                ItemId = itemId,
                                WriterChanged = false,
                                LockedAreasChanged = false,
                                ReviewChanged = false,
                            });
                        }
                    }
                }
            }

            var actualInProgress = ComputeActualInProgressCount(repoBoardItems, board.Schema, applied, dryRun, plan.InProgressCountAfterPlan);
            if (!dryRun && actualInProgress != plan.InProgressCountAfterPlan)
            {
                warnings.RemoveAll(static w => w.Code == KanbanSyncConstants.WarningCodeWipLimitExceeded);
                if (actualInProgress > KanbanSyncConstants.DefaultWipWarningThreshold)
                {
                    warnings.Add(new KanbanSyncWarning(
                        ws.WorkspaceId,
                        ws.GitHubRepository,
                        KanbanSyncConstants.WarningCodeWipLimitExceeded,
                        $"WIP > {KanbanSyncConstants.DefaultWipWarningThreshold} for {ws.DisplayName} ({ws.GitHubRepository}): {actualInProgress} issues In progress.",
                        actualInProgress,
                        KanbanSyncConstants.DefaultWipWarningThreshold));
                }
            }

            return new KanbanWorkspaceSyncResult(
                ws.WorkspaceId,
                ws.DisplayName,
                ws.GitHubRepository,
                ws.GitHubProjectNumber,
                Ok: workspaceOk,
                EvaluatedIssues: plan.Changes.Count,
                AddedToBoardCount: addedCount,
                UpdatedCount: updatedCount,
                SkippedMaintainerOverrideCount: plan.SkippedMaintainerOverrideCount,
                InProgressCount: actualInProgress,
                AppliedChanges: applied,
                Warnings: warnings,
                Error: workspaceOk ? null : string.Join("; ", warnings.Where(static w => w.Code == KanbanSyncConstants.WarningCodeWorkspaceError).Select(static w => w.Message)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var warn = new KanbanSyncWarning(
                ws.WorkspaceId,
                ws.GitHubRepository,
                KanbanSyncConstants.WarningCodeWorkspaceError,
                ex.Message);
            return new KanbanWorkspaceSyncResult(
                ws.WorkspaceId, ws.DisplayName, ws.GitHubRepository, ws.GitHubProjectNumber,
                Ok: false, EvaluatedIssues: 0, AddedToBoardCount: 0, UpdatedCount: 0,
                SkippedMaintainerOverrideCount: 0, InProgressCount: 0,
                AppliedChanges: [], Warnings: [warn], Error: ex.Message);
        }
    }
}
