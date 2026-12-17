using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    internal async Task<HygieneView> GetWorkspaceHygieneViewAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> targets,
        string selected,
        bool forceRefresh,
        CancellationToken cancellationToken,
        PipelineResponse? resolvedPipeline = null,
        long? resolvedPipelineGeneration = null,
        long? pipelineEpoch = null,
        long? resolvedDefaultPipelineGeneration = null,
        bool allowStaleWhileRevalidate = false)
    {
        var chosen = SelectTargets(targets, selected);
        var key = BuildWorkspaceCacheKey(options, paths, selected);
        var now = _timeProvider.GetUtcNow();
        if (!forceRefresh &&
            TryGetCurrentHygieneEntryLocked(
                key, chosen, options, paths, now, resolvedPipelineGeneration, allowStaleWhileRevalidate, out var fastCached))
        {
            return fastCached;
        }

        var hygieneLock = GetWorkspaceHygieneLock(key);
        await hygieneLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = _timeProvider.GetUtcNow();
            if (!forceRefresh &&
                TryGetCurrentHygieneEntryLocked(
                    key, chosen, options, paths, now, resolvedPipelineGeneration, allowStaleWhileRevalidate, out var lockedCached))
            {
                return lockedCached;
            }

            var usesDefaultTarget = chosen.Any(ws => MatchesDefaultPipelineTarget(ws, options));
            var order = targets
                .Select((w, i) => (w.WorkspaceId, i))
                .ToDictionary(x => x.WorkspaceId, x => x.i, StringComparer.OrdinalIgnoreCase);
            int Order(string? id) => id is not null && order.TryGetValue(id, out var i) ? i : int.MaxValue;
            var allKey = BuildWorkspaceCacheKey(options, paths, AllWorkspaces);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                long epochBefore;
                PipelineResponse pipeline;
                long pipelineGen;
                long resolvedDefaultGen;
                if (attempt == 0 && resolvedPipeline is not null)
                {
                    pipeline = resolvedPipeline;
                    pipelineGen = resolvedPipelineGeneration ?? 0;
                    resolvedDefaultGen = resolvedDefaultPipelineGeneration ??
                        (usesDefaultTarget ? Volatile.Read(ref _defaultPipelineGeneration) : 0);
                    epochBefore = pipelineEpoch ?? Volatile.Read(ref _workspaceForceRefreshEpoch);
                }
                else
                {
                    var resolution = await GetWorkspacePipelineDetailsAsync(
                            options,
                            paths,
                            targets,
                            selected,
                            forceRefresh: false,
                            cancellationToken,
                            allowStaleWhileRevalidate: false)
                        .ConfigureAwait(false);
                    pipeline = resolution.Response;
                    pipelineGen = resolution.Generation;
                    resolvedDefaultGen = resolution.DefaultGeneration;
                    epochBefore = resolution.ForceRefreshEpoch;
                }

                var scanTasks = chosen.Select(async ws =>
                {
                    var prs = pipeline.PullRequests
                        .Where(p => string.Equals(p.WorkspaceId, ws.WorkspaceId, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    // RepoPath already passed PathWhitelistGuard inside workspace resolution; blank means blocked/unavailable.
                    var wsPaths = paths with { MobaFlowRepoPath = ws.RepoPath, AgentsFlowRepoPath = string.Empty };
                    var worktreeTask = _worktreeProvider.GetWorktreesAsync(wsPaths, prs, cancellationToken);
                    var branchTask = _worktreeProvider.GetBranchHygieneAsync(wsPaths, prs, cancellationToken);
                    await Task.WhenAll(worktreeTask, branchTask).ConfigureAwait(false);

                    var (worktrees, source) = worktreeTask.Result;
                    var (branches, _, _) = branchTask.Result;
                    if (!string.IsNullOrWhiteSpace(ws.PathNotice) && source.Status != "ok")
                    {
                        source = source with { Notice = $"{ws.DisplayName}: {ws.PathNotice}" };
                    }
                    else if (source.Status != "ok")
                    {
                        source = source with { Notice = $"{ws.DisplayName}: {source.Notice}" };
                    }

                    return (
                        Worktrees: worktrees
                            .Select(w => w with { WorkspaceId = ws.WorkspaceId, ProjectDisplayName = ws.DisplayName })
                            .ToList(),
                        Branches: branches
                            .Select(b => b with
                            {
                                Repository = ws.DisplayName,
                                WorkspaceId = ws.WorkspaceId,
                                ProjectDisplayName = ws.DisplayName
                            })
                            .ToList(),
                        Source: source);
                }).ToArray();

                var parts = await Task.WhenAll(scanTasks).ConfigureAwait(false);

                var worktreesAll = parts
                    .SelectMany(p => p.Worktrees)
                    .OrderBy(w => w.Status switch
                    {
                        "stale" when !w.IsDirty && !w.IsStatusUnknown => 0,
                        "stale" => 1,
                        "active" => 2,
                        _ => 3
                    })
                    .ThenBy(w => Order(w.WorkspaceId))
                    .ThenBy(w => w.FolderName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var branchesAll = parts
                    .SelectMany(p => p.Branches)
                    .OrderBy(b => b.Status == "stale" ? 0 : 1)
                    .ThenBy(b => b.Scope == "local" ? 0 : 1)
                    .ThenBy(b => Order(b.WorkspaceId))
                    .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var sourceNotices = parts
                    .Where(p => !string.IsNullOrWhiteSpace(p.Source.Notice))
                    .Select(p => p.Source.Notice!)
                    .ToList();
                var scanNow = _timeProvider.GetUtcNow();
                var view = new HygieneView(
                    worktreesAll,
                    branchesAll,
                    branchesAll.Count(b => b.Status == "stale" && b.Scope == "local"),
                    branchesAll.Count(b => b.Status == "stale" && b.Scope == "remote"),
                    parts.Length == 1
                        ? parts[0].Source
                        : AggregateWorkspaceSources(parts.Select(p => p.Source).ToList(), sourceNotices, scanNow),
                    pipelineGen,
                    scanNow,
                    pipeline);

                var ttl = Math.Max(1, options.LocalCacheTtlSeconds);
                lock (_workspaceCachePublishGate)
                {
                    var latestPipelineGen = _workspacePipelineCache.TryGetValue(key, out var latestPipeline)
                        ? latestPipeline.Generation
                        : 0;
                    var existingHygieneGen = _workspaceHygieneCache.TryGetValue(key, out var existingHygiene)
                        ? existingHygiene.Value.PipelineGeneration
                        : 0;
                    var isLatestGeneration = pipelineGen >= latestPipelineGen && pipelineGen >= existingHygieneGen;
                    var currentDefaultGen = Volatile.Read(ref _defaultPipelineGeneration);
                    var defaultStale = usesDefaultTarget && resolvedDefaultGen > 0 && resolvedDefaultGen < currentDefaultGen;
                    var partPipelineStale = HasNewerPartPipelineLocked(chosen, options, paths, pipelineGen);
                    var superseded = !isLatestGeneration || defaultStale || partPipelineStale || _workspaceForceRefreshEpoch != epochBefore;

                    if (!superseded)
                    {
                        var publishedPipelineGen = pipelineGen > 0 ? pipelineGen : ++_workspacePipelineGeneration;
                        var viewWithGen = publishedPipelineGen == view.PipelineGeneration
                            ? view
                            : view with { PipelineGeneration = publishedPipelineGen };
                        var entryDefaultGen = usesDefaultTarget
                            ? (resolvedDefaultGen > 0 ? resolvedDefaultGen : currentDefaultGen)
                            : 0;
                        _workspaceHygieneCache[key] = new TimedEntry<HygieneView>(
                            viewWithGen,
                            _timeProvider.GetUtcNow().AddSeconds(ttl),
                            publishedPipelineGen,
                            entryDefaultGen);
                        if (chosen.Count == 1 && !string.Equals(selected, AllWorkspaces, StringComparison.OrdinalIgnoreCase) && forceRefresh)
                        {
                            _workspaceForceRefreshEpoch++;
                            _workspaceHygieneCache.TryRemove(allKey, out _);
                            _workspacePipelineCache.TryRemove(allKey, out _);
                        }

                        return viewWithGen;
                    }
                }

                if (attempt == 2)
                {
                    throw new WorkspacePipelineContentionException(
                        "Workspace hygiene scan superseded after 3 attempts; retry request.");
                }
            }

            throw new WorkspacePipelineContentionException(
                "Workspace hygiene scan superseded; retry request.");
        }
        finally
        {
            hygieneLock.Release();
        }
    }

    private bool TryGetCurrentHygieneEntryLocked(
        string key,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> chosen,
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        DateTimeOffset now,
        long? resolvedPipelineGeneration,
        bool allowStaleWhileRevalidate,
        out HygieneView value)
    {
        lock (_workspaceCachePublishGate)
        {
            var swrBackgroundInFlight = allowStaleWhileRevalidate && IsBackgroundWorkspacePipelineRefreshInFlight(key);
            if (_workspaceHygieneCache.TryGetValue(key, out var cached) &&
                now < cached.ExpiresAtUtc &&
                ((swrBackgroundInFlight && chosen.Count > 1) || cached.DefaultGeneration == 0 || cached.DefaultGeneration == Volatile.Read(ref _defaultPipelineGeneration)) &&
                (!_workspacePipelineCache.TryGetValue(key, out var latestPipeline) ||
                 cached.Value.PipelineGeneration >= latestPipeline.Generation) &&
                (swrBackgroundInFlight || !HasNewerPartPipelineLocked(chosen, options, paths, cached.Value.PipelineGeneration)) &&
                (!resolvedPipelineGeneration.HasValue || cached.Value.PipelineGeneration == resolvedPipelineGeneration.Value))
            {
                value = cached.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }
}
