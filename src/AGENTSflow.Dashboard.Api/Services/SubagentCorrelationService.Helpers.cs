using System.Globalization;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.Dashboard.Api.Services;

public static partial class SubagentCorrelationService
{
    internal static bool IsSessionStrictlyActive(SwarmBusSessionInfo session, DateTimeOffset now) =>
        session.ActivityExpiresUtc.HasValue &&
        session.ActivityExpiresUtc.Value > now &&
        !string.Equals(session.EffectiveState, "idle", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(session.State, "idle", StringComparison.OrdinalIgnoreCase);

    internal static int? ParseIssueNumberFromWorktree(string? branch, string? folderName)
    {
        if (!string.IsNullOrWhiteSpace(branch))
        {
            var branchMatch = BranchIssueRegex().Match(branch.Trim());
            if (branchMatch.Success &&
                int.TryParse(branchMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var branchNum) &&
                branchNum > 0)
            {
                return branchNum;
            }
        }

        if (!string.IsNullOrWhiteSpace(folderName))
        {
            var folderMatch = FolderIssueRegex().Match(folderName.Trim());
            if (folderMatch.Success &&
                int.TryParse(folderMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var folderNum) &&
                folderNum > 0)
            {
                return folderNum;
            }
        }

        return null;
    }

    internal static int? ParseIssueNumberFromAgent(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return null;
        }

        var match = AgentIssueRegex().Match(agent.Trim());
        return match.Success &&
               int.TryParse(match.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
               num > 0
            ? num
            : null;
    }

    internal static int? ParseIssueReferenceFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var branchOrFolder = TextBranchOrFolderIssueRegex().Match(text);
        if (branchOrFolder.Success &&
            int.TryParse(branchOrFolder.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var branchNum) &&
            branchNum > 0)
        {
            return branchNum;
        }

        var explicitRef = TextExplicitIssueRegex().Match(text);
        return explicitRef.Success &&
               int.TryParse(explicitRef.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var refNum) &&
               refNum > 0
            ? refNum
            : null;
    }

