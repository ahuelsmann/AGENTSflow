using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Watches the active Swarm Bus SQLite WAL directory and pushes debounced updates over <see cref="SwarmDashboardHub"/>.
/// Runs a 1-second local telemetry fast-lane alongside periodic pipeline refreshes so Monitor &amp; Issue Cards
/// update immediately without waiting on GitHub.
/// </summary>
public sealed partial class SwarmLiveBroadcastService(
    DashboardSnapshotService snapshotService,
    IHubContext<SwarmDashboardHub, ISwarmDashboardClient> hubContext,
    IOptionsMonitor<DashboardOptions> optionsMonitor,
    ILogger<SwarmLiveBroadcastService> logger,
    IResolvedPathsProvider? pathsProvider = null,
    IHubContext<FlowDeckHub, IFlowDeckClient>? flowDeckHubContext = null,
    IHostEnvironment? hostEnvironment = null,
    KanbanSyncEventTrigger? kanbanSyncTrigger = null,
    IOptionsMonitor<RoutineSchedulerOptions>? schedulerOptionsMonitor = null) : BackgroundService
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan WatcherRetryInterval = TimeSpan.FromSeconds(5);
    private readonly IResolvedPathsProvider _pathsProvider =
        pathsProvider ?? new OptionsMonitorResolvedPathsProvider(optionsMonitor);

    internal TimeSpan? LiveTelemetryIntervalOverride { get; set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var busChangedSignal = new SemaphoreSlim(0, 1);
        var watcherGate = new Lock();
        var watchers = new Dictionary<string, FileSystemWatcher>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var stopping = false;

        void TrySignalChange()
        {
            try
            {
                if (busChangedSignal.CurrentCount == 0)
                {
                    busChangedSignal.Release();
                }
            }
            catch (ObjectDisposedException)
            {
                // Shutdown in progress.
            }
            catch (SemaphoreFullException)
            {
                // Change already queued.
            }
        }

        static string? NormalizeWatchTarget(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return null;
            }

            try
            {
                var full = Path.GetFullPath(rawPath);
                var dir = Path.GetDirectoryName(full);
                var file = Path.GetFileName(full);
                return string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(file) ? null : Path.Combine(dir, file);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        void EnsureWatcherConfigured()
        {
            var targets = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var dashboardDb = NormalizeWatchTarget(_pathsProvider.GetResolvedPaths().SwarmBusDbPath);
            if (dashboardDb is not null) targets.Add(dashboardDb);
            var schedulerDb = NormalizeWatchTarget(schedulerOptionsMonitor?.CurrentValue.SwarmBusDbPath);
            if (schedulerDb is not null) targets.Add(schedulerDb);

            lock (watcherGate)
            {
                if (stopping)
                {
                    return;
                }

                foreach (var staleKey in watchers.Keys.Where(k => !targets.Contains(k)).ToArray())
                {
                    watchers[staleKey].Dispose();
                    watchers.Remove(staleKey);
                }

                foreach (var targetKey in targets)
                {
                    if (watchers.ContainsKey(targetKey))
                    {
                        continue;
                    }

                    var normalizedDir = Path.GetDirectoryName(targetKey);
                    var fileName = Path.GetFileName(targetKey);
                    if (string.IsNullOrWhiteSpace(normalizedDir) ||
                        string.IsNullOrWhiteSpace(fileName) ||
                        !Directory.Exists(normalizedDir))
                    {
                        continue;
                    }

                    try
                    {
                        var created = new FileSystemWatcher(normalizedDir, $"{fileName}*")
                        {
                            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                            IncludeSubdirectories = false
                        };

                        static bool ShouldIgnoreEvent(string? name) =>
                            !string.IsNullOrEmpty(name) && name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

                        created.Changed += (_, e) =>
                        {
                            if (!ShouldIgnoreEvent(e.Name)) TrySignalChange();
                        };
                        created.Created += (_, e) =>
                        {
                            if (!ShouldIgnoreEvent(e.Name)) TrySignalChange();
                        };
                        created.Renamed += (_, e) =>
                        {
                            if (!ShouldIgnoreEvent(e.Name)) TrySignalChange();
                        };
                        created.Error += (_, _) =>
                        {
                            lock (watcherGate)
                            {
                                if (watchers.TryGetValue(targetKey, out var current) && ReferenceEquals(current, created))
                                {
                                    current.Dispose();
                                    watchers.Remove(targetKey);
                                }
                            }

                            TrySignalChange();
                        };
                        created.EnableRaisingEvents = true;
                        watchers[targetKey] = created;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                    {
                        logger.LogDebug(ex, "SwarmBus watcher setup deferred for directory {Directory}.", normalizedDir);
                    }
                }
            }
        }

        using var optionsSubscription = optionsMonitor.OnChange(_ =>
        {
            _pathsProvider.Invalidate();
            EnsureWatcherConfigured();
        });
        EnsureWatcherConfigured();

        var lastTickerKey = string.Empty;
        var tickerKeyGate = new Lock();
        Task? periodicSnapshotTask = null;
        var nextLiveTelemetryCheckUtc = DateTimeOffset.UtcNow.Add(GetLiveTelemetryInterval());
        var nextSnapshotCheckUtc = DateTimeOffset.UtcNow.AddSeconds(GetSnapshotIntervalSeconds());
        Task? warmupTask = null;
        if (hostEnvironment is null || !hostEnvironment.IsEnvironment("Testing"))
        {
            warmupTask = WarmupAllWorkspacesAsync(stoppingToken);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                EnsureWatcherConfigured();

                var liveInterval = GetLiveTelemetryInterval();
                var waitTimeout = liveInterval < WatcherRetryInterval ? liveInterval : WatcherRetryInterval;
                var signaled = await busChangedSignal.WaitAsync(waitTimeout, stoppingToken).ConfigureAwait(false);
                if (signaled)
                {
                    // Coalesce burst writes across WAL + main db files.
                    await Task.Delay(DebounceDelay, stoppingToken).ConfigureAwait(false);
                    while (busChangedSignal.CurrentCount > 0)
                    {
                        await busChangedSignal.WaitAsync(0, stoppingToken).ConfigureAwait(false);
                    }

                    await PublishSwarmBusUpdateAsync(stoppingToken).ConfigureAwait(false);
                    kanbanSyncTrigger?.SignalChanged();
                    var walKey = await PublishLiveTelemetryIfChangedAsync(GetTickerKey(), stoppingToken).ConfigureAwait(false);
                    UpdateTickerKey(walKey);
                }

                var now = DateTimeOffset.UtcNow;
                if (now >= nextLiveTelemetryCheckUtc)
                {
                    nextLiveTelemetryCheckUtc = now.Add(GetLiveTelemetryInterval());
                    var fastKey = await PublishLiveTelemetryIfChangedAsync(GetTickerKey(), stoppingToken).ConfigureAwait(false);
                    UpdateTickerKey(fastKey);
                }

                if (now >= nextSnapshotCheckUtc)
                {
                    nextSnapshotCheckUtc = now.AddSeconds(GetSnapshotIntervalSeconds());
                    if (periodicSnapshotTask is null || periodicSnapshotTask.IsCompleted)
                    {
                        periodicSnapshotTask = Task.Run(async () =>
                        {
                            var nextKey = await PublishSnapshotIfChangedAsync(GetTickerKey(), stoppingToken).ConfigureAwait(false);
                            UpdateTickerKey(nextKey);
                        }, stoppingToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            lock (watcherGate)
            {
                stopping = true;
                foreach (var w in watchers.Values)
                {
                    w.Dispose();
                }

                watchers.Clear();
            }

            if (warmupTask is not null)
            {
                try
                {
                    await warmupTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Normal shutdown.
                }
            }

            if (periodicSnapshotTask is not null)
            {
                try
                {
                    await periodicSnapshotTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Normal shutdown.
                }
            }
        }

        string GetTickerKey()
        {
            lock (tickerKeyGate)
            {
                return lastTickerKey;
            }
        }

        void UpdateTickerKey(string nextKey)
        {
            lock (tickerKeyGate)
            {
                lastTickerKey = nextKey;
            }
        }
    }

    internal async Task PublishSwarmBusUpdateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var freshBus = await snapshotService.TryRefreshActiveSwarmBusAsync(cancellationToken).ConfigureAwait(false);
            if (freshBus is not null)
            {
                await hubContext.Clients.All.SwarmBusUpdated(freshBus).ConfigureAwait(false);
                if (flowDeckHubContext is not null)
                {
                    await flowDeckHubContext.Clients.All
                        .FlowDeckUpdated(new FlowDeckLiveNotification("wal-change", DateTimeOffset.UtcNow))
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to push live SwarmBus update over SignalR.");
        }
    }

    internal async Task<string> PublishLiveTelemetryIfChangedAsync(string previousKey, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await snapshotService
                .GetLiveTelemetrySnapshotAsync(preferredWorkspace: null, cancellationToken)
                .ConfigureAwait(false);
            if (snapshot is null)
            {
                return previousKey;
            }

            var key = BuildSnapshotChangeKey(snapshot);
            if (!string.Equals(key, previousKey, StringComparison.Ordinal))
            {
                await hubContext.Clients.All.SnapshotUpdated(snapshot).ConfigureAwait(false);
            }

            return key;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return previousKey;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Fast live telemetry SignalR check failed.");
            return previousKey;
        }
    }

    private async Task<string> PublishSnapshotIfChangedAsync(string previousKey, CancellationToken cancellationToken)
    {
        try
        {
            var targetWorkspace = snapshotService.HasCachedWorkspacePipeline(DashboardSnapshotService.AllWorkspaces)
                ? DashboardSnapshotService.AllWorkspaces
                : null;
            var snapshot = targetWorkspace is null
                ? await snapshotService.GetSnapshotAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false)
                : await snapshotService.GetSnapshotAsync(forceRefresh: false, targetWorkspace, cancellationToken).ConfigureAwait(false);
            var key = BuildSnapshotChangeKey(snapshot);

            if (!string.Equals(key, previousKey, StringComparison.Ordinal))
            {
                await hubContext.Clients.All.SnapshotUpdated(snapshot).ConfigureAwait(false);
            }

            return key;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return previousKey;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Periodic SignalR snapshot check failed.");
            return previousKey;
        }
    }

    private async Task WarmupAllWorkspacesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await snapshotService
                .GetSnapshotAsync(forceRefresh: false, DashboardSnapshotService.AllWorkspaces, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Startup background snapshot warmup failed.");
        }
    }

    private TimeSpan GetLiveTelemetryInterval() =>
        LiveTelemetryIntervalOverride ??
        TimeSpan.FromSeconds(Math.Clamp(optionsMonitor.CurrentValue.LiveTelemetryIntervalSeconds, 1, 300));

    private int GetSnapshotIntervalSeconds() =>
        Math.Clamp(optionsMonitor.CurrentValue.GitHubCacheTtlSeconds, 15, 300);
}
