using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using Microsoft.Extensions.Logging;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    internal sealed record LocalSnapshotBundle(
        MonitorsResponse Monitors,
        GovernanceResponse Governance,
        HygieneResponse Hygiene,
        SwarmBusResponse SwarmBus,
        MultiWorkspaceSummary MultiWorkspace,
        Providers.ReviewFindingsSnapshot ReviewFindings,
        string? ChangelogVersion,
        DateTimeOffset LocalExpiresAtUtc);

    internal sealed record SnapshotPhaseTimings(
        double PipelineMs,
        double MonitorsMs,
        double WorktreesMs,
        double MultiWorkspaceMs,
        double ReviewFindingsMs,
        double TotalMs,
        bool LocalCacheHit,
        bool PipelineCacheHit);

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

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedLocalBundleLocked(localCacheKey, forceRefresh, now, out var fastBundle))
            {
                var (pipeline, pipelineExpiresAt, defaultPipelineGen) = await pipelineTask.ConfigureAwait(false);
                var hitNow = _timeProvider.GetUtcNow();
                RecordPhaseTimings(new SnapshotPhaseTimings(
                    PipelineMs: 0,
                    MonitorsMs: 0,
                    WorktreesMs: 0,
                    MultiWorkspaceMs: 0,
                    ReviewFindingsMs: 0,
                    TotalMs: totalSw.Elapsed.TotalMilliseconds,
                    LocalCacheHit: true,
                    PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
                return (fastBundle, pipeline, pipelineExpiresAt, defaultPipelineGen, hitNow);
            }
        }
        finally
        {
            _localLock.Release();
        }

        await _localRefreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long epochBefore;
            now = _timeProvider.GetUtcNow();
            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (TryGetCachedLocalBundleLocked(localCacheKey, forceRefresh, now, out var warmBundle))
                {
                    var (pipeline, pipelineExpiresAt, defaultPipelineGen) = await pipelineTask.ConfigureAwait(false);
                    var warmNow = _timeProvider.GetUtcNow();
                    RecordPhaseTimings(new SnapshotPhaseTimings(
                        PipelineMs: 0,
                        MonitorsMs: 0,
                        WorktreesMs: 0,
                        MultiWorkspaceMs: 0,
                        ReviewFindingsMs: 0,
                        TotalMs: totalSw.Elapsed.TotalMilliseconds,
                        LocalCacheHit: true,
                        PipelineCacheHit: pipelineTask.IsCompletedSuccessfully));
                    return (warmBundle, pipeline, pipelineExpiresAt, defaultPipelineGen, warmNow);
                }

                epochBefore = _localCacheEpoch;
            }
            finally
            {
                _localLock.Release();
            }

            var busyIdleThreshold = options.ResolveBusyIdleThreshold();
            var monitorSw = Stopwatch.StartNew();
            var busTask = _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken);
            var codexTask = _codexProvider.GetMonitorAsync(paths, cancellationToken);
            var antigravityTask = _antigravityProvider.GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken);
            var governanceTask = _governanceProvider.GetGovernanceAsync(paths, cancellationToken);

            var swarmBus = await busTask.ConfigureAwait(false);
            var claudeTask = _claudeProvider.GetMonitorAsync(paths, busyIdleThreshold, swarmBus.Sessions, cancellationToken);

            var multiWsSw = Stopwatch.StartNew();
            var multiWorkspaceTask = _multiWorkspaceProvider
                .GetMultiWorkspaceAsync(options, paths, swarmBus, cancellationToken);
            var reviewSw = Stopwatch.StartNew();
            var reviewFindingsTask = GetOrRefreshReviewFindingsAsync(
                options, paths, swarmBus, localCacheKey, forceRefresh, _timeProvider.GetUtcNow(), cancellationToken);

            var pipeSw = Stopwatch.StartNew();
            var pipelineWasCompleted = pipelineTask.IsCompleted;
            var (resolvedPipeline, resolvedPipelineExpiresAt, resolvedDefaultGen) = await pipelineTask.ConfigureAwait(false);
            var pipelineMs = pipeSw.Elapsed.TotalMilliseconds;

            var wtSw = Stopwatch.StartNew();
            var worktreeTask = _worktreeProvider.GetWorktreesAsync(paths, resolvedPipeline.PullRequests, cancellationToken);
            var branchTask = _worktreeProvider.GetBranchHygieneAsync(paths, resolvedPipeline.PullRequests, cancellationToken);

            await Task.WhenAll(
                claudeTask,
                codexTask,
                antigravityTask,
                governanceTask,
                worktreeTask,
                branchTask,
                multiWorkspaceTask,
                reviewFindingsTask).ConfigureAwait(false);

            var monitorsMs = monitorSw.Elapsed.TotalMilliseconds;
            var worktreesMs = wtSw.Elapsed.TotalMilliseconds;
            var multiWsMs = multiWsSw.Elapsed.TotalMilliseconds;
            var reviewMs = reviewSw.Elapsed.TotalMilliseconds;

            var completedNow = _timeProvider.GetUtcNow();
            var monitorList = new List<MonitorInfo>(2 + antigravityTask.Result.Count)
            {
                codexTask.Result,
                claudeTask.Result
            };
            monitorList.AddRange(antigravityTask.Result);

            var monitorSource = AggregateSourceHealth(monitorList.Select(static m => m.Source), completedNow);
            var monitorSummary = ComputeActiveAgentsSummary(monitorList);
            var monitors = new MonitorsResponse(completedNow, monitorList, monitorSource, monitorSummary);
            var governance = governanceTask.Result;

            var (worktrees, worktreeSource) = worktreeTask.Result;
            var (branches, staleLocalBranches, staleRemoteBranches) = branchTask.Result;
            var sessions = BuildSessionHygieneList(monitorList);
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

            var multiWorkspace = multiWorkspaceTask.Result;
            var reviewFindings = reviewFindingsTask.Result;
            var changelogVersion = ReadLatestChangelogVersion(paths.AgentsFlowRepoPath);

            var ttl = Math.Max(1, options.LocalCacheTtlSeconds);
            var localExpiresAt = completedNow.AddSeconds(ttl);

            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_localCacheEpoch == epochBefore)
                {
                    _cachedMonitors = monitors;
                    _cachedGovernance = governance;
                    _cachedHygiene = hygiene;
                    _cachedSwarmBus = swarmBus;
                    _cachedMultiWorkspace = multiWorkspace;
                    _cachedReviewFindings = reviewFindings;
                    _cachedChangelogVersion = changelogVersion;
                    _cachedLocalKey = localCacheKey;
                    _swarmBusCacheEpoch++;
                    _localCacheEpoch++;
                    _localCacheExpiresAt = localExpiresAt;
                }
            }
            finally
            {
                _localLock.Release();
            }

            var timings = new SnapshotPhaseTimings(
                PipelineMs: pipelineMs,
                MonitorsMs: monitorsMs,
                WorktreesMs: worktreesMs,
                MultiWorkspaceMs: multiWsMs,
                ReviewFindingsMs: reviewMs,
                TotalMs: totalSw.Elapsed.TotalMilliseconds,
                LocalCacheHit: false,
                PipelineCacheHit: pipelineWasCompleted);
            RecordPhaseTimings(timings);
            LogSlowSnapshotIfNeeded(timings, "default");

            var bundle = new LocalSnapshotBundle(
                monitors,
                governance,
                hygiene,
                swarmBus,
                multiWorkspace,
                reviewFindings,
                changelogVersion,
                localExpiresAt);
            return (bundle, resolvedPipeline, resolvedPipelineExpiresAt, resolvedDefaultGen, completedNow);
        }
        finally
        {
            _localRefreshLock.Release();
        }
    }

    private bool TryGetCachedLocalBundleLocked(
        string localCacheKey,
        bool forceRefresh,
        DateTimeOffset now,
        out LocalSnapshotBundle bundle)
    {
        if (!forceRefresh &&
            string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
            _cachedMonitors is not null &&
            _cachedGovernance is not null &&
            _cachedHygiene is not null &&
            _cachedSwarmBus is not null &&
            _cachedMultiWorkspace is not null &&
            _cachedReviewFindings is not null &&
            now < _localCacheExpiresAt)
        {
            bundle = new LocalSnapshotBundle(
                _cachedMonitors,
                _cachedGovernance,
                _cachedHygiene,
                _cachedSwarmBus,
                _cachedMultiWorkspace,
                _cachedReviewFindings,
                _cachedChangelogVersion,
                _localCacheExpiresAt);
            return true;
        }

        bundle = default!;
        return false;
    }

    private void RecordPhaseTimings(SnapshotPhaseTimings timings) =>
        Volatile.Write(ref _lastPhaseTimings, timings);

    private void LogSlowSnapshotIfNeeded(SnapshotPhaseTimings timings, string workspaceScope)
    {
        if (_logger is null)
        {
            return;
        }

        if (timings.TotalMs >= 2000)
        {
            _logger.LogInformation(
                "Slow snapshot ({Scope}): total={TotalMs:F0}ms pipeline={PipelineMs:F0}ms monitors={MonitorsMs:F0}ms worktrees={WorktreesMs:F0}ms multiWs={MultiWsMs:F0}ms reviewFindings={ReviewMs:F0}ms cacheHit(local={LocalHit},pipe={PipeHit})",
                workspaceScope,
                timings.TotalMs,
                timings.PipelineMs,
                timings.MonitorsMs,
                timings.WorktreesMs,
                timings.MultiWorkspaceMs,
                timings.ReviewFindingsMs,
                timings.LocalCacheHit,
                timings.PipelineCacheHit);
        }
    }
}
