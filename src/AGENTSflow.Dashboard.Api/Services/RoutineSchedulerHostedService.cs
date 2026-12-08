using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Built-in non-blocking background host running routine daily audits and SwarmBus retention maintenance
/// via <see cref="RoutineSchedulerEngine"/>.
/// </summary>
public sealed class RoutineSchedulerHostedService : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

    private readonly IOptionsMonitor<RoutineSchedulerOptions> _optionsMonitor;
    private readonly IResolvedPathsProvider _pathsProvider;
    private readonly ILogger<RoutineSchedulerHostedService> _logger;
    private readonly IHostEnvironment? _hostEnvironment;
    private readonly TimeProvider _timeProvider;
    private readonly RoutineSchedulerEngine _engine;

    private DateTimeOffset? _lastAuditAtUtc;
    private DateTimeOffset? _lastMaintenanceAtUtc;

    public RoutineSchedulerHostedService(
        IOptionsMonitor<RoutineSchedulerOptions> optionsMonitor,
        IResolvedPathsProvider pathsProvider,
        ICommandRunner commandRunner,
        ILogger<RoutineSchedulerHostedService> logger,
        IHostEnvironment? hostEnvironment = null,
        TimeProvider? timeProvider = null,
        RoutineSchedulerEngine? engine = null)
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
        _engine = engine ?? new RoutineSchedulerEngine(
            dailyAuditRunner: new DailyAuditRunner(
                processRunner: new CommandRunnerProcessAdapter(commandRunner),
                timeProvider: _timeProvider),
            maintenanceRunner: new SwarmBusMaintenanceRunner(_timeProvider),
            timeProvider: _timeProvider);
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
            await RunDueTasksSafeAsync(runAudit: true, runMaintenance: true, stoppingToken).ConfigureAwait(false);
        }
        else
        {
            _lastAuditAtUtc = now;
            _lastMaintenanceAtUtc = now;
        }

        using var timer = new PeriodicTimer(TickInterval, _timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await ExecuteTickAsync(stoppingToken).ConfigureAwait(false);
        }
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

        var auditDue = _lastAuditAtUtc is null || now - _lastAuditAtUtc.Value >= auditInterval;
        var maintenanceDue = _lastMaintenanceAtUtc is null || now - _lastMaintenanceAtUtc.Value >= maintenanceInterval;

        if (!auditDue && !maintenanceDue)
        {
            return null;
        }

        return await RunDueTasksSafeAsync(auditDue, maintenanceDue, cancellationToken).ConfigureAwait(false);
    }

    internal Task<RoutineCycleReport> RunNowAsync(
        bool runAudit,
        bool runMaintenance,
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

        return _engine.RunCycleAsync(effectiveOptions, runAudit, runMaintenance, cancellationToken);
    }

    private async Task<RoutineCycleReport?> RunDueTasksSafeAsync(
        bool runAudit,
        bool runMaintenance,
        CancellationToken cancellationToken)
    {
        try
        {
            var report = await RunNowAsync(runAudit, runMaintenance, cancellationToken).ConfigureAwait(false);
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
                    "Routine scheduler cycle finished (audit={AuditStatus}, prunedMessages={PrunedMessages}, dryRun={DryRun}).",
                    report.AuditReport?.OverallStatus ?? "skipped",
                    report.MaintenanceReport?.PrunedMessages ?? 0,
                    report.DryRun);
            }

            return report;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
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

        return new RoutineSchedulerOptions
        {
            Enabled = configured.Enabled,
            DailyAuditIntervalMinutes = configured.DailyAuditIntervalMinutes,
            MaintenanceIntervalMinutes = configured.MaintenanceIntervalMinutes,
            RunOnStartup = configured.RunOnStartup,
            DryRun = configured.DryRun,
            WorkspacePaths = workspacePaths,
            SwarmBusDbPath = dbPath,
            RecordSummaryToSwarmBus = configured.RecordSummaryToSwarmBus,
        };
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
