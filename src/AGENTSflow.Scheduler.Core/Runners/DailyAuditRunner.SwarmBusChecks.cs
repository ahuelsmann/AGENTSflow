using System.Globalization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.Runners;

public sealed partial class DailyAuditRunner
{
    private async Task<(SwarmBusAuditSummary Summary, IReadOnlyList<SwarmBusProjectSnapshot> Projects)> InspectSwarmBusAsync(
        string? swarmBusDbPath,
        bool dryRun,
        DateTimeOffset now,
        int staleUnreadThresholdHours,
        List<AuditFinding> findings,
        List<string> recommendations,
        CancellationToken cancellationToken)
    {
        var resolvedPath = string.IsNullOrWhiteSpace(swarmBusDbPath)
            ? SwarmBusStore.ResolveDefaultDbPath()
            : Path.GetFullPath(swarmBusDbPath);

        var dbExists = File.Exists(resolvedPath);
        if (!dbExists && _storeFactory is null)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Info,
                "swarmbus_db_missing",
                "swarmbus",
                $"SwarmBus database does not exist yet at '{resolvedPath}'."));

            return (
                new SwarmBusAuditSummary(
                    DatabasePath: resolvedPath,
                    DatabaseExists: false,
                    UserVersion: 0,
                    MigrationsTableVersion: 0,
                    SupportedVersion: SwarmBusConstants.CurrentSchemaVersion,
                    SchemaConsistent: true,
                    ActiveLockCount: 0,
                    UnreadInboxCount: 0,
                    SourceStatus: "uninitialized",
                    Notice: "Database file not found.",
                    StaleUnreadCount: 0,
                    StaleUnreadThresholdHours: staleUnreadThresholdHours,
                    StaleUnreadBreakdown: []),
                []);
        }

        try
        {
            var effectivePath = resolvedPath;
            SwarmSchemaDiagnostics diagnostics;

            if (!dryRun && _storeFactory is not null)
            {
                var store = _storeFactory(resolvedPath);
                effectivePath = store.DatabasePath;
                diagnostics = await store.GetSchemaDiagnosticsAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (_storeFactory is not null)
                {
                    effectivePath = _storeFactory(resolvedPath).DatabasePath;
                }

                diagnostics = SwarmBusReadOnlyInspector.ReadSchemaDiagnostics(effectivePath);
            }

            var snapshot = await _readModel.ReadSnapshotAsync(effectivePath, cancellationToken).ConfigureAwait(false);
            var (staleCount, staleBreakdown) = SwarmBusReadOnlyInspector.ReadStaleUnreadBacklog(
                effectivePath,
                now,
                staleUnreadThresholdHours);

            EvaluateSwarmBusDiagnostics(
                diagnostics,
                snapshot,
                staleCount,
                staleUnreadThresholdHours,
                staleBreakdown,
                findings,
                recommendations);

            return (
                new SwarmBusAuditSummary(
                    DatabasePath: effectivePath,
                    DatabaseExists: File.Exists(effectivePath),
                    UserVersion: diagnostics.UserVersion,
                    MigrationsTableVersion: diagnostics.MigrationsTableVersion,
                    SupportedVersion: diagnostics.SupportedVersion,
                    SchemaConsistent: diagnostics.IsConsistent,
                    ActiveLockCount: snapshot.ActiveLockCount,
                    UnreadInboxCount: snapshot.UnreadCount,
                    SourceStatus: snapshot.Source.Status,
                    Notice: snapshot.Source.Notice,
                    StaleUnreadCount: staleCount,
                    StaleUnreadThresholdHours: staleUnreadThresholdHours,
                    StaleUnreadBreakdown: staleBreakdown),
                snapshot.Projects);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Error,
                "swarmbus_diagnostics_failed",
                "swarmbus",
                $"Failed to inspect SwarmBus diagnostics: {ex.Message}"));
            AddUniqueRecommendation(
                recommendations,
                $"Inspect SwarmBus SQLite integrity at '{resolvedPath}'.");

            return (
                new SwarmBusAuditSummary(
                    DatabasePath: resolvedPath,
                    DatabaseExists: dbExists,
                    UserVersion: 0,
                    MigrationsTableVersion: 0,
                    SupportedVersion: SwarmBusConstants.CurrentSchemaVersion,
                    SchemaConsistent: false,
                    ActiveLockCount: 0,
                    UnreadInboxCount: 0,
                    SourceStatus: "error",
                    Notice: ex.Message,
                    StaleUnreadCount: 0,
                    StaleUnreadThresholdHours: staleUnreadThresholdHours,
                    StaleUnreadBreakdown: []),
                []);
        }
    }

    private static void EvaluateSwarmBusDiagnostics(
        SwarmSchemaDiagnostics diagnostics,
        SwarmBusReadSnapshot snapshot,
        int staleUnreadCount,
        int staleUnreadThresholdHours,
        IReadOnlyList<StaleUnreadRecipientSummary> staleBreakdown,
        List<AuditFinding> findings,
        List<string> recommendations)
    {
        if (!diagnostics.IsConsistent || diagnostics.UserVersion > diagnostics.SupportedVersion)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Error,
                "swarmbus_schema_inconsistent",
                "swarmbus",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SwarmBus schema mismatch: PRAGMA user_version={diagnostics.UserVersion}, schema_migrations={diagnostics.MigrationsTableVersion}, supported={diagnostics.SupportedVersion}.")));
            AddUniqueRecommendation(
                recommendations,
                "Run SwarmBus diagnostics/migration check before continuing writes.");
        }
        else if (diagnostics.UserVersion < diagnostics.SupportedVersion)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "swarmbus_schema_outdated",
                "swarmbus",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SwarmBus schema v{diagnostics.UserVersion} is behind supported v{diagnostics.SupportedVersion}.")));
            AddUniqueRecommendation(
                recommendations,
                "Run SwarmBus maintenance or open SwarmBusStore to apply forward schema migrations.");
        }

        if (snapshot.ActiveLockCount > 0)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "swarmbus_active_locks",
                "swarmbus",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SwarmBus reports {snapshot.ActiveLockCount} active path lock(s).")));
            AddUniqueRecommendation(
                recommendations,
                "Verify active SwarmBus locks belong to live work and release orphaned locks via bus_finish_work.");
        }

        if (snapshot.UnreadCount > 0)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "swarmbus_unread_inbox",
                "swarmbus",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SwarmBus has {snapshot.UnreadCount} unread inbox message(s).")));
            AddUniqueRecommendation(
                recommendations,
                "Review and acknowledge unread SwarmBus handoff messages.");
        }

        if (staleUnreadCount > 0)
        {
            var topTargets = string.Join(
                ", ",
                staleBreakdown.Take(3).Select(static g => $"{g.WorkspaceId}/{g.Recipient}:{g.Count}"));

            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "swarmbus_communication_stau",
                "swarmbus",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Communication-Stau: {staleUnreadCount} unread message(s) older than {staleUnreadThresholdHours}h ({topTargets}).")));
            AddUniqueRecommendation(
                recommendations,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Acknowledge stale SwarmBus backlog via 'agentsflow maintenance --ack-stale-hours {staleUnreadThresholdHours}' or 'bus_ack'."));
        }
    }
}
