using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using Microsoft.Extensions.Logging;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private SnapshotPhaseTimings? _lastPhaseTimings;

    internal SnapshotPhaseTimings? LastPhaseTimings => Volatile.Read(ref _lastPhaseTimings);

    private async Task<(LocalSnapshotBundle Bundle, PipelineResponse Pipeline, DateTimeOffset PipelineExpiresAt, long DefaultPipelineGen, DateTimeOffset Now)>
        GetOrRefreshLocalSnapshotAsync(
            DashboardOptions options,
            ResolvedDashboardPaths paths,
            string localCacheKey,
            bool forceRefresh,
            Task<(PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation)> pipelineTask,
            CancellationToken cancellationToken)
    {
        var totalSw = Stopwatch.StartNew();
        var now = _timeProvider.GetUtcNow();

        LocalSnapshotBundle? fastBundle = null;
        long fastEpochBefore;
        long fastBusEpochBefore;
        long fastMonitorsEpochBefore;
        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TryGetCachedLocalBundleLocked(localCacheKey, forceRefresh, now, out fastBundle);
            fastEpochBefore = _localCacheEpoch;
            fastBusEpochBefore = _swarmBusCacheEpoch;
            fastMonitorsEpochBefore = _monitorsCacheEpoch;
        }
        finally
        {
            _localLock.Release();
        }

        if (fastBundle is not null &&
            await CompleteLocalCacheHitAsync(
                options, paths, localCacheKey, fastBundle, null,
                fastEpochBefore, fastBusEpochBefore, fastMonitorsEpochBefore, pipelineTask, totalSw, cancellationToken).ConfigureAwait(false) is { } fastHit)
        {
            return fastHit;
        }

        // GitHub can take seconds: wait for it before taking the lock, so other requests are only held up by local scans.
        var pipelineWasCompleted = pipelineTask.IsCompletedSuccessfully;
        double pipelineMs = 0;
        await MeasureAsync(() => pipelineTask, elapsed => pipelineMs = elapsed).ConfigureAwait(false);

        await _localRefreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long epochBefore;
            long swarmBusEpochBefore;
            long monitorsEpochBefore;
            now = _timeProvider.GetUtcNow();
            LocalSnapshotBundle? warmBundle = null;
            SwarmBusResponse? alignedOnlyBus = null;
            CachedRepoScans? warmRepoScans = null;
            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                TryGetCachedLocalBundleLocked(localCacheKey, forceRefresh, now, out warmBundle);
                if (!forceRefresh &&
                    string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                    _cachedGovernance is not null && _cachedHygiene is not null && _cachedSwarmBus is not null &&
                    _cachedMultiWorkspace is not null && _cachedReviewFindings is not null && now < _localCacheExpiresAt)
                {
                    warmRepoScans = new CachedRepoScans(_cachedGovernance, _cachedHygiene, _cachedMultiWorkspace, _cachedReviewFindings, _cachedChangelogVersion, _localCacheExpiresAt);
                    if (warmBundle is null) alignedOnlyBus = _cachedSwarmBus;
                }

                epochBefore = _localCacheEpoch;
                swarmBusEpochBefore = _swarmBusCacheEpoch;
                monitorsEpochBefore = _monitorsCacheEpoch;
            }
            finally
            {
                _localLock.Release();
            }

            if (warmBundle is not null &&
                await CompleteLocalCacheHitAsync(
                    options, paths, localCacheKey, warmBundle, warmRepoScans,
                    epochBefore, swarmBusEpochBefore, monitorsEpochBefore, pipelineTask, totalSw, cancellationToken).ConfigureAwait(false) is { } warmHit)
            {
                return warmHit;
            }

            if (warmRepoScans is { } scans && alignedOnlyBus is not null)
            {
                return await CompleteRealignedRepoScanHitAsync(
                    options,
                    paths,
                    alignedOnlyBus,
                    scans,
                    epochBefore,
                    swarmBusEpochBefore,
                    monitorsEpochBefore,
                    pipelineTask,
                    totalSw,
                    cancellationToken).ConfigureAwait(false);
            }

            var busyIdleThreshold = options.ResolveBusyIdleThreshold();
            var monitorSw = Stopwatch.StartNew();
            var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
            var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);
            var governanceTask = _governanceProvider.GetGovernanceAsync(paths, cancellationToken);

            double multiWsMs = 0;
            double reviewMs = 0;
            double worktreesMs = 0;

            async Task<(SwarmBusResponse SwarmBus, MonitorInfo Claude, MultiWorkspaceSummary MultiWorkspace, Providers.ReviewFindingsSnapshot ReviewFindings)>
                LoadBusDependentAsync()
            {
                var bus = await _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);
                var claudeT = _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, bus.Sessions, cancellationToken);
                var multiWsT = MeasureAsync(
                    () => _multiWorkspaceProvider.GetMultiWorkspaceAsync(options, paths, bus, cancellationToken),
                    elapsed => multiWsMs = elapsed);
                var reviewT = MeasureAsync(
                    () => GetOrRefreshReviewFindingsAsync(
                        options, paths, bus, localCacheKey, forceRefresh, _timeProvider.GetUtcNow(), cancellationToken),
                    elapsed => reviewMs = elapsed);
                await Task.WhenAll(claudeT, multiWsT, reviewT).ConfigureAwait(false);
                return (bus, claudeT.Result, multiWsT.Result, reviewT.Result);
            }

            async Task<(
                PipelineResponse Pipeline,
                DateTimeOffset PipelineExpiresAt,
                long DefaultGen,
                IReadOnlyList<WorktreeInfo> Worktrees,
                SourceHealth WorktreeSource,
                IReadOnlyList<BranchHygieneInfo> Branches,
                int StaleLocal,
                int StaleRemote)> LoadPipelineAndHygieneAsync()
            {
                var (resolvedPipe, resolvedPipeExp, resolvedGen) = await pipelineTask.ConfigureAwait(false);
                var wtSw = Stopwatch.StartNew();
                var worktreeT = _worktreeProvider.GetWorktreesAsync(paths, resolvedPipe.PullRequests, cancellationToken);
                var branchT = _worktreeProvider.GetBranchHygieneAsync(paths, resolvedPipe.PullRequests, cancellationToken);
                await Task.WhenAll(worktreeT, branchT).ConfigureAwait(false);
                worktreesMs = wtSw.Elapsed.TotalMilliseconds;
                var (wts, wtSrc) = worktreeT.Result;
                var (brs, stLocal, stRemote) = branchT.Result;
                return (resolvedPipe, resolvedPipeExp, resolvedGen, wts, wtSrc, brs, stLocal, stRemote);
            }

            var busDependentTask = LoadBusDependentAsync();
            var buildFreshness = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh, now);
            var pipelineAndHygieneTask = LoadPipelineAndHygieneAsync();

            // Await all independent branches together so hygiene overlaps with monitors/bus/multi-workspace
            // and no started task is left unobserved if another faults.
            await Task.WhenAll(
                busDependentTask,
                codexTask,
                antigravityTask,
                governanceTask,
                pipelineAndHygieneTask).ConfigureAwait(false);

            var (swarmBus, claudeMonitor, multiWorkspace, reviewFindings) = busDependentTask.Result;
            var (resolvedPipeline, resolvedPipelineExpiresAt, resolvedDefaultGen, worktrees, worktreeSource, branches, staleLocalBranches, staleRemoteBranches) =
                pipelineAndHygieneTask.Result;

            var monitorsMs = monitorSw.Elapsed.TotalMilliseconds;

            var completedNow = _timeProvider.GetUtcNow();
            var monitors = BuildMonitorsResponse(codexTask.Result, claudeMonitor, antigravityTask.Result, completedNow);
            var governance = governanceTask.Result;

            var sessions = BuildSessionHygieneList(monitors.Monitors);
            var staleCount = worktrees.Count(static w => w.Status == "stale" && !w.IsDirty && !w.IsStatusUnknown);
            var hygiene = new HygieneResponse(
                completedNow,
                sessions,
                worktrees,
                staleCount,
                worktreeSource,
                Branches: branches,
                StaleLocalBranchCount: staleLocalBranches,
                StaleRemoteBranchCount: staleRemoteBranches,
                RepoHygieneGeneratedAtUtc: completedNow);

            var changelogVersion = ReadLatestChangelogVersion(paths.AgentsFlowRepoPath);

            var ttl = Math.Max(1, options.LocalCacheTtlSeconds);
            var localExpiresAt = completedNow.AddSeconds(ttl);

            var effectiveMonitors = monitors;
            var effectiveHygiene = hygiene;
            var effectiveSwarmBus = swarmBus;
            var effectiveMultiWorkspace = multiWorkspace;
            var publishedSwarmBusEpoch = swarmBusEpochBefore;
            var publishedMonitorsEpoch = monitorsEpochBefore;
            var publishedLocalEpoch = epochBefore;
            const int maxBusAlignmentRetries = 3;
            for (var attempt = 0; attempt <= maxBusAlignmentRetries; attempt++)
            {
                SwarmBusResponse? busToAlign = null;
                bool rereadBusFromProvider = false;
                SwarmBusResponse? postExhaustionBus = null;
                MonitorsResponse? postExhaustionMonitors = null;
                long postExhaustionBusEpoch = 0;
                long postExhaustionMonitorsEpoch = 0;
                var (currentOptions, currentPaths) = CaptureOptionsAndPaths();
                var currentLocalKey = BuildLocalCacheKey(currentPaths, currentOptions);

                await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var configUnchanged = string.Equals(currentLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase);
                    if (!configUnchanged || _localCacheEpoch != epochBefore)
                    {
                        publishedLocalEpoch = -1;
                        break;
                    }

                    var sameCachedKey = _cachedLocalKey is null ||
                                        string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase);
                    if (!sameCachedKey)
                    {
                        // Active workspace/options reloaded cleanly while this refresh ran; replace prior workspace cache.
                        _cachedSwarmBus = effectiveSwarmBus;
                        _cachedMonitors = effectiveMonitors;
                        _swarmBusCacheEpoch++;
                        _monitorsCacheEpoch++;
                        _cachedMonitorsSwarmBusEpoch = _swarmBusCacheEpoch;
                        PublishLocalScanCachesLocked(
                            effectiveMultiWorkspace, governance, effectiveHygiene, reviewFindings, changelogVersion, localCacheKey, localExpiresAt);
                        publishedSwarmBusEpoch = _swarmBusCacheEpoch;
                        publishedMonitorsEpoch = _monitorsCacheEpoch;
                        publishedLocalEpoch = _localCacheEpoch;
                        break;
                    }

                    var busMoved = _swarmBusCacheEpoch != swarmBusEpochBefore;
                    var busOnlyMoved = busMoved &&
                        (_monitorsCacheEpoch == monitorsEpochBefore || _cachedMonitorsSwarmBusEpoch != _swarmBusCacheEpoch);
                    var telemetrySuperseded = busMoved && !busOnlyMoved;

                    if (telemetrySuperseded && attempt < maxBusAlignmentRetries)
                    {
                        // Another telemetry pass published during our refresh; re-read SwarmBus directly so we never
                        // fall back to an older bus snapshot.
                        rereadBusFromProvider = true;
                        swarmBusEpochBefore = _swarmBusCacheEpoch;
                        monitorsEpochBefore = _monitorsCacheEpoch;
                    }
                    else if (busOnlyMoved && _cachedSwarmBus is { } newerBus && attempt < maxBusAlignmentRetries)
                    {
                        if (newerBus.GeneratedAtUtc > effectiveSwarmBus.GeneratedAtUtc)
                        {
                            busToAlign = newerBus;
                        }
                        else
                        {
                            // Concurrent bus-only refresh read an older/equal DB snapshot first; re-read directly.
                            rereadBusFromProvider = true;
                        }

                        swarmBusEpochBefore = _swarmBusCacheEpoch;
                    }
                    else if (busMoved)
                    {
                        // Retry budget exhausted under sustained bus churn: capture the latest bus (and matching monitors
                        // if aligned) so we can finalize OUTSIDE `_localLock` without discarding repository scans.
                        if (_cachedSwarmBus is { } lockedBus)
                        {
                            postExhaustionBus = lockedBus;
                            postExhaustionBusEpoch = _swarmBusCacheEpoch;
                            if (_cachedMonitors is { } lockedMonitors && _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch)
                            {
                                postExhaustionMonitors = lockedMonitors;
                                postExhaustionMonitorsEpoch = _monitorsCacheEpoch;
                            }
                        }

                        publishedLocalEpoch = -1;
                    }
                    else
                    {
                        _cachedSwarmBus = effectiveSwarmBus;
                        _swarmBusCacheEpoch++;
                        _cachedMonitors = effectiveMonitors;
                        _monitorsCacheEpoch++;
                        _cachedMonitorsSwarmBusEpoch = _swarmBusCacheEpoch;

                        PublishLocalScanCachesLocked(
                            effectiveMultiWorkspace, governance, effectiveHygiene, reviewFindings, changelogVersion, localCacheKey, localExpiresAt);
                        publishedSwarmBusEpoch = _swarmBusCacheEpoch;
                        publishedMonitorsEpoch = _monitorsCacheEpoch;
                        publishedLocalEpoch = _localCacheEpoch;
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
                        multiWorkspace,
                        currentOptions.ResolveBusyIdleThreshold(),
                        cancellationToken).ConfigureAwait(false);
                    effectiveSwarmBus = busToAlign;
                    effectiveMonitors = alignedMonitors;
                    completedNow = alignedMonitors.GeneratedAtUtc;
                    effectiveMultiWorkspace = alignedMulti ?? effectiveMultiWorkspace;
                    effectiveHygiene = effectiveHygiene with
                    {
                        GeneratedAtUtc = alignedMonitors.GeneratedAtUtc,
                        Sessions = alignedSessions
                    };
                }
                else if (postExhaustionBus is not null)
                {
                    var alignedMonitors = postExhaustionMonitors;
                    var alignedMulti = alignedMonitors is not null
                        ? _multiWorkspaceProvider.RefreshWithSwarmBus(
                            effectiveMultiWorkspace, currentOptions, currentPaths, postExhaustionBus, alignedMonitors.GeneratedAtUtc)
                        : null;
                    IReadOnlyList<ToolSessionHygiene>? alignedSessions = alignedMonitors is not null
                        ? BuildSessionHygieneList(alignedMonitors.Monitors)
                        : null;
                    if (alignedMonitors is null || alignedMulti is null || alignedSessions is null)
                    {
                        (alignedMonitors, alignedMulti, alignedSessions) = await RealignTelemetryToSwarmBusAsync(
                            currentOptions, currentPaths, postExhaustionBus, effectiveMultiWorkspace, currentOptions.ResolveBusyIdleThreshold(), cancellationToken).ConfigureAwait(false);
                    }

                    var overlaidMulti = alignedMulti ?? effectiveMultiWorkspace;
                    var overlaidHygiene = effectiveHygiene with { GeneratedAtUtc = alignedMonitors.GeneratedAtUtc, Sessions = alignedSessions };
                    var (finalOptions, finalPaths) = CaptureOptionsAndPaths();
                    var finalConfigSame = string.Equals(BuildLocalCacheKey(finalPaths, finalOptions), localCacheKey, StringComparison.OrdinalIgnoreCase);

                    await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        var fullyAligned = _swarmBusCacheEpoch == postExhaustionBusEpoch &&
                                           (postExhaustionMonitors is null || _monitorsCacheEpoch == postExhaustionMonitorsEpoch);
                        if (finalConfigSame && _localCacheEpoch == epochBefore)
                        {
                            if (fullyAligned)
                            {
                                effectiveSwarmBus = postExhaustionBus;
                                effectiveMonitors = alignedMonitors;
                                completedNow = alignedMonitors.GeneratedAtUtc;
                                effectiveMultiWorkspace = overlaidMulti;
                                effectiveHygiene = overlaidHygiene;
                                if (postExhaustionMonitors is null)
                                {
                                    _cachedMonitors = alignedMonitors;
                                    _monitorsCacheEpoch++;
                                    _cachedMonitorsSwarmBusEpoch = _swarmBusCacheEpoch;
                                }

                                PublishLocalScanCachesLocked(
                                    effectiveMultiWorkspace, governance, effectiveHygiene, reviewFindings, changelogVersion, localCacheKey, localExpiresAt);
                                publishedSwarmBusEpoch = _swarmBusCacheEpoch;
                                publishedMonitorsEpoch = _monitorsCacheEpoch;
                                publishedLocalEpoch = _localCacheEpoch;
                            }
                            else
                            {
                                // Preserve coherent telemetry for this response (and only swap to cache when aligned);
                                // always persist completed repo scans so the next request skips git/worktree scans.
                                if (_cachedSwarmBus is { } lockedBus &&
                                    _cachedMonitors is { } lockedMonitors &&
                                    _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch)
                                {
                                    effectiveSwarmBus = lockedBus;
                                    effectiveMonitors = lockedMonitors;
                                }
                                else
                                {
                                    effectiveSwarmBus = postExhaustionBus;
                                    effectiveMonitors = alignedMonitors;
                                }

                                completedNow = effectiveMonitors.GeneratedAtUtc;
                                effectiveMultiWorkspace = _multiWorkspaceProvider.RefreshWithSwarmBus(
                                    effectiveMultiWorkspace, finalOptions, finalPaths, effectiveSwarmBus, completedNow);
                                effectiveHygiene = effectiveHygiene with
                                {
                                    GeneratedAtUtc = completedNow,
                                    Sessions = BuildSessionHygieneList(effectiveMonitors.Monitors)
                                };
                                PublishLocalScanCachesLocked(
                                    effectiveMultiWorkspace, governance, effectiveHygiene, reviewFindings, changelogVersion, localCacheKey, localExpiresAt);
                                publishedSwarmBusEpoch = _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch ? _swarmBusCacheEpoch : postExhaustionBusEpoch;
                                publishedMonitorsEpoch = _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch ? _monitorsCacheEpoch : postExhaustionMonitorsEpoch;
                                publishedLocalEpoch = _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch ? _localCacheEpoch : -1;
                            }
                        }
                    }
                    finally
                    {
                        _localLock.Release();
                    }

                    break;
                }
            }

            var timings = new SnapshotPhaseTimings(
                pipelineMs, monitorsMs, worktreesMs, multiWsMs, reviewMs,
                totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: false, PipelineCacheHit: pipelineWasCompleted);
            RecordPhaseTimings(timings);
            LogSlowSnapshotIfNeeded(timings, "default");

            var bundle = new LocalSnapshotBundle(
                effectiveMonitors, governance, effectiveHygiene, effectiveSwarmBus, effectiveMultiWorkspace,
                reviewFindings, changelogVersion, localExpiresAt, buildFreshness,
                publishedSwarmBusEpoch, publishedMonitorsEpoch, publishedLocalEpoch);
            return (bundle, resolvedPipeline, resolvedPipelineExpiresAt, resolvedDefaultGen, completedNow);
        }
        finally
        {
            _localRefreshLock.Release();
        }
    }

    private void RecordPhaseTimings(SnapshotPhaseTimings timings) =>
        Volatile.Write(ref _lastPhaseTimings, timings);
}
