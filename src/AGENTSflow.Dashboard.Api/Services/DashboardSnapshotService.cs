using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Scheduler.Core.Options;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Aggregates all read-only dashboard providers with short TTL caching and card-isolated health metadata.
/// </summary>
public sealed partial class DashboardSnapshotService : IDisposable
{
    private const int ChangelogHeaderScanLineLimit = 200;

    private readonly IOptionsMonitor<DashboardOptions> _optionsMonitor;
    private readonly IResolvedPathsProvider _pathsProvider;
    private readonly Providers.ClaudeMonitorProvider _claudeProvider;
    private readonly Providers.CodexMonitorProvider _codexProvider;
    private readonly Providers.AntigravityMonitorProvider _antigravityProvider;
    private readonly Providers.GovernanceProvider _governanceProvider;
    private readonly Providers.ConfigDocsProvider _configDocsProvider;
    private readonly Providers.PipelineProvider _pipelineProvider;
    private readonly Providers.WorktreeProvider _worktreeProvider;
    private readonly Providers.SwarmBusProvider _swarmBusProvider;
    private readonly Providers.MultiWorkspaceProvider _multiWorkspaceProvider;
    private readonly Providers.ReviewFindingsProvider _reviewFindingsProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Providers.ICommandRunner _commandRunner;
    private readonly Func<string?> _buildCommitResolver;
    private readonly string? _verifiedMainTipsPath;
    private readonly bool _allowDefaultAppDataVerifiedTips;
    private readonly IOptionsMonitor<RoutineSchedulerOptions>? _schedulerOptionsMonitor;
    private readonly IConfiguration? _configuration;
    private readonly ILogger<DashboardSnapshotService>? _logger;
    private readonly IDisposable? _optionsChangeSubscription;
    private long _optionsChangeEpoch;

    public DashboardSnapshotService(
        IOptionsMonitor<DashboardOptions> optionsMonitor,
        Providers.ClaudeMonitorProvider claudeProvider,
        Providers.CodexMonitorProvider codexProvider,
        Providers.AntigravityMonitorProvider antigravityProvider,
        Providers.GovernanceProvider governanceProvider,
        Providers.ConfigDocsProvider configDocsProvider,
        Providers.PipelineProvider pipelineProvider,
        Providers.WorktreeProvider worktreeProvider,
        Providers.SwarmBusProvider swarmBusProvider,
        Providers.MultiWorkspaceProvider? multiWorkspaceProvider = null,
        IResolvedPathsProvider? pathsProvider = null,
        TimeProvider? timeProvider = null,
        Providers.ReviewFindingsProvider? reviewFindingsProvider = null,
        IOptionsMonitor<RoutineSchedulerOptions>? schedulerOptionsMonitor = null,
        ILogger<DashboardSnapshotService>? logger = null,
        Providers.ICommandRunner? commandRunner = null,
        Func<string?>? buildCommitResolver = null,
        string? verifiedMainTipsPath = null,
        IConfiguration? configuration = null)
    {
        _optionsMonitor = optionsMonitor;
        _pathsProvider = pathsProvider ?? new OptionsMonitorResolvedPathsProvider(optionsMonitor);
        _claudeProvider = claudeProvider;
        _codexProvider = codexProvider;
        _antigravityProvider = antigravityProvider;
        _governanceProvider = governanceProvider;
        _configDocsProvider = configDocsProvider;
        _pipelineProvider = pipelineProvider;
        _worktreeProvider = worktreeProvider;
        _swarmBusProvider = swarmBusProvider;
        var resolvedRunner = commandRunner ?? new Providers.ProcessCommandRunner();
        _commandRunner = resolvedRunner;
        _buildCommitResolver = buildCommitResolver ?? ResolveAssemblyBuildCommitSha;
        _verifiedMainTipsPath = !string.IsNullOrWhiteSpace(verifiedMainTipsPath)
            ? Path.GetFullPath(verifiedMainTipsPath)
            : ResolveDefaultVerifiedMainTipsPath();
        _allowDefaultAppDataVerifiedTips = string.IsNullOrWhiteSpace(verifiedMainTipsPath);
        _multiWorkspaceProvider = multiWorkspaceProvider ?? new Providers.MultiWorkspaceProvider(resolvedRunner);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _reviewFindingsProvider = reviewFindingsProvider ?? new Providers.ReviewFindingsProvider(resolvedRunner, _timeProvider);
        _schedulerOptionsMonitor = schedulerOptionsMonitor;
        _configuration = configuration;
        _logger = logger;
        _optionsChangeSubscription = _optionsMonitor.OnChange((_, _) => Interlocked.Increment(ref _optionsChangeEpoch));
    }

