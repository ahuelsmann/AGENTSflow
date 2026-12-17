using System.Collections.Concurrent;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _workspacePipelineLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _workspaceCachePublishGate = new();
    private long _workspaceForceRefreshEpoch;
    private long _workspacePipelineGeneration;

    private SemaphoreSlim GetWorkspacePipelineLock(string key) =>
        _workspacePipelineLocks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));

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

    private bool IsPipelineEntryCurrent(TimedEntry<PipelineResponse> entry, DateTimeOffset now) =>
        now < entry.ExpiresAtUtc &&
        (entry.DefaultGeneration == 0 || entry.DefaultGeneration == Volatile.Read(ref _defaultPipelineGeneration));

    private bool IsPipelineEntryCurrentLocked(
        TimedEntry<PipelineResponse> entry,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> chosen,
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        DateTimeOffset now)
    {
        if (!IsPipelineEntryCurrent(entry, now))
        {
            return false;
        }

        if (chosen.Count > 1 && HasNewerPartPipelineLocked(chosen, options, paths, entry.Generation))
        {
            return false;
        }

        return true;
    }

    private bool HasNewerPartPipelineLocked(
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> chosen,
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        long aggregateGeneration)
    {
        foreach (var ws in chosen)
        {
            var partKey = BuildWorkspaceCacheKey(options, paths, ws.WorkspaceId);
            if (_workspacePipelineCache.TryGetValue(partKey, out var currentPart) &&
                currentPart.Generation > aggregateGeneration)
            {
                return true;
            }
        }

        return false;
    }

    internal sealed record PrefetchedDefaultPipeline(
        PipelineResponse Pipeline,
        DateTimeOffset ExpiresAtUtc,
        long Generation,
        string PipelineCacheKey);

    internal sealed record WorkspacePipelineResolution(
        PipelineResponse Response,
        long Generation,
        long DefaultGeneration,
        long ForceRefreshEpoch);

    internal async Task<(PipelineResponse Response, long Generation)> GetWorkspacePipelineWithGenerationAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected,
        bool forceRefresh,
        CancellationToken cancellationToken,
        PrefetchedDefaultPipeline? prefetchedDefault = null)
    {
        var resolved = await GetWorkspacePipelineDetailsAsync(
                options, paths, targets, selected, forceRefresh, cancellationToken, prefetchedDefault)
            .ConfigureAwait(false);
        return (resolved.Response, resolved.Generation);
    }

    internal async Task<WorkspacePipelineResolution> GetWorkspacePipelineDetailsAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected,
        bool forceRefresh,
        CancellationToken cancellationToken,
        PrefetchedDefaultPipeline? prefetchedDefault = null,
        bool allowStaleWhileRevalidate = false)
    {
        var chosen = SelectTargets(targets, selected);
        var key = BuildWorkspaceCacheKey(options, paths, selected);
        var now = _timeProvider.GetUtcNow();
        if (!forceRefresh)
        {
            if (TryResolveWorkspacePipelineFromCache(
                    options, paths, targets, chosen, selected, key, now,
                    prefetchedDefault, allowStaleWhileRevalidate, out var fastResolution))
            {
                return fastResolution;
            }
        }

        var ttl = Math.Max(5, options.GitHubCacheTtlSeconds);
        var allKey = BuildWorkspaceCacheKey(options, paths, AllWorkspaces);

        if (chosen.Count == 1)
        {
            var single = await FetchOrReuseSingleWorkspacePipelineAsync(
                    options,
                    paths,
                    chosen[0],
                    forceRefresh,
                    invalidateAllOnForceRefresh: true,
                    ttl,
                    prefetchedDefault,
                    allKey,
                    cancellationToken,
                    allowStaleWhileRevalidate)
                .ConfigureAwait(false);
            return new WorkspacePipelineResolution(
                single.Response,
                single.Generation,
                single.DefaultGeneration,
                single.ForceRefreshEpoch);
        }

        var keyLock = GetWorkspacePipelineLock(key);
        await WaitForWorkspacePipelineLockAsync(key, keyLock, cancellationToken).ConfigureAwait(false);
        try
        {
            now = _timeProvider.GetUtcNow();
            if (!forceRefresh)
            {
                lock (_workspaceCachePublishGate)
                {
                    if (_workspacePipelineCache.TryGetValue(key, out var cached) &&
                        IsPipelineEntryCurrentLocked(cached, chosen, options, paths, now))
                    {
                        return new WorkspacePipelineResolution(
                            cached.Value,
                            cached.Generation,
                            cached.DefaultGeneration,
                            Volatile.Read(ref _workspaceForceRefreshEpoch));
                    }
                }
            }

            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (attempt == 0 && forceRefresh)
                {
                    lock (_workspaceCachePublishGate)
                    {
                        _workspaceForceRefreshEpoch++;
                        _workspacePipelineCache.TryRemove(allKey, out _);
                        _workspaceHygieneCache.TryRemove(allKey, out _);
                    }
                }

                var epochBefore = Volatile.Read(ref _workspaceForceRefreshEpoch);
                var attemptForceRefresh = attempt == 0 && forceRefresh;
                var tasks = chosen.Select(ws => FetchOrReuseSingleWorkspacePipelineAsync(
                        options,
                        paths,
                        ws,
                        attemptForceRefresh,
                        invalidateAllOnForceRefresh: false,
                        ttl,
                        attempt == 0 ? prefetchedDefault : null,
                        allKey,
                        cancellationToken,
                        attempt == 0 && allowStaleWhileRevalidate))
                    .ToArray();

                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                var completedAt = _timeProvider.GetUtcNow();
                var merged = MergePipelines(results.Select(r => (r.Workspace, r.Response)).ToList(), selected, completedAt);
                var minPartExpiresAt = results.Length > 0
                    ? results.Min(static r => r.ExpiresAtUtc)
                    : completedAt.AddSeconds(ttl);
                var mergedDefaultGen = results.Select(static r => r.DefaultGeneration).FirstOrDefault(static g => g > 0);

                lock (_workspaceCachePublishGate)
                {
                    var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
                    var defaultStale = mergedDefaultGen > 0 && mergedDefaultGen < currentDefaultGen;
                    var partStale = results.Any(r =>
                    {
                        var partKey = BuildWorkspaceCacheKey(options, paths, r.Workspace.WorkspaceId);
                        return _workspacePipelineCache.TryGetValue(partKey, out var currentPart) &&
                               r.Generation < currentPart.Generation;
                    });
                    if (_workspaceForceRefreshEpoch == epochBefore && !defaultStale && !partStale)
                    {
                        var mergedGen = ++_workspacePipelineGeneration;
                        var winning = UpsertWorkspacePipelineEntryLocked(key, merged, minPartExpiresAt, mergedGen, mergedDefaultGen);
                        return new WorkspacePipelineResolution(
                            winning.Value,
                            winning.Generation,
                            winning.DefaultGeneration,
                            Volatile.Read(ref _workspaceForceRefreshEpoch));
                    }
                }

                if (attempt == 2)
                {
                    throw new WorkspacePipelineContentionException(
                        "All Projects pipeline refresh superseded after 3 attempts; retry request.");
                }
            }

            throw new WorkspacePipelineContentionException(
                "All Projects pipeline refresh superseded; retry request.");
        }
        finally
        {
            keyLock.Release();
        }
    }

    private async Task<(MultiWorkspaceProvider.ResolvedWorkspace Workspace, PipelineResponse Response, DateTimeOffset ExpiresAtUtc, long Generation, long DefaultGeneration, long ForceRefreshEpoch)>
        FetchOrReuseSingleWorkspacePipelineAsync(
            DashboardOptions options,
            ResolvedDashboardPaths paths,
            MultiWorkspaceProvider.ResolvedWorkspace ws,
            bool forceRefresh,
            bool invalidateAllOnForceRefresh,
            int ttl,
            PrefetchedDefaultPipeline? prefetchedDefault,
            string allKey,
            CancellationToken cancellationToken,
            bool allowStaleWhileRevalidate = false)
    {
        var wsCacheKey = BuildWorkspaceCacheKey(options, paths, ws.WorkspaceId);
        if (!forceRefresh &&
            allowStaleWhileRevalidate &&
            TryResolveSingleWorkspaceStaleFast(
                options, paths, ws, wsCacheKey, prefetchedDefault, out var fastSingleResult))
        {
            return fastSingleResult;
        }

        var wsLock = GetWorkspacePipelineLock(wsCacheKey);
        await WaitForWorkspacePipelineLockAsync(wsCacheKey, wsLock, cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (MatchesDefaultPipelineTarget(ws, options))
            {
                var (warmDefault, warmExpires, liveDefaultGen) =
                    await TryGetWarmDefaultPipelineAsync(options, cancellationToken).ConfigureAwait(false);
                var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
                var expectedPipelineKey = BuildPipelineCacheKey(options);
                var prefetchMatchesKey = prefetchedDefault is not null &&
                    string.Equals(prefetchedDefault.PipelineCacheKey, expectedPipelineKey, StringComparison.OrdinalIgnoreCase);
                PipelineResponse? reusableDefault = null;
                var reusableExpiresAt = DateTimeOffset.MinValue;
                long reusableDefaultGen = 0;

                if (warmDefault is not null &&
                    (!forceRefresh || (prefetchMatchesKey && liveDefaultGen >= prefetchedDefault!.Generation)))
                {
                    reusableDefault = warmDefault;
                    reusableExpiresAt = warmExpires;
                    reusableDefaultGen = liveDefaultGen;
                }
                else if (prefetchMatchesKey && currentDefaultGen == prefetchedDefault!.Generation)
                {
                    reusableDefault = prefetchedDefault.Pipeline;
                    reusableExpiresAt = prefetchedDefault.ExpiresAtUtc;
                    reusableDefaultGen = prefetchedDefault.Generation;
                }

                if (reusableDefault is not null)
                {
                    if (!forceRefresh &&
                        _workspacePipelineCache.TryGetValue(wsCacheKey, out var existingEntry) &&
                        existingEntry.DefaultGeneration == reusableDefaultGen &&
                        (now < existingEntry.ExpiresAtUtc || reusableExpiresAt <= now))
                    {
                        return (
                            ws,
                            TagPipeline(existingEntry.Value, ws),
                            existingEntry.ExpiresAtUtc,
                            existingEntry.Generation,
                            existingEntry.DefaultGeneration,
                            Volatile.Read(ref _workspaceForceRefreshEpoch));
                    }

                    var taggedDefault = MergePipelines(
                        [(ws, TagPipeline(reusableDefault, ws))],
                        ws.WorkspaceId,
                        reusableDefault.GeneratedAtUtc);
                    TimedEntry<PipelineResponse> winning;
                    long winningEpoch;
                    lock (_workspaceCachePublishGate)
                    {
                        var gen = ++_workspacePipelineGeneration;
                        winning = UpsertWorkspacePipelineEntryLocked(wsCacheKey, taggedDefault, reusableExpiresAt, gen, reusableDefaultGen);
                        if (forceRefresh)
                        {
                            if (invalidateAllOnForceRefresh)
                            {
                                _workspaceForceRefreshEpoch++;
                            }

                            _workspacePipelineCache.TryRemove(allKey, out _);
                            _workspaceHygieneCache.TryRemove(allKey, out _);
                        }

                        winningEpoch = Volatile.Read(ref _workspaceForceRefreshEpoch);
                    }

                    return (ws, winning.Value, winning.ExpiresAtUtc, winning.Generation, winning.DefaultGeneration, winningEpoch);
                }
            }

            if (!forceRefresh &&
                _workspacePipelineCache.TryGetValue(wsCacheKey, out var cached) &&
                IsPipelineEntryCurrent(cached, now))
            {
                return (ws, TagPipeline(cached.Value, ws), cached.ExpiresAtUtc, cached.Generation, cached.DefaultGeneration, Volatile.Read(ref _workspaceForceRefreshEpoch));
            }

            PipelineResponse response;
            DateTimeOffset expiresAtUtc;
            long defaultGen = 0;
            if (MatchesDefaultPipelineTarget(ws, options))
            {
                (response, expiresAtUtc, defaultGen) = await GetPipelineCachedAsync(
                        options,
                        forceRefresh,
                        cancellationToken,
                        invalidateWorkspaceCaches: invalidateAllOnForceRefresh)
                    .ConfigureAwait(false);
            }
            else
            {
                var wsOptions = new DashboardOptions();
                wsOptions.CopyFrom(options);
                wsOptions.GitHubRepository = ws.GitHubRepository;
                wsOptions.GitHubProjectOwner = string.IsNullOrWhiteSpace(ws.GitHubProjectOwner)
                    ? options.GitHubProjectOwner
                    : ws.GitHubProjectOwner;
                wsOptions.GitHubProjectNumber = ws.GitHubProjectNumber;
                wsOptions.MonitoredRepositories = [ws.GitHubRepository];
                response = await _pipelineProvider.GetPipelineAsync(wsOptions, cancellationToken).ConfigureAwait(false);
                expiresAtUtc = _timeProvider.GetUtcNow().AddSeconds(ttl);
            }

            var tagged = MergePipelines([(ws, TagPipeline(response, ws))], ws.WorkspaceId, response.GeneratedAtUtc);
            TimedEntry<PipelineResponse> published;
            long publishedEpoch;
            lock (_workspaceCachePublishGate)
            {
                var wsGen = ++_workspacePipelineGeneration;
                published = UpsertWorkspacePipelineEntryLocked(wsCacheKey, tagged, expiresAtUtc, wsGen, defaultGen);
                if (forceRefresh)
                {
                    if (invalidateAllOnForceRefresh)
                    {
                        _workspaceForceRefreshEpoch++;
                    }

                    _workspacePipelineCache.TryRemove(allKey, out _);
                    _workspaceHygieneCache.TryRemove(allKey, out _);
                }

                publishedEpoch = Volatile.Read(ref _workspaceForceRefreshEpoch);
            }

            return (ws, published.Value, published.ExpiresAtUtc, published.Generation, published.DefaultGeneration, publishedEpoch);
        }
        finally
        {
            wsLock.Release();
        }
    }

    private TimedEntry<PipelineResponse> UpsertWorkspacePipelineEntryLocked(
        string cacheKey,
        PipelineResponse value,
        DateTimeOffset expiresAtUtc,
        long generation,
        long defaultGeneration)
    {
        var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
        if (defaultGeneration > 0 && defaultGeneration < currentDefaultGen)
        {
            return _workspacePipelineCache.TryGetValue(cacheKey, out var current)
                ? current
                : new TimedEntry<PipelineResponse>(value, expiresAtUtc, generation, defaultGeneration);
        }

        return _workspacePipelineCache.AddOrUpdate(
            cacheKey,
            _ => new TimedEntry<PipelineResponse>(value, expiresAtUtc, generation, defaultGeneration),
            (_, existing) => generation >= existing.Generation
                ? new TimedEntry<PipelineResponse>(value, expiresAtUtc, generation, defaultGeneration)
                : existing);
    }
}
