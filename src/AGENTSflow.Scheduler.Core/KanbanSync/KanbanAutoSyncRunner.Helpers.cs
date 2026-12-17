using System.Globalization;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

public sealed partial class KanbanAutoSyncRunner
{
    private static bool IsIssueStateConsistentWithTarget(string? issueState, string? targetStatus)
    {
        if (string.IsNullOrWhiteSpace(issueState))
        {
            return true;
        }

        var isClosed = string.Equals(issueState, "CLOSED", StringComparison.OrdinalIgnoreCase);
        var targetDone = string.Equals(targetStatus, KanbanSyncConstants.StatusDone, StringComparison.OrdinalIgnoreCase);
        return targetDone ? isClosed : !isClosed;
    }

    private async Task<List<GitCommitSignal>> ReadRecentMainCommitsAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return [];
        }

        var result = await _processRunner.RunAsync(
            "git",
            [
                "--no-optional-locks",
                "-c",
                "core.fsmonitor=false",
                "-c",
                "core.hooksPath=",
                "-C",
                repoPath,
                "log",
                "-n",
                "25",
                "--first-parent",
                "--format=%cI%x09%an%x09%s",
                "main"
            ],
            workingDirectory: null,
            TimeSpan.FromSeconds(5),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
        {
            return [];
        }

        var commits = new List<GitCommitSignal>();
        foreach (var rawLine in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawLine.Split('\t', 3);
            if (parts.Length < 3 ||
                !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var committedAt))
            {
                continue;
            }

            var author = parts[1];
            var subject = parts[2];
            foreach (var issueNum in SwarmBusKanbanSignalReader.ParseCommitIssueReferences(subject))
            {
                commits.Add(new GitCommitSignal(issueNum, committedAt, author));
            }
        }

        return commits;
    }

    private static int ComputeActualInProgressCount(
        IReadOnlyList<KanbanBoardItemState> initialItems,
        KanbanBoardFieldSchema schema,
        IReadOnlyList<KanbanPlannedChange> applied,
        bool dryRun,
        int plannedInProgressCount)
    {
        if (dryRun)
        {
            return plannedInProgressCount;
        }

        var statusByIssue = new Dictionary<int, string?>();
        foreach (var item in initialItems)
        {
            statusByIssue[item.IssueNumber] = item.KanbanStatus;
        }

        foreach (var change in applied)
        {
            if (change.StatusChanged ||
                (change.NeedsAddToBoard &&
                 !string.IsNullOrWhiteSpace(change.TargetStatus) &&
                 schema.StatusOptionIdsByName.ContainsKey(change.TargetStatus)))
            {
                statusByIssue[change.IssueNumber] = change.TargetStatus;
            }
        }

        return statusByIssue.Values.Count(static s =>
            string.Equals(s, KanbanSyncConstants.StatusInProgress, StringComparison.OrdinalIgnoreCase));
    }

    public static KanbanSyncLastSummary BuildSummary(KanbanSyncRunReport report) =>
        new(
            LastSyncAtUtc: report.ExecutedAtUtc,
            Ok: report.Ok,
            DryRun: report.DryRun,
            UpdatedCount: report.TotalUpdatedCount,
            AddedCount: report.TotalAddedCount,
            WarningCount: report.WarningCount,
            Warnings: report.Warnings,
            Workspaces: report.Workspaces
                .Select(static w => new KanbanWorkspaceSyncStatus(
                    w.WorkspaceId,
                    w.DisplayName,
                    w.GitHubRepository,
                    w.Ok,
                    w.UpdatedCount,
                    w.InProgressCount,
                    w.Error))
                .ToList(),
            RecentChanges: report.Workspaces
                .SelectMany(static w => w.AppliedChanges)
                .Take(25)
                .Select(static c => new KanbanSyncAppliedChangeSummary(
                    c.WorkspaceId,
                    c.IssueNumber,
                    c.PreviousStatus,
                    c.TargetStatus,
                    c.Reason))
                .ToList());
}