    private static List<WorktreeInfo> CollectWorktrees(
        HygieneResponse hygiene,
        MultiWorkspaceSummary? multiWorkspace,
        string fallbackWorkspace)
    {
        var list = new List<WorktreeInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<WorktreeInfo> source, string? overrideWs)
        {
            foreach (var wt in source)
            {
                if (wt.IsMain || string.Equals(wt.Branch, "main", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ws = NormalizeWorkspace(wt.WorkspaceId ?? overrideWs, fallbackWorkspace);
                var key = $"{ws}|{wt.Branch}|{wt.FolderName}";
                if (seen.Add(key))
                {
                    list.Add(wt with { WorkspaceId = ws });
                }
            }
        }

        AddRange(hygiene.Worktrees, null);
        if (multiWorkspace?.Projects is { Count: > 0 } pods)
        {
            foreach (var pod in pods)
            {
                AddRange(pod.ActiveWorktrees, pod.WorkspaceId);
            }
        }

        return list;
    }

    private static List<WorktreeInfo> FindMatchingWorktrees(
        IReadOnlyList<WorktreeInfo> worktrees,
        ActiveIssueInfo issue,
        string issueWs)
    {
        var linkedPrNumbers = issue.LinkedPullRequests.Select(static p => p.Number).ToHashSet();
        var matches = new List<WorktreeInfo>();

        foreach (var wt in worktrees)
        {
            if (!string.Equals(wt.WorkspaceId, issueWs, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parsedIssue = ParseIssueNumberFromWorktree(wt.Branch, wt.FolderName);
            var matchesPr = wt.LinkedPrNumber.HasValue && linkedPrNumbers.Contains(wt.LinkedPrNumber.Value);
            if (parsedIssue == issue.Number || matchesPr)
            {
                matches.Add(wt);
            }
        }

        return matches;
    }

    private static List<SwarmBusLockInfo> FindMatchingLocks(
        IReadOnlyList<SwarmBusLockInfo> activeLocks,
        ActiveIssueInfo issue,
        string issueWs,
        string fallbackWorkspace)
    {
        var linkedPrNumbers = issue.LinkedPullRequests.Select(static p => p.Number).ToHashSet();
        var matches = new List<SwarmBusLockInfo>();

        foreach (var lockInfo in activeLocks)
        {
            var lockWs = NormalizeWorkspace(lockInfo.WorkspaceId, fallbackWorkspace);
            if (!string.Equals(lockWs, issueWs, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var matchesAgentIssue = ParseIssueNumberFromAgent(lockInfo.Agent) == issue.Number;
            var matchesPr = lockInfo.PrNumber.HasValue && linkedPrNumbers.Contains(lockInfo.PrNumber.Value);
            var matchesLockedArea = issue.LockedAreas.Count > 0 &&
                                    issue.LockedAreas.Any(area =>
                                        !string.IsNullOrWhiteSpace(area) &&
                                        PathPatternMatcher.LocksOverlap(issueWs, area, issueWs, lockInfo.PathPattern));

            if (matchesAgentIssue || matchesPr || matchesLockedArea)
            {
                matches.Add(lockInfo);
            }
        }

        return matches;
    }

    private static (string Model, string Profile) ResolveModelAndProfile(string? rawModel, string? agent)
    {
        var candidate = !string.IsNullOrWhiteSpace(rawModel) ? rawModel : agent;
        var fallback = (agent ?? string.Empty).ToLowerInvariant() switch
        {
            var a when a.Contains("codex", StringComparison.Ordinal) || a.Contains("gpt", StringComparison.Ordinal) => "GPT-6.2-sol",
            var a when a.Contains("claude", StringComparison.Ordinal) || a.Contains("opus", StringComparison.Ordinal) => "Claude Opus 5.5",
            var a when a.Contains("hydrogen", StringComparison.Ordinal) => "Gemini 4 Hydrogen",
            _ => "Gemini 4 Carbon"
        };
        return SubAgentModelCatalog.Normalize(candidate, fallback);
    }

    private static string BuildEvidenceSuffix(bool hasWorktree, bool hasLock) => (hasWorktree, hasLock) switch
    {
        (true, true) => " + Worktree + SwarmBus Lock",
        (true, false) => " + Worktree",
        (false, true) => " + SwarmBus Lock",
        _ => string.Empty
    };

    private static bool IsTerminalState(string? gitHubState) =>
        string.Equals(gitHubState, "CLOSED", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(gitHubState, "MERGED", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeWorkspace(string? workspaceId, string fallback = "default") =>
        WorkspaceIdAliases.Normalize(string.IsNullOrWhiteSpace(workspaceId) ? fallback : workspaceId);

    [GeneratedRegex(@"^(?:(?:feat|fix|chore|docs|refactor|test|ci|build|issue|codex|claude|antigravity)/)(?:issue[-_])?(?<num>\d{1,6})(?:[-/]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BranchIssueRegex();

    [GeneratedRegex(@"(?:^|[\\/]|-)issue[-_](?<num>\d{1,6})(?:[-_]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FolderIssueRegex();

    [GeneratedRegex(@"(?:^|[-_])issue[-_](?<num>\d{1,6})(?:[-_]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AgentIssueRegex();

    [GeneratedRegex(@"(?:(?:feat|fix|chore|docs|refactor|test|ci|build|issue)/(?:issue[-_])?|(?:^|[\\/\s`""'(:\[])(?:[a-z0-9_\-]+-)?issue[-_])(?<num>\d{1,6})(?=[-_/\\\s`""'),.:;\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TextBranchOrFolderIssueRegex();

    [GeneratedRegex(@"\b(?:Closes|Fixes|Resolves|Refs?|References|Tracks|Addresses|Related\s+to|Part\s+of|Issue)\s*:?\s*#?(?<num>\d{1,6})\b|\b(?:See|For|On|About)\s+#(?<num>\d{1,6})\b|\(\s*#(?<num>\d{1,6})\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TextExplicitIssueRegex();
}