    public void Dispose()
    {
        var (cts, task) = DetachBuildFreshnessOnDispose();
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        if (task is { IsCompleted: true })
        {
            _inflightBuildFreshnessCts?.Dispose();
        }

        _inflightBuildFreshnessCts = null;
        _optionsChangeSubscription?.Dispose();
        CancelForcedRefreshOnDispose();
        _localLock.Dispose();
        _localRefreshLock.Dispose();
        _pipelineLock.Dispose();
    }

    public async Task<MonitorsResponse> GetMonitorsAsync(bool forceRefresh, CancellationToken cancellationToken) =>
        (await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false)).Monitors;

    public async Task<GovernanceResponse> GetGovernanceAsync(bool forceRefresh, CancellationToken cancellationToken) =>
        (await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false)).Governance;

    public Task<RuleDiffResponse?> GetRuleDiffAsync(string tool, string kind, string fileName, CancellationToken cancellationToken) =>
        _governanceProvider.GetRuleDiffAsync(_pathsProvider.GetResolvedPaths(), tool, kind, fileName, cancellationToken);

    public Task<ConfigDocsCatalogResponse> GetConfigDocsCatalogAsync(string scope, CancellationToken cancellationToken) =>
        _configDocsProvider.GetCatalogAsync(_pathsProvider.GetResolvedPaths(), scope, cancellationToken);

    public Task<ConfigDocContentResponse?> GetConfigDocContentAsync(string scope, string path, CancellationToken cancellationToken) =>
        _configDocsProvider.GetDocumentContentAsync(_pathsProvider.GetResolvedPaths(), scope, path, cancellationToken);

    public async Task<PipelineResponse> GetPipelineAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var (pipeline, _, _) = await GetPipelineCachedAsync(_optionsMonitor.CurrentValue, forceRefresh, cancellationToken).ConfigureAwait(false);
        return pipeline;
    }

    public async Task<HygieneResponse> GetHygieneAsync(bool forceRefresh, CancellationToken cancellationToken) =>
        (await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false)).Hygiene;

    public async Task<DashboardSnapshot> GetSnapshotAsync(bool forceRefresh, CancellationToken cancellationToken) =>
        (await GetSnapshotWithDefaultGenerationAsync(forceRefresh, cancellationToken).ConfigureAwait(false)).Snapshot;

    private async Task<(DashboardSnapshot Snapshot, DateTimeOffset PipelineExpiresAtUtc, long DefaultPipelineGeneration, string PipelineCacheKey, Providers.ReviewFindingsSnapshot ReviewFindings)> GetSnapshotWithDefaultGenerationAsync(
        bool forceRefresh,
        CancellationToken cancellationToken,
        DashboardOptions? capturedOptions = null,
        ResolvedDashboardPaths? capturedPaths = null)
    {
        if (forceRefresh && capturedPaths is null)
        {
            _pathsProvider.Invalidate();
        }

        var (liveOptions, livePaths) = capturedOptions is null || capturedPaths is null
            ? CaptureOptionsAndPaths()
            : (capturedOptions, capturedPaths);
        var options = capturedOptions ?? liveOptions;
        var paths = capturedPaths ?? livePaths;
        var workspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
        var pipelineCacheKey = BuildPipelineCacheKey(options);
        var localCacheKey = BuildLocalCacheKey(paths, options);

        var (bundle, pipeline, pipelineExpiresAt, defaultPipelineGen, now) = forceRefresh
            ? await JoinForcedRefreshAsync(options, paths, localCacheKey, pipelineCacheKey, cancellationToken).ConfigureAwait(false)
            : await LoadPipelineAndLocalSnapshotAsync(options, paths, localCacheKey, forceRefresh: false, cancellationToken).ConfigureAwait(false);

        var defaultWorkspaceId = ResolveDefaultWorkspaceId(options, paths);
        var correlatedPipeline = SubagentCorrelationService.CorrelatePipeline(
            pipeline,
            bundle.Monitors,
            bundle.Hygiene,
            bundle.SwarmBus,
            bundle.MultiWorkspace,
            defaultWorkspaceId,
            now);
        correlatedPipeline = Providers.ReviewFindingsProvider.AttachToPipeline(
            correlatedPipeline,
            bundle.ReviewFindings,
            string.IsNullOrWhiteSpace(defaultWorkspaceId) ? null : [defaultWorkspaceId]);

        var (driftPipeline, driftHygiene, driftMultiWorkspace) = KanbanDriftDetector.Attach(
            correlatedPipeline,
            bundle.Hygiene,
            bundle.MultiWorkspace,
            defaultWorkspaceId);

        var pausedWorkspaces = TeamPersonaAndSpecialistResolver.LoadPausedWorkspaces(_configuration, options.PausedWorkspaces);
        var (overallStatus, warningCount) = ComputeOverallStatus(bundle.Monitors, bundle.Governance, driftPipeline, driftHygiene);
        var teamPersonas = TeamPersonaAndSpecialistResolver.LoadTeamPersonas(_configuration);
        var onDemandSpecialists = TeamPersonaAndSpecialistResolver.BuildOnDemandSpecialists(bundle.Governance, bundle.Monitors, teamPersonas);

        var snapshot = new DashboardSnapshot(
            GeneratedAtUtc: now,
            ReadOnly: true,
            BindAddress: options.BindUrl,
            OverallStatus: overallStatus,
            WarningCount: warningCount,
            Monitors: bundle.Monitors,
            Governance: bundle.Governance,
            Pipeline: driftPipeline,
            Hygiene: driftHygiene,
            ChangelogVersion: bundle.ChangelogVersion,
            SwarmBus: bundle.SwarmBus,
            MultiWorkspace: driftMultiWorkspace,
            KanbanSync: ReadKanbanSyncStatus(paths),
            BuildFreshness: bundle.BuildFreshness,
            TeamPersonas: teamPersonas,
            OnDemandSpecialists: onDemandSpecialists,
            PausedWorkspaces: pausedWorkspaces);

        var (currentOptions, currentPaths) = CaptureOptionsAndPaths();
        var currentStamp = ResolvedPathsOptionsStamp.Capture(currentOptions);
        var currentWorkspaceKey = GetCurrentHealthWorkspaceKey(currentOptions, currentPaths);
        if (string.Equals(currentWorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            var healthExpiresAt = pipelineExpiresAt < bundle.LocalExpiresAtUtc ? pipelineExpiresAt : bundle.LocalExpiresAtUtc;
            await PublishHealthEntryIfEpochCurrentAsync(
                currentStamp,
                workspaceKey,
                snapshot,
                healthExpiresAt,
                bundle.SwarmBusEpoch,
                bundle.MonitorsEpoch,
                bundle.LocalEpoch,
                cancellationToken).ConfigureAwait(false);
        }

        return (snapshot, pipelineExpiresAt, defaultPipelineGen, pipelineCacheKey, bundle.ReviewFindings);
    }

    internal static ActiveAgentsSummary ComputeActiveAgentsSummary(IReadOnlyList<MonitorInfo> monitors)
    {
        var standingTotal = monitors.Count;
        var standingOnline = monitors.Count(m => m.State is "standby" or "idle" or "busy" or "rate_limited");
        var standingBusy = monitors.Count(m => m.State == "busy");
        var activeSubAgents = monitors.Sum(m => m.ActiveSubAgentCount);
        var recentSubAgents = monitors.Sum(m => m.RecentSubAgentCount);
        var subAgentsByModel = SubAgentModelCatalog.BuildSummaryList(monitors);
        return new ActiveAgentsSummary(
            StandingMonitorsTotal: standingTotal,
            StandingMonitorsOnline: standingOnline,
            StandingMonitorsBusy: standingBusy,
            ActiveSubAgentsTotal: activeSubAgents,
            TotalActiveAgents: standingBusy + activeSubAgents,
            SubAgentsByModel: subAgentsByModel,
            RecentSubAgentsTotal: recentSubAgents);
    }

    private static List<ToolSessionHygiene> BuildSessionHygieneList(IReadOnlyList<MonitorInfo> monitors)
    {
        var results = new List<ToolSessionHygiene>();
        foreach (var group in monitors.GroupBy(m => m.Tool, StringComparer.OrdinalIgnoreCase))
        {
            var toolMonitors = group.ToList();
            var targetCount = toolMonitors.Count;
            var actualCount = toolMonitors.Sum(m => m.ActiveSessionCount);
            var monitorName = toolMonitors.Count == 1
                ? toolMonitors[0].DisplayName
                : string.Join(" + ", toolMonitors.Select(m => m.DisplayName));

            string status;
            string? notice;
            if (actualCount > targetCount)
            {
                status = "warning";
                notice = $"{actualCount} active sessions found (target: {targetCount}) — archive extra sessions.";
            }
            else if (actualCount == 0)
            {
                if (toolMonitors.Any(m => m.State == "rate_limited"))
                {
                    status = "ok";
                    notice = "Paused (Quota)";
                }
                else if (toolMonitors.Any(m => m.State is "idle" or "standby"))
                {
                    status = "ok";
                    notice = "Sessionless on-demand";
                }
                else
                {
                    status = "inactive";
                    notice = targetCount > 1
                        ? "No standing Root Head sessions detected."
                        : "No standing monitor session detected.";
                }
            }
            else
            {
                status = "ok";
                notice = toolMonitors.Any(m => m.State == "rate_limited")
                    ? "Paused (Quota)"
                    : null;
            }

            results.Add(new ToolSessionHygiene(
                Tool: group.Key,
                MonitorName: monitorName,
                TargetCount: targetCount,
                ActualCount: actualCount,
                Status: status,
                Notice: notice));
        }

        return results;
    }

    private static SourceHealth AggregateSourceHealth(IEnumerable<SourceHealth> items, DateTimeOffset now)
    {
        var list = items.ToList();
        if (list.All(s => s.Status == "unavailable"))
        {
            return new SourceHealth("unavailable", now, "No local monitor sources available.");
        }

        if (list.Any(s => s.Status is "degraded" or "unavailable"))
        {
            var degradedCount = list.Count(s => s.Status != "ok");
            return new SourceHealth("degraded", now, $"{degradedCount} of {list.Count} monitor sources degraded.");
        }

        return new SourceHealth("ok", now);
    }

    internal static (string OverallStatus, int WarningCount) ComputeOverallStatus(
        MonitorsResponse monitors,
        GovernanceResponse governance,
        PipelineResponse pipeline,
        HygieneResponse hygiene,
        IReadOnlyList<string>? pausedWorkspaces = null,
        bool excludePausedKanbanDrift = false)
    {
        var warnings = 0;

        warnings += monitors.Monitors.Count(m => m.State == "rate_limited");
        warnings += hygiene.Sessions
            .Where(s => s.Status == "warning")
            .Sum(s => Math.Max(1, s.ActualCount - s.TargetCount));
        warnings += governance.DriftCount + governance.MissingCount;
        warnings += hygiene.StaleWorktreeCount;
        warnings += hygiene.StaleLocalBranchCount + hygiene.StaleRemoteBranchCount;
        warnings += CountEffectiveKanbanDrift(hygiene, pausedWorkspaces, excludePausedKanbanDrift);

        var anyDegraded = new[]
        {
            monitors.Source.Status,
            governance.Source.Status,
            pipeline.Source.Status,
            hygiene.Source.Status
        }.Any(s => s is "degraded" or "unavailable");

        if (anyDegraded)
        {
            return ("degraded", warnings);
        }

        return warnings > 0 ? ("warnings", warnings) : ("healthy", 0);
    }

    private static int CountEffectiveKanbanDrift(
        HygieneResponse hygiene,
        IReadOnlyList<string>? pausedWorkspaces,
        bool excludePausedKanbanDrift)
    {
        if (!excludePausedKanbanDrift ||
            pausedWorkspaces is not { Count: > 0 } ||
            hygiene.KanbanDrift is not { Count: > 0 })
        {
            return hygiene.KanbanDriftCount;
        }

        var pausedSet = new HashSet<string>(
            pausedWorkspaces.Select(CanonicalizeWorkspaceId),
            StringComparer.OrdinalIgnoreCase);

        return hygiene.KanbanDrift.Count(f =>
            !pausedSet.Contains(CanonicalizeWorkspaceId(f.WorkspaceId)));
    }

    private static string? ReadLatestChangelogVersion(string agentsFlowRepoPath)
    {
        if (string.IsNullOrWhiteSpace(agentsFlowRepoPath))
        {
            return null;
        }

        var changelogPath = Path.Combine(agentsFlowRepoPath, "CHANGELOG.md");
        if (!File.Exists(changelogPath) || !Security.PathWhitelistGuard.IsAllowedFilePath(changelogPath))
        {
            return null;
        }

        try
        {
            foreach (var line in File.ReadLines(changelogPath).Take(ChangelogHeaderScanLineLimit))
            {
                var match = ChangelogVersionHeadingRegex().Match(line);
                if (match.Success)
                {
                    return match.Groups["ver"].Value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    [GeneratedRegex(@"^##\s+\[(?<ver>[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.\-]+)?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex ChangelogVersionHeadingRegex();
}
