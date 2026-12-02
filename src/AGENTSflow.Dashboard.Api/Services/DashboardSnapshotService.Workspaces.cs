using System.Collections.Concurrent;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Multi-project (<c>workspace=all|&lt;configured-workspace-id&gt;</c>) views over the pipeline and hygiene sources.
/// Requests without a workspace keep the original single-project behavior untouched.
/// </summary>
public sealed partial class DashboardSnapshotService
{
    public const string AllWorkspaces = "all";

    private sealed record TimedEntry<T>(T Value, DateTimeOffset ExpiresAtUtc);

    private sealed record HygieneView(
        IReadOnlyList<WorktreeInfo> Worktrees,
        IReadOnlyList<BranchHygieneInfo> Branches,
        int StaleLocalBranchCount,
        int StaleRemoteBranchCount,
        SourceHealth Source);

    private readonly ConcurrentDictionary<string, TimedEntry<PipelineResponse>> _workspacePipelineCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, TimedEntry<HygieneView>> _workspaceHygieneCache =
        new(StringComparer.OrdinalIgnoreCase);

    private void ClearWorkspaceCaches()
    {
        _workspacePipelineCache.Clear();
        _workspaceHygieneCache.Clear();
    }

    /// <summary>
    /// Validates and normalizes a <c>workspace</c> query value. Returns <c>null</c> when omitted (legacy behavior),
    /// <c>"all"</c>, or a canonical configured workspace id (<c>agentsflow</c> is an alias for <c>agentsflow</c>).
    /// </summary>
    /// <exception cref="ArgumentException">The value does not match a configured workspace.</exception>
    public string? NormalizeWorkspace(string? workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
        {
            return null;
        }

        var trimmed = workspace.Trim().ToLowerInvariant();
        if (trimmed == AllWorkspaces)
        {
            return AllWorkspaces;
        }

        var canonical = CanonicalizeWorkspaceId(trimmed);
        var options = _optionsMonitor.CurrentValue;
        var known = ResolveWorkspaceTargets(options, _pathsProvider.GetResolvedPaths());
        var match = known.FirstOrDefault(w =>
            string.Equals(CanonicalizeWorkspaceId(w.WorkspaceId), canonical, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new ArgumentException(
                $"Unknown workspace '{workspace}'. Expected one of: all, {string.Join(", ", known.Select(w => w.WorkspaceId))}.",
                nameof(workspace));
        }

        return match.WorkspaceId;
    }

    /// <summary>
    /// Configured workspace ids (for startup diagnostics). Never throws; returns an empty list on resolution failure.
    /// </summary>
    public IReadOnlyList<string> GetConfiguredWorkspaceIds()
    {
        try
        {
            var options = _optionsMonitor.CurrentValue;
            return ResolveWorkspaceTargets(options, _pathsProvider.GetResolvedPaths()).Select(w => w.WorkspaceId).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<DashboardSnapshot> GetSnapshotAsync(
        bool forceRefresh,
        string? workspace,
        CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            _pathsProvider.Invalidate();
        }

        var selected = NormalizeWorkspace(workspace);
        var baseSnapshot = await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        if (selected is null)
        {
            return baseSnapshot;
        }

        var options = _optionsMonitor.CurrentValue;
        var paths = _pathsProvider.GetResolvedPaths();
        var targets = ResolveWorkspaceTargets(options, paths);

        var pipelineTask = GetWorkspacePipelineAsync(options, paths, targets, selected, forceRefresh, cancellationToken);
        var hygieneTask = GetWorkspaceHygieneViewAsync(options, paths, targets, selected, forceRefresh, cancellationToken);
        await Task.WhenAll(pipelineTask, hygieneTask).ConfigureAwait(false);

        var pipeline = pipelineTask.Result;
        var view = hygieneTask.Result;
        var baseHygiene = baseSnapshot.Hygiene;
        var hygiene = baseHygiene with
        {
            Worktrees = view.Worktrees,
            StaleWorktreeCount = view.Worktrees.Count(w => w.Status == "stale" && !w.IsDirty),
            Source = view.Source,
            Branches = view.Branches,
            StaleLocalBranchCount = view.StaleLocalBranchCount,
            StaleRemoteBranchCount = view.StaleRemoteBranchCount
        };

        var (overallStatus, warningCount) = ComputeOverallStatus(baseSnapshot.Monitors, baseSnapshot.Governance, pipeline, hygiene);
        return baseSnapshot with
        {
            Pipeline = pipeline,
            Hygiene = hygiene,
            OverallStatus = overallStatus,
            WarningCount = warningCount,
            SelectedWorkspaceId = selected,
            AvailableWorkspaces = BuildWorkspaceOptions(targets)
        };
    }

    public async Task<PipelineResponse> GetPipelineAsync(
        bool forceRefresh,
        string? workspace,
        CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            _pathsProvider.Invalidate();
        }

        var selected = NormalizeWorkspace(workspace);
        if (selected is null)
        {
            return await GetPipelineAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        }

        var options = _optionsMonitor.CurrentValue;
        var paths = _pathsProvider.GetResolvedPaths();
        var targets = ResolveWorkspaceTargets(options, paths);
        return await GetWorkspacePipelineAsync(options, paths, targets, selected, forceRefresh, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<HygieneResponse> GetHygieneAsync(
        bool forceRefresh,
        string? workspace,
        CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(forceRefresh, workspace, cancellationToken).ConfigureAwait(false);
        return snapshot.Hygiene;
    }

    private static string CanonicalizeWorkspaceId(string id) =>
        WorkspaceIdAliases.Normalize(id);

    private static IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> ResolveWorkspaceTargets(
        DashboardOptions options,
        ResolvedDashboardPaths paths)
    {
        var resolved = MultiWorkspaceProvider.ResolveWorkspaces(options, paths);
        return resolved
            .Select(w => w.GitHubProjectNumber > 0
                ? w
                : w with
                {
                    GitHubProjectOwner = options.GitHubProjectOwner,
                    GitHubProjectNumber = options.GitHubProjectNumber
                })
            .ToList();
    }

    private static IReadOnlyList<WorkspaceOptionInfo> BuildWorkspaceOptions(
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets) =>
        targets
            .Select(w => new WorkspaceOptionInfo(
                w.WorkspaceId,
                w.DisplayName,
                w.GitHubRepository,
                BuildBoardUrl(w),
                w.CodeWipLimit))
            .ToList();

    private static string? BuildBoardUrl(MultiWorkspaceProvider.ResolvedWorkspace w) =>
        w.GitHubProjectNumber > 0 && !string.IsNullOrWhiteSpace(w.GitHubProjectOwner)
            ? $"https://github.com/users/{w.GitHubProjectOwner}/projects/{w.GitHubProjectNumber}"
            : null;

    private static IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> SelectTargets(
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected) =>
        selected == AllWorkspaces
            ? targets
            : targets.Where(w => string.Equals(w.WorkspaceId, selected, StringComparison.OrdinalIgnoreCase)).ToList();

    private static string BuildWorkspaceCacheKey(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        string selected) =>
        $"{selected}|{BuildPipelineCacheKey(options)}|{BuildLocalCacheKey(paths, options)}";

    private async Task<PipelineResponse> GetWorkspacePipelineAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var key = BuildWorkspaceCacheKey(options, paths, selected);
        var now = DateTimeOffset.UtcNow;
        if (!forceRefresh && _workspacePipelineCache.TryGetValue(key, out var cached) && now < cached.ExpiresAtUtc)
        {
            return cached.Value;
        }

        var chosen = SelectTargets(targets, selected);
        var tasks = chosen.Select(async ws =>
        {
            var wsOptions = new DashboardOptions();
            wsOptions.CopyFrom(options);
            wsOptions.GitHubRepository = ws.GitHubRepository;
            wsOptions.GitHubProjectOwner = string.IsNullOrWhiteSpace(ws.GitHubProjectOwner)
                ? options.GitHubProjectOwner
                : ws.GitHubProjectOwner;
            wsOptions.GitHubProjectNumber = ws.GitHubProjectNumber;
            wsOptions.MonitoredRepositories = [ws.GitHubRepository];
            var response = await _pipelineProvider.GetPipelineAsync(wsOptions, cancellationToken).ConfigureAwait(false);
            return (Workspace: ws, Response: TagPipeline(response, ws));
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var merged = MergePipelines(results.Select(r => (r.Workspace, r.Response)).ToList(), selected, now);

        var ttl = Math.Max(5, options.GitHubCacheTtlSeconds);
        _workspacePipelineCache[key] = new TimedEntry<PipelineResponse>(merged, now.AddSeconds(ttl));
        return merged;
    }

    private static PipelineResponse TagPipeline(PipelineResponse response, MultiWorkspaceProvider.ResolvedWorkspace ws)
    {
        var id = ws.WorkspaceId;
        var name = ws.DisplayName;
        return response with
        {
            PullRequests = response.PullRequests.Select(p => p with { WorkspaceId = id, ProjectDisplayName = name }).ToList(),
            RecentlyMerged = response.RecentlyMerged.Select(p => p with { WorkspaceId = id, ProjectDisplayName = name }).ToList(),
            ActiveIssues = response.ActiveIssues.Select(i => i with { WorkspaceId = id, ProjectDisplayName = name }).ToList(),
            WorkflowRuns = response.WorkflowRuns?.Select(r => r with { WorkspaceId = id, ProjectDisplayName = name }).ToList()
        };
    }

    private static PipelineResponse MergePipelines(
        IReadOnlyList<(MultiWorkspaceProvider.ResolvedWorkspace Workspace, PipelineResponse Response)> parts,
        string selected,
        DateTimeOffset now)
    {
        var boards = parts
            .Select(p => new WorkspaceBoardLink(
                p.Workspace.WorkspaceId,
                p.Workspace.DisplayName,
                p.Response.ProjectBoardUrl ?? BuildBoardUrl(p.Workspace) ?? string.Empty,
                p.Response.ProjectBoardAvailable && !string.IsNullOrEmpty(p.Response.ProjectBoardUrl ?? BuildBoardUrl(p.Workspace))))
            .ToList();

        if (parts.Count == 1)
        {
            return parts[0].Response with { ProjectBoards = boards };
        }

        var statuses = parts.Select(p => p.Response.Source).ToList();
        var notices = parts
            .Where(p => !string.IsNullOrWhiteSpace(p.Response.Source.Notice))
            .Select(p => $"{p.Workspace.DisplayName}: {p.Response.Source.Notice}")
            .ToList();
        var source = AggregateWorkspaceSources(statuses, notices, now);

        var boardNotices = parts
            .Where(p => !string.IsNullOrWhiteSpace(p.Response.ProjectBoardNotice))
            .Select(p => $"{p.Workspace.DisplayName}: {p.Response.ProjectBoardNotice}")
            .ToList();

        var runSources = parts.Select(p => p.Response.WorkflowRunsSource).Where(s => s is not null).Select(s => s!).ToList();
        SourceHealth? runsSource = runSources.Count == 0
            ? null
            : AggregateWorkspaceSources(runSources, [], now);

        return new PipelineResponse(
            GeneratedAtUtc: now,
            Repository: selected,
            PullRequests: parts.SelectMany(p => p.Response.PullRequests)
                .OrderByDescending(p => p.UpdatedAtUtc)
                .ToList(),
            RecentlyMerged: parts.SelectMany(p => p.Response.RecentlyMerged)
                .OrderByDescending(p => p.MergedAtUtc ?? p.UpdatedAtUtc)
                .Take(10)
                .ToList(),
            ActiveIssues: parts.SelectMany(p => p.Response.ActiveIssues).ToList(),
            ProjectBoardAvailable: parts.Any(p => p.Response.ProjectBoardAvailable),
            ProjectBoardNotice: boardNotices.Count > 0 ? string.Join(" · ", boardNotices) : null,
            ProjectBoardUrl: null,
            Source: source,
            WorkflowRuns: parts.SelectMany(p => p.Response.WorkflowRuns ?? [])
                .OrderByDescending(r => r.CreatedAtUtc)
                .Take(20)
                .ToList(),
            WorkflowRunsSource: runsSource,
            ProjectBoards: boards);
    }

    private static SourceHealth AggregateWorkspaceSources(
        IReadOnlyList<SourceHealth> sources,
        IReadOnlyList<string> notices,
        DateTimeOffset now)
    {
        var notice = notices.Count > 0 ? string.Join(" · ", notices) : null;
        if (sources.Count > 0 && sources.All(s => s.Status == "unavailable"))
        {
            return new SourceHealth("unavailable", now, notice ?? "All project sources unavailable.");
        }

        if (sources.Any(s => s.Status is "degraded" or "unavailable"))
        {
            return new SourceHealth("degraded", now, notice, sources.Any(s => s.FromCache));
        }

        return new SourceHealth("ok", now, notice, sources.Any(s => s.FromCache));
    }

    private async Task<HygieneView> GetWorkspaceHygieneViewAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var key = BuildWorkspaceCacheKey(options, paths, selected);
        var now = DateTimeOffset.UtcNow;
        if (!forceRefresh && _workspaceHygieneCache.TryGetValue(key, out var cached) && now < cached.ExpiresAtUtc)
        {
            return cached.Value;
        }

        var pipeline = await GetWorkspacePipelineAsync(options, paths, targets, selected, forceRefresh: false, cancellationToken)
            .ConfigureAwait(false);

        var chosen = SelectTargets(targets, selected);
        var tasks = chosen.Select(async ws =>
        {
            var prs = pipeline.PullRequests
                .Where(p => string.Equals(p.WorkspaceId, ws.WorkspaceId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // RepoPath already passed PathWhitelistGuard inside workspace resolution; blank means blocked/unavailable.
            var wsPaths = paths with { MobaFlowRepoPath = ws.RepoPath, AgentsFlowRepoPath = string.Empty };
            var worktreeTask = _worktreeProvider.GetWorktreesAsync(wsPaths, prs, cancellationToken);
            var branchTask = _worktreeProvider.GetBranchHygieneAsync(wsPaths, prs, cancellationToken);
            await Task.WhenAll(worktreeTask, branchTask).ConfigureAwait(false);

            var (worktrees, source) = worktreeTask.Result;
            var (branches, _, _) = branchTask.Result;
            if (!string.IsNullOrWhiteSpace(ws.PathNotice) && source.Status != "ok")
            {
                source = source with { Notice = $"{ws.DisplayName}: {ws.PathNotice}" };
            }
            else if (source.Status != "ok")
            {
                source = source with { Notice = $"{ws.DisplayName}: {source.Notice}" };
            }

            return (
                Workspace: ws,
                Worktrees: worktrees
                    .Select(w => w with { WorkspaceId = ws.WorkspaceId, ProjectDisplayName = ws.DisplayName })
                    .ToList(),
                Branches: branches
                    .Select(b => b with
                    {
                        Repository = ws.DisplayName,
                        WorkspaceId = ws.WorkspaceId,
                        ProjectDisplayName = ws.DisplayName
                    })
                    .ToList(),
                Source: source);
        }).ToArray();

        var parts = await Task.WhenAll(tasks).ConfigureAwait(false);
        var order = targets.Select((w, i) => (w.WorkspaceId, i)).ToDictionary(x => x.WorkspaceId, x => x.i, StringComparer.OrdinalIgnoreCase);
        int Order(string? id) => id is not null && order.TryGetValue(id, out var i) ? i : int.MaxValue;

        var worktreesAll = parts
            .SelectMany(p => p.Worktrees)
            .OrderBy(w => w.Status switch
            {
                "stale" when !w.IsDirty => 0,
                "stale" => 1,
                "active" => 2,
                _ => 3
            })
            .ThenBy(w => Order(w.WorkspaceId))
            .ThenBy(w => w.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var branchesAll = parts
            .SelectMany(p => p.Branches)
            .OrderBy(b => b.Status == "stale" ? 0 : 1)
            .ThenBy(b => b.Scope == "local" ? 0 : 1)
            .ThenBy(b => Order(b.WorkspaceId))
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sourceNotices = parts
            .Where(p => !string.IsNullOrWhiteSpace(p.Source.Notice))
            .Select(p => p.Source.Notice!)
            .ToList();
        var view = new HygieneView(
            worktreesAll,
            branchesAll,
            branchesAll.Count(b => b.Status == "stale" && b.Scope == "local"),
            branchesAll.Count(b => b.Status == "stale" && b.Scope == "remote"),
            parts.Length == 1
                ? parts[0].Source
                : AggregateWorkspaceSources(parts.Select(p => p.Source).ToList(), sourceNotices, now));

        var ttl = Math.Max(1, options.LocalCacheTtlSeconds);
        _workspaceHygieneCache[key] = new TimedEntry<HygieneView>(view, now.AddSeconds(ttl));
        return view;
    }
}
