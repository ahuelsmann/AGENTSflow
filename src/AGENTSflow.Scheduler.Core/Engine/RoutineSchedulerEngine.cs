using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.Engine;

/// <summary>
/// Shared dual-host orchestrator coordinating <c>daily-audit</c>, <c>swarmbus-maintenance</c>,
/// and <c>kanban-sync</c> with dry-run protection, non-fatal check isolation, and optional SwarmBus summary recording.
/// </summary>
public sealed class RoutineSchedulerEngine
{
    internal const string MetaKeyLastDailyAudit = "routine_last_daily_audit";
    internal const string MetaKeyLastMaintenance = "routine_last_maintenance";
    internal const string MetaKeyLastKanbanSync = KanbanSyncConstants.MetaKeyLastKanbanSync;

    private readonly DailyAuditRunner _dailyAuditRunner;
    private readonly SwarmBusMaintenanceRunner _maintenanceRunner;
    private readonly KanbanAutoSyncRunner _kanbanSyncRunner;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string?, SwarmBusStore>? _storeFactory;

    public RoutineSchedulerEngine(
        DailyAuditRunner? dailyAuditRunner = null,
        SwarmBusMaintenanceRunner? maintenanceRunner = null,
        TimeProvider? timeProvider = null,
        Func<string?, SwarmBusStore>? storeFactory = null,
        KanbanAutoSyncRunner? kanbanSyncRunner = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _storeFactory = storeFactory;
        _dailyAuditRunner = dailyAuditRunner ?? new DailyAuditRunner(timeProvider: _timeProvider, storeFactory: storeFactory);
        _maintenanceRunner = maintenanceRunner ?? new SwarmBusMaintenanceRunner(_timeProvider, storeFactory);
        _kanbanSyncRunner = kanbanSyncRunner ?? new KanbanAutoSyncRunner(timeProvider: _timeProvider);
    }

    public async Task<DailyAuditReport> RunDailyAuditAsync(
        RoutineSchedulerOptions options,
        bool? dryRunOverride = null,
        IReadOnlyList<string>? workspacePathsOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var effectiveDryRun = dryRunOverride ?? options.DryRun;
        var effectiveWorkspaces = workspacePathsOverride is { Count: > 0 }
            ? workspacePathsOverride
            : options.WorkspacePaths;

        var report = await _dailyAuditRunner
            .RunAsync(
                effectiveWorkspaces,
                options.SwarmBusDbPath,
                effectiveDryRun,
                options.StaleUnreadThresholdHours,
                cancellationToken)
            .ConfigureAwait(false);

        if (!effectiveDryRun && options.RecordSummaryToSwarmBus)
        {
            var summary = new
            {
                report.GeneratedAtUtc,
                report.OverallStatus,
                workspaceCount = report.Workspaces.Count,
                findingCount = report.Findings.Count,
                staleUnreadCount = report.SwarmBus.StaleUnreadCount,
            };
            await TrySyncSummaryAsync(
                options.SwarmBusDbPath,
                MetaKeyLastDailyAudit,
                SchedulerReportFormatter.ToJson(summary, indented: false),
                cancellationToken).ConfigureAwait(false);
        }

        return report;
    }

    public async Task<MaintenanceRunReport> RunMaintenanceAsync(
        RoutineSchedulerOptions options,
        bool? dryRunOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var effectiveDryRun = dryRunOverride ?? options.DryRun;
        var report = await _maintenanceRunner
            .RunAsync(
                options.SwarmBusDbPath,
                effectiveDryRun,
                options.AckStaleAfterHours,
                options.IncludeHighPriorityInStaleAck,
                cancellationToken)
            .ConfigureAwait(false);

        if (!effectiveDryRun && options.RecordSummaryToSwarmBus && report.Ok)
        {
            var summary = new
            {
                report.ExecutedAtUtc,
                report.PrunedMessages,
                report.PrunedTurns,
                report.PrunedEvents,
                report.StaleMessagesAcked,
                report.RemainingMessageBytes,
                report.RemainingFlowDeckBytes,
                report.VacuumStatus,
                report.SchemaVersion,
            };
            await TrySyncSummaryAsync(
                options.SwarmBusDbPath,
                MetaKeyLastMaintenance,
                SchedulerReportFormatter.ToJson(summary, indented: false),
                cancellationToken).ConfigureAwait(false);
        }

        return report;
    }

    public async Task<KanbanSyncRunReport> RunKanbanSyncAsync(
        RoutineSchedulerOptions options,
        bool? dryRunOverride = null,
        IReadOnlyList<KanbanWorkspaceConfig>? workspacesOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var effectiveDryRun = dryRunOverride ?? options.DryRun;
        var effectiveWorkspaces = workspacesOverride is { Count: > 0 }
            ? workspacesOverride
            : options.KanbanWorkspaces;

        var report = await _kanbanSyncRunner
            .RunAsync(effectiveWorkspaces, options.SwarmBusDbPath, effectiveDryRun, cancellationToken)
            .ConfigureAwait(false);

        if (!effectiveDryRun && options.RecordSummaryToSwarmBus)
        {
            var summary = KanbanAutoSyncRunner.BuildSummary(report);
            await TrySyncSummaryAsync(
                options.SwarmBusDbPath,
                MetaKeyLastKanbanSync,
                SchedulerReportFormatter.ToJson(summary, indented: false),
                cancellationToken).ConfigureAwait(false);
        }

        return report;
    }

    public async Task<RoutineCycleReport> RunCycleAsync(
        RoutineSchedulerOptions options,
        bool runAudit = true,
        bool runMaintenance = true,
        bool runKanbanSync = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var errors = new List<string>();
        DailyAuditReport? auditReport = null;
        MaintenanceRunReport? maintenanceReport = null;
        KanbanSyncRunReport? kanbanSyncReport = null;

        if (runMaintenance)
        {
            try
            {
                maintenanceReport = await RunMaintenanceAsync(options, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (!maintenanceReport.Ok && !string.IsNullOrWhiteSpace(maintenanceReport.Error))
                {
                    errors.Add($"Maintenance error: {maintenanceReport.Error}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"Maintenance failed: {ex.Message}");
            }
        }

        if (runAudit)
        {
            try
            {
                auditReport = await RunDailyAuditAsync(options, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"Daily audit failed: {ex.Message}");
            }
        }

        if (runKanbanSync)
        {
            try
            {
                kanbanSyncReport = await RunKanbanSyncAsync(options, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                if (!kanbanSyncReport.Ok && !string.IsNullOrWhiteSpace(kanbanSyncReport.Error))
                {
                    errors.Add($"Kanban sync error: {kanbanSyncReport.Error}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"Kanban sync failed: {ex.Message}");
            }
        }

        return new RoutineCycleReport(
            ExecutedAtUtc: now,
            DryRun: options.DryRun,
            AuditReport: auditReport,
            MaintenanceReport: maintenanceReport,
            NonFatalErrors: errors,
            KanbanSyncReport: kanbanSyncReport);
    }

    private async Task TrySyncSummaryAsync(
        string? swarmBusDbPath,
        string metaKey,
        string compactJson,
        CancellationToken cancellationToken)
    {
        try
        {
            var store = _storeFactory is not null
                ? _storeFactory(swarmBusDbPath)
                : new SwarmBusStore(
                    string.IsNullOrWhiteSpace(swarmBusDbPath) ? null : Path.GetFullPath(swarmBusDbPath),
                    new SwarmBusStoreOptions { TimeProvider = _timeProvider });

            await store.SyncMetaAsync(metaKey, compactJson, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Never crash host when persisting routine summary metadata fails.
        }
    }
}
