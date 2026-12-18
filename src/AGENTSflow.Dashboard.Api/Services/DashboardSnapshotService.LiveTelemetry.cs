using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    /// <summary>
    /// Evaluates fast local live telemetry (<c>Monitors</c>, <c>LiveSubagents</c>, <c>SwarmBus</c>,
    /// in-memory <c>MultiWorkspace</c> seats, and <see cref="SubagentCorrelationService"/>) against the
    /// currently cached pipeline without blocking on GitHub CLI or spawning git processes.
    /// Returns <see langword="null"/> on cold startup when no pipeline or local snapshot is cached yet.
    /// </summary>
    internal async Task<DashboardSnapshot?> GetLiveTelemetrySnapshotAsync(
        string? preferredWorkspace,
        CancellationToken cancellationToken)
    {
        var (options, paths) = CaptureOptionsAndPaths();
        var localCacheKey = BuildLocalCacheKey(paths, options);
        var workspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
        var pipelineKey = BuildPipelineCacheKey(options);

        string? selected = null;
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace>? targets = null;
        if (!string.IsNullOrWhiteSpace(preferredWorkspace))
        {
            selected = NormalizeWorkspace(preferredWorkspace, options, paths);
        }
        else
        {
            var allKey = BuildWorkspaceCacheKey(options, paths, AllWorkspaces);
            if (_workspacePipelineCache.ContainsKey(allKey))
            {
                selected = AllWorkspaces;
            }
        }

        GovernanceResponse? cachedGovernance;
        HygieneResponse? cachedHygiene;
        MultiWorkspaceSummary? cachedMultiWorkspace;
        Providers.ReviewFindingsSnapshot? cachedReviewFindings;
        string? cachedChangelogVersion;
        long observedEpoch;

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            cachedGovernance = _cachedGovernance;
            cachedHygiene = _cachedHygiene;
            cachedMultiWorkspace = _cachedMultiWorkspace;
            cachedReviewFindings = _cachedReviewFindings;
            cachedChangelogVersion = _cachedChangelogVersion;
            observedEpoch = _swarmBusCacheEpoch;
        }
        finally
        {
            _localLock.Release();
        }

        if (cachedGovernance is null || cachedHygiene is null)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        PipelineResponse? cachedPipeline;
        DateTimeOffset? capturedDefaultExpiresAt = null;
        HygieneResponse effectiveHygiene = cachedHygiene;
        IReadOnlyList<WorkspaceOptionInfo>? availableWorkspaces = null;

        if (selected is null)
        {
            var defaultEntry = Volatile.Read(ref _cachedDefaultPipeline);
            if (defaultEntry is null ||
                !string.Equals(defaultEntry.CacheKey, pipelineKey, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (now >= defaultEntry.ExpiresAtUtc)
            {
                TryTriggerBackgroundDefaultPipelineRefresh(options, pipelineKey);
            }

            cachedPipeline = defaultEntry.Response;
            capturedDefaultExpiresAt = defaultEntry.ExpiresAtUtc;
        }
        else
        {
            targets = ResolveWorkspaceTargets(options, paths);
            var wsKey = BuildWorkspaceCacheKey(options, paths, selected);
            TimedEntry<PipelineResponse>? wsPipelineEntry;
            TimedEntry<HygieneView>? wsHygieneEntry;
            lock (_workspaceCachePublishGate)
            {
                _workspacePipelineCache.TryGetValue(wsKey, out wsPipelineEntry);
                _workspaceHygieneCache.TryGetValue(wsKey, out wsHygieneEntry);
            }

            if (wsPipelineEntry is null)
            {
                return null;
            }

            if (now >= wsPipelineEntry.ExpiresAtUtc)
            {
                TryTriggerBackgroundWorkspacePipelineRefresh(options, paths, targets, selected);
            }

            cachedPipeline = wsHygieneEntry is not null &&
                             wsHygieneEntry.Value.Pipeline is not null &&
                             wsHygieneEntry.Value.PipelineGeneration >= wsPipelineEntry.Generation
                ? wsHygieneEntry.Value.Pipeline
                : wsPipelineEntry.Value;
            if (wsHygieneEntry is not null)
            {
                var view = wsHygieneEntry.Value;
                effectiveHygiene = cachedHygiene with
                {
                    Worktrees = view.Worktrees,
                    StaleWorktreeCount = view.Worktrees.Count(static w => w.Status == "stale" && !w.IsDirty && !w.IsStatusUnknown),
                    Source = view.Source,
                    Branches = view.Branches,
                    StaleLocalBranchCount = view.StaleLocalBranchCount,
                    StaleRemoteBranchCount = view.StaleRemoteBranchCount,
                    RepoHygieneGeneratedAtUtc = view.GeneratedAtUtc
                };
            }

            availableWorkspaces = BuildWorkspaceOptions(targets);
        }

        var busyIdleThreshold = options.ResolveBusyIdleThreshold();
        var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
        var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);
        var busTask = _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken);
        var swarmBus = await busTask.ConfigureAwait(false);
        var claudeTask = _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, swarmBus.Sessions, cancellationToken);

        await Task.WhenAll(claudeTask, codexTask, antigravityTask).ConfigureAwait(false);

        var refreshedAt = _timeProvider.GetUtcNow();
        var monitorList = new List<MonitorInfo>(2 + antigravityTask.Result.Count)
        {
            codexTask.Result,
            claudeTask.Result
        };
        monitorList.AddRange(antigravityTask.Result);

        var monitorSource = AggregateSourceHealth(monitorList.Select(static m => m.Source), refreshedAt);
        var monitorSummary = ComputeActiveAgentsSummary(monitorList);
        var monitors = new MonitorsResponse(refreshedAt, monitorList, monitorSource, monitorSummary);
        var sessions = BuildSessionHygieneList(monitorList);
        effectiveHygiene = effectiveHygiene with
        {
            GeneratedAtUtc = refreshedAt,
            Sessions = sessions
        };

        var multiWorkspace = cachedMultiWorkspace is not null
            ? _multiWorkspaceProvider.RefreshWithSwarmBus(cachedMultiWorkspace, options, paths, swarmBus, refreshedAt)
            : null;

        DateTimeOffset localExpiresAt;
        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (currentOptions, currentPaths) = CaptureOptionsAndPaths();
            var currentKey = BuildLocalCacheKey(currentPaths, currentOptions);
            var currentWorkspaceKey = GetCurrentHealthWorkspaceKey(currentOptions, currentPaths);
            var sameWorkspace = string.Equals(currentKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(currentWorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase) &&
                                (_cachedLocalKey is null || string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase));
            if (!sameWorkspace)
            {
                return null;
            }

            localExpiresAt = _localCacheExpiresAt;
            if (observedEpoch == _swarmBusCacheEpoch)
            {
                _cachedMonitors = monitors;
                _cachedSwarmBus = swarmBus;
                if (multiWorkspace is not null)
                {
                    _cachedMultiWorkspace = multiWorkspace;
                }

                _swarmBusCacheEpoch++;
            }
            else
            {
                monitors = _cachedMonitors ?? monitors;
                swarmBus = _cachedSwarmBus ?? swarmBus;
                multiWorkspace = _cachedMultiWorkspace ?? multiWorkspace;
                cachedReviewFindings = _cachedReviewFindings ?? cachedReviewFindings;
            }
        }
        finally
        {
            _localLock.Release();
        }

        var defaultWorkspaceId = ResolveDefaultWorkspaceId(options, paths);
        var correlatedPipeline = SubagentCorrelationService.CorrelatePipeline(
            cachedPipeline,
            monitors,
            effectiveHygiene,
            swarmBus,
            multiWorkspace,
            defaultWorkspaceId,
            refreshedAt);
        var selectedWorkspaceIds = selected is not null && targets is not null
            ? SelectTargets(targets, selected).Select(static w => w.WorkspaceId).ToList()
            : (string.IsNullOrWhiteSpace(defaultWorkspaceId) ? null : new List<string> { defaultWorkspaceId });
        correlatedPipeline = Providers.ReviewFindingsProvider.AttachToPipeline(
            correlatedPipeline,
            cachedReviewFindings,
            selectedWorkspaceIds);

        var (overallStatus, warningCount) = ComputeOverallStatus(monitors, cachedGovernance, correlatedPipeline, effectiveHygiene);

        var snapshot = new DashboardSnapshot(
            GeneratedAtUtc: refreshedAt,
            ReadOnly: true,
            BindAddress: options.BindUrl,
            OverallStatus: overallStatus,
            WarningCount: warningCount,
            Monitors: monitors,
            Governance: cachedGovernance,
            Pipeline: correlatedPipeline,
            Hygiene: effectiveHygiene,
            ChangelogVersion: cachedChangelogVersion,
            SwarmBus: swarmBus,
            MultiWorkspace: multiWorkspace,
            SelectedWorkspaceId: selected ?? "mobaflow",
            AvailableWorkspaces: availableWorkspaces,
            KanbanSync: ReadKanbanSyncStatus(paths));

        if (selected is null)
        {
            var healthStamp = ResolvedPathsOptionsStamp.Capture(options);
            var defaultExpiresAt = capturedDefaultExpiresAt ?? refreshedAt;
            var healthExpiresAt = defaultExpiresAt < localExpiresAt ? defaultExpiresAt : localExpiresAt;
            Volatile.Write(
                ref _cachedHealthEntry,
                new CachedHealthEntry(healthStamp, workspaceKey, BuildHealthResponseFromSnapshot(snapshot), healthExpiresAt));
        }

        return snapshot;
    }
}
