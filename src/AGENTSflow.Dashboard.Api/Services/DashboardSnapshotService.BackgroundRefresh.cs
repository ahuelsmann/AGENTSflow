using System.Diagnostics.CodeAnalysis;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private static readonly TimeSpan BackgroundRefreshFailureBackoff = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, DateTimeOffset> _backgroundRefreshCooldownUntilUtc =
        new(StringComparer.OrdinalIgnoreCase);

    internal bool HasCachedWorkspacePipeline(string workspace)
    {
        var (options, paths) = CaptureOptionsAndPaths();
        var key = BuildWorkspaceCacheKey(options, paths, workspace);
        return _workspacePipelineCache.ContainsKey(key);
    }

    internal bool TryTriggerBackgroundPipelineRefresh(DashboardOptions options, string? workspace = null)
    {
        var paths = _pathsProvider.GetResolvedPaths();
        var selected = NormalizeWorkspace(workspace, options, paths);
        if (selected is null)
        {
            return TryTriggerBackgroundDefaultPipelineRefresh(options, BuildPipelineCacheKey(options));
        }

        var targets = ResolveWorkspaceTargets(options, paths);
        return TryTriggerBackgroundWorkspacePipelineRefresh(options, paths, targets, selected);
    }

    internal bool TryTriggerBackgroundDefaultPipelineRefresh(DashboardOptions options, string pipelineKey)
    {
        var refreshKey = $"default|{pipelineKey}";
        var capturedOptions = CloneOptions(options);
        return TryScheduleBackgroundPipelineRefresh(refreshKey, async ct =>
        {
            await GetPipelineCachedAsync(
                    capturedOptions,
                    forceRefresh: false,
                    ct,
                    invalidateWorkspaceCaches: false,
                    allowStaleWhileRevalidate: false,
                    isBackgroundRefresh: true)
                .ConfigureAwait(false);
        });
    }

    internal bool TryTriggerBackgroundWorkspacePipelineRefresh(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected)
    {
        var wsKey = BuildWorkspaceCacheKey(options, paths, selected);
        var refreshKey = $"ws|{wsKey}";
        var capturedOptions = CloneOptions(options);
        var capturedTargets = targets.ToList();
        return TryScheduleBackgroundPipelineRefresh(refreshKey, async ct =>
        {
            var currentOptions = _optionsMonitor.CurrentValue;
            var currentPaths = _pathsProvider.GetResolvedPaths();
            if (!string.Equals(
                    BuildWorkspaceCacheKey(currentOptions, currentPaths, selected),
                    wsKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await GetWorkspacePipelineDetailsAsync(
                    capturedOptions,
                    paths,
                    capturedTargets,
                    selected,
                    forceRefresh: false,
                    ct,
                    prefetchedDefault: null,
                    allowStaleWhileRevalidate: false)
                .ConfigureAwait(false);
        });
    }

    internal Action<string>? OnWorkspacePipelineLockWaitForTesting { get; set; }

    private async Task WaitForWorkspacePipelineLockAsync(
        string lockKey,
        SemaphoreSlim keyLock,
        CancellationToken cancellationToken)
    {
        var lockWaitTask = keyLock.WaitAsync(cancellationToken);
        try
        {
            if (!lockWaitTask.IsCompleted)
            {
                OnWorkspacePipelineLockWaitForTesting?.Invoke(lockKey);
            }

            await lockWaitTask.ConfigureAwait(false);
        }
        catch
        {
            _ = lockWaitTask.ContinueWith(
                static (t, state) =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        ((SemaphoreSlim)state!).Release();
                    }
                },
                keyLock,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    internal async Task WaitForBackgroundPipelineRefreshForTestingAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_backgroundRefreshGate)
            {
                pending = _inflightBackgroundPipelineRefreshes.Values
                    .Where(static t => !t.IsCompleted)
                    .ToArray();
            }

            if (pending.Length == 0)
            {
                return;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private bool TryScheduleBackgroundPipelineRefresh(string refreshKey, Func<CancellationToken, Task> refreshAsync)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_backgroundRefreshGate)
        {
            if (_inflightBackgroundPipelineRefreshes.TryGetValue(refreshKey, out var existing) &&
                !existing.IsCompleted)
            {
                return false;
            }

            if (_backgroundRefreshCooldownUntilUtc.TryGetValue(refreshKey, out var cooldownUntil) &&
                now < cooldownUntil)
            {
                return false;
            }

            var timeout = BackgroundHealthRefreshTimeout;
            Task? scheduled = null;
            scheduled = Task.Run(async () =>
            {
                var failed = false;
                try
                {
                    using var cts = new CancellationTokenSource(timeout);
                    await refreshAsync(cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Background SWR pipeline refreshes never fault request callers.
                    failed = true;
                }
                finally
                {
                    lock (_backgroundRefreshGate)
                    {
                        if (failed)
                        {
                            _backgroundRefreshCooldownUntilUtc[refreshKey] =
                                _timeProvider.GetUtcNow().Add(BackgroundRefreshFailureBackoff);
                        }
                        else
                        {
                            _backgroundRefreshCooldownUntilUtc.Remove(refreshKey);
                        }

                        if (scheduled is not null &&
                            _inflightBackgroundPipelineRefreshes.TryGetValue(refreshKey, out var current) &&
                            ReferenceEquals(current, scheduled))
                        {
                            _inflightBackgroundPipelineRefreshes.TryRemove(refreshKey, out _);
                        }
                    }
                }
            });

            _inflightBackgroundPipelineRefreshes[refreshKey] = scheduled;
            return true;
        }
    }

    private bool TryResolveWorkspacePipelineFromCache(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> chosen,
        string selected,
        string key,
        DateTimeOffset now,
        PrefetchedDefaultPipeline? prefetchedDefault,
        bool allowStaleWhileRevalidate,
        [NotNullWhen(true)] out WorkspacePipelineResolution? resolution)
    {
        lock (_workspaceCachePublishGate)
        {
            if (!_workspacePipelineCache.TryGetValue(key, out var cachedFast))
            {
                resolution = null;
                return false;
            }

            var currentEpoch = Volatile.Read(ref _workspaceForceRefreshEpoch);
            if (IsPipelineEntryCurrentLocked(cachedFast, chosen, options, paths, now))
            {
                resolution = new WorkspacePipelineResolution(
                    cachedFast.Value,
                    cachedFast.Generation,
                    cachedFast.DefaultGeneration,
                    currentEpoch);
                return true;
            }

            if (!allowStaleWhileRevalidate)
            {
                resolution = null;
                return false;
            }

            if (chosen.Count == 1)
            {
                var ws = chosen[0];
                var defaultGenNow = Volatile.Read(ref _defaultPipelineGeneration);
                var hasNewerDefault = MatchesDefaultPipelineTarget(ws, options) &&
                    ((prefetchedDefault is not null && prefetchedDefault.Generation > cachedFast.DefaultGeneration) ||
                     (cachedFast.DefaultGeneration > 0 && defaultGenNow > cachedFast.DefaultGeneration));
                if (hasNewerDefault)
                {
                    resolution = null;
                    return false;
                }

                TryTriggerBackgroundWorkspacePipelineRefresh(options, paths, targets, selected);
                resolution = new WorkspacePipelineResolution(
                    cachedFast.Value,
                    cachedFast.Generation,
                    cachedFast.DefaultGeneration,
                    currentEpoch);
                return true;
            }

            var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
            var defaultChanged = cachedFast.DefaultGeneration > 0 && cachedFast.DefaultGeneration != currentDefaultGen;
            if (!defaultChanged && !HasNewerPartPipelineLocked(chosen, options, paths, cachedFast.Generation))
            {
                TryTriggerBackgroundWorkspacePipelineRefresh(options, paths, targets, selected);
                resolution = new WorkspacePipelineResolution(
                    cachedFast.Value,
                    cachedFast.Generation,
                    cachedFast.DefaultGeneration,
                    currentEpoch);
                return true;
            }

            if (IsBackgroundWorkspacePipelineRefreshInFlight(key))
            {
                resolution = new WorkspacePipelineResolution(
                    cachedFast.Value,
                    cachedFast.Generation,
                    cachedFast.DefaultGeneration,
                    currentEpoch);
                return true;
            }
        }

        resolution = null;
        return false;
    }

    private bool IsBackgroundWorkspacePipelineRefreshInFlight(string wsKey)
    {
        var refreshKey = $"ws|{wsKey}";
        lock (_backgroundRefreshGate)
        {
            return _inflightBackgroundPipelineRefreshes.TryGetValue(refreshKey, out var task) && !task.IsCompleted;
        }
    }

    private bool TryResolveSingleWorkspaceStaleFast(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        MultiWorkspaceProvider.ResolvedWorkspace ws,
        string wsCacheKey,
        PrefetchedDefaultPipeline? prefetchedDefault,
        out (MultiWorkspaceProvider.ResolvedWorkspace Workspace, PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation, long DefaultGeneration, long ForceRefreshEpoch) result)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_workspaceCachePublishGate)
        {
            if (_workspacePipelineCache.TryGetValue(wsCacheKey, out var cached))
            {
                var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
                var hasNewerDefault = MatchesDefaultPipelineTarget(ws, options) &&
                    ((prefetchedDefault is not null && prefetchedDefault.Generation > cached.DefaultGeneration) ||
                     (cached.DefaultGeneration > 0 && currentDefaultGen > cached.DefaultGeneration));
                if (!hasNewerDefault)
                {
                    if (!IsPipelineEntryCurrent(cached, now))
                    {
                        TryTriggerBackgroundWorkspacePipelineRefresh(options, paths, [ws], ws.WorkspaceId);
                    }

                    result = (
                        ws,
                        TagPipeline(cached.Value, ws),
                        cached.ExpiresAtUtc,
                        cached.Generation,
                        cached.DefaultGeneration,
                        Volatile.Read(ref _workspaceForceRefreshEpoch));
                    return true;
                }
            }
        }

        result = default;
        return false;
    }

    private static DashboardOptions CloneOptions(DashboardOptions source)
    {
        var copy = new DashboardOptions();
        copy.CopyFrom(source);
        return copy;
    }
}
