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
        var optionsEpochBefore = Volatile.Read(ref _optionsChangeEpoch);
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
        long observedMonitorsEpoch;
        long observedLocalEpoch;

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
            observedMonitorsEpoch = _monitorsCacheEpoch;
            observedLocalEpoch = _localCacheEpoch;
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

        HygieneView? selectedHygieneOverride = null;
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
                selectedHygieneOverride = wsHygieneEntry.Value;
                effectiveHygiene = ApplyHygieneOverlay(cachedHygiene, selectedHygieneOverride);
            }

            availableWorkspaces = BuildWorkspaceOptions(targets);
        }

        var busyIdleThreshold = options.ResolveBusyIdleThreshold();
        var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
        var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);

        async Task<(SwarmBusResponse SwarmBus, MonitorInfo Claude)> LoadBusAndClaudeAsync()
        {
            var bus = await _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);
            var claude = await _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, bus.Sessions, cancellationToken).ConfigureAwait(false);
            return (bus, claude);
        }

        var busAndClaudeTask = LoadBusAndClaudeAsync();
        await Task.WhenAll(busAndClaudeTask, codexTask, antigravityTask).ConfigureAwait(false);
        var (swarmBus, claudeMonitor) = busAndClaudeTask.Result;

        var refreshedAt = _timeProvider.GetUtcNow();
        var monitors = BuildMonitorsResponse(codexTask.Result, claudeMonitor, antigravityTask.Result, refreshedAt);
        var sessions = BuildSessionHygieneList(monitors.Monitors);
        effectiveHygiene = effectiveHygiene with
        {
            GeneratedAtUtc = refreshedAt,
            Sessions = sessions
        };

        var multiWorkspace = cachedMultiWorkspace is not null
            ? _multiWorkspaceProvider.RefreshWithSwarmBus(cachedMultiWorkspace, options, paths, swarmBus, refreshedAt)
            : null;

        DateTimeOffset localExpiresAt = DateTimeOffset.MinValue;
        long publishedSwarmBusEpoch = observedEpoch;
        long publishedMonitorsEpoch = observedMonitorsEpoch;
        long publishedLocalEpoch = observedLocalEpoch;
        var baseMultiForOverlay = cachedMultiWorkspace;
        const int maxBusAlignmentRetries = 3;
        for (var attempt = 0; attempt <= maxBusAlignmentRetries; attempt++)
        {
            SwarmBusResponse? busToAlign = null;
            bool rereadBusFromProvider = false;
            MultiWorkspaceSummary? latestGitBase = null;
            var optionsEpochAfter = Volatile.Read(ref _optionsChangeEpoch);
            var (currentOptions, currentPaths) = CaptureOptionsAndPaths();
            var currentKey = BuildLocalCacheKey(currentPaths, currentOptions);
            var currentWorkspaceKey = GetCurrentHealthWorkspaceKey(currentOptions, currentPaths);

            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var sameConfigGeneration = optionsEpochBefore == optionsEpochAfter &&
                    Volatile.Read(ref _optionsChangeEpoch) == optionsEpochAfter &&
                    ReferenceEquals(_optionsMonitor.CurrentValue, options);
                var sameWorkspace = sameConfigGeneration &&
                                    string.Equals(currentKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(currentWorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase) &&
                                    (_cachedLocalKey is null || string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase));
                if (!sameWorkspace)
                {
                    return null;
                }

                var latestCachedMulti = _cachedMultiWorkspace;
                var localGitUpdated = _localCacheEpoch != observedLocalEpoch &&
                                      latestCachedMulti is not null &&
                                      !ReferenceEquals(latestCachedMulti, baseMultiForOverlay);

                var busMoved = observedEpoch != _swarmBusCacheEpoch;
                var busOnlyMoved = busMoved &&
                    (observedMonitorsEpoch == _monitorsCacheEpoch || _cachedMonitorsSwarmBusEpoch != _swarmBusCacheEpoch);
                var telemetrySuperseded = busMoved && !busOnlyMoved;

                if (telemetrySuperseded && attempt < maxBusAlignmentRetries)
                {
                    rereadBusFromProvider = true;
                    latestGitBase = latestCachedMulti ?? baseMultiForOverlay;
                    cachedGovernance = _cachedGovernance ?? cachedGovernance;
                    cachedHygiene = _cachedHygiene ?? cachedHygiene;
                    cachedReviewFindings = _cachedReviewFindings ?? cachedReviewFindings;
                    cachedChangelogVersion = _cachedChangelogVersion ?? cachedChangelogVersion;
                    effectiveHygiene = ApplyHygieneOverlay(cachedHygiene, selectedHygieneOverride);
                    observedEpoch = _swarmBusCacheEpoch;
                    observedMonitorsEpoch = _monitorsCacheEpoch;
                    observedLocalEpoch = _localCacheEpoch;
                }
                else if (busOnlyMoved && _cachedSwarmBus is { } newerBus && attempt < maxBusAlignmentRetries)
                {
                    if (newerBus.GeneratedAtUtc > swarmBus.GeneratedAtUtc)
                    {
                        busToAlign = newerBus;
                    }
                    else
                    {
                        // Concurrent bus-only refresh read an older/equal DB snapshot first; re-read directly.
                        rereadBusFromProvider = true;
                    }

                    latestGitBase = latestCachedMulti ?? baseMultiForOverlay;
                    cachedGovernance = _cachedGovernance ?? cachedGovernance;
                    cachedHygiene = _cachedHygiene ?? cachedHygiene;
                    cachedReviewFindings = _cachedReviewFindings ?? cachedReviewFindings;
                    cachedChangelogVersion = _cachedChangelogVersion ?? cachedChangelogVersion;
                    effectiveHygiene = ApplyHygieneOverlay(cachedHygiene, selectedHygieneOverride);
                    observedEpoch = _swarmBusCacheEpoch;
                    observedLocalEpoch = _localCacheEpoch;
                }
                else if (localGitUpdated && !busMoved && attempt < maxBusAlignmentRetries)
                {
                    latestGitBase = latestCachedMulti;
                    cachedGovernance = _cachedGovernance ?? cachedGovernance;
                    cachedHygiene = _cachedHygiene ?? cachedHygiene;
                    cachedReviewFindings = _cachedReviewFindings ?? cachedReviewFindings;
                    cachedChangelogVersion = _cachedChangelogVersion ?? cachedChangelogVersion;
                    effectiveHygiene = ApplyHygieneOverlay(cachedHygiene, selectedHygieneOverride);
                    observedLocalEpoch = _localCacheEpoch;
                }
                else if (busMoved || localGitUpdated)
                {
                    // Retry budget exhausted under sustained churn: drop this superseded push so stale state
                    // stamped at a newer time never overwrites fresher dashboard telemetry on clients.
                    return null;
                }
                else
                {
                    localExpiresAt = _localCacheExpiresAt;
                    _cachedSwarmBus = swarmBus;
                    _swarmBusCacheEpoch++;

                    // Always publish the monitors and workspace summary built from this exact SwarmBus read so
                    // another request aligning against the older bus cannot leave newer bus data paired with stale monitors.
                    _cachedMonitors = monitors;
                    if (multiWorkspace is not null)
                    {
                        _cachedMultiWorkspace = multiWorkspace;
                    }

                    _monitorsCacheEpoch++;
                    _cachedMonitorsSwarmBusEpoch = _swarmBusCacheEpoch;

                    effectiveHygiene = ApplyHygieneOverlay(cachedHygiene, selectedHygieneOverride) with
                    {
                        GeneratedAtUtc = refreshedAt,
                        Sessions = BuildSessionHygieneList(monitors.Monitors)
                    };
                    publishedSwarmBusEpoch = _swarmBusCacheEpoch;
                    publishedMonitorsEpoch = _monitorsCacheEpoch;
                    publishedLocalEpoch = observedLocalEpoch;
                    break;
                }
            }
            finally
            {
                _localLock.Release();
            }

            if (rereadBusFromProvider)
            {
                busToAlign = await _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);
            }

            if (busToAlign is not null)
            {
                var (alignedMonitors, alignedMulti, alignedSessions) = await RealignTelemetryToSwarmBusAsync(
                    currentOptions,
                    currentPaths,
                    busToAlign,
                    latestGitBase,
                    currentOptions.ResolveBusyIdleThreshold(),
                    cancellationToken).ConfigureAwait(false);
                swarmBus = busToAlign;
                monitors = alignedMonitors;
                multiWorkspace = alignedMulti;
                baseMultiForOverlay = latestGitBase;
                refreshedAt = alignedMonitors.GeneratedAtUtc;
                effectiveHygiene = effectiveHygiene with
                {
                    GeneratedAtUtc = refreshedAt,
                    Sessions = alignedSessions
                };
            }
            else if (latestGitBase is not null)
            {
                multiWorkspace = _multiWorkspaceProvider.RefreshWithSwarmBus(
                    latestGitBase,
                    options,
                    paths,
                    swarmBus,
                    refreshedAt);
                baseMultiForOverlay = latestGitBase;
            }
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

        var pausedWorkspaces = TeamPersonaAndSpecialistResolver.LoadPausedWorkspaces(_configuration, options.PausedWorkspaces);
        var isAllWorkspaces = string.Equals(selected, AllWorkspaces, StringComparison.OrdinalIgnoreCase);
        var (overallStatus, warningCount) = ComputeOverallStatus(
            monitors,
            cachedGovernance,
            correlatedPipeline,
            effectiveHygiene,
            pausedWorkspaces,
            excludePausedKanbanDrift: isAllWorkspaces);
        var teamPersonas = TeamPersonaAndSpecialistResolver.LoadTeamPersonas(_configuration);
        var onDemandSpecialists = TeamPersonaAndSpecialistResolver.BuildOnDemandSpecialists(cachedGovernance, monitors, teamPersonas);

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
            KanbanSync: ReadKanbanSyncStatus(paths),
            BuildFreshness: GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, refreshedAt),
            TeamPersonas: teamPersonas,
            OnDemandSpecialists: onDemandSpecialists,
            PausedWorkspaces: pausedWorkspaces);

        if (selected is null)
        {
            var healthStamp = ResolvedPathsOptionsStamp.Capture(options);
            var defaultExpiresAt = capturedDefaultExpiresAt ?? refreshedAt;
            var healthExpiresAt = defaultExpiresAt < localExpiresAt ? defaultExpiresAt : localExpiresAt;
            await PublishHealthEntryIfEpochCurrentAsync(
                healthStamp,
                workspaceKey,
                snapshot,
                healthExpiresAt,
                publishedSwarmBusEpoch,
                publishedMonitorsEpoch,
                publishedLocalEpoch,
                cancellationToken).ConfigureAwait(false);
        }

        return snapshot;
    }

    private static MonitorsResponse BuildMonitorsResponse(
        MonitorInfo codexMonitor,
        MonitorInfo claudeMonitor,
        IReadOnlyList<MonitorInfo> antigravityMonitors,
        DateTimeOffset now)
    {
        var monitorList = new List<MonitorInfo>(2 + antigravityMonitors.Count)
        {
            codexMonitor,
            claudeMonitor
        };
        monitorList.AddRange(antigravityMonitors);
        var monitorSource = AggregateSourceHealth(monitorList.Select(static m => m.Source), now);
        var monitorSummary = ComputeActiveAgentsSummary(monitorList);
        return new MonitorsResponse(now, monitorList, monitorSource, monitorSummary);
    }

    private async Task<(MonitorsResponse Monitors, MultiWorkspaceSummary? MultiWorkspace, IReadOnlyList<ToolSessionHygiene> Sessions)>
        RealignTelemetryToSwarmBusAsync(
            DashboardOptions options,
            ResolvedDashboardPaths paths,
            SwarmBusResponse alignedBus,
            MultiWorkspaceSummary? baseMultiWorkspace,
            TimeSpan busyIdleThreshold,
            CancellationToken cancellationToken)
    {
        var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
        var claudeTask = _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, alignedBus.Sessions, cancellationToken);
        var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);
        await Task.WhenAll(codexTask, claudeTask, antigravityTask).ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var alignedMonitors = BuildMonitorsResponse(codexTask.Result, claudeTask.Result, antigravityTask.Result, now);
        var alignedMulti = baseMultiWorkspace is not null
            ? _multiWorkspaceProvider.RefreshWithSwarmBus(baseMultiWorkspace, options, paths, alignedBus, now)
            : null;
        var alignedSessions = BuildSessionHygieneList(alignedMonitors.Monitors);
        return (alignedMonitors, alignedMulti, alignedSessions);
    }

    private static HygieneResponse ApplyHygieneOverlay(HygieneResponse baseHygiene, HygieneView? overrideView) =>
        overrideView is null
            ? baseHygiene
            : baseHygiene with
            {
                Worktrees = overrideView.Worktrees,
                StaleWorktreeCount = overrideView.Worktrees.Count(static w => w.Status == "stale" && !w.IsDirty && !w.IsStatusUnknown),
                Source = overrideView.Source,
                Branches = overrideView.Branches,
                StaleLocalBranchCount = overrideView.StaleLocalBranchCount,
                StaleRemoteBranchCount = overrideView.StaleRemoteBranchCount,
                RepoHygieneGeneratedAtUtc = overrideView.GeneratedAtUtc
            };
}
