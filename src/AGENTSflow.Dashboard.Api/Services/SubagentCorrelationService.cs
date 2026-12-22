using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Correlates live active subagents, active git worktrees (<c>feat/&lt;N&gt;-*</c>, <c>issue-&lt;N&gt;-*</c>),
/// active SwarmBus locks, and strictly non-expired <c>agent_sessions</c> onto active Kanban issue cards.
/// </summary>
public static partial class SubagentCorrelationService
{
    public static PipelineResponse CorrelatePipeline(
        PipelineResponse pipeline,
        MonitorsResponse monitors,
        HygieneResponse hygiene,
        SwarmBusResponse? swarmBus,
        MultiWorkspaceSummary? multiWorkspace,
        string? defaultWorkspaceId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(hygiene);

        if (pipeline.ActiveIssues.Count == 0)
        {
            return pipeline;
        }

        var fallbackWorkspace = NormalizeWorkspace(defaultWorkspaceId);
        var monitorSubAgents = monitors.Monitors
            .SelectMany(static m => m.ActiveSubAgents ?? [])
            .ToList();

        var worktrees = CollectWorktrees(hygiene, multiWorkspace, fallbackWorkspace);
        var activeLocks = (swarmBus?.ActiveLocks ?? [])
            .Where(l => l.ExpiresAtUtc > now)
            .ToList();

        var activeSessions = (swarmBus?.Sessions ?? [])
            .Where(s => IsSessionStrictlyActive(s, now))
            .ToList();

        var openIssueNumbersByWs = pipeline.ActiveIssues
            .Where(static i => !IsTerminalState(i.GitHubState))
            .Select(i => (WorkspaceId: NormalizeWorkspace(i.WorkspaceId, fallbackWorkspace), i.Number))
            .Distinct()
            .ToList();

        var isSingleWorkspaceDeployment = multiWorkspace is null || multiWorkspace.Projects.Count <= 1;

        var correlatedIssues = new List<ActiveIssueInfo>(pipeline.ActiveIssues.Count);
        foreach (var issue in pipeline.ActiveIssues)
        {
            if (IsTerminalState(issue.GitHubState))
            {
                correlatedIssues.Add(issue.ActiveSubAgents is { Count: > 0 }
                    ? issue with { ActiveSubAgents = [] }
                    : issue);
                continue;
            }

            var issueWs = NormalizeWorkspace(issue.WorkspaceId, fallbackWorkspace);
            var matchedWorktrees = FindMatchingWorktrees(worktrees, issue, issueWs);
            var matchedLocks = FindMatchingLocks(activeLocks, issue, issueWs, fallbackWorkspace);
            var isUniqueIssueNumberAcrossOpen = openIssueNumbersByWs.Count(x => x.Number == issue.Number) == 1;

            var matched = new List<ActiveSubAgentInfo>();
            var evidenceSuffix = BuildEvidenceSuffix(matchedWorktrees.Count > 0, matchedLocks.Count > 0);

            AddMatchedMonitorSubAgents(
                matched,
                monitorSubAgents,
                issue,
                issueWs,
                isSingleWorkspaceDeployment && isUniqueIssueNumberAcrossOpen,
                evidenceSuffix);

            AddMatchedSessions(
                matched,
                activeSessions,
                matchedLocks,
                issue,
                issueWs,
                fallbackWorkspace,
                evidenceSuffix);

            correlatedIssues.Add(issue with
            {
                ActiveSubAgents = matched.Count > 0 ? matched : null
            });
        }

        return pipeline with { ActiveIssues = correlatedIssues };
    }

