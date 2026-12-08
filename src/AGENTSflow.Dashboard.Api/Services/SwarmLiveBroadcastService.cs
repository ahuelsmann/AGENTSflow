using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Watches the active Swarm Bus SQLite WAL directory and pushes debounced updates over <see cref="SwarmDashboardHub"/>.
/// Also broadcasts periodic snapshot refreshes so main landing / PR news-ticker updates arrive without client polling.
/// </summary>
public sealed class SwarmLiveBroadcastService(
    DashboardSnapshotService snapshotService,
    IHubContext<SwarmDashboardHub, ISwarmDashboardClient> hubContext,
    IOptionsMonitor<DashboardOptions> optionsMonitor,
    ILogger<SwarmLiveBroadcastService> logger,
    IResolvedPathsProvider? pathsProvider = null,
    IHubContext<FlowDeckHub, IFlowDeckClient>? flowDeckHubContext = null,
    IHostEnvironment? hostEnvironment = null) : BackgroundService
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan WatcherRetryInterval = TimeSpan.FromSeconds(5);
    private readonly IResolvedPathsProvider _pathsProvider =
        pathsProvider ?? new OptionsMonitorResolvedPathsProvider(optionsMonitor);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var busChangedSignal = new SemaphoreSlim(0, 1);
        var watcherGate = new Lock();
        FileSystemWatcher? watcher = null;
        string? watchedPath = null;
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

        void EnsureWatcherConfigured()
        {
            var configuredPath = _pathsProvider.GetResolvedPaths().SwarmBusDbPath;
            var normalizedDir = string.IsNullOrWhiteSpace(configuredPath) ? null : Path.GetDirectoryName(configuredPath);
            var fileName = string.IsNullOrWhiteSpace(configuredPath) ? null : Path.GetFileName(configuredPath);
            var targetKey = string.IsNullOrWhiteSpace(normalizedDir) || string.IsNullOrWhiteSpace(fileName)
                ? null
                : Path.Combine(normalizedDir, fileName);

            lock (watcherGate)
            {
                if (stopping ||
                    (watcher is not null && string.Equals(watchedPath, targetKey, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                watcher?.Dispose();
                watcher = null;
                watchedPath = targetKey;

                if (string.IsNullOrWhiteSpace(normalizedDir) ||
                    string.IsNullOrWhiteSpace(fileName) ||
                    !Directory.Exists(normalizedDir))
                {
                    return;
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
                            if (ReferenceEquals(watcher, created))
                            {
                                watcher?.Dispose();
                                watcher = null;
                            }
                        }

                        TrySignalChange();
                    };
                    created.EnableRaisingEvents = true;
                    watcher = created;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    logger.LogDebug(ex, "SwarmBus watcher setup deferred for directory {Directory}.", normalizedDir);
                    watcher?.Dispose();
                    watcher = null;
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

                var signaled = await busChangedSignal.WaitAsync(WatcherRetryInterval, stoppingToken).ConfigureAwait(false);
                if (signaled)
                {
                    // Coalesce burst writes across WAL + main db files.
                    await Task.Delay(DebounceDelay, stoppingToken).ConfigureAwait(false);
                    while (busChangedSignal.CurrentCount > 0)
                    {
                        await busChangedSignal.WaitAsync(0, stoppingToken).ConfigureAwait(false);
                    }

                    await PublishSwarmBusUpdateAsync(stoppingToken).ConfigureAwait(false);
                }

                var now = DateTimeOffset.UtcNow;
                if (now >= nextSnapshotCheckUtc)
                {
                    nextSnapshotCheckUtc = now.AddSeconds(GetSnapshotIntervalSeconds());
                    lastTickerKey = await PublishSnapshotIfChangedAsync(lastTickerKey, stoppingToken).ConfigureAwait(false);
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
                watcher?.Dispose();
                watcher = null;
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

    internal static string BuildSnapshotChangeKey(DashboardSnapshot snapshot)
    {
        var workflowKey = snapshot.Pipeline.WorkflowRuns is { Count: > 0 } runs
            ? string.Join(",", runs.Select(static r => $"{r.Repository}:{r.DatabaseId}:{r.Status}:{r.Conclusion ?? string.Empty}"))
            : string.Empty;

        var monitorKey = snapshot.Monitors.Monitors is { Count: > 0 } monitors
            ? string.Join(",", monitors.Select(static m =>
            {
                var subSummary = m.ActiveSubAgentsByModel is { Count: > 0 }
                    ? string.Join("+", m.ActiveSubAgentsByModel
                        .OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(static kv => $"{kv.Key}={kv.Value}"))
                    : string.Empty;
                var subIds = m.ActiveSubAgents is { Count: > 0 }
                    ? string.Join("+", m.ActiveSubAgents.Select(static s =>
                        $"{s.ConversationId}:{s.ShortId}:{s.Model}:{s.Profile}:{s.Role}:{s.Status}:{s.WorkspaceId ?? string.Empty}:{s.IssueNumber}:{s.EvidenceSource}"))
                    : string.Empty;
                return $"{m.Id}:{m.State}:{m.Model}:{m.ActiveSessionCount}:{m.ActiveSubAgentCount}:[{subSummary}]:[{subIds}]";
            }))
            : string.Empty;

        var issueSubAgentKey = snapshot.Pipeline.ActiveIssues is { Count: > 0 } activeIssues
            ? string.Join(",", activeIssues
                .Where(static i => i.ActiveSubAgents is { Count: > 0 })
                .Select(static i => $"{i.WorkspaceId ?? string.Empty}#{i.Number}=[{string.Join("+", i.ActiveSubAgents!.Select(static s => $"{s.ConversationId}:{s.ShortId}:{s.Model}:{s.Profile}:{s.Role}:{s.Status}:{s.EvidenceSource}"))}]"))
            : string.Empty;

        return string.Join('|',
            snapshot.OverallStatus,
            snapshot.WarningCount,
            snapshot.Pipeline.PullRequests.Count,
            snapshot.Pipeline.RecentlyMerged.FirstOrDefault()?.Number ?? 0,
            snapshot.Pipeline.ActiveIssues.Count,
            issueSubAgentKey,
            workflowKey,
            monitorKey,
            snapshot.SwarmBus?.UnreadCount ?? 0,
            snapshot.SwarmBus?.ActiveLockCount ?? 0,
            BuildMultiWorkspaceFingerprint(snapshot.MultiWorkspace));
    }

    internal static string BuildMultiWorkspaceFingerprint(MultiWorkspaceSummary? summary)
    {
        if (summary is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append(summary.TotalCommits24h)
          .Append('|').Append(summary.ActiveWorkspaces24h)
          .Append('|').Append(summary.Source.Status)
          .Append('|').Append(summary.CrossProjectMessages.Count)
          .Append('|').Append(summary.CrossProjectMessages.FirstOrDefault()?.Id ?? 0);

        foreach (var c in summary.RecentShipped24h)
        {
            sb.Append('|').Append(c.WorkspaceId).Append(':').Append(c.CommitSha);
        }

        foreach (var pod in summary.Projects)
        {
            sb.Append("||").Append(pod.WorkspaceId)
              .Append(':').Append(pod.RepoAvailable ? '1' : '0')
              .Append(':').Append(pod.HeadShort ?? string.Empty)
              .Append(':').Append(pod.LeadAgent ?? string.Empty)
              .Append(':').Append(pod.IsLeadActive ? '1' : '0')
              .Append(':').Append(pod.ActiveGoal ?? string.Empty)
              .Append(':').Append(pod.CurrentSlice ?? string.Empty)
              .Append(':').Append(pod.Decisions.Count)
              .Append(':').Append(pod.Decisions.LastOrDefault() ?? string.Empty)
              .Append(':').Append(pod.Commits24hCount)
              .Append(':').Append(pod.ActiveLockCount)
              .Append(':').Append(pod.QueuedIdeaCount)
              .Append(':').Append(pod.StatusNotice ?? string.Empty)
              .Append(':').Append(pod.LastAuditSha ?? string.Empty)
              .Append(':').Append(pod.LastAuditAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty)
              .Append(':').Append(pod.CommitsSinceLastAudit?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
              .Append(':').Append(pod.AuditDue ? '1' : '0');

            if (pod.RoundState is { } round)
            {
                sb.Append(";round:").Append(round.LifecyclePhase)
                  .Append('/').Append(round.RoundNumber)
                  .Append('/').Append(round.SolStatus)
                  .Append('/').Append(round.OpusStatus)
                  .Append('/').Append(round.GeminiStatus);
            }

            foreach (var seat in pod.Seats)
            {
                sb.Append(';').Append(seat.SeatId)
                  .Append('=').Append(seat.Model)
                  .Append('/').Append(seat.EffectiveState)
                  .Append('/').Append(seat.IsLead ? '1' : '0')
                  .Append('/').Append(seat.Activity ?? string.Empty)
                  .Append('/').Append(seat.ActiveLockCount);
            }

            foreach (var wt in pod.ActiveWorktrees)
            {
                sb.Append(';').Append("wt:").Append(wt.Branch).Append('@').Append(wt.HeadShort);
            }

            foreach (var idea in pod.QueuedIdeas)
            {
                sb.Append(';').Append("idea:").Append(idea.Id).Append(':').Append(idea.Priority).Append(':').Append(idea.Title);
            }

            foreach (var task in pod.ActiveSubTasks ?? [])
            {
                sb.Append(';').Append("st:").Append(task.Id)
                  .Append(':').Append(task.Status)
                  .Append(':').Append(task.ExecutionMode)
                  .Append(':').Append(task.AssignedFamily)
                  .Append(':').Append(task.RiskClass)
                  .Append(':').Append(task.Title);
            }

            if (pod.FamilyCoverage is { } fc)
            {
                sb.Append(';').Append("fam:")
                  .Append(fc.OpenAi ? '1' : '0')
                  .Append(fc.Claude ? '1' : '0')
                  .Append(fc.Gemini ? '1' : '0')
                  .Append(fc.RiskClass);
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    private async Task<string> PublishSnapshotIfChangedAsync(string previousKey, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await snapshotService.GetSnapshotAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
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

    private int GetSnapshotIntervalSeconds() =>
        Math.Clamp(optionsMonitor.CurrentValue.GitHubCacheTtlSeconds, 15, 300);
}
