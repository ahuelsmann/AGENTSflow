using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Aggregates all read-only dashboard providers with short TTL caching and card-isolated health metadata.
/// </summary>
public sealed partial class DashboardSnapshotService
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
        IResolvedPathsProvider? pathsProvider = null)
    {
        _optionsMonitor = optionsMonitor;
        _claudeProvider = claudeProvider;
        _codexProvider = codexProvider;
        _antigravityProvider = antigravityProvider;
        _governanceProvider = governanceProvider;
        _configDocsProvider = configDocsProvider;
        _pipelineProvider = pipelineProvider;
        _worktreeProvider = worktreeProvider;
        _swarmBusProvider = swarmBusProvider;
        _multiWorkspaceProvider = multiWorkspaceProvider ?? new Providers.MultiWorkspaceProvider(new Providers.ProcessCommandRunner());
        _pathsProvider = pathsProvider ?? new OptionsMonitorResolvedPathsProvider(optionsMonitor);
    }

    public async Task<MonitorsResponse> GetMonitorsAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return snapshot.Monitors;
    }

    public async Task<GovernanceResponse> GetGovernanceAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return snapshot.Governance;
    }

    public Task<RuleDiffResponse?> GetRuleDiffAsync(
        string tool,
        string kind,
        string fileName,
        CancellationToken cancellationToken)
    {
        var paths = _pathsProvider.GetResolvedPaths();
        return _governanceProvider.GetRuleDiffAsync(paths, tool, kind, fileName, cancellationToken);
    }

    public Task<ConfigDocsCatalogResponse> GetConfigDocsCatalogAsync(
        string scope,
        CancellationToken cancellationToken)
    {
        var paths = _pathsProvider.GetResolvedPaths();
        return _configDocsProvider.GetCatalogAsync(paths, scope, cancellationToken);
    }

    public Task<ConfigDocContentResponse?> GetConfigDocContentAsync(
        string scope,
        string path,
        CancellationToken cancellationToken)
    {
        var paths = _pathsProvider.GetResolvedPaths();
        return _configDocsProvider.GetDocumentContentAsync(paths, scope, path, cancellationToken);
    }

    public async Task<PipelineResponse> GetPipelineAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var options = _optionsMonitor.CurrentValue;
        var (pipeline, _) = await GetPipelineCachedAsync(options, forceRefresh, cancellationToken).ConfigureAwait(false);
        return pipeline;
    }

    public async Task<HygieneResponse> GetHygieneAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        var snapshot = await GetSnapshotAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return snapshot.Hygiene;
    }

    public async Task<DashboardSnapshot> GetSnapshotAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            _pathsProvider.Invalidate();
        }

        var options = _optionsMonitor.CurrentValue;
        var paths = _pathsProvider.GetResolvedPaths();
        var workspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
        var now = DateTimeOffset.UtcNow;

        var (pipeline, pipelineExpiresAt) = await GetPipelineCachedAsync(options, forceRefresh, cancellationToken).ConfigureAwait(false);

        MonitorsResponse monitors;
        GovernanceResponse governance;
        HygieneResponse hygiene;
        SwarmBusResponse swarmBus;
        MultiWorkspaceSummary multiWorkspace;
        string? changelogVersion;
        DateTimeOffset localExpiresAt;

        DashboardSnapshot snapshot;
        var localCacheKey = BuildLocalCacheKey(paths, options);
        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh &&
                string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                _cachedMonitors is not null &&
                _cachedGovernance is not null &&
                _cachedHygiene is not null &&
                _cachedSwarmBus is not null &&
                _cachedMultiWorkspace is not null &&
                now < _localCacheExpiresAt)
            {
                monitors = _cachedMonitors;
                governance = _cachedGovernance;
                hygiene = _cachedHygiene;
                swarmBus = _cachedSwarmBus;
                multiWorkspace = _cachedMultiWorkspace;
                changelogVersion = _cachedChangelogVersion;
                localExpiresAt = _localCacheExpiresAt;
            }
            else
            {
                var busyIdleThreshold = options.ResolveBusyIdleThreshold();
                var claudeTask = _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, cancellationToken);
                var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
                var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);
                var governanceTask = _governanceProvider.GetGovernanceAsync(paths, cancellationToken);
                var worktreeTask = _worktreeProvider.GetWorktreesAsync(paths, pipeline.PullRequests, cancellationToken);
                var branchTask = _worktreeProvider.GetBranchHygieneAsync(paths, pipeline.PullRequests, cancellationToken);
                var busTask = _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken);

                await Task.WhenAll(claudeTask, codexTask, antigravityTask, governanceTask, worktreeTask, branchTask, busTask).ConfigureAwait(false);

                var monitorList = new List<MonitorInfo>(2 + antigravityTask.Result.Count)
                {
                    codexTask.Result,
                    claudeTask.Result
                };
                monitorList.AddRange(antigravityTask.Result);

                var monitorSource = AggregateSourceHealth(monitorList.Select(m => m.Source), now);
                var monitorSummary = ComputeActiveAgentsSummary(monitorList);
                monitors = new MonitorsResponse(now, monitorList, monitorSource, monitorSummary);

                governance = governanceTask.Result;

                var (worktrees, worktreeSource) = worktreeTask.Result;
                var (branches, staleLocalBranches, staleRemoteBranches) = branchTask.Result;
                var sessions = BuildSessionHygieneList(monitorList);
                var staleCount = worktrees.Count(w => w.Status == "stale" && !w.IsDirty);
                hygiene = new HygieneResponse(
                    now,
                    sessions,
                    worktrees,
                    staleCount,
                    worktreeSource,
                    Branches: branches,
                    StaleLocalBranchCount: staleLocalBranches,
                    StaleRemoteBranchCount: staleRemoteBranches);
                swarmBus = busTask.Result;
                multiWorkspace = await _multiWorkspaceProvider
                    .GetMultiWorkspaceAsync(options, paths, swarmBus, cancellationToken)
                    .ConfigureAwait(false);
                changelogVersion = ReadLatestChangelogVersion(paths.AgentsFlowRepoPath);

                _cachedMonitors = monitors;
                _cachedGovernance = governance;
                _cachedHygiene = hygiene;
                _cachedSwarmBus = swarmBus;
                _cachedMultiWorkspace = multiWorkspace;
                _cachedChangelogVersion = changelogVersion;
                _cachedLocalKey = localCacheKey;
                _swarmBusCacheEpoch++;

                var ttl = Math.Max(1, options.LocalCacheTtlSeconds);
                localExpiresAt = now.AddSeconds(ttl);
                _localCacheExpiresAt = localExpiresAt;
            }

            var (overallStatus, warningCount) = ComputeOverallStatus(monitors, governance, pipeline, hygiene);

            snapshot = new DashboardSnapshot(
                GeneratedAtUtc: now,
                ReadOnly: true,
                BindAddress: options.BindUrl,
                OverallStatus: overallStatus,
                WarningCount: warningCount,
                Monitors: monitors,
                Governance: governance,
                Pipeline: pipeline,
                Hygiene: hygiene,
                ChangelogVersion: changelogVersion,
                SwarmBus: swarmBus,
                MultiWorkspace: multiWorkspace);

            var currentOptions = _optionsMonitor.CurrentValue;
            var currentStamp = ResolvedPathsOptionsStamp.Capture(currentOptions);
            var currentPaths = _pathsProvider.GetResolvedPaths();
            var currentWorkspaceKey = GetCurrentHealthWorkspaceKey(currentOptions, currentPaths);
            if (string.Equals(currentWorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
            {
                var healthExpiresAt = pipelineExpiresAt < localExpiresAt ? pipelineExpiresAt : localExpiresAt;
                Volatile.Write(
                    ref _cachedHealthEntry,
                    new CachedHealthEntry(currentStamp, workspaceKey, BuildHealthResponseFromSnapshot(snapshot), healthExpiresAt));
            }
        }
        finally
        {
            _localLock.Release();
        }

        return snapshot;
    }

    private static ActiveAgentsSummary ComputeActiveAgentsSummary(IReadOnlyList<MonitorInfo> monitors)
    {
        var standingTotal = monitors.Count;
        var standingOnline = monitors.Count(m => m.State is "standby" or "idle" or "busy" or "rate_limited");
        var standingBusy = monitors.Count(m => m.State == "busy");
        var activeSubAgents = monitors.Sum(m => m.ActiveSubAgentCount);
        var subAgentsByModel = SubAgentModelCatalog.BuildSummaryList(monitors);
        return new ActiveAgentsSummary(
            StandingMonitorsTotal: standingTotal,
            StandingMonitorsOnline: standingOnline,
            StandingMonitorsBusy: standingBusy,
            ActiveSubAgentsTotal: activeSubAgents,
            TotalActiveAgents: standingBusy + activeSubAgents,
            SubAgentsByModel: subAgentsByModel);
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
            if (actualCount == 0)
            {
                status = "inactive";
                notice = targetCount > 1
                    ? "No standing Root Head sessions detected."
                    : "No standing monitor session detected.";
            }
            else if (actualCount <= targetCount)
            {
                status = "ok";
                notice = null;
            }
            else
            {
                status = "warning";
                notice = $"{actualCount} active sessions found (target: {targetCount}) — archive extra sessions.";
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

    private static (string OverallStatus, int WarningCount) ComputeOverallStatus(
        MonitorsResponse monitors,
        GovernanceResponse governance,
        PipelineResponse pipeline,
        HygieneResponse hygiene)
    {
        var warnings = 0;

        warnings += monitors.Monitors.Count(m => m.State == "rate_limited");
        warnings += hygiene.Sessions.Count(s => s.Status == "warning");
        warnings += governance.DriftCount + governance.MissingCount;
        warnings += hygiene.StaleWorktreeCount;
        warnings += hygiene.StaleLocalBranchCount + hygiene.StaleRemoteBranchCount;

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
