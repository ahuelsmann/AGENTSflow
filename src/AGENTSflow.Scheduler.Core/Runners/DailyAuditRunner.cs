using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.Scheduler.Core.Runners;

/// <summary>
/// Executes the zero-token local checks from <c>docs/daily_audit.md</c> across configured workspaces
/// and the SwarmBus SQLite database via injectable abstractions.
/// </summary>
public sealed partial class DailyAuditRunner
{
    internal const int AuditCadenceCommitThreshold = 8;
    internal const int DocStaleSrcCommitThreshold = 10;
    internal const int DefaultStaleUnreadThresholdHours = 24;

    private const int ChangelogScanMaxLines = 200;
    private const int PropsScanMaxLines = 120;
    private const int MaxLinkedWorktreeStatusProbes = 16;
    private const int MaxMarkdownFilesPerWorkspace = 64;
    private const int MaxMarkdownLinesPerFile = 1000;
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(5);

    private readonly IProcessRunner _processRunner;
    private readonly IWorkspaceFileSystem _fileSystem;
    private readonly ISwarmBusReadModel _readModel;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string?, SwarmBusStore>? _storeFactory;

    public DailyAuditRunner(
        IProcessRunner? processRunner = null,
        IWorkspaceFileSystem? fileSystem = null,
        ISwarmBusReadModel? readModel = null,
        TimeProvider? timeProvider = null,
        Func<string?, SwarmBusStore>? storeFactory = null)
    {
        _processRunner = processRunner ?? SystemProcessRunner.Shared;
        _fileSystem = fileSystem ?? PhysicalWorkspaceFileSystem.Shared;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _readModel = readModel ?? new SqliteSwarmBusReadModel(_timeProvider);
        _storeFactory = storeFactory;
    }

    public async Task<DailyAuditReport> RunAsync(
        IReadOnlyList<string> workspacePaths,
        string? swarmBusDbPath = null,
        bool dryRun = false,
        int staleUnreadThresholdHours = DefaultStaleUnreadThresholdHours,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspacePaths);
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var effectiveThresholdHours = Math.Max(1, staleUnreadThresholdHours);
        var findings = new List<AuditFinding>();
        var recommendations = new List<string>();

        var (busSummary, projects) = await InspectSwarmBusAsync(
            swarmBusDbPath,
            dryRun,
            now,
            effectiveThresholdHours,
            findings,
            recommendations,
            cancellationToken).ConfigureAwait(false);

        var normalizedPaths = NormalizeDistinctWorkspacePaths(workspacePaths);
        var workspaceResults = new List<WorkspaceAuditResult>(normalizedPaths.Count);

        if (normalizedPaths.Count == 0)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "no_workspaces_configured",
                "scheduler",
                "No workspace paths were provided for daily audit."));
            AddUniqueRecommendation(
                recommendations,
                "Configure RoutineScheduler:WorkspacePaths or pass --workspace <path>.");
        }
        else
        {
            foreach (var wsPath in normalizedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await AuditWorkspaceAsync(
                    wsPath,
                    projects,
                    recommendations,
                    cancellationToken).ConfigureAwait(false);
                workspaceResults.Add(result);
                findings.AddRange(result.Findings);
            }
        }

        var overallStatus = ComputeOverallStatus(findings);
        return new DailyAuditReport(
            GeneratedAtUtc: now,
            OverallStatus: overallStatus,
            DryRun: dryRun,
            Workspaces: workspaceResults,
            SwarmBus: busSummary,
            Findings: findings,
            RecommendedActions: recommendations);
    }

    public Task<DailyAuditReport> RunAsync(
        IReadOnlyList<string> workspacePaths,
        string? swarmBusDbPath,
        bool dryRun,
        CancellationToken cancellationToken) =>
        RunAsync(workspacePaths, swarmBusDbPath, dryRun, DefaultStaleUnreadThresholdHours, cancellationToken);

    private static List<string> NormalizeDistinctWorkspacePaths(IReadOnlyList<string> workspacePaths)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var result = new List<string>(workspacePaths.Count);

        foreach (var raw in workspacePaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var trimmed = raw.Trim();
            var normalized = Path.IsPathFullyQualified(trimmed)
                ? Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static string ComputeOverallStatus(IReadOnlyList<AuditFinding> findings)
    {
        if (findings.Any(static f => f.Severity == AuditSeverity.Error))
        {
            return "error";
        }

        return findings.Any(static f => f.Severity == AuditSeverity.Warning)
            ? "warnings"
            : "healthy";
    }

    private static void AddUniqueRecommendation(List<string> recommendations, string action)
    {
        if (!recommendations.Contains(action, StringComparer.Ordinal))
        {
            recommendations.Add(action);
        }
    }
}
