using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private sealed record CachedHealthEntry(
        ResolvedPathsOptionsStamp OptionsStamp,
        string WorkspaceKey,
        HealthResponse Response,
        DateTimeOffset ExpiresAtUtc);

    private sealed class InflightHealthRefresh(string workspaceKey)
    {
        public string WorkspaceKey { get; } = workspaceKey;

        public Task RefreshTask { get; set; } = Task.CompletedTask;
    }

    private sealed class InflightHealthProbe(ResolvedPathsOptionsStamp optionsStamp)
    {
        private string? _resolvedWorkspaceKey;

        public ResolvedPathsOptionsStamp OptionsStamp { get; } = optionsStamp;

        public string? ResolvedWorkspaceKey
        {
            get => Volatile.Read(ref _resolvedWorkspaceKey);
            set => Volatile.Write(ref _resolvedWorkspaceKey, value);
        }

        public Task<HealthResponse> ProbeTask { get; set; } = null!;
    }

    private static readonly TimeSpan DefaultColdHealthWaitBudget = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan DefaultBackgroundHealthRefreshTimeout = TimeSpan.FromSeconds(45);

    private readonly Lock _healthRefreshGate = new();

    private InflightHealthProbe? _inflightHealthProbe;
    private InflightHealthRefresh? _inflightHealthRefresh;
    private CachedHealthEntry? _cachedHealthEntry;

    internal TimeSpan ColdHealthWaitBudget { get; set; } = DefaultColdHealthWaitBudget;

    internal TimeSpan BackgroundHealthRefreshTimeout { get; set; } = DefaultBackgroundHealthRefreshTimeout;

    public async Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var options = _optionsMonitor.CurrentValue;
        var stamp = ResolvedPathsOptionsStamp.Capture(options);
        var now = DateTimeOffset.UtcNow;

        var cached = Volatile.Read(ref _cachedHealthEntry);
        if (cached is not null &&
            now < cached.ExpiresAtUtc &&
            TryGetFreshPathsWithoutIo(stamp, out var fastPaths))
        {
            var fastWorkspaceKey = GetCurrentHealthWorkspaceKey(options, fastPaths);
            if (string.Equals(cached.WorkspaceKey, fastWorkspaceKey, StringComparison.OrdinalIgnoreCase))
            {
                return cached.Response;
            }
        }

        var probe = EnsureHealthProbeStarted(stamp);
        try
        {
            return await probe.ProbeTask.WaitAsync(ColdHealthWaitBudget, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Cold-start or workspace-switch wait budget elapsed; return "starting" (or matching warm entry)
            // while background resolution and snapshot refresh continue.
        }

        var currentOptions = _optionsMonitor.CurrentValue;
        var currentStamp = ResolvedPathsOptionsStamp.Capture(currentOptions);
        cached = Volatile.Read(ref _cachedHealthEntry);
        if (cached is not null)
        {
            if (probe.ResolvedWorkspaceKey is { } resolvedWorkspaceKey &&
                probe.OptionsStamp == currentStamp)
            {
                if (string.Equals(cached.WorkspaceKey, resolvedWorkspaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    return cached.Response;
                }
            }
            else if (cached.OptionsStamp == currentStamp)
            {
                return cached.Response;
            }
        }

        return CreateStartingHealthResponse(currentOptions);
    }

    private bool TryGetFreshPathsWithoutIo(
        ResolvedPathsOptionsStamp stamp,
        [NotNullWhen(true)] out ResolvedDashboardPaths? paths)
    {
        if (_pathsProvider is CachedResolvedPathsProvider cachedProvider)
        {
            return cachedProvider.TryGetFreshPathsWithoutIo(stamp, out paths);
        }

        paths = null;
        return false;
    }

    private static HealthResponse CreateStartingHealthResponse(DashboardOptions options) =>
        new(
            Status: "starting",
            DotNetVersion: RuntimeInformation.FrameworkDescription,
            ReadOnly: true,
            BindAddress: options.BindUrl,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            Sources: new Dictionary<string, SourceHealth>(StringComparer.OrdinalIgnoreCase));

    private InflightHealthProbe EnsureHealthProbeStarted(ResolvedPathsOptionsStamp stamp)
    {
        lock (_healthRefreshGate)
        {
            if (_inflightHealthProbe is { } existing &&
                !existing.ProbeTask.IsCompleted &&
                existing.OptionsStamp == stamp)
            {
                return existing;
            }

            var probe = new InflightHealthProbe(stamp);
            var probeTask = Task.Run(async () =>
            {
                try
                {
                    return await ProbeOrRefreshHealthCoreAsync(probe).ConfigureAwait(false);
                }
                catch
                {
                    return CreateStartingHealthResponse(_optionsMonitor.CurrentValue);
                }
                finally
                {
                    lock (_healthRefreshGate)
                    {
                        if (ReferenceEquals(_inflightHealthProbe, probe))
                        {
                            _inflightHealthProbe = null;
                        }
                    }
                }
            });

            probe.ProbeTask = probeTask;
            _inflightHealthProbe = probe;
            return probe;
        }
    }

    private async Task<HealthResponse> ProbeOrRefreshHealthCoreAsync(InflightHealthProbe probe)
    {
        var options = _optionsMonitor.CurrentValue;
        var paths = _pathsProvider.GetResolvedPaths();
        var workspaceKey = GetCurrentHealthWorkspaceKey(options, paths);
        probe.ResolvedWorkspaceKey = workspaceKey;

        var cached = Volatile.Read(ref _cachedHealthEntry);
        if (cached is not null &&
            string.Equals(cached.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            if (DateTimeOffset.UtcNow >= cached.ExpiresAtUtc)
            {
                _ = EnsureBackgroundSnapshotRefreshStarted(workspaceKey);
            }

            return cached.Response;
        }

        var refreshTask = EnsureBackgroundSnapshotRefreshStarted(workspaceKey);
        await refreshTask.ConfigureAwait(false);

        cached = Volatile.Read(ref _cachedHealthEntry);
        if (cached is not null &&
            string.Equals(cached.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
        {
            return cached.Response;
        }

        return CreateStartingHealthResponse(options);
    }

    internal void ExpireCachesForTesting()
    {
        _localLock.Wait();
        try
        {
            var existingPipeline = Volatile.Read(ref _cachedDefaultPipeline);
            if (existingPipeline is not null)
            {
                Volatile.Write(ref _cachedDefaultPipeline, existingPipeline with { ExpiresAtUtc = DateTimeOffset.MinValue });
            }
            _localCacheExpiresAt = DateTimeOffset.MinValue;
            _reviewFindingsCacheExpiresAt = DateTimeOffset.MinValue;
            _localCacheEpoch++;
            ClearWorkspaceCaches();
            _pathsProvider.Invalidate();
            var existing = Volatile.Read(ref _cachedHealthEntry);
            if (existing is not null)
            {
                Volatile.Write(ref _cachedHealthEntry, existing with { ExpiresAtUtc = DateTimeOffset.MinValue });
            }
        }
        finally
        {
            _localLock.Release();
        }
    }

    internal async Task WaitForInflightHealthRefreshForTestingAsync()
    {
        while (true)
        {
            Task? probeTask;
            Task? refreshTask;
            lock (_healthRefreshGate)
            {
                probeTask = _inflightHealthProbe?.ProbeTask;
                refreshTask = _inflightHealthRefresh?.RefreshTask;
            }

            var pending = new List<Task>(2);
            if (probeTask is { IsCompleted: false })
            {
                pending.Add(probeTask);
            }

            if (refreshTask is { IsCompleted: false })
            {
                pending.Add(refreshTask);
            }

            if (pending.Count == 0)
            {
                return;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private Task EnsureBackgroundSnapshotRefreshStarted(string workspaceKey)
    {
        lock (_healthRefreshGate)
        {
            if (_inflightHealthRefresh is { } existing &&
                !existing.RefreshTask.IsCompleted &&
                string.Equals(existing.WorkspaceKey, workspaceKey, StringComparison.OrdinalIgnoreCase))
            {
                return existing.RefreshTask;
            }

            var inflight = new InflightHealthRefresh(workspaceKey);
            var timeout = BackgroundHealthRefreshTimeout;
            var refreshTask = Task.Run(async () =>
            {
                try
                {
                    using var refreshCts = new CancellationTokenSource(timeout);
                    await GetSnapshotAsync(forceRefresh: false, refreshCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Background refresh errors or deadlines never fault health callers.
                }
                finally
                {
                    lock (_healthRefreshGate)
                    {
                        if (ReferenceEquals(_inflightHealthRefresh, inflight))
                        {
                            _inflightHealthRefresh = null;
                        }
                    }
                }
            });

            inflight.RefreshTask = refreshTask;
            _inflightHealthRefresh = inflight;
            return refreshTask;
        }
    }

    private async Task PublishHealthEntryIfEpochCurrentAsync(
        ResolvedPathsOptionsStamp stamp,
        string workspaceKey,
        DashboardSnapshot snapshot,
        DateTimeOffset expiresAtUtc,
        long observedSwarmBusEpoch,
        long observedMonitorsEpoch,
        long observedLocalEpoch,
        CancellationToken cancellationToken)
    {
        await _localLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_swarmBusCacheEpoch != observedSwarmBusEpoch ||
                _monitorsCacheEpoch != observedMonitorsEpoch ||
                _localCacheEpoch != observedLocalEpoch)
            {
                return;
            }

            Volatile.Write(
                ref _cachedHealthEntry,
                new CachedHealthEntry(stamp, workspaceKey, BuildHealthResponseFromSnapshot(snapshot), expiresAtUtc));
        }
        finally
        {
            _localLock.Release();
        }
    }

    private static HealthResponse BuildHealthResponseFromSnapshot(DashboardSnapshot snapshot)
    {
        var sources = new Dictionary<string, SourceHealth>(StringComparer.OrdinalIgnoreCase)
        {
            ["monitors"] = snapshot.Monitors.Source,
            ["governance"] = snapshot.Governance.Source,
            ["pipeline"] = snapshot.Pipeline.Source,
            ["hygiene"] = snapshot.Hygiene.Source
        };
        if (snapshot.SwarmBus is not null)
        {
            sources["swarmBus"] = snapshot.SwarmBus.Source;
        }
        if (snapshot.MultiWorkspace is not null)
        {
            sources["multiWorkspace"] = snapshot.MultiWorkspace.Source;
        }

        return new HealthResponse(
            Status: snapshot.OverallStatus,
            DotNetVersion: RuntimeInformation.FrameworkDescription,
            ReadOnly: true,
            BindAddress: snapshot.BindAddress,
            GeneratedAtUtc: snapshot.GeneratedAtUtc,
            Sources: sources);
    }

    private static string GetCurrentHealthWorkspaceKey(DashboardOptions options, ResolvedDashboardPaths paths) =>
        $"{options.BindUrl?.Trim()}||{BuildPipelineCacheKey(options)}||{BuildLocalCacheKey(paths, options)}";
}
