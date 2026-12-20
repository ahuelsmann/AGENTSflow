using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly record struct CachedRepoScans(
        GovernanceResponse Governance,
        HygieneResponse Hygiene,
        MultiWorkspaceSummary MultiWorkspace,
        Providers.ReviewFindingsSnapshot ReviewFindings,
        string? ChangelogVersion,
        DateTimeOffset LocalExpiresAt);

    private async Task<(LocalSnapshotBundle Bundle, PipelineResponse Pipeline, DateTimeOffset PipelineExpiresAt, long DefaultPipelineGen, DateTimeOffset Now)?>
        CompleteLocalCacheHitAsync(
            DashboardOptions options,
            ResolvedDashboardPaths paths,
            string localCacheKey,
            LocalSnapshotBundle bundle,
            CachedRepoScans? warmRepoScans,
            long epochBefore,
            long swarmBusEpochBefore,
            long monitorsEpochBefore,
            Task<(PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation)> pipelineTask,
            Stopwatch totalSw,
            CancellationToken cancellationToken)
    {
        var pipelineWasCached = pipelineTask.IsCompletedSuccessfully;
        var (pipeline, pipelineExpiresAt, defaultPipelineGen) = await pipelineTask.ConfigureAwait(false);
        var hitNow = _timeProvider.GetUtcNow();
        if (!pipelineWasCached)
        {
            LocalSnapshotBundle? updatedBundle = null;
            SwarmBusResponse? updatedBus = null;
            CachedRepoScans? updatedScans = null;
            long updatedEpoch = 0;
            long updatedBusEpoch = 0;
            long updatedMonitorsEpoch = 0;
            var unchanged = false;

            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                unchanged = _localCacheEpoch == epochBefore &&
                            _swarmBusCacheEpoch == swarmBusEpochBefore &&
                            _monitorsCacheEpoch == monitorsEpochBefore &&
                            string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase);
                if (!unchanged)
                {
                    if (TryGetCachedLocalBundleLocked(localCacheKey, forceRefresh: false, hitNow, out var newerBundle) &&
                        newerBundle is not null)
                    {
                        updatedBundle = newerBundle;
                    }
                    else if (string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                             _cachedSwarmBus is { } freshBus &&
                             _cachedGovernance is not null && _cachedHygiene is not null &&
                             _cachedMultiWorkspace is not null && _cachedReviewFindings is not null)
                    {
                        updatedBus = freshBus;
                        updatedScans = new CachedRepoScans(_cachedGovernance, _cachedHygiene, _cachedMultiWorkspace, _cachedReviewFindings, _cachedChangelogVersion, _localCacheExpiresAt);
                        updatedEpoch = _localCacheEpoch;
                        updatedBusEpoch = _swarmBusCacheEpoch;
                        updatedMonitorsEpoch = _monitorsCacheEpoch;
                    }
                    else if (warmRepoScans is { } fallbackScans && _cachedSwarmBus is { } fallbackBus &&
                             string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase))
                    {
                        updatedBus = fallbackBus;
                        updatedScans = fallbackScans;
                        updatedEpoch = _localCacheEpoch;
                        updatedBusEpoch = _swarmBusCacheEpoch;
                        updatedMonitorsEpoch = _monitorsCacheEpoch;
                    }
                }
            }
            finally
            {
                _localLock.Release();
            }

            if (updatedBundle is not null)
            {
                var freshBuildUpdated = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, hitNow);
                RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: true, PipelineCacheHit: false));
                return (updatedBundle with { BuildFreshness = freshBuildUpdated }, pipeline, pipelineExpiresAt, defaultPipelineGen, hitNow);
            }

            if (updatedBus is not null && updatedScans is { } scansToAlign)
            {
                return await CompleteRealignedRepoScanHitAsync(
                    options,
                    paths,
                    updatedBus,
                    scansToAlign,
                    updatedEpoch,
                    updatedBusEpoch,
                    updatedMonitorsEpoch,
                    Task.FromResult((pipeline, pipelineExpiresAt, defaultPipelineGen)),
                    totalSw,
                    cancellationToken).ConfigureAwait(false);
            }

            if (!unchanged)
            {
                // Local cache was invalidated or workspace config switched while waiting on pipelineTask; recompute fresh.
                return null;
            }
        }

        var freshBuild = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, hitNow);
        RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: true, PipelineCacheHit: pipelineWasCached));
        return (bundle with { BuildFreshness = freshBuild }, pipeline, pipelineExpiresAt, defaultPipelineGen, hitNow);
    }

    private async Task<(LocalSnapshotBundle Bundle, PipelineResponse Pipeline, DateTimeOffset PipelineExpiresAt, long DefaultPipelineGen, DateTimeOffset Now)>
        CompleteRealignedRepoScanHitAsync(
            DashboardOptions options,
            ResolvedDashboardPaths paths,
            SwarmBusResponse alignedOnlyBus,
            CachedRepoScans scans,
            long epochBefore,
            long swarmBusEpochBefore,
            long monitorsEpochBefore,
            Task<(PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation)> pipelineTask,
            Stopwatch totalSw,
            CancellationToken cancellationToken)
    {
        var currentBus = alignedOnlyBus;
        var currentBusEpoch = swarmBusEpochBefore;
        var currentMonitorsEpoch = monitorsEpochBefore;
        var (pipe, pipeExp, pipeGen) = await pipelineTask.ConfigureAwait(false);
        const int maxAlignRetries = 3;

        for (var attempt = 0; attempt <= maxAlignRetries; attempt++)
        {
            var (alMon, alMulti, alSess) = await RealignTelemetryToSwarmBusAsync(
                options, paths, currentBus, scans.MultiWorkspace, options.ResolveBusyIdleThreshold(), cancellationToken).ConfigureAwait(false);
            var alignedNow = alMon.GeneratedAtUtc;
            var alHyg = scans.Hygiene with { GeneratedAtUtc = alignedNow, Sessions = alSess };
            var alMultiOut = alMulti ?? scans.MultiWorkspace;
            SwarmBusResponse? retryBus = null;
            LocalSnapshotBundle? newerAlignedBundle = null;

            var expectedLocalKey = BuildLocalCacheKey(paths, options);
            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var sameLocalKey = ReferenceEquals(_optionsMonitor.CurrentValue, options) &&
                                   string.Equals(_cachedLocalKey, expectedLocalKey, StringComparison.OrdinalIgnoreCase);
                if (sameLocalKey &&
                    _localCacheEpoch != epochBefore &&
                    TryGetCachedLocalBundleLocked(expectedLocalKey, forceRefresh: false, alignedNow, out var cached))
                {
                    newerAlignedBundle = cached;
                }
                else if ((_cachedLocalKey is null || sameLocalKey) &&
                         ReferenceEquals(_optionsMonitor.CurrentValue, options) &&
                         _swarmBusCacheEpoch == currentBusEpoch &&
                         _monitorsCacheEpoch == currentMonitorsEpoch &&
                         _localCacheEpoch == epochBefore)
                {
                    _cachedMonitors = alMon;
                    _monitorsCacheEpoch++;
                    _cachedMonitorsSwarmBusEpoch = _swarmBusCacheEpoch;
                    _cachedMultiWorkspace = alMultiOut;
                    _cachedHygiene = alHyg;
                    var build = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, alignedNow);
                    RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: false, PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
                    return (
                        new LocalSnapshotBundle(
                            alMon,
                            scans.Governance,
                            alHyg,
                            currentBus,
                            alMultiOut,
                            scans.ReviewFindings,
                            scans.ChangelogVersion,
                            scans.LocalExpiresAt,
                            build,
                            currentBusEpoch,
                            _monitorsCacheEpoch,
                            epochBefore),
                        pipe,
                        pipeExp,
                        pipeGen,
                        alignedNow);
                }
                else if (sameLocalKey &&
                         _cachedSwarmBus is { } lockedBus &&
                         _cachedMonitors is { } lockedMonitors &&
                         _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch)
                {
                    var lockedNow = lockedMonitors.GeneratedAtUtc;
                    var lockedMulti = _multiWorkspaceProvider.RefreshWithSwarmBus(scans.MultiWorkspace, options, paths, lockedBus, lockedNow);
                    var lockedHyg = scans.Hygiene with { GeneratedAtUtc = lockedNow, Sessions = BuildSessionHygieneList(lockedMonitors.Monitors) };
                    var build = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, lockedNow);
                    RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: false, PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
                    return (
                        new LocalSnapshotBundle(
                            lockedMonitors,
                            scans.Governance,
                            lockedHyg,
                            lockedBus,
                            lockedMulti,
                            scans.ReviewFindings,
                            scans.ChangelogVersion,
                            scans.LocalExpiresAt,
                            build,
                            _swarmBusCacheEpoch,
                            _monitorsCacheEpoch,
                            _localCacheEpoch),
                        pipe,
                        pipeExp,
                        pipeGen,
                        lockedNow);
                }
                else if (sameLocalKey && attempt < maxAlignRetries && _cachedSwarmBus is { } movedBus && _localCacheEpoch == epochBefore)
                {
                    retryBus = movedBus;
                    currentBusEpoch = _swarmBusCacheEpoch;
                    currentMonitorsEpoch = _monitorsCacheEpoch;
                }
            }
            finally
            {
                _localLock.Release();
            }

            if (newerAlignedBundle is not null)
            {
                var build = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, alignedNow);
                RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: true, PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
                return (newerAlignedBundle with { BuildFreshness = build }, pipe, pipeExp, pipeGen, alignedNow);
            }

            if (retryBus is not null)
            {
                currentBus = retryBus;
                continue;
            }

            var fallbackBuild = GetOrRefreshBuildFreshnessNonBlocking(paths, forceRefresh: false, alignedNow);
            RecordPhaseTimings(new SnapshotPhaseTimings(0, 0, 0, 0, 0, totalSw.Elapsed.TotalMilliseconds, LocalCacheHit: false, PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
            return (
                new LocalSnapshotBundle(
                    alMon,
                    scans.Governance,
                    alHyg,
                    currentBus,
                    alMultiOut,
                    scans.ReviewFindings,
                    scans.ChangelogVersion,
                    scans.LocalExpiresAt,
                    fallbackBuild,
                    currentBusEpoch,
                    currentMonitorsEpoch,
                    -1),
                pipe,
                pipeExp,
                pipeGen,
                alignedNow);
        }

        throw new UnreachableException();
    }
}