    private static void AddMatchedMonitorSubAgents(
        List<ActiveSubAgentInfo> matched,
        IReadOnlyList<ActiveSubAgentInfo> monitorSubAgents,
        ActiveIssueInfo issue,
        string issueWs,
        bool isUniqueIssueNumberAcrossOpen,
        string evidenceSuffix)
    {
        foreach (var sub in monitorSubAgents)
        {
            var resolvedIssueNumber = sub.IssueNumber ??
                (string.Equals(sub.EvidenceSource, "Codex", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : ParseIssueReferenceFromText(sub.Role));
            if (resolvedIssueNumber != issue.Number)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(sub.WorkspaceId))
            {
                var subWs = NormalizeWorkspace(sub.WorkspaceId);
                if (!string.Equals(subWs, issueWs, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            else if (!isUniqueIssueNumberAcrossOpen)
            {
                // Fail closed when workspace is omitted and multiple workspaces share the same issue number.
                continue;
            }

            if (matched.Any(existing => string.Equals(existing.ConversationId, sub.ConversationId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var updatedSource = string.IsNullOrEmpty(evidenceSuffix)
                ? sub.EvidenceSource
                : $"{sub.EvidenceSource}{evidenceSuffix}";
            matched.Add(sub with
            {
                WorkspaceId = issueWs,
                IssueNumber = resolvedIssueNumber,
                EvidenceSource = updatedSource
            });
        }
    }

    private static void AddMatchedSessions(
        List<ActiveSubAgentInfo> matched,
        IReadOnlyList<SwarmBusSessionInfo> activeSessions,
        IReadOnlyList<SwarmBusLockInfo> matchedLocks,
        ActiveIssueInfo issue,
        string issueWs,
        string fallbackWorkspace,
        string evidenceSuffix)
    {
        foreach (var session in activeSessions)
        {
            var sessionWs = NormalizeWorkspace(session.WorkspaceId, fallbackWorkspace);
            if (!string.Equals(sessionWs, issueWs, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var branchIssue = ParseIssueNumberFromWorktree(session.Branch, null);
            var agentIssue = ParseIssueNumberFromAgent(session.Agent);
            var activityIssue = !session.IssueNumber.HasValue && !branchIssue.HasValue && !agentIssue.HasValue
                ? ParseIssueReferenceFromText(session.Activity)
                : null;

            // Reject conflicting issue metadata across session fields rather than fanning out to multiple cards.
            if (session.IssueNumber.HasValue && session.IssueNumber.Value != issue.Number)
            {
                continue;
            }

            if (branchIssue.HasValue && branchIssue.Value != issue.Number)
            {
                continue;
            }

            if (agentIssue.HasValue && agentIssue.Value != issue.Number)
            {
                continue;
            }

            var linkedPrNumbers = issue.LinkedPullRequests.Select(static p => p.Number).ToHashSet();
            var matchesSpecificLock = matchedLocks.Any(l =>
                string.Equals(l.Agent, session.Agent, StringComparison.OrdinalIgnoreCase) &&
                (ParseIssueNumberFromAgent(l.Agent) == issue.Number ||
                 (l.PrNumber.HasValue && linkedPrNumbers.Contains(l.PrNumber.Value))));
            var matchesIssue = session.IssueNumber == issue.Number ||
                               branchIssue == issue.Number ||
                               agentIssue == issue.Number ||
                               activityIssue == issue.Number ||
                               matchesSpecificLock;

            if (!matchesIssue)
            {
                continue;
            }

            var (normModel, normProfile) = ResolveModelAndProfile(session.Model, session.Agent);
            var sessionId = string.IsNullOrWhiteSpace(session.SessionId) ? $"session:{issueWs}:{session.Agent}" : session.SessionId;
            var shortId = session.Agent.Length > 18 ? session.Agent[..18] : session.Agent;

            if (matched.Any(m =>
                    string.Equals(m.ConversationId, sessionId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.ShortId, shortId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var role = !string.IsNullOrWhiteSpace(session.Activity)
                ? session.Activity.Trim()
                : session.Agent;

            matched.Add(new ActiveSubAgentInfo(
                ConversationId: sessionId,
                ShortId: shortId,
                Model: normModel,
                Profile: normProfile,
                Role: role,
                Status: "Active",
                WorkspaceId: issueWs,
                IssueNumber: issue.Number,
                EvidenceSource: $"SwarmBus Session{evidenceSuffix}"));
        }
    }
}
