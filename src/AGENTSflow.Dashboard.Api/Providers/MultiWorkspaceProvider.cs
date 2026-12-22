using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Aggregates local git activity (worktrees + 24h commits) and SwarmBus v2.1 state across
/// configured workspaces strictly read-only.
/// </summary>
public sealed partial class MultiWorkspaceProvider
{
    internal const int SystemAuditCadenceCommitThreshold = 8;
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RecentMessageActivityWindow = TimeSpan.FromMinutes(10);

    private static readonly SeatTemplate[] CanonicalSeats =
    [
        new SeatTemplate("codex", "ChatGPT Codex", SwarmRoleCatalog.Systems, "ChatGPT Codex", "GPT-6.2 Sol"),
        new SeatTemplate("claude-opus", "Claude Code", SwarmRoleCatalog.Architect, "Claude Code", "Claude Opus 5.6"),
        new SeatTemplate("antigravity-gemini", "Antigravity", SwarmRoleCatalog.Creative, "Antigravity", "Gemini 4 Neon")
    ];

    private readonly ICommandRunner _commandRunner;

    public MultiWorkspaceProvider(ICommandRunner commandRunner)
    {
        _commandRunner = commandRunner;
    }

    public async Task<MultiWorkspaceSummary> GetMultiWorkspaceAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;

        var resolvedWorkspaces = ResolveWorkspaces(options, paths);
        var totalPods = resolvedWorkspaces.Count;
        var sessions = swarmBus?.Sessions ?? [];
        var projectsState = swarmBus?.Projects ?? [];
        var queuedIdeas = swarmBus?.QueuedIdeas ?? [];
        var activeLocks = swarmBus?.ActiveLocks ?? [];
        var recentMessages = swarmBus?.RecentMessages ?? [];
        var allSubTasks = swarmBus?.SubTasks ?? [];

        var matchedProjectStates = resolvedWorkspaces
            .Select(ws => projectsState.FirstOrDefault(p => WorkspaceMatches(p.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods)))
            .ToArray();

        var gitTasks = resolvedWorkspaces
            .Select((ws, idx) => InspectWorkspaceGitAsync(ws, matchedProjectStates[idx], cancellationToken))
            .ToArray();

        var gitResults = await Task.WhenAll(gitTasks).ConfigureAwait(false);

        var pods = new List<WorkspaceProjectPodInfo>(resolvedWorkspaces.Count);
        var allShipped24h = new List<ShippedCommitInfo>();
        var totalCommits24h = 0;
        var activeWorkspacesWithCommits = 0;
        var podNotices = new List<string>();

        for (var i = 0; i < resolvedWorkspaces.Count; i++)
        {
            var ws = resolvedWorkspaces[i];
            var git = gitResults[i];
            var wsProjectState = matchedProjectStates[i];

            if (git.Commits24hCount > 0)
            {
                activeWorkspacesWithCommits++;
                totalCommits24h += git.Commits24hCount;
            }

            if (git.Shipped24h.Count > 0)
            {
                allShipped24h.AddRange(git.Shipped24h);
            }

            if (!string.IsNullOrWhiteSpace(git.StatusNotice))
            {
                podNotices.Add($"{ws.DisplayName}: {git.StatusNotice}");
            }

            var pod = BuildWorkspacePodFromSwarmBus(
                ws,
                wsProjectState,
                sessions,
                queuedIdeas,
                activeLocks,
                recentMessages,
                allSubTasks,
                totalPods,
                now,
                git.RepoAvailable,
                git.HeadShort,
                git.HeadSubject,
                git.HeadCommittedAtUtc,
                git.ActiveWorktrees,
                git.Commits24hCount,
                git.StatusNotice,
                git.CommitsSinceLastAudit);
            pods.Add(pod);
        }

        var orderedCommits = allShipped24h
            .OrderByDescending(static c => c.CommittedAtUtc)
            .ToList();

