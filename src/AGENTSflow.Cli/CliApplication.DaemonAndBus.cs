using System.Globalization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.Cli;

public sealed partial class CliApplication
{
    private async Task<int> RunDaemonAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        var intervalMinutes = 60;
        int? auditIntervalOverride = null;
        int? maintenanceIntervalOverride = null;
        var dryRun = false;
        var json = false;
        var once = false;
        string? dbPath = null;
        var workspaces = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var (name, inlineValue) = SplitFlag(args[i]);
            switch (name)
            {
                case "--interval-minutes":
                    intervalMinutes = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                case "--audit-interval-minutes":
                    auditIntervalOverride = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                case "--maintenance-interval-minutes":
                    maintenanceIntervalOverride = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--once":
                    once = true;
                    break;
                case "--workspace":
                    workspaces.Add(ReadValue(args, ref i, inlineValue, "--workspace"));
                    break;
                case "--db":
                case "--db-path":
                    dbPath = ReadValue(args, ref i, inlineValue, name);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}' for 'daemon'.");
            }
        }

        var effectiveAuditMinutes = auditIntervalOverride ?? intervalMinutes;
        var effectiveMaintenanceMinutes = maintenanceIntervalOverride ?? intervalMinutes;
        var resolvedWorkspaces = WorkspaceDiscovery.ResolveWorkspaces(workspaces);

        var options = new RoutineSchedulerOptions
        {
            Enabled = true,
            DailyAuditIntervalMinutes = effectiveAuditMinutes,
            MaintenanceIntervalMinutes = effectiveMaintenanceMinutes,
            RunOnStartup = true,
            DryRun = dryRun,
            SwarmBusDbPath = dbPath,
            WorkspacePaths = [.. resolvedWorkspaces],
        };

        var cycle = await _engine.RunCycleAsync(options, runAudit: true, runMaintenance: true, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await WriteDaemonCycleAsync(cycle, json, output, cancellationToken).ConfigureAwait(false);

        if (once)
        {
            var hasFailure = cycle.NonFatalErrors.Count > 0 ||
                             cycle.MaintenanceReport is { Ok: false } ||
                             cycle.AuditReport?.SwarmBus.SourceStatus == "error";
            return hasFailure ? 1 : 0;
        }

        var tickInterval = TimeSpan.FromMinutes(Math.Min(effectiveAuditMinutes, effectiveMaintenanceMinutes));
        var lastAudit = _timeProvider.GetUtcNow();
        var lastMaintenance = lastAudit;

        using var timer = new PeriodicTimer(tickInterval, _timeProvider);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var now = _timeProvider.GetUtcNow();
            var runAudit = now - lastAudit >= TimeSpan.FromMinutes(effectiveAuditMinutes);
            var runMaintenance = now - lastMaintenance >= TimeSpan.FromMinutes(effectiveMaintenanceMinutes);
            if (!runAudit && !runMaintenance)
            {
                continue;
            }

            if (runAudit) lastAudit = now;
            if (runMaintenance) lastMaintenance = now;

            var nextCycle = await _engine.RunCycleAsync(options, runAudit, runMaintenance, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await WriteDaemonCycleAsync(nextCycle, json, output, cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> RunBusAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || !string.Equals(args[0].Trim(), "status", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Expected subcommand 'bus status'.");
        }

        var json = false;
        string? dbPath = null;
        string? workspaceId = null;
        var limit = 15;

        for (var i = 1; i < args.Length; i++)
        {
            var (name, inlineValue) = SplitFlag(args[i]);
            switch (name)
            {
                case "--json":
                    json = true;
                    break;
                case "--db":
                case "--db-path":
                    dbPath = ReadValue(args, ref i, inlineValue, name);
                    break;
                case "--workspace":
                case "--workspace-id":
                    workspaceId = ReadValue(args, ref i, inlineValue, name);
                    break;
                case "--limit":
                    limit = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}' for 'bus status'.");
            }
        }

        var resolvedDbPath = string.IsNullOrWhiteSpace(dbPath)
            ? SwarmBusStore.ResolveDefaultDbPath()
            : Path.GetFullPath(dbPath);

        if (_storeFactory is not null)
        {
            resolvedDbPath = _storeFactory(resolvedDbPath).DatabasePath;
        }

        var dbExists = File.Exists(resolvedDbPath);
        SwarmSchemaDiagnostics? diagnostics = null;
        SwarmBusStatusSnapshot? snapshot = null;

        if (dbExists)
        {
            (diagnostics, snapshot) = SwarmBusReadOnlyInspector.ReadBusStatus(
                resolvedDbPath,
                _timeProvider.GetUtcNow(),
                workspaceId,
                limit);
        }

        if (json)
        {
            var payload = new
            {
                ok = true,
                databasePath = resolvedDbPath,
                databaseExists = dbExists,
                diagnostics,
                status = snapshot,
            };
            await WriteLineAsync(output, SchedulerReportFormatter.ToJson(payload), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var table = SchedulerReportFormatter.FormatSwarmBusStatusTable(resolvedDbPath, dbExists, diagnostics, snapshot);
            await WriteLineAsync(output, table, cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> RunKanbanSyncAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        var dryRun = false;
        var json = false;
        string? dbPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var (name, inlineValue) = SplitFlag(args[i]);
            switch (name)
            {
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--db":
                case "--db-path":
                    dbPath = ReadValue(args, ref i, inlineValue, name);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}' for 'kanban-sync'.");
            }
        }

        var options = new RoutineSchedulerOptions
        {
            DryRun = dryRun,
            SwarmBusDbPath = dbPath,
        };

        var report = await _engine.RunKanbanSyncAsync(options, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var formatted = json
            ? SchedulerReportFormatter.ToJson(report)
            : SchedulerReportFormatter.FormatKanbanSyncTable(report);
        await WriteLineAsync(output, formatted, cancellationToken).ConfigureAwait(false);

        return report.Ok ? 0 : 1;
    }

    private static async Task WriteDaemonCycleAsync(
        RoutineCycleReport cycle,
        bool json,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            await WriteLineAsync(output, SchedulerReportFormatter.ToJson(cycle, indented: false), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"[{cycle.ExecutedAtUtc:yyyy-MM-ddTHH:mm:ssZ}] dryRun={cycle.DryRun} audit={cycle.AuditReport?.OverallStatus ?? "skipped"} pruned={cycle.MaintenanceReport?.PrunedMessages ?? 0} errors={cycle.NonFatalErrors.Count}");
        await WriteLineAsync(output, line, cancellationToken).ConfigureAwait(false);
    }
}
