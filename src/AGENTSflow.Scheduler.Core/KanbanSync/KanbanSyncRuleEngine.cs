namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Pure, deterministic Kanban board transition planner (#92).
/// Evaluates SwarmBus signals against current ProjectV2 items, enforces idempotency,
/// respects manual maintainer <c>Ready</c> overrides, and checks the WIP &gt; 3 threshold.
/// </summary>
public static class KanbanSyncRuleEngine
{
    public static KanbanSyncPlan PlanWorkspaceSync(
        KanbanWorkspaceConfig workspace,
        KanbanBoardSnapshot board,
        IReadOnlyDictionary<int, SwarmBusIssueSignal> signalsByIssue,
        IReadOnlyDictionary<int, KanbanGitHubIssueInfo>? knownIssuesByNumber = null,
        int wipWarningThreshold = KanbanSyncConstants.DefaultWipWarningThreshold)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(signalsByIssue);

        if (wipWarningThreshold <= 0)
        {
            wipWarningThreshold = KanbanSyncConstants.DefaultWipWarningThreshold;
        }

        var itemsByIssue = new Dictionary<int, KanbanBoardItemState>();
        foreach (var item in board.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.RepositoryNameWithOwner) &&
                !string.Equals(item.RepositoryNameWithOwner, workspace.GitHubRepository, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            itemsByIssue.TryAdd(item.IssueNumber, item);
        }

        var allIssueNumbers = itemsByIssue.Keys
            .Concat(signalsByIssue.Keys)
            .Distinct()
            .OrderBy(static n => n)
            .ToList();

        var changes = new List<KanbanPlannedChange>();
        var skippedOverrideCount = 0;
        var inProgressCount = 0;

        foreach (var issueNumber in allIssueNumbers)
        {
            itemsByIssue.TryGetValue(issueNumber, out var boardItem);
            signalsByIssue.TryGetValue(issueNumber, out var signal);
            KanbanGitHubIssueInfo? knownIssue = null;
            knownIssuesByNumber?.TryGetValue(issueNumber, out knownIssue);

            if (boardItem is null && knownIssue?.ExistingBoardItem is not null)
            {
                boardItem = knownIssue.ExistingBoardItem;
            }

            if (boardItem is null && signal is null)
            {
                continue;
            }

            var planned = PlanSingleIssue(workspace, board.Schema, issueNumber, boardItem, signal, knownIssue);
            if (planned.ProtectedMaintainerOverride)
            {
                skippedOverrideCount++;
            }

            var effectiveStatus = planned.StatusChanged || planned.NeedsAddToBoard
                ? planned.TargetStatus
                : boardItem?.KanbanStatus;
            if (string.Equals(effectiveStatus, KanbanSyncConstants.StatusInProgress, StringComparison.OrdinalIgnoreCase))
            {
                inProgressCount++;
            }

            changes.Add(planned);
        }

        var warnings = new List<KanbanSyncWarning>();
        if (inProgressCount > wipWarningThreshold)
        {
            warnings.Add(new KanbanSyncWarning(
                WorkspaceId: workspace.WorkspaceId,
                GitHubRepository: workspace.GitHubRepository,
                Code: KanbanSyncConstants.WarningCodeWipLimitExceeded,
                Message: $"WIP > {wipWarningThreshold} for {workspace.DisplayName} ({workspace.GitHubRepository}): {inProgressCount} issues In progress.",
                InProgressCount: inProgressCount,
                WipThreshold: wipWarningThreshold));
        }

        return new KanbanSyncPlan(
            Changes: changes,
            Warnings: warnings,
            InProgressCountAfterPlan: inProgressCount,
            SkippedMaintainerOverrideCount: skippedOverrideCount);
    }

    private static KanbanPlannedChange PlanSingleIssue(
        KanbanWorkspaceConfig workspace,
        KanbanBoardFieldSchema schema,
        int issueNumber,
        KanbanBoardItemState? boardItem,
        SwarmBusIssueSignal? signal,
        KanbanGitHubIssueInfo? knownIssue)
    {
        var currentStatus = NormalizeOptional(boardItem?.KanbanStatus);
        var currentWriter = NormalizeOptional(boardItem?.Writer);
        var currentLockedAreas = NormalizeOptional(boardItem?.LockedAreas);
        var currentReview = NormalizeOptional(boardItem?.Review);

        var isClosed = (signal?.IsIssueClosedOnGitHub ?? false) ||
                       string.Equals(boardItem?.GitHubState, "CLOSED", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(knownIssue?.State, "CLOSED", StringComparison.OrdinalIgnoreCase);

        var issueNodeId = boardItem?.ContentNodeId ?? knownIssue?.NodeId ?? signal?.GitHubIssueNodeId;
        var needsAddToBoard = boardItem is null && !string.IsNullOrWhiteSpace(issueNodeId);

        string? targetStatus = currentStatus;
        string? targetWriter = currentWriter;
        string? targetLockedAreas = currentLockedAreas;
        string? targetReview = currentReview;
        string reason;
        var protectedOverride = false;

        if (isClosed)
        {
            targetStatus = KanbanSyncConstants.StatusDone;
            targetLockedAreas = currentLockedAreas is not null ? string.Empty : null;
            reason = "GitHub issue is closed -> Done";
        }
        else if (signal is not null && signal.HasActiveLock)
        {
            var isNewerManualReady = string.Equals(currentStatus, KanbanSyncConstants.StatusReady, StringComparison.OrdinalIgnoreCase) &&
                                     boardItem?.UpdatedAtUtc is DateTimeOffset boardUpdatedAt &&
                                     signal.ActiveStartedAtUtc is DateTimeOffset lockStartedAt &&
                                     lockStartedAt <= boardUpdatedAt;
            if (isNewerManualReady)
            {
                targetStatus = KanbanSyncConstants.StatusReady;
                protectedOverride = true;
                reason = "Maintainer manual Ready is newer than active SwarmBus lock; preserved";
            }
            else
            {
                targetStatus = KanbanSyncConstants.StatusInProgress;
                targetWriter = !string.IsNullOrWhiteSpace(signal.ActiveWriter)
                    ? signal.ActiveWriter.Trim()
                    : currentWriter;
                targetLockedAreas = signal.LockedAreas.Count > 0
                    ? string.Join(", ", signal.LockedAreas)
                    : (currentLockedAreas ?? string.Empty);

                if (signal.HasActiveReviewClaim && !string.IsNullOrWhiteSpace(signal.ActiveReviewInfo))
                {
                    targetReview = signal.ActiveReviewInfo.Trim();
                }

                reason = signal.HasActiveReviewClaim
                    ? "Active SwarmBus work lock + review claim -> In progress"
                    : "Active SwarmBus work lock/session -> In progress";
            }
        }
        else if (signal is not null && signal.IsDelivered)
        {
            var isDoneAlready = string.Equals(currentStatus, KanbanSyncConstants.StatusDone, StringComparison.OrdinalIgnoreCase);
            var isProtectedReady = IsProtectedReadyForDelivery(currentStatus, boardItem?.UpdatedAtUtc, signal.DeliveredAtUtc);

            if (isDoneAlready)
            {
                reason = "Already Done; delivery signal ignored";
            }
            else if (isProtectedReady)
            {
                targetStatus = KanbanSyncConstants.StatusReady;
                protectedOverride = true;
                reason = "Maintainer manual Ready preserved (no active work lock or newer delivery)";
            }
            else
            {
                targetStatus = KanbanSyncConstants.StatusInReview;
                targetLockedAreas = currentLockedAreas is not null ? string.Empty : null;
                if (string.IsNullOrWhiteSpace(targetWriter) && !string.IsNullOrWhiteSpace(signal.DeliveryWriter))
                {
                    targetWriter = signal.DeliveryWriter.Trim();
                }

                reason = "Delivered / fast-forwarded with open issue -> In review";
            }
        }
        else if (signal is not null && signal.HasActiveReviewClaim)
        {
            if (IsMaintainerManualBacklog(currentStatus))
            {
                protectedOverride = true;
                reason = $"Maintainer manual '{currentStatus}' preserved (review claim without work lock)";
            }
            else
            {
                if (!string.Equals(currentStatus, KanbanSyncConstants.StatusInReview, StringComparison.OrdinalIgnoreCase))
                {
                    targetStatus = KanbanSyncConstants.StatusInProgress;
                }

                if (!string.IsNullOrWhiteSpace(signal.ActiveReviewInfo))
                {
                    targetReview = signal.ActiveReviewInfo.Trim();
                }

                reason = "Active review claim -> keep In progress + Review metadata";
            }
        }
        else if (signal is not null && signal.LocksReleasedWithoutDelivery)
        {
            if (string.Equals(currentStatus, KanbanSyncConstants.StatusInProgress, StringComparison.OrdinalIgnoreCase))
            {
                targetStatus = KanbanSyncConstants.StatusReady;
                targetWriter = currentWriter is not null ? string.Empty : null;
                targetLockedAreas = currentLockedAreas is not null ? string.Empty : null;
                reason = "SwarmBus locks released without delivery -> Ready";
            }
            else if (string.Equals(currentStatus, KanbanSyncConstants.StatusReady, StringComparison.OrdinalIgnoreCase))
            {
                targetStatus = KanbanSyncConstants.StatusReady;
                targetWriter = currentWriter is not null ? string.Empty : null;
                targetLockedAreas = currentLockedAreas is not null ? string.Empty : null;
                protectedOverride = true;
                reason = "Maintainer Ready preserved; cleared stale lock metadata if present";
            }
            else
            {
                reason = "No active lock; non-In-progress status preserved";
            }
        }
        else
        {
            if (string.Equals(currentStatus, KanbanSyncConstants.StatusReady, StringComparison.OrdinalIgnoreCase))
            {
                protectedOverride = true;
                if (currentLockedAreas is not null)
                {
                    targetLockedAreas = string.Empty;
                }
            }

            reason = "No SwarmBus transition required";
        }

        if (needsAddToBoard && string.IsNullOrWhiteSpace(targetStatus))
        {
            targetStatus = KanbanSyncConstants.StatusReady;
        }

        var statusChanged = !string.IsNullOrWhiteSpace(targetStatus) &&
                            !string.Equals(currentStatus, targetStatus, StringComparison.OrdinalIgnoreCase) &&
                            schema.StatusOptionIdsByName.ContainsKey(targetStatus);
        var writerChanged = !string.IsNullOrWhiteSpace(schema.WriterFieldId) &&
                            !string.Equals(currentWriter ?? string.Empty, targetWriter ?? string.Empty, StringComparison.Ordinal);
        var lockedAreasChanged = !string.IsNullOrWhiteSpace(schema.LockedAreasFieldId) &&
                                 !string.Equals(currentLockedAreas ?? string.Empty, targetLockedAreas ?? string.Empty, StringComparison.Ordinal);
        var reviewChanged = !string.IsNullOrWhiteSpace(schema.ReviewFieldId) &&
                            CanApplyReviewValue(schema, targetReview) &&
                            !string.Equals(currentReview ?? string.Empty, targetReview ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // When adding a missing item, do not trigger spurious mutations for unresolvable fields.
        var hasMutation = needsAddToBoard || statusChanged || writerChanged || lockedAreasChanged || reviewChanged;

        return new KanbanPlannedChange(
            WorkspaceId: workspace.WorkspaceId,
            IssueNumber: issueNumber,
            NeedsAddToBoard: needsAddToBoard,
            ItemId: boardItem?.ItemId,
            IssueNodeId: issueNodeId,
            PreviousStatus: currentStatus,
            TargetStatus: targetStatus,
            PreviousWriter: currentWriter,
            TargetWriter: targetWriter,
            PreviousLockedAreas: currentLockedAreas,
            TargetLockedAreas: targetLockedAreas,
            PreviousReview: currentReview,
            TargetReview: targetReview,
            Reason: reason,
            HasMutation: hasMutation,
            StatusChanged: statusChanged,
            WriterChanged: writerChanged,
            LockedAreasChanged: lockedAreasChanged,
            ReviewChanged: reviewChanged,
            ProtectedMaintainerOverride: protectedOverride);
    }

    private static bool IsMaintainerManualBacklog(string? currentStatus) =>
        string.Equals(currentStatus, KanbanSyncConstants.StatusReady, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(currentStatus, KanbanSyncConstants.StatusPlanned, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(currentStatus, KanbanSyncConstants.StatusInbox, StringComparison.OrdinalIgnoreCase);

    private static bool IsProtectedReadyForDelivery(
        string? currentStatus,
        DateTimeOffset? boardUpdatedAtUtc,
        DateTimeOffset? deliveredAtUtc)
    {
        if (!string.Equals(currentStatus, KanbanSyncConstants.StatusReady, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Only move Ready -> In review when a recorded delivery happened strictly after the board Ready update.
        return !(deliveredAtUtc.HasValue &&
                 boardUpdatedAtUtc.HasValue &&
                 deliveredAtUtc.Value > boardUpdatedAtUtc.Value);
    }

    private static bool CanApplyReviewValue(KanbanBoardFieldSchema schema, string? targetReview)
    {
        if (string.IsNullOrWhiteSpace(targetReview))
        {
            return false;
        }

        if (!schema.ReviewIsSingleSelect)
        {
            return true;
        }

        return schema.ReviewOptionIdsByName is not null &&
               schema.ReviewOptionIdsByName.ContainsKey(targetReview);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