        var crossProjectMessages = recentMessages
            .Where(static m =>
                m.Topic.Contains("cross-project", StringComparison.OrdinalIgnoreCase) ||
                m.Topic.Contains("cross-workspace", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var availableRepoCount = pods.Count(static p => p.RepoAvailable);
        var source = podNotices.Count > 0
            ? new SourceHealth("degraded", now, string.Join(" · ", podNotices))
            : availableRepoCount > 0 || swarmBus?.Source.Status == "ok"
                ? new SourceHealth("ok", now)
                : new SourceHealth("degraded", now, "No local workspace repositories available.");

        return new MultiWorkspaceSummary(
            GeneratedAtUtc: now,
            Projects: pods,
            RecentShipped24h: orderedCommits,
            TotalCommits24h: totalCommits24h,
            ActiveWorkspaces24h: activeWorkspacesWithCommits,
            CrossProjectMessages: crossProjectMessages,
            Source: source);
    }

    /// <summary>
    /// Recomputes SwarmBus-backed seats, locks, subtasks, queued ideas, and cross-project messages
    /// in-memory against an already-scanned <see cref="MultiWorkspaceSummary"/> without spawning git.
    /// </summary>
    public MultiWorkspaceSummary RefreshWithSwarmBus(
        MultiWorkspaceSummary existing,
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(existing);

        var resolvedWorkspaces = ResolveWorkspaces(options, paths);
        var totalPods = Math.Max(resolvedWorkspaces.Count, existing.Projects.Count);
        var sessions = swarmBus?.Sessions ?? [];
        var projectsState = swarmBus?.Projects ?? [];
        var queuedIdeas = swarmBus?.QueuedIdeas ?? [];
        var activeLocks = swarmBus?.ActiveLocks ?? [];
        var recentMessages = swarmBus?.RecentMessages ?? [];
        var allSubTasks = swarmBus?.SubTasks ?? [];

        var updatedPods = new List<WorkspaceProjectPodInfo>(existing.Projects.Count);
        foreach (var existingPod in existing.Projects)
        {
            var resolved = resolvedWorkspaces.FirstOrDefault(w =>
                string.Equals(w.WorkspaceId, existingPod.WorkspaceId, StringComparison.OrdinalIgnoreCase));
            var isDefault = resolved?.IsDefault ?? existing.Projects.Count <= 1;
            var ws = resolved ?? new ResolvedWorkspace(
                existingPod.WorkspaceId,
                existingPod.DisplayName,
                string.Empty,
                existingPod.GitHubRepository,
                isDefault,
                existingPod.StatusNotice,
                string.Empty,
                0,
                3);
            var wsProjectState = projectsState.FirstOrDefault(p =>
                WorkspaceMatches(p.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods));
            var resolvedAuditBaseline = wsProjectState?.LastAuditSha;
            var baselineUnchanged = string.IsNullOrWhiteSpace(resolvedAuditBaseline)
                ? string.IsNullOrWhiteSpace(existingPod.LastAuditSha) && existingPod.LastAuditAtUtc == wsProjectState?.LastAuditAtUtc
                : string.Equals(existingPod.LastAuditSha, resolvedAuditBaseline, StringComparison.OrdinalIgnoreCase);
            var alignedCommitsSinceAudit = baselineUnchanged ? existingPod.CommitsSinceLastAudit : null;

            updatedPods.Add(BuildWorkspacePodFromSwarmBus(
                ws,
                wsProjectState,
                sessions,
                queuedIdeas,
                activeLocks,
                recentMessages,
                allSubTasks,
                totalPods,
                now,
                existingPod.RepoAvailable,
                existingPod.HeadShort,
                existingPod.HeadSubject,
                existingPod.HeadCommittedAtUtc,
                existingPod.ActiveWorktrees,
                existingPod.Commits24hCount,
                existingPod.StatusNotice,
                alignedCommitsSinceAudit));
        }

        var crossProjectMessages = recentMessages
            .Where(static m =>
                m.Topic.Contains("cross-project", StringComparison.OrdinalIgnoreCase) ||
                m.Topic.Contains("cross-workspace", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return existing with
        {
            GeneratedAtUtc = now,
            Projects = updatedPods,
            CrossProjectMessages = crossProjectMessages
        };
    }

    private static WorkspaceProjectPodInfo BuildWorkspacePodFromSwarmBus(
        ResolvedWorkspace ws,
        SwarmBusProjectStateInfo? wsProjectState,
        IReadOnlyList<SwarmBusSessionInfo> sessions,
        IReadOnlyList<SwarmBusIdeaInfo> queuedIdeas,
        IReadOnlyList<SwarmBusLockInfo> activeLocks,
        IReadOnlyList<SwarmBusMessageInfo> recentMessages,
        IReadOnlyList<ProjectSubTaskInfo> allSubTasks,
        int totalPods,
        DateTimeOffset now,
        bool repoAvailable,
        string? headShort,
        string? headSubject,
        DateTimeOffset? headCommittedAtUtc,
        IReadOnlyList<WorktreeInfo> activeWorktrees,
        int commits24hCount,
        string? statusNotice,
        int? commitsSinceLastAudit)
    {
        var wsSessions = sessions
            .Where(s => WorkspaceMatches(s.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
            .ToList();
        var wsIdeas = queuedIdeas
            .Where(idea => WorkspaceMatches(idea.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
            .OrderBy(static idea => idea.Priority)
            .ThenBy(static idea => idea.Id)
            .ToList();
        var wsLocks = activeLocks
            .Where(l => WorkspaceMatches(l.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
            .ToList();
        var wsMessages = recentMessages
            .Where(m => WorkspaceMatches(m.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
            .ToList();

        var seats = BuildSeats(wsSessions, wsProjectState, wsLocks, wsMessages, now);
        var wsSubTasks = allSubTasks
            .Where(t => WorkspaceMatches(t.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
            .OrderBy(static t => string.Equals(t.Status, "done", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(static t => t.UpdatedAtUtc)
            .ThenByDescending(static t => t.Id)
            .ToList();
        var familyCoverage = BuildFamilyCoverage(wsSubTasks, wsSessions);

        return new WorkspaceProjectPodInfo(
            WorkspaceId: ws.WorkspaceId,
            DisplayName: ws.DisplayName,
            GitHubRepository: ws.GitHubRepository,
            RepoAvailable: repoAvailable,
            HeadShort: headShort,
            HeadSubject: headSubject,
            HeadCommittedAtUtc: headCommittedAtUtc,
            ActiveGoal: wsProjectState?.ActiveGoal,
            CurrentSlice: wsProjectState?.CurrentSlice,
            LeadAgent: wsProjectState?.LeadAgent,
            IsLeadActive: wsProjectState?.IsLeadActive ?? false,
            Decisions: wsProjectState?.Decisions ?? [],
            Seats: seats,
            ActiveWorktrees: activeWorktrees,
            ActiveLockCount: wsLocks.Count,
            QueuedIdeaCount: wsIdeas.Count,
            QueuedIdeas: wsIdeas,
            Commits24hCount: commits24hCount,
            StatusNotice: statusNotice,
            ActiveSubTasks: wsSubTasks,
            FamilyCoverage: familyCoverage,
            RoundState: wsProjectState?.RoundState,
            LastAuditSha: wsProjectState?.LastAuditSha,
            LastAuditAtUtc: wsProjectState?.LastAuditAtUtc,
            CommitsSinceLastAudit: commitsSinceLastAudit,
            AuditDue: commitsSinceLastAudit is >= SystemAuditCadenceCommitThreshold);
    }

    internal static TriFamilyCoverageInfo BuildFamilyCoverage(
        IReadOnlyList<ProjectSubTaskInfo> subTasks,
        IReadOnlyList<SwarmBusSessionInfo> sessions)
    {
        var openAi = false;
        var claude = false;
        var gemini = false;

        foreach (var task in subTasks)
        {
            switch (task.AssignedFamily?.Trim().ToLowerInvariant())
            {
                case "openai": openAi = true; break;
                case "claude": claude = true; break;
                case "gemini": gemini = true; break;
            }
        }

        foreach (var session in sessions)
        {
            if (string.Equals(session.EffectiveState, "idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var model = session.Model ?? string.Empty;
            if (model.Contains("gpt", StringComparison.OrdinalIgnoreCase) ||
                model.Contains("codex", StringComparison.OrdinalIgnoreCase))
            {
                openAi = true;
            }
            else if (model.Contains("claude", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("opus", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("sonnet", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("haiku", StringComparison.OrdinalIgnoreCase))
            {
                claude = true;
            }
            else if (model.Contains("gemini", StringComparison.OrdinalIgnoreCase))
            {
                gemini = true;
            }
        }

        var risk = "M";
        if (subTasks.Count > 0)
        {
            risk = subTasks.Any(static t => string.Equals(t.RiskClass, "H", StringComparison.OrdinalIgnoreCase)) ? "H"
                : subTasks.All(static t => string.Equals(t.RiskClass, "L", StringComparison.OrdinalIgnoreCase)) ? "L"
                : "M";
        }

        return new TriFamilyCoverageInfo(openAi, claude, gemini, risk);
    }

    private static List<VirtualMasterSeatInfo> BuildSeats(
        List<SwarmBusSessionInfo> wsSessions,
        SwarmBusProjectStateInfo? wsProjectState,
        List<SwarmBusLockInfo> wsLocks,
        List<SwarmBusMessageInfo> wsMessages,
        DateTimeOffset now)
    {
        var leadSeatId = wsProjectState is { IsLeadActive: true }
            ? MapAgentToSeatId(wsProjectState.LeadAgent)
            : null;

        var seats = new List<VirtualMasterSeatInfo>(CanonicalSeats.Length);
        foreach (var template in CanonicalSeats)
        {
            var session = wsSessions
                .Where(s => string.Equals(MapAgentToSeatId(s.Agent), template.SeatId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(static s => !s.EffectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(static s => s.UpdatedAtUtc)
                .FirstOrDefault();

            var seatLocks = wsLocks
                .Where(l => string.Equals(MapAgentToSeatId(l.Agent), template.SeatId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var activeLockCount = seatLocks.Count;
            var isLead = string.Equals(leadSeatId, template.SeatId, StringComparison.OrdinalIgnoreCase);
            var model = !string.IsNullOrWhiteSpace(session?.Model) ? session.Model! : template.DefaultModel;
            var effectiveState = session?.EffectiveState ?? "idle";
            var activity = session?.Activity;
            var lastUpdatedUtc = session?.UpdatedAtUtc;

            if (activeLockCount > 0 && effectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
            {
                effectiveState = "building";
                activity = $"Holding {activeLockCount} path lock(s)";
                lastUpdatedUtc ??= seatLocks.Max(static l => l.ClaimedAtUtc);
            }
            else if (effectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
            {
                var cutoff = now - RecentMessageActivityWindow;
                var recentMsg = wsMessages
                    .Where(m =>
                        string.Equals(MapAgentToSeatId(m.Sender), template.SeatId, StringComparison.OrdinalIgnoreCase) &&
                        m.CreatedAtUtc >= cutoff)
                    .OrderByDescending(static m => m.CreatedAtUtc)
                    .FirstOrDefault();

                if (recentMsg is not null)
                {
                    activity = $"[{recentMsg.Topic}] -> {recentMsg.Recipient}";
                    if (!lastUpdatedUtc.HasValue || recentMsg.CreatedAtUtc > lastUpdatedUtc.Value)
                    {
                        lastUpdatedUtc = recentMsg.CreatedAtUtc;
                    }
                }
            }

            seats.Add(new VirtualMasterSeatInfo(
                SeatId: template.SeatId,
                Tool: template.Tool,
                Profile: template.Profile,
                DisplayName: template.DisplayName,
                Model: model,
                EffectiveState: effectiveState,
                IsLead: isLead,
                Activity: activity,
                IssueNumber: session?.IssueNumber,
                Branch: session?.Branch,
                ActiveLockCount: activeLockCount,
                LastUpdatedUtc: lastUpdatedUtc));
        }

        return seats;
    }

    private static string? MapAgentToSeatId(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return null;
        }

        var lower = agent.Trim().ToLowerInvariant();
        if (lower.Contains("antigravity", StringComparison.Ordinal) || lower.Contains("gemini", StringComparison.Ordinal))
        {
            return "antigravity-gemini";
        }

        if (lower.Contains("codex", StringComparison.Ordinal) ||
            lower.Contains("chatgpt", StringComparison.Ordinal) ||
            lower.Contains("gpt", StringComparison.Ordinal))
        {
            return "codex";
        }

        return lower.Contains("claude", StringComparison.Ordinal) || lower.Contains("opus", StringComparison.Ordinal)
            ? "claude-opus"
            : null;
    }

    private sealed record SeatTemplate(
        string SeatId,
        string Tool,
        string Profile,
        string DisplayName,
        string DefaultModel);
}
