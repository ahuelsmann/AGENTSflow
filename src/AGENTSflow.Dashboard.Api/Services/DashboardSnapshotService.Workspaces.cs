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

    private sealed record TimedEntry<T>(T Value, DateTimeOffset ExpiresAtUtc, long Generation = 0, long DefaultGeneration = 0);

    internal sealed record HygieneView(
        IReadOnlyList<WorktreeInfo> Worktrees,
        IReadOnlyList<BranchHygieneInfo> Branches,
        int StaleLocalBranchCount,
        int StaleRemoteBranchCount,
        SourceHealth Source,
        long PipelineGeneration,
        DateTimeOffset GeneratedAtUtc,
        PipelineResponse? Pipeline = null);

    private readonly ConcurrentDictionary<string, TimedEntry<PipelineResponse>> _workspacePipelineCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, TimedEntry<HygieneView>> _workspaceHygieneCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _workspaceHygieneLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private SemaphoreSlim GetWorkspaceHygieneLock(string key) =>
        _workspaceHygieneLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));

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
    private (DashboardOptions Options, ResolvedDashboardPaths Paths) CaptureOptionsAndPaths()
    {
        var options = _optionsMonitor.CurrentValue;
        var paths = _pathsProvider switch
        {
            CachedResolvedPathsProvider cached => cached.GetResolvedPaths(options),
            OptionsMonitorResolvedPathsProvider => options.ResolvePaths(),
            _ => _pathsProvider.GetResolvedPaths()
        };
        return (options, paths);
    }

    public string? NormalizeWorkspace(string? workspace)
    {
        var (options, paths) = CaptureOptionsAndPaths();
        return NormalizeWorkspace(workspace, options, paths);
    }

    private static string? NormalizeWorkspace(string? workspace, DashboardOptions options, ResolvedDashboardPaths paths)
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
        var known = ResolveWorkspaceTargets(options, paths);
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
            var (options, paths) = CaptureOptionsAndPaths();
            return ResolveWorkspaceTargets(options, paths).Select(w => w.WorkspaceId).ToList();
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

        var (options, paths) = CaptureOptionsAndPaths();
        var selected = NormalizeWorkspace(workspace, options, paths);
        var (baseSnapshot, pipelineExpiresAtUtc, defaultPipelineGen, defaultPipelineKey, reviewFindings) =
            await GetSnapshotWithDefaultGenerationAsync(forceRefresh, cancellationToken, options, paths).ConfigureAwait(false);
        if (selected is null)
        {
            return baseSnapshot;
        }

        var targets = ResolveWorkspaceTargets(options, paths);

        var pipelineResolution = await GetWorkspacePipelineDetailsAsync(
                options,
                paths,
                targets,
                selected,
                forceRefresh,
                cancellationToken,
                prefetchedDefault: new PrefetchedDefaultPipeline(baseSnapshot.Pipeline, pipelineExpiresAtUtc, defaultPipelineGen, defaultPipelineKey),
                allowStaleWhileRevalidate: !forceRefresh)
            .ConfigureAwait(false);
        var pipeline = pipelineResolution.Response;
        var view = await GetWorkspaceHygieneViewAsync(
                options,
                paths,
                targets,
                selected,
                forceRefresh,
                cancellationToken,
                resolvedPipeline: pipeline,
                resolvedPipelineGeneration: pipelineResolution.Generation,
                pipelineEpoch: pipelineResolution.ForceRefreshEpoch,
                resolvedDefaultPipelineGeneration: pipelineResolution.DefaultGeneration,
                allowStaleWhileRevalidate: !forceRefresh)
            .ConfigureAwait(false);
        var finalPipeline = view.Pipeline ?? pipeline;
        var baseHygiene = baseSnapshot.Hygiene;
        var hygiene = baseHygiene with
        {
            Worktrees = view.Worktrees,
            StaleWorktreeCount = view.Worktrees.Count(w => w.Status == "stale" && !w.IsDirty && !w.IsStatusUnknown),
            Source = view.Source,
            Branches = view.Branches,
            StaleLocalBranchCount = view.StaleLocalBranchCount,
            StaleRemoteBranchCount = view.StaleRemoteBranchCount,
            RepoHygieneGeneratedAtUtc = view.GeneratedAtUtc
        };

        var defaultWorkspaceId = ResolveDefaultWorkspaceId(options, paths);
        var correlatedPipeline = SubagentCorrelationService.CorrelatePipeline(
            finalPipeline,
            baseSnapshot.Monitors,
            hygiene,
            baseSnapshot.SwarmBus,
            baseSnapshot.MultiWorkspace,
            defaultWorkspaceId,
            _timeProvider.GetUtcNow());
        var selectedWorkspaceIds = SelectTargets(targets, selected)
            .Select(static w => w.WorkspaceId)
            .ToList();
        correlatedPipeline = Providers.ReviewFindingsProvider.AttachToPipeline(
            correlatedPipeline,
            reviewFindings,
            selectedWorkspaceIds);

        var (driftPipeline, driftHygiene, driftMultiWorkspace) = KanbanDriftDetector.Attach(
            correlatedPipeline,
            hygiene,
            baseSnapshot.MultiWorkspace,
            defaultWorkspaceId);

        var pausedWorkspaces = baseSnapshot.PausedWorkspaces;
        var isAllWorkspaces = string.Equals(selected, AllWorkspaces, StringComparison.OrdinalIgnoreCase);
        var (overallStatus, warningCount) = ComputeOverallStatus(
            baseSnapshot.Monitors,
            baseSnapshot.Governance,
            driftPipeline,
            driftHygiene,
            pausedWorkspaces,
            excludePausedKanbanDrift: isAllWorkspaces);
        return baseSnapshot with
        {
            Pipeline = driftPipeline,
            Hygiene = driftHygiene,
            MultiWorkspace = driftMultiWorkspace,
            OverallStatus = overallStatus,
            WarningCount = warningCount,
            SelectedWorkspaceId = selected,
            AvailableWorkspaces = BuildWorkspaceOptions(targets),
            PausedWorkspaces = pausedWorkspaces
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

        var (options, paths) = CaptureOptionsAndPaths();
        var selected = NormalizeWorkspace(workspace, options, paths);
        if (selected is null)
        {
            return await GetPipelineAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        }

        var targets = ResolveWorkspaceTargets(options, paths);
        var (pipeline, _) = await GetWorkspacePipelineWithGenerationAsync(options, paths, targets, selected, forceRefresh, cancellationToken)
            .ConfigureAwait(false);
        return pipeline;
    }

    public async Task<HygieneResponse> GetHygieneAsync(
        bool forceRefresh,
        string? workspace,
        CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(forceRefresh, workspace, cancellationToken).ConfigureAwait(false);
        return snapshot.Hygiene;
    }

    public async Task<ReviewFindingsResponse> GetReviewFindingsAsync(
        bool forceRefresh,
        string? workspace,
        CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            _pathsProvider.Invalidate();
        }

        var (options, paths) = CaptureOptionsAndPaths();
        var selected = NormalizeWorkspace(workspace, options, paths);
        var (baseSnapshot, _, _, _, reviewFindings) =
            await GetSnapshotWithDefaultGenerationAsync(forceRefresh, cancellationToken, options, paths).ConfigureAwait(false);

        IReadOnlyCollection<string>? selectedWorkspaceIds;
        if (selected is not null)
        {
            var targets = ResolveWorkspaceTargets(options, paths);
            selectedWorkspaceIds = SelectTargets(targets, selected).Select(static w => w.WorkspaceId).ToList();
        }
        else
        {
            var defaultWs = ResolveDefaultWorkspaceId(options, paths);
            selectedWorkspaceIds = string.IsNullOrWhiteSpace(defaultWs) ? null : [defaultWs];
        }

        var pipeline = Providers.ReviewFindingsProvider.AttachToPipeline(baseSnapshot.Pipeline, reviewFindings, selectedWorkspaceIds);
        var issues = pipeline.ReviewedIssues ?? [];
        var summary = pipeline.ReviewFindingsSummary
                      ?? Providers.ReviewFindingsProvider.BuildMultiModelCatchSummary(issues);
        return new ReviewFindingsResponse(
            GeneratedAtUtc: reviewFindings.GeneratedAtUtc,
            Summary: summary,
            Issues: issues,
            Source: reviewFindings.Source);
    }

    private static string CanonicalizeWorkspaceId(string id) =>
        WorkspaceIdAliases.Normalize(id);

    private static string? ResolveDefaultWorkspaceId(DashboardOptions options, ResolvedDashboardPaths paths) =>
        MultiWorkspaceProvider.ResolveWorkspaces(options, paths)
            .FirstOrDefault(static w => w.IsDefault)?.WorkspaceId
        ?? options.WorkspaceId;

    internal static IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> ResolveWorkspaceTargets(
        DashboardOptions options,
        ResolvedDashboardPaths paths)
    {
        var resolved = MultiWorkspaceProvider.ResolveWorkspaces(options, paths);
        return resolved
            .Select(w => w.GitHubProjectNumber > 0 ||
                         !string.Equals(w.GitHubRepository?.Trim(), options.GitHubRepository?.Trim(), StringComparison.OrdinalIgnoreCase)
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

    private static bool MatchesDefaultPipelineTarget(
        MultiWorkspaceProvider.ResolvedWorkspace ws,
        DashboardOptions options)
    {
        var wsOwner = string.IsNullOrWhiteSpace(ws.GitHubProjectOwner)
            ? options.GitHubProjectOwner
            : ws.GitHubProjectOwner;
        var monitored = options.ResolveMonitoredRepositories();
        return string.Equals(ws.GitHubRepository?.Trim(), options.GitHubRepository?.Trim(), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(wsOwner?.Trim(), options.GitHubProjectOwner?.Trim(), StringComparison.OrdinalIgnoreCase) &&
               ws.GitHubProjectNumber == options.GitHubProjectNumber &&
               monitored.Count == 1 &&
               string.Equals(monitored[0], ws.GitHubRepository?.Trim(), StringComparison.OrdinalIgnoreCase);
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

    internal static PipelineResponse MergePipelines(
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
            .Where(static b => !string.IsNullOrEmpty(b.Url))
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

        // A project without a run source could not be loaded; it must not disappear behind the healthy ones.
        var runSources = parts
            .Where(p => !string.IsNullOrWhiteSpace(p.Workspace.GitHubRepository))
            .Select(p => p.Response.WorkflowRunsSource ?? new SourceHealth("unavailable", now))
            .ToList();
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
}
