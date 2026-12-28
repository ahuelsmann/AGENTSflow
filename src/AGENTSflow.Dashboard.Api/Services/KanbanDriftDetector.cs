using System.Globalization;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Deterministically detects Kanban drift by comparing active local issue worktrees against loaded
/// GitHub Project Kanban items while guaranteeing zero false positives for merged, newly created
/// (0 commits ahead of main), pruned/unknown, or board-unavailable worktrees.
/// </summary>
public static partial class KanbanDriftDetector
{
    public static int? ExtractIssueNumber(string? branchName, string? worktreeName)
    {
        if (string.IsNullOrWhiteSpace(branchName))
        {
            return null;
        }

        var trimmedBranch = branchName.Trim();
        if (string.Equals(trimmedBranch, "main", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmedBranch, "(detached)", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmedBranch, "claude/review-from-start", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var explicitBranchMatch = ExplicitIssueSegmentRegex().Match(trimmedBranch);
        if (explicitBranchMatch.Success &&
            int.TryParse(explicitBranchMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var explicitNum) &&
            explicitNum > 0)
        {
            return explicitNum;
        }

        var prefixedBranchMatch = PrefixedIssueBranchRegex().Match(trimmedBranch);
        if (prefixedBranchMatch.Success &&
            int.TryParse(prefixedBranchMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var prefixedNum) &&
            prefixedNum > 0)
        {
            return prefixedNum;
        }

        if (!string.IsNullOrWhiteSpace(worktreeName))
        {
            var folderMatch = ExplicitIssueSegmentRegex().Match(worktreeName.Trim());
            if (folderMatch.Success &&
                int.TryParse(folderMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var folderNum) &&
                folderNum > 0)
            {
                return folderNum;
            }
        }

        return null;
    }

    public static IReadOnlyList<KanbanDriftFinding> Detect(
        IReadOnlyList<WorktreeInfo>? worktrees,
        PipelineResponse? pipeline,
        string? defaultWorkspaceId = null)
    {
        if (worktrees is null || worktrees.Count == 0 || pipeline is null)
        {
            return [];
        }

        var fallbackWs = NormalizeWorkspace(defaultWorkspaceId, "default");
        var boardsByWorkspace = BuildBoardsByWorkspace(pipeline);
        var issuesByWorkspaceAndNumber = BuildKanbanIssueIndex(pipeline.ActiveIssues, fallbackWs);

        var findings = new List<KanbanDriftFinding>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var wt in worktrees)
        {
            // Zero false positives: ignore main, already-merged ("stale"), 0-commit ("new"),
            // and pruned/unverified ("IsStatusUnknown") worktrees.
            if (wt.IsMain ||
                !string.Equals(wt.Status, "active", StringComparison.OrdinalIgnoreCase) ||
                wt.IsStatusUnknown)
            {
                continue;
            }

            var issueNumber = ExtractIssueNumber(wt.Branch, wt.FolderName);
            if (!issueNumber.HasValue)
            {
                continue;
            }

            var wsId = NormalizeWorkspace(wt.WorkspaceId, fallbackWs);
            if (!TryResolveAvailableBoard(boardsByWorkspace, pipeline, wsId, out var boardUrl, out var boardDisplayName))
            {
                // Never emit false positives when the workspace's GitHub Kanban board is unavailable or unconfigured.
                continue;
            }

            string? currentStatus = null;
            string? reason = null;

            if (!issuesByWorkspaceAndNumber.TryGetValue((wsId, issueNumber.Value), out var kanbanIssue))
            {
                reason = "Missing from GitHub Kanban board";
            }
            else if (IsSyncedActiveStatus(kanbanIssue.KanbanStatus))
            {
                continue;
            }
            else if (IsDriftedStatus(kanbanIssue.KanbanStatus))
            {
                currentStatus = kanbanIssue.KanbanStatus;
                reason = $"Kanban status is '{kanbanIssue.KanbanStatus}' instead of 'In progress' / 'In review'";
            }
            else
            {
                // Other non-active status (e.g. Triage / Todo) while local branch has unmerged commits.
                currentStatus = kanbanIssue.KanbanStatus;
                reason = $"Kanban status is '{kanbanIssue.KanbanStatus}' instead of 'In progress' / 'In review'";
            }

            var dedupeKey = $"{wsId}|{issueNumber.Value}|{wt.Branch}";
            if (!seen.Add(dedupeKey))
            {
                continue;
            }

            findings.Add(new KanbanDriftFinding(
                WorkspaceId: wsId,
                IssueNumber: issueNumber.Value,
                BranchName: wt.Branch,
                WorktreeName: wt.FolderName,
                CurrentKanbanStatus: currentStatus,
                Reason: reason,
                BoardUrl: boardUrl,
                ProjectDisplayName: wt.ProjectDisplayName ?? boardDisplayName));
        }

        return findings
            .OrderBy(static f => f.WorkspaceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.IssueNumber)
            .ThenBy(static f => f.BranchName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (PipelineResponse Pipeline, HygieneResponse Hygiene, MultiWorkspaceSummary? MultiWorkspace) Attach(
        PipelineResponse pipeline,
        HygieneResponse hygiene,
        MultiWorkspaceSummary? multiWorkspace,
        string? defaultWorkspaceId = null)
    {
        var findings = Detect(hygiene.Worktrees, pipeline, defaultWorkspaceId);
        var updatedPipeline = pipeline with
        {
            KanbanDrift = findings,
            KanbanDriftCount = findings.Count
        };
        var updatedHygiene = hygiene with
        {
            KanbanDrift = findings,
            KanbanDriftCount = findings.Count
        };

        if (multiWorkspace is null || multiWorkspace.Projects.Count == 0)
        {
            return (updatedPipeline, updatedHygiene, multiWorkspace);
        }

        var findingsByWorkspace = findings
            .GroupBy(static f => f.WorkspaceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static g => g.Key, static g => (IReadOnlyList<KanbanDriftFinding>)g.ToList(), StringComparer.OrdinalIgnoreCase);

        var updatedProjects = new List<WorkspaceProjectPodInfo>(multiWorkspace.Projects.Count);
        foreach (var pod in multiWorkspace.Projects)
        {
            var podWs = NormalizeWorkspace(pod.WorkspaceId, "default");
            if (findingsByWorkspace.TryGetValue(podWs, out var podFindings))
            {
                updatedProjects.Add(pod with
                {
                    KanbanDrift = podFindings,
                    KanbanDriftCount = podFindings.Count
                });
            }
            else
            {
                updatedProjects.Add(pod with
                {
                    KanbanDrift = [],
                    KanbanDriftCount = 0
                });
            }
        }

        var updatedMultiWorkspace = multiWorkspace with { Projects = updatedProjects };
        return (updatedPipeline, updatedHygiene, updatedMultiWorkspace);
    }

    private static Dictionary<string, (bool Available, string? Url, string? DisplayName)> BuildBoardsByWorkspace(
        PipelineResponse pipeline)
    {
        var map = new Dictionary<string, (bool Available, string? Url, string? DisplayName)>(StringComparer.OrdinalIgnoreCase);
        if (pipeline.ProjectBoards is not { Count: > 0 })
        {
            return map;
        }

        foreach (var board in pipeline.ProjectBoards)
        {
            if (string.IsNullOrWhiteSpace(board.WorkspaceId))
            {
                continue;
            }

            var wsKey = NormalizeWorkspace(board.WorkspaceId, "default");
            map[wsKey] = (board.Available, string.IsNullOrWhiteSpace(board.Url) ? null : board.Url, board.DisplayName);
        }

        return map;
    }

    private static bool TryResolveAvailableBoard(
        Dictionary<string, (bool Available, string? Url, string? DisplayName)> boardsByWorkspace,
        PipelineResponse pipeline,
        string workspaceId,
        out string? boardUrl,
        out string? displayName)
    {
        if (boardsByWorkspace.Count > 0)
        {
            if (boardsByWorkspace.TryGetValue(workspaceId, out var board) && board.Available)
            {
                boardUrl = board.Url ?? pipeline.ProjectBoardUrl;
                displayName = board.DisplayName;
                return true;
            }

            boardUrl = null;
            displayName = null;
            return false;
        }

        if (pipeline.ProjectBoardAvailable)
        {
            boardUrl = pipeline.ProjectBoardUrl;
            displayName = null;
            return true;
        }

        boardUrl = null;
        displayName = null;
        return false;
    }

    private static Dictionary<(string WorkspaceId, int IssueNumber), ActiveIssueInfo> BuildKanbanIssueIndex(
        IReadOnlyList<ActiveIssueInfo>? activeIssues,
        string fallbackWorkspace)
    {
        var index = new Dictionary<(string WorkspaceId, int IssueNumber), ActiveIssueInfo>();
        if (activeIssues is null || activeIssues.Count == 0)
        {
            return index;
        }

        foreach (var issue in activeIssues)
        {
            if (!string.IsNullOrWhiteSpace(issue.ItemKind) &&
                !string.Equals(issue.ItemKind, "Issue", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var wsId = NormalizeWorkspace(issue.WorkspaceId, fallbackWorkspace);
            var key = (wsId, issue.Number);
            if (!index.TryGetValue(key, out var existing) ||
                (!IsSyncedActiveStatus(existing.KanbanStatus) && IsSyncedActiveStatus(issue.KanbanStatus)))
            {
                index[key] = issue;
            }
        }

        return index;
    }

    private static bool IsSyncedActiveStatus(string? status) =>
        string.Equals(status?.Trim(), "In progress", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "In review", StringComparison.OrdinalIgnoreCase);

    private static bool IsDriftedStatus(string? status) =>
        string.Equals(status?.Trim(), "Ready", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "Planned", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status?.Trim(), "Backlog", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeWorkspace(string? workspaceId, string fallback) =>
        WorkspaceIdAliases.Normalize(string.IsNullOrWhiteSpace(workspaceId) ? fallback : workspaceId);

    [GeneratedRegex(@"(?:^|[\\/]|[-_])issue[-_](?<num>\d{1,6})(?:[-_/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitIssueSegmentRegex();

    [GeneratedRegex(@"^(?:feat|fix|perf|chore|docs|refactor|test|ci|build|style|ops|sec|hotfix|bug|task|slice|issue|codex|claude|antigravity)/(?:issue[-_])?(?<num>\d{1,6})(?:[-_/]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixedIssueBranchRegex();
}
