using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private const int DefaultMaxRefreshAttempts = 8;

    private readonly SemaphoreSlim _localLock = new(1, 1);
    private readonly SemaphoreSlim _pipelineLock = new(1, 1);

    private MonitorsResponse? _cachedMonitors;
    private GovernanceResponse? _cachedGovernance;
    private HygieneResponse? _cachedHygiene;
    private SwarmBusResponse? _cachedSwarmBus;
    private MultiWorkspaceSummary? _cachedMultiWorkspace;
    private string? _cachedChangelogVersion;
    private string? _cachedLocalKey;
    private long _swarmBusCacheEpoch;
    private DateTimeOffset _localCacheExpiresAt = DateTimeOffset.MinValue;

    private PipelineResponse? _cachedPipeline;
    private string? _cachedPipelineKey;
    private DateTimeOffset _pipelineCacheExpiresAt = DateTimeOffset.MinValue;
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
        DashboardOptions options;
        ResolvedDashboardPaths paths;
        string localCacheKey;
        string observedWorkspaceKey;
        long observedEpoch;

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            options = _optionsMonitor.CurrentValue;
            paths = _pathsProvider.GetResolvedPaths();
            localCacheKey = BuildLocalCacheKey(paths, options);
            observedWorkspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
            observedEpoch = _swarmBusCacheEpoch;
        }
        finally
        {
            _localLock.Release();
        }

        var fresh = await _swarmBusProvider.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);

        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var currentOptions = _optionsMonitor.CurrentValue;
            var currentPaths = _pathsProvider.GetResolvedPaths();
            var currentKey = BuildLocalCacheKey(currentPaths, currentOptions);
            var currentWorkspaceKey = GetCurrentHealthWorkspaceKey(currentOptions, currentPaths);
            var sameWorkspace = string.Equals(currentKey, localCacheKey, StringComparison.OrdinalIgnoreCase)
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

    internal async Task<(PipelineResponse? Response, DateTimeOffset ExpiresAtUtc, long Generation)> TryGetWarmDefaultPipelineAsync(
        DashboardOptions options,
        CancellationToken cancellationToken)
    {
        var pipelineKey = BuildPipelineCacheKey(options);

        await _pipelineLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_cachedPipeline is not null &&
                string.Equals(_cachedPipelineKey, pipelineKey, StringComparison.OrdinalIgnoreCase) &&
                now < _pipelineCacheExpiresAt)
            {
                return (_cachedPipeline, _pipelineCacheExpiresAt, Volatile.Read(ref _defaultPipelineGeneration));
            }

            return (null, DateTimeOffset.MinValue, 0);
        }
        finally
        {
            _pipelineLock.Release();
        }
    }

    private async Task<(PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation)> GetPipelineCachedAsync(
        DashboardOptions options,
        bool forceRefresh,
        CancellationToken cancellationToken,
        bool invalidateWorkspaceCaches = true)
    {
        var pipelineKey = BuildPipelineCacheKey(options);

        await _pipelineLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (!forceRefresh &&
                _cachedPipeline is not null &&
                string.Equals(_cachedPipelineKey, pipelineKey, StringComparison.OrdinalIgnoreCase) &&
                now < _pipelineCacheExpiresAt)
            {
                return (_cachedPipeline, _pipelineCacheExpiresAt, Volatile.Read(ref _defaultPipelineGeneration));
            }

            var result = await _pipelineProvider.GetPipelineAsync(options, cancellationToken).ConfigureAwait(false);
            var completedAt = _timeProvider.GetUtcNow();
            _cachedPipeline = result;
            _cachedPipelineKey = pipelineKey;
            var newGen = Interlocked.Increment(ref _defaultPipelineGeneration);

            var ttl = Math.Max(5, options.GitHubCacheTtlSeconds);
            var expiresAt = completedAt.AddSeconds(ttl);
            _pipelineCacheExpiresAt = expiresAt;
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
