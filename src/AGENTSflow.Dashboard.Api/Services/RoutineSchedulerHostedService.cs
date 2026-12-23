using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Built-in non-blocking background host running routine daily audits, SwarmBus retention maintenance,
/// and event-driven + 15-minute GitHub Kanban synchronization via <see cref="RoutineSchedulerEngine"/>.
/// </summary>
public sealed class RoutineSchedulerHostedService : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan EventDebounceDelay = TimeSpan.FromSeconds(2);

    private readonly IOptionsMonitor<RoutineSchedulerOptions> _optionsMonitor;
    private readonly IResolvedPathsProvider _pathsProvider;
    private readonly ILogger<RoutineSchedulerHostedService> _logger;
    private readonly IHostEnvironment? _hostEnvironment;
    private readonly TimeProvider _timeProvider;
    private readonly RoutineSchedulerEngine _engine;
    private readonly KanbanSyncEventTrigger? _kanbanSyncTrigger;

    private DateTimeOffset? _lastAuditAtUtc;
    private DateTimeOffset? _lastMaintenanceAtUtc;
    private DateTimeOffset? _lastKanbanSyncAtUtc;
    private string? _lastKanbanSignalFingerprint;

    public RoutineSchedulerHostedService(
        IOptionsMonitor<RoutineSchedulerOptions> optionsMonitor,
        IResolvedPathsProvider pathsProvider,
        ICommandRunner commandRunner,
        ILogger<RoutineSchedulerHostedService> logger,
        IHostEnvironment? hostEnvironment = null,
        TimeProvider? timeProvider = null,
        RoutineSchedulerEngine? engine = null,
        KanbanSyncEventTrigger? kanbanSyncTrigger = null,
        IGitHubKanbanClient? kanbanClient = null)
    {
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(pathsProvider);
        ArgumentNullException.ThrowIfNull(commandRunner);
        ArgumentNullException.ThrowIfNull(logger);

        _optionsMonitor = optionsMonitor;
        _pathsProvider = pathsProvider;
        _logger = logger;
        _hostEnvironment = hostEnvironment;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _kanbanSyncTrigger = kanbanSyncTrigger;
        var processAdapter = new CommandRunnerProcessAdapter(commandRunner);
        _engine = engine ?? new RoutineSchedulerEngine(
            dailyAuditRunner: new DailyAuditRunner(
                processRunner: processAdapter,
                timeProvider: _timeProvider),
            maintenanceRunner: new SwarmBusMaintenanceRunner(_timeProvider),
            timeProvider: _timeProvider,
            kanbanSyncRunner: new KanbanAutoSyncRunner(
                kanbanClient: kanbanClient,
                processRunner: processAdapter,
                timeProvider: _timeProvider));
    }

    internal bool IsDisabledByEnvironment =>
        string.Equals(_hostEnvironment?.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (IsDisabledByEnvironment)
        {
            return;
        }

        // Yield immediately so Kestrel startup and HTTP /api/snapshot are never stalled.
        await Task.Yield();

        var initialOptions = _optionsMonitor.CurrentValue;
        var now = _timeProvider.GetUtcNow();
        if (initialOptions.Enabled && initialOptions.RunOnStartup)
        {
            await RunDueTasksSafeAsync(
                runAudit: true,
                runMaintenance: true,
                runKanbanSync: initialOptions.KanbanSyncEnabled,
                stoppingToken).ConfigureAwait(false);
        }
        else
        {
            _lastAuditAtUtc = now;
            _lastMaintenanceAtUtc = now;
            if (initialOptions.Enabled && initialOptions.KanbanSyncEnabled)
            {
                await RunDueTasksSafeAsync(runAudit: false, runMaintenance: false, runKanbanSync: true, stoppingToken)
                    .ConfigureAwait(false);
            }
            else
            {
                _lastKanbanSyncAtUtc = now;
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var signaled = _kanbanSyncTrigger is not null
                ? await _kanbanSyncTrigger.WaitForSignalAsync(TickInterval, stoppingToken).ConfigureAwait(false)
                : await WaitTimerFallbackAsync(stoppingToken).ConfigureAwait(false);

            if (signaled)
            {
                await Task.Delay(EventDebounceDelay, stoppingToken).ConfigureAwait(false);
                await ExecuteEventDrivenKanbanSyncIfChangedAsync(stoppingToken).ConfigureAwait(false);
            }

            await ExecuteTickAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> WaitTimerFallbackAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false);
        return false;
    }

    internal async Task<RoutineCycleReport?> ExecuteTickAsync(CancellationToken cancellationToken)
    {
        if (IsDisabledByEnvironment)
        {
            return null;
        }

        var options = _optionsMonitor.CurrentValue;
        if (!options.Enabled)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var auditInterval = TimeSpan.FromMinutes(Math.Max(1, options.DailyAuditIntervalMinutes));
        var maintenanceInterval = TimeSpan.FromMinutes(Math.Max(1, options.MaintenanceIntervalMinutes));
        var kanbanInterval = TimeSpan.FromMinutes(Math.Max(1, options.KanbanSyncIntervalMinutes));

        var auditDue = _lastAuditAtUtc is null || now - _lastAuditAtUtc.Value >= auditInterval;
        var maintenanceDue = _lastMaintenanceAtUtc is null || now - _lastMaintenanceAtUtc.Value >= maintenanceInterval;
        var kanbanDue = options.KanbanSyncEnabled &&
                        (_lastKanbanSyncAtUtc is null || now - _lastKanbanSyncAtUtc.Value >= kanbanInterval);

        if (!auditDue && !maintenanceDue && !kanbanDue)
        {
            return null;
        }

        return await RunDueTasksSafeAsync(auditDue, maintenanceDue, kanbanDue, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<RoutineCycleReport?> ExecuteEventDrivenKanbanSyncIfChangedAsync(CancellationToken cancellationToken)
    {
        if (IsDisabledByEnvironment)
        {
            return null;
        }

        try
        {
            var options = _optionsMonitor.CurrentValue;
            if (!options.Enabled || !options.KanbanSyncEnabled)
            {
                return null;
            }

            var effectiveOptions = BuildEffectiveOptions(options);
            var workspaceIds = effectiveOptions.KanbanWorkspaces.Select(static w => w.WorkspaceId).ToArray();
            var currentFingerprint = SwarmBusKanbanSignalReader.ComputeSyncSignalFingerprint(
                effectiveOptions.SwarmBusDbPath,
                _timeProvider.GetUtcNow(),
                workspaceIds);

            if (string.Equals(currentFingerprint, _lastKanbanSignalFingerprint, StringComparison.Ordinal))
            {
                return null;
            }

            return await RunDueTasksSafeAsync(runAudit: false, runMaintenance: false, runKanbanSync: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Event-driven Kanban sync check failed; host remains healthy.");
            return null;
        }
    }

    internal Task<RoutineCycleReport> RunNowAsync(
        bool runAudit,
        bool runMaintenance,
        CancellationToken cancellationToken) =>
        RunNowAsync(runAudit, runMaintenance, runKanbanSync: false, cancellationToken);

    internal async Task<RoutineCycleReport> RunNowAsync(
        bool runAudit,
        bool runMaintenance,
        bool runKanbanSync,
        CancellationToken cancellationToken)
    {
        var effectiveOptions = BuildEffectiveOptions(_optionsMonitor.CurrentValue);
        var now = _timeProvider.GetUtcNow();
        if (runAudit)
        {
            _lastAuditAtUtc = now;
        }

        if (runMaintenance)
        {
            _lastMaintenanceAtUtc = now;
        }

        var workspaceIds = effectiveOptions.KanbanWorkspaces.Select(static w => w.WorkspaceId).ToArray();
        var preSyncFingerprint = runKanbanSync
            ? SwarmBusKanbanSignalReader.ComputeSyncSignalFingerprint(effectiveOptions.SwarmBusDbPath, now, workspaceIds)
            : null;

        try
        {
            var report = await _engine
                .RunCycleAsync(effectiveOptions, runAudit, runMaintenance, runKanbanSync, cancellationToken)
                .ConfigureAwait(false);

            if (runKanbanSync && report.KanbanSyncReport is { } syncReport)
            {
                foreach (var ws in syncReport.Workspaces)
                {
                    foreach (var change in ws.AppliedChanges)
                    {
                        _logger.LogInformation(
                            "KanbanSync [{WorkspaceId}] #{IssueNumber}: {PrevStatus} -> {TargetStatus} ({Reason})",
                            change.WorkspaceId,
                            change.IssueNumber,
                            change.PreviousStatus ?? "(none)",
                            change.TargetStatus ?? "(unchanged)",
                            change.Reason);
                    }
                }
            }

            return report;
        }
        finally
        {
            if (runKanbanSync)
            {
                // Always record attempt time and pre-sync fingerprint even if a DB/network exception occurs so
                // persisted error summaries or overdue ticks cannot cause continuous WAL retry loops.
                _lastKanbanSyncAtUtc = _timeProvider.GetUtcNow();
                _lastKanbanSignalFingerprint = preSyncFingerprint;
            }
        }
    }

    private async Task<RoutineCycleReport?> RunDueTasksSafeAsync(
        bool runAudit,
        bool runMaintenance,
        bool runKanbanSync,
        CancellationToken cancellationToken)
    {
        try
        {
            var report = await RunNowAsync(runAudit, runMaintenance, runKanbanSync, cancellationToken).ConfigureAwait(false);
            if (report.NonFatalErrors.Count > 0)
            {
                _logger.LogWarning(
                    "Routine scheduler completed with {ErrorCount} non-fatal error(s): {Errors}",
                    report.NonFatalErrors.Count,
                    string.Join("; ", report.NonFatalErrors));
            }
            else
            {
                _logger.LogDebug(
                    "Routine scheduler cycle finished (audit={AuditStatus}, prunedMessages={PrunedMessages}, kanbanUpdated={KanbanUpdated}, dryRun={DryRun}).",
                    report.AuditReport?.OverallStatus ?? "skipped",
                    report.MaintenanceReport?.PrunedMessages ?? 0,
                    report.KanbanSyncReport?.TotalUpdatedCount ?? 0,
                    report.DryRun);
            }

            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Routine scheduler cycle failed; host remains healthy.");
            return null;
        }
    }

    private RoutineSchedulerOptions BuildEffectiveOptions(RoutineSchedulerOptions configured)
    {
        var resolved = _pathsProvider.GetResolvedPaths();
        var workspacePaths = configured.WorkspacePaths is { Length: > 0 }
            ? configured.WorkspacePaths
            : ResolveWorkspacePaths(resolved);

        var dbPath = string.IsNullOrWhiteSpace(configured.SwarmBusDbPath)
            ? resolved.SwarmBusDbPath
            : configured.SwarmBusDbPath;

        var kanbanWorkspaces = configured.KanbanWorkspaces is { Length: > 0 }
            ? configured.KanbanWorkspaces
            : ResolveKanbanWorkspaces(resolved);

        return new RoutineSchedulerOptions
        {
            Enabled = configured.Enabled,
            KanbanSyncEnabled = configured.KanbanSyncEnabled,
            KanbanSyncIntervalMinutes = configured.KanbanSyncIntervalMinutes,
            KanbanWorkspaces = kanbanWorkspaces,
            DailyAuditIntervalMinutes = configured.DailyAuditIntervalMinutes,
            MaintenanceIntervalMinutes = configured.MaintenanceIntervalMinutes,
            RunOnStartup = configured.RunOnStartup,
            DryRun = configured.DryRun,
            WorkspacePaths = workspacePaths,
            SwarmBusDbPath = dbPath,
            EnableStuckHandoffWatchdog = configured.EnableStuckHandoffWatchdog,
            StuckHandoffThresholdMinutes = configured.StuckHandoffThresholdMinutes,
            RecordSummaryToSwarmBus = configured.RecordSummaryToSwarmBus,
        };
    }

    private static KanbanWorkspaceConfig[] ResolveKanbanWorkspaces(ResolvedDashboardPaths resolved)
    {
        var discovered = KanbanWorkspaceDiscovery.DiscoverWorkspaces(resolved.AgentsFlowRepoPath);
        if (discovered.Count > 0)
        {
            return discovered.ToArray();
        }

        return (resolved.Workspaces ?? [])
            .Where(static ws =>
                !string.IsNullOrWhiteSpace(ws.WorkspaceId) &&
                !string.IsNullOrWhiteSpace(ws.GitHubRepository) &&
                !string.IsNullOrWhiteSpace(ws.GitHubProjectOwner) &&
                ws.GitHubProjectNumber > 0 &&
                !string.IsNullOrWhiteSpace(ws.RepoPath) &&
                Directory.Exists(ws.RepoPath) &&
                KanbanWorkspaceDiscovery.LocalGitCheckoutMatchesRepository(ws.RepoPath, ws.GitHubRepository))
            .Select(static ws => new KanbanWorkspaceConfig(
                WorkspaceId: WorkspaceIdAliases.Normalize(ws.WorkspaceId),
                DisplayName: ws.DisplayName,
                RepoPath: ws.RepoPath,
                GitHubRepository: ws.GitHubRepository,
                GitHubProjectOwner: ws.GitHubProjectOwner,
                GitHubProjectNumber: ws.GitHubProjectNumber,
                CodeWipLimit: ws.CodeWipLimit > 0 ? ws.CodeWipLimit : KanbanSyncConstants.DefaultWipWarningThreshold))
            .ToArray();
    }

    private static string[] ResolveWorkspacePaths(ResolvedDashboardPaths resolved)
    {
        var paths = (resolved.Workspaces ?? [])
            .Select(static ws => ws.RepoPath)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        if (paths.Length > 0)
        {
            return paths;
        }

        if (!string.IsNullOrWhiteSpace(resolved.AgentsFlowRepoPath))
        {
            return [resolved.AgentsFlowRepoPath];
        }

        return string.IsNullOrWhiteSpace(resolved.MobaFlowRepoPath) ? [] : [resolved.MobaFlowRepoPath];
    }

    private sealed class CommandRunnerProcessAdapter(ICommandRunner inner) : IProcessRunner
    {
        public async Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var result = await inner.RunAsync(fileName, arguments, workingDirectory, timeout, cancellationToken)
                .ConfigureAwait(false);
            return new ProcessRunResult(result.ExitCode, result.StdOut, result.StdErr, result.TimedOut, result.NotFound);
        }
    }
}
