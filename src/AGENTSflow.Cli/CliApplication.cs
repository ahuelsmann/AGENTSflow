using System.Globalization;
using System.Reflection;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Cli;

/// <summary>
/// Unified <c>agentsflow.exe</c> command dispatcher for audit, maintenance, daemon, and SwarmBus status commands.
/// </summary>
public sealed partial class CliApplication
{
    private readonly RoutineSchedulerEngine _engine;
    private readonly Func<string?, SwarmBusStore>? _storeFactory;
    private readonly TimeProvider _timeProvider;

    public CliApplication(
        RoutineSchedulerEngine? engine = null,
        Func<string?, SwarmBusStore>? storeFactory = null,
        TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _storeFactory = storeFactory;
        _engine = engine ?? new RoutineSchedulerEngine(timeProvider: _timeProvider, storeFactory: storeFactory);
    }

    public async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter errorOutput,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errorOutput);

        if (args.Length == 0 || IsHelpArg(args[0]))
        {
            await WriteLineAsync(output, BuildHelpText(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (IsVersionArg(args[0]))
        {
            await WriteLineAsync(output, BuildVersionText(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        var command = args[0].Trim().ToLowerInvariant();
        var tail = args[1..];

        if (tail.Any(IsHelpArg))
        {
            await WriteLineAsync(output, BuildHelpText(), cancellationToken).ConfigureAwait(false);
            return 0;
        }

        try
        {
            return command switch
            {
                "audit" => await RunAuditAsync(tail, output, cancellationToken).ConfigureAwait(false),
                "maintenance" => await RunMaintenanceAsync(tail, output, cancellationToken).ConfigureAwait(false),
                "daemon" => await RunDaemonAsync(tail, output, cancellationToken).ConfigureAwait(false),
                "bus" => await RunBusAsync(tail, output, cancellationToken).ConfigureAwait(false),
                "kanban-sync" => await RunKanbanSyncAsync(tail, output, cancellationToken).ConfigureAwait(false),
                _ => await FailAsync(errorOutput, $"Unknown command '{args[0]}'. Run 'agentsflow --help' for usage.", cancellationToken).ConfigureAwait(false),
            };
        }
        catch (ArgumentException ex)
        {
            return await FailAsync(errorOutput, ex.Message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return await FailAsync(errorOutput, ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> RunAuditAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        var dryRun = false;
        var json = false;
        var failOnFindings = false;
        var staleHours = RoutineSchedulerOptions.DefaultStaleUnreadThresholdHours;
        string? dbPath = null;
        var workspaces = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var (name, inlineValue) = SplitFlag(args[i]);
            switch (name)
            {
                case "--daily":
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--fail-on-findings":
                    failOnFindings = true;
                    break;
                case "--stale-hours":
                    staleHours = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                case "--workspace":
                    workspaces.Add(ReadValue(args, ref i, inlineValue, "--workspace"));
                    break;
                case "--db":
                case "--db-path":
                    dbPath = ReadValue(args, ref i, inlineValue, name);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}' for 'audit'.");
            }
        }

        var resolvedWorkspaces = WorkspaceDiscovery.ResolveWorkspaces(workspaces);
        var options = new RoutineSchedulerOptions
        {
            DryRun = dryRun,
            SwarmBusDbPath = dbPath,
            StaleUnreadThresholdHours = staleHours,
            WorkspacePaths = [.. resolvedWorkspaces],
        };

        var report = await _engine.RunDailyAuditAsync(options, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var formatted = json
            ? SchedulerReportFormatter.ToJson(report)
            : SchedulerReportFormatter.FormatDailyAuditTable(report);
        await WriteLineAsync(output, formatted, cancellationToken).ConfigureAwait(false);

        if (string.Equals(report.OverallStatus, "error", StringComparison.OrdinalIgnoreCase) &&
            report.SwarmBus.SourceStatus == "error" &&
            !failOnFindings)
        {
            return 1;
        }

        return failOnFindings && report.HasWarningsOrErrors ? 2 : 0;
    }

    private async Task<int> RunMaintenanceAsync(string[] args, TextWriter output, CancellationToken cancellationToken)
    {
        var dryRun = false;
        var json = false;
        var includeHighPriority = false;
        int? ackStaleHours = null;
        string? dbPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var (name, inlineValue) = SplitFlag(args[i]);
            switch (name)
            {
                case "--prune":
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--ack-all-priorities":
                    includeHighPriority = true;
                    break;
                case "--ack-stale-hours":
                    ackStaleHours = ParsePositiveInt(ReadValue(args, ref i, inlineValue, name), name);
                    break;
                case "--db":
                case "--db-path":
                    dbPath = ReadValue(args, ref i, inlineValue, name);
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{args[i]}' for 'maintenance'.");
            }
        }

        var options = new RoutineSchedulerOptions
        {
            DryRun = dryRun,
            SwarmBusDbPath = dbPath,
            AckStaleAfterHours = ackStaleHours,
            IncludeHighPriorityInStaleAck = includeHighPriority,
        };

        var report = await _engine.RunMaintenanceAsync(options, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var formatted = json
            ? SchedulerReportFormatter.ToJson(report)
            : SchedulerReportFormatter.FormatMaintenanceTable(report);
        await WriteLineAsync(output, formatted, cancellationToken).ConfigureAwait(false);

        return report.Ok ? 0 : 1;
    }

    private static (string Name, string? InlineValue) SplitFlag(string arg)
    {
        var eqIdx = arg.IndexOf('=', StringComparison.Ordinal);
        if (eqIdx <= 0)
        {
            return (arg.Trim().ToLowerInvariant(), null);
        }

        return (arg[..eqIdx].Trim().ToLowerInvariant(), arg[(eqIdx + 1)..]);
    }

    private static string ReadValue(string[] args, ref int index, string? inlineValue, string flagName)
    {
        if (inlineValue is not null)
        {
            if (string.IsNullOrWhiteSpace(inlineValue))
            {
                throw new ArgumentException($"Option '{flagName}' requires a non-empty value.");
            }

            return inlineValue;
        }

        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Option '{flagName}' requires a value.");
        }

        index++;
        var next = args[index];
        if (string.IsNullOrWhiteSpace(next) ||
            next.StartsWith("--", StringComparison.Ordinal) ||
            next.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
            next.Equals("-v", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Option '{flagName}' requires a value before flag '{next}'.");
        }

        return next;
    }

    private static int ParsePositiveInt(string raw, string flagName)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
        {
            throw new ArgumentException($"Option '{flagName}' requires a positive integer (got '{raw}').");
        }

        return parsed;
    }

    private static bool IsHelpArg(string arg) =>
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("help", StringComparison.OrdinalIgnoreCase);

    private static bool IsVersionArg(string arg) =>
        arg.Equals("--version", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-v", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("version", StringComparison.OrdinalIgnoreCase);

    private static string BuildVersionText()
    {
        var asm = typeof(CliApplication).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? asm.GetName().Version?.ToString()
            ?? "4.7.0";
        var plusIdx = infoVer.IndexOf('+', StringComparison.Ordinal);
        var cleanVer = plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
        return $"agentsflow {cleanVer}";
    }

    private static string BuildHelpText() => """
        AGENTSflow Orchestrator CLI (agentsflow)

        Usage:
          agentsflow audit --daily [--dry-run] [--json] [--workspace <path>] [--db <path>] [--stale-hours <n>] [--fail-on-findings]
          agentsflow maintenance --prune [--ack-stale-hours <n>] [--ack-all-priorities] [--dry-run] [--json] [--db <path>]
          agentsflow kanban-sync [--dry-run] [--json] [--db <path>]
          agentsflow daemon [--interval-minutes <n>] [--dry-run] [--once] [--json] [--workspace <path>] [--db <path>]
          agentsflow bus status [--json] [--db <path>] [--workspace <id>] [--limit <n>]
          agentsflow --help | --version

        Exit Codes:
          0  Healthy / completed successfully
          1  Invalid arguments or execution error
          2  Findings or warnings detected (when --fail-on-findings is set)
        """;

    private static async Task<int> FailAsync(TextWriter errorOutput, string message, CancellationToken cancellationToken)
    {
        await WriteLineAsync(errorOutput, $"error: {message}", cancellationToken).ConfigureAwait(false);
        return 1;
    }

    private static async Task WriteLineAsync(TextWriter writer, string text, CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
