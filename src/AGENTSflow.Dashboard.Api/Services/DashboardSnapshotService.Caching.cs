using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using Microsoft.Extensions.Logging;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private const int DefaultMaxRefreshAttempts = 8;

    internal sealed record LocalSnapshotBundle(
        MonitorsResponse Monitors,
        GovernanceResponse Governance,
        HygieneResponse Hygiene,
        SwarmBusResponse SwarmBus,
        MultiWorkspaceSummary MultiWorkspace,
        Providers.ReviewFindingsSnapshot ReviewFindings,
        string? ChangelogVersion,
        DateTimeOffset LocalExpiresAtUtc,
        BuildFreshnessInfo? BuildFreshness = null,
        long SwarmBusEpoch = 0,
        long MonitorsEpoch = 0,
        long LocalEpoch = 0);

    internal sealed record SnapshotPhaseTimings(
        double PipelineMs,
        double MonitorsMs,
        double WorktreesMs,
        double MultiWorkspaceMs,
        double ReviewFindingsMs,
        double TotalMs,
        bool LocalCacheHit,
        bool PipelineCacheHit);

    private sealed record CachedDefaultPipeline(
        PipelineResponse Response,
        string CacheKey,
        DateTimeOffset ExpiresAtUtc,
        long Generation);

    private readonly SemaphoreSlim _localLock = new(1, 1);
    private readonly SemaphoreSlim _localRefreshLock = new(1, 1);
    private readonly SemaphoreSlim _pipelineLock = new(1, 1);
    private readonly Lock _backgroundRefreshGate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> _inflightBackgroundPipelineRefreshes =
        new(StringComparer.OrdinalIgnoreCase);

    private MonitorsResponse? _cachedMonitors;
    private GovernanceResponse? _cachedGovernance;
    private HygieneResponse? _cachedHygiene;
    private SwarmBusResponse? _cachedSwarmBus;
    private MultiWorkspaceSummary? _cachedMultiWorkspace;
    private Providers.ReviewFindingsSnapshot? _cachedReviewFindings;
    private DateTimeOffset _reviewFindingsCacheExpiresAt = DateTimeOffset.MinValue;
    private string? _cachedReviewFindingsKey;
    private string? _cachedChangelogVersion;
    private string? _cachedLocalKey;
    private long _swarmBusCacheEpoch;
    private long _monitorsCacheEpoch;
    private long _cachedMonitorsSwarmBusEpoch;
    private long _localCacheEpoch;
    private DateTimeOffset _localCacheExpiresAt = DateTimeOffset.MinValue;

    private CachedDefaultPipeline? _cachedDefaultPipeline;
    private long _defaultPipelineGeneration;

    public async Task<SwarmBusResponse> GetSwarmBusAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        if (forceRefresh)
        {
            return await RefreshSwarmBusAsync(cancellationToken).ConfigureAwait(false);
        }

        var snapshot = await GetSnapshotAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
        return snapshot.SwarmBus ?? await RefreshSwarmBusAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<SwarmBusResponse> RefreshSwarmBusAsync(CancellationToken cancellationToken) =>
        RefreshSwarmBusAsync(maxAttempts: DefaultMaxRefreshAttempts, cancellationToken);

    internal async Task<SwarmBusResponse> RefreshSwarmBusAsync(int maxAttempts, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var refreshed = await TryRefreshActiveSwarmBusAsync(cancellationToken).ConfigureAwait(false);
            if (refreshed is not null)
            {
                return refreshed;
            }
        }

        throw new SwarmBusContentionException(
            $"Swarm bus refresh superseded after {maxAttempts} attempts; retry request.");
    }

    public async Task<SwarmBusResponse?> TryRefreshActiveSwarmBusAsync(CancellationToken cancellationToken)
    {
        var optionsEpochBefore = Volatile.Read(ref _optionsChangeEpoch);
        var (options, paths) = CaptureOptionsAndPaths();
        var localCacheKey = BuildLocalCacheKey(paths, options);
        var observedWorkspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
        long observedEpoch;

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            observedEpoch = _swarmBusCacheEpoch;
        }
        finally
        {
            _localLock.Release();
        }

        var fresh = await _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);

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
            var sameWorkspace = sameConfigGeneration
                && string.Equals(currentKey, localCacheKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(currentWorkspaceKey, observedWorkspaceKey, StringComparison.OrdinalIgnoreCase)
                && (_cachedLocalKey is null || string.Equals(_cachedLocalKey, localCacheKey, StringComparison.OrdinalIgnoreCase));
            if (sameWorkspace && observedEpoch == _swarmBusCacheEpoch)
            {
                _cachedSwarmBus = fresh;
                _cachedLocalKey ??= localCacheKey;
                _swarmBusCacheEpoch++;

                var existingHealth = Volatile.Read(ref _cachedHealthEntry);
                if (existingHealth is not null &&
                    string.Equals(existingHealth.WorkspaceKey, currentWorkspaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    var updatedSources = new Dictionary<string, SourceHealth>(
                        existingHealth.Response.Sources,
                        StringComparer.OrdinalIgnoreCase)
                    {
                        ["swarmBus"] = fresh.Source
                    };
                    Volatile.Write(
                        ref _cachedHealthEntry,
                        existingHealth with { Response = existingHealth.Response with { Sources = updatedSources } });
                }

                return fresh;
            }

            return null;
        }
        finally
        {
            _localLock.Release();
        }
    }

    internal async Task<Providers.ReviewFindingsSnapshot> GetOrRefreshReviewFindingsAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmBusResponse swarmBus,
        string localCacheKey,
        bool forceRefresh,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!forceRefresh)
        {
            await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_cachedReviewFindings is not null &&
                    string.Equals(_cachedReviewFindingsKey, localCacheKey, StringComparison.OrdinalIgnoreCase) &&
                    now < _reviewFindingsCacheExpiresAt)
                {
                    return _cachedReviewFindings;
                }
            }
            finally
            {
                _localLock.Release();
            }
        }

        var fresh = await _reviewFindingsProvider
            .GetFindingsAsync(options, paths, swarmBus, cancellationToken)
            .ConfigureAwait(false);

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _cachedReviewFindings = fresh;
            _cachedReviewFindingsKey = localCacheKey;
            _reviewFindingsCacheExpiresAt = _timeProvider.GetUtcNow().AddSeconds(Math.Max(30, options.GitHubCacheTtlSeconds));
        }
        finally
        {
            _localLock.Release();
        }

        return fresh;
    }

    internal Task<(PipelineResponse? Response, DateTimeOffset ExpiresAtUtc, long Generation)> TryGetWarmDefaultPipelineAsync(
        DashboardOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pipelineKey = BuildPipelineCacheKey(options);
        var entry = Volatile.Read(ref _cachedDefaultPipeline);
        var now = _timeProvider.GetUtcNow();
        if (entry is not null &&
            string.Equals(entry.CacheKey, pipelineKey, StringComparison.OrdinalIgnoreCase) &&
            now < entry.ExpiresAtUtc)
        {
            return Task.FromResult<(PipelineResponse?, DateTimeOffset, long)>((entry.Response, entry.ExpiresAtUtc, entry.Generation));
        }

        return Task.FromResult<(PipelineResponse?, DateTimeOffset, long)>((null, DateTimeOffset.MinValue, 0));
    }

    private async Task<(PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation)> GetPipelineCachedAsync(
        DashboardOptions options,
        bool forceRefresh,
        CancellationToken cancellationToken,
        bool invalidateWorkspaceCaches = true,
        bool allowStaleWhileRevalidate = false,
        bool isBackgroundRefresh = false)
    {
        var pipelineKey = BuildPipelineCacheKey(options);

        if (!forceRefresh)
        {
            var fastEntry = Volatile.Read(ref _cachedDefaultPipeline);
            var fastNow = _timeProvider.GetUtcNow();
            if (fastEntry is not null &&
                string.Equals(fastEntry.CacheKey, pipelineKey, StringComparison.OrdinalIgnoreCase))
            {
                if (fastNow < fastEntry.ExpiresAtUtc)
                {
                    return (fastEntry.Response, fastEntry.ExpiresAtUtc, fastEntry.Generation);
                }

                if (allowStaleWhileRevalidate)
                {
                    TryTriggerBackgroundDefaultPipelineRefresh(options, pipelineKey);
                    return (fastEntry.Response, fastEntry.ExpiresAtUtc, fastEntry.Generation);
                }
            }
        }

        await _pipelineLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var lockedEntry = Volatile.Read(ref _cachedDefaultPipeline);
            if (!forceRefresh &&
                lockedEntry is not null &&
                string.Equals(lockedEntry.CacheKey, pipelineKey, StringComparison.OrdinalIgnoreCase))
            {
                if (now < lockedEntry.ExpiresAtUtc)
                {
                    return (lockedEntry.Response, lockedEntry.ExpiresAtUtc, lockedEntry.Generation);
                }

                if (allowStaleWhileRevalidate)
                {
                    TryTriggerBackgroundDefaultPipelineRefresh(options, pipelineKey);
                    return (lockedEntry.Response, lockedEntry.ExpiresAtUtc, lockedEntry.Generation);
                }
            }

            var result = await _pipelineProvider.GetPipelineAsync(options, cancellationToken).ConfigureAwait(false);
            var completedAt = _timeProvider.GetUtcNow();

            if (isBackgroundRefresh)
            {
                var currentKey = BuildPipelineCacheKey(_optionsMonitor.CurrentValue);
                if (!string.Equals(currentKey, pipelineKey, StringComparison.OrdinalIgnoreCase))
                {
                    var latest = Volatile.Read(ref _cachedDefaultPipeline);
                    return latest is not null
                        ? (latest.Response, latest.ExpiresAtUtc, latest.Generation)
                        : (result, completedAt, Volatile.Read(ref _defaultPipelineGeneration));
                }
            }

            var newGen = Interlocked.Increment(ref _defaultPipelineGeneration);
            var ttl = Math.Max(5, options.GitHubCacheTtlSeconds);
            var expiresAt = completedAt.AddSeconds(ttl);
            Volatile.Write(ref _cachedDefaultPipeline, new CachedDefaultPipeline(result, pipelineKey, expiresAt, newGen));
            if (forceRefresh && invalidateWorkspaceCaches)
            {
                InvalidateDefaultDependentWorkspaceCachesLocked();
            }

            return (result, expiresAt, newGen);
        }
        finally
        {
            _pipelineLock.Release();
        }
    }

    private static string BuildPipelineCacheKey(DashboardOptions options) =>
        $"{options.GitHubRepository?.Trim()}|{options.GitHubProjectOwner?.Trim()}|{options.GitHubProjectNumber}";

    private static string BuildLocalCacheKey(ResolvedDashboardPaths paths, DashboardOptions options) =>
        $"{paths.AgentsFlowRepoPath}|{paths.MobaFlowRepoPath}|{paths.SwarmBusDbPath}|{options.BusyIdleAfterMinutes}|{options.SwarmConfigPath}|{options.WorkspaceId}";

    private void InvalidateDefaultDependentWorkspaceCachesLocked()
    {
        lock (_workspaceCachePublishGate)
        {
            _workspaceForceRefreshEpoch++;
            foreach (var pair in _workspacePipelineCache.ToArray())
            {
                if (pair.Value.DefaultGeneration > 0 ||
                    pair.Key.StartsWith($"{AllWorkspaces}|", StringComparison.OrdinalIgnoreCase))
                {
                    _workspacePipelineCache.TryRemove(pair.Key, out _);
                }
            }

            foreach (var pair in _workspaceHygieneCache.ToArray())
            {
                if (pair.Value.DefaultGeneration > 0 ||
                    pair.Key.StartsWith($"{AllWorkspaces}|", StringComparison.OrdinalIgnoreCase))
                {
                    _workspaceHygieneCache.TryRemove(pair.Key, out _);
                }
            }
        }
    }

    private static async Task<T> MeasureAsync<T>(Func<Task<T>> action, Action<double> recordElapsedMs)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            recordElapsedMs(sw.Elapsed.TotalMilliseconds);
        }
    }

    private void LogSlowSnapshotIfNeeded(SnapshotPhaseTimings timings, string workspaceScope)
    {
        if (_logger is null || timings.TotalMs < 2000)
        {
            return;
        }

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

    private void PublishLocalScanCachesLocked(
        MultiWorkspaceSummary multiWorkspace,
        GovernanceResponse governance,
        HygieneResponse hygiene,
        Providers.ReviewFindingsSnapshot reviewFindings,
        string? changelogVersion,
        string localCacheKey,
        DateTimeOffset localExpiresAt)
    {
        _cachedMultiWorkspace = multiWorkspace;
        _cachedGovernance = governance;
        _cachedHygiene = hygiene;
        _cachedReviewFindings = reviewFindings;
        _cachedChangelogVersion = changelogVersion;
        _cachedLocalKey = localCacheKey;
        _localCacheEpoch++;
        _localCacheExpiresAt = localExpiresAt;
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
            _cachedMonitorsSwarmBusEpoch == _swarmBusCacheEpoch &&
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
                _localCacheExpiresAt,
                BuildFreshness: null,
                _swarmBusCacheEpoch,
                _monitorsCacheEpoch,
                _localCacheEpoch);
            return true;
        }

        bundle = default!;
        return false;
    }
}

/// <summary>
/// Raised when bounded <see cref="DashboardSnapshotService.RefreshSwarmBusAsync(CancellationToken)"/> attempts
/// are repeatedly superseded by concurrent workspace changes or cache updates.
/// </summary>
public sealed class SwarmBusContentionException(string message) : Exception(message);

/// <summary>
/// Raised when bounded All Projects pipeline aggregate refresh attempts are repeatedly superseded by concurrent updates.
/// </summary>
public sealed class WorkspacePipelineContentionException(string message) : Exception(message);
