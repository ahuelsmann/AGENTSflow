using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Scheduler.Core.Formatting;

/// <summary>
/// Deterministic JSON and console-table formatters for scheduler and SwarmBus reports.
/// </summary>
public static class SchedulerReportFormatter
{
    public static JsonSerializerOptions IndentedJsonOptions { get; } = CreateJsonOptions(indented: true);

    public static JsonSerializerOptions CompactJsonOptions { get; } = CreateJsonOptions(indented: false);

    public static string ToJson<T>(T value, bool indented = true) =>
        JsonSerializer.Serialize(value, indented ? IndentedJsonOptions : CompactJsonOptions);

    public static string FormatDailyAuditTable(DailyAuditReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"AGENTSflow Daily Audit ({report.GeneratedAtUtc:yyyy-MM-ddTHH:mm:ssZ}) | Status: {report.OverallStatus.ToUpperInvariant()} | DryRun: {report.DryRun}"));
        sb.AppendLine(new string('-', 108));
        sb.AppendLine("WORKSPACE             STATUS     CHANGELOG   DIRTY  WT(EXTRA/PRUNE)  DOCS(BRK/STALE)  AUDIT_DUE  COMMITS");

        foreach (var ws in report.Workspaces)
        {
            var id = Truncate(ws.WorkspaceId, 20).PadRight(20);
            var status = ws.Status.PadRight(9);
            var ver = Truncate(ws.ChangelogVersion ?? (ws.ChangelogExists ? "no-hdr" : "missing"), 10).PadRight(10);
            var dirty = (ws.IsDirty ? ws.DirtyFileCount.ToString(CultureInfo.InvariantCulture) : "0").PadRight(5);
            var wt = $"{ws.ExtraWorktreeCount}/{ws.PrunableWorktreeCount}".PadRight(15);
            var docs = $"{ws.BrokenDocLinkCount}/{(ws.DocsStale ? "YES" : "no")}".PadRight(15);
            var due = (ws.AuditDue ? "YES" : "no").PadRight(9);
            var commits = ws.CommitsSinceLastAudit?.ToString(CultureInfo.InvariantCulture) ?? "-";

            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{id}  {status}  {ver}  {dirty}  {wt}  {docs}  {due}  {commits}"));
        }

        sb.AppendLine(new string('-', 108));
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"SwarmBus: exists={report.SwarmBus.DatabaseExists}, schema=v{report.SwarmBus.UserVersion}/{report.SwarmBus.SupportedVersion} (consistent={report.SwarmBus.SchemaConsistent}), locks={report.SwarmBus.ActiveLockCount}, unread={report.SwarmBus.UnreadInboxCount}, staleUnread(>{report.SwarmBus.StaleUnreadThresholdHours}h)={report.SwarmBus.StaleUnreadCount}"));

        if (report.SwarmBus.StaleUnreadBreakdown is { Count: > 0 } staleGroups)
        {
            sb.AppendLine("SwarmBus Communication-Stau Breakdown:");
            foreach (var group in staleGroups)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  - [{group.WorkspaceId}] -> {group.Recipient}: {group.Count} msg(s), oldest {group.OldestCreatedAtUtc:yyyy-MM-ddTHH:mm:ssZ}"));
            }
        }

        if (report.Findings.Count > 0)
        {
            sb.AppendLine("Findings:");
            foreach (var f in report.Findings)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  [{f.Severity}] ({f.Scope}) {f.Code}: {f.Message}"));
            }
        }

        if (report.RecommendedActions.Count > 0)
        {
            sb.AppendLine("Recommended Actions:");
            foreach (var action in report.RecommendedActions)
            {
                sb.AppendLine($"  - {action}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatMaintenanceTable(MaintenanceRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"AGENTSflow SwarmBus Maintenance ({report.ExecutedAtUtc:yyyy-MM-ddTHH:mm:ssZ}) | Ok: {report.Ok} | DryRun: {report.DryRun}"));
        sb.AppendLine($"  DB            : {report.DatabasePath} (exists={report.DatabaseExists})");
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Schema        : v{report.SchemaVersion} (consistent={report.SchemaConsistent})"));
        if (report.AckStaleHours.HasValue)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  Stale Unread  : candidates={report.StaleMessagesCandidateCount}, acked={report.StaleMessagesAcked} (>{report.AckStaleHours.Value}h)"));
        }

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Pruned        : messages={report.PrunedMessages}, turns={report.PrunedTurns}, events={report.PrunedEvents}"));
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Remaining     : messages={report.RemainingMessageBytes} B / {report.MessagesMaxBytes} B | flowdeck={report.RemainingFlowDeckBytes} B / {report.FlowDeckHistoryMaxBytes} B"));
        sb.AppendLine($"  Vacuum        : ran={report.IncrementalVacuumRan}, status={report.VacuumStatus}");
        if (!string.IsNullOrWhiteSpace(report.Error))
        {
            sb.AppendLine($"  Error         : {report.Error}");
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatSwarmBusStatusTable(
        string databasePath,
        bool databaseExists,
        SwarmSchemaDiagnostics? diagnostics,
        SwarmBusStatusSnapshot? snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"AGENTSflow SwarmBus Status | DB: {databasePath} (exists={databaseExists})");
        if (diagnostics is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  Schema        : user_version={diagnostics.UserVersion}, migrations={diagnostics.MigrationsTableVersion}, supported={diagnostics.SupportedVersion}, consistent={diagnostics.IsConsistent}"));
        }

        if (snapshot is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  Workspace     : {snapshot.WorkspaceId} | Unread: {snapshot.TotalUnread} | Active Locks: {snapshot.ActiveLocks.Count} | Queued Ideas: {snapshot.QueuedIdeaCount}"));
            if (snapshot.ActiveLocks.Count > 0)
            {
                sb.AppendLine("  Locks:");
                foreach (var l in snapshot.ActiveLocks)
                {
                    sb.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"    - [{l.WorkspaceId}] {l.Agent}: {l.PathPattern} (expires {l.ExpiresAtUtc:yyyy-MM-ddTHH:mm:ssZ})"));
                }
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatKanbanSyncTable(KanbanSyncRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"AGENTSflow Kanban Sync ({report.ExecutedAtUtc:yyyy-MM-ddTHH:mm:ssZ}) | Ok: {report.Ok} | DryRun: {report.DryRun} | Updated: {report.TotalUpdatedCount} | Added: {report.TotalAddedCount} | Warnings: {report.WarningCount}"));
        sb.AppendLine(new string('-', 96));

        foreach (var ws in report.Workspaces)
        {
            var status = ws.Ok ? "OK" : "ERR";
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  [{status}] {ws.DisplayName} (#{ws.GitHubProjectNumber}, {ws.GitHubRepository}): evaluated={ws.EvaluatedIssues}, updated={ws.UpdatedCount}, added={ws.AddedToBoardCount}, inProgress={ws.InProgressCount}, protected={ws.SkippedMaintainerOverrideCount}"));
            foreach (var ch in ws.AppliedChanges)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"    - #{ch.IssueNumber}: {ch.PreviousStatus ?? "(none)"} -> {ch.TargetStatus ?? "(unchanged)"} ({ch.Reason})"));
            }

            if (!string.IsNullOrWhiteSpace(ws.Error))
            {
                sb.AppendLine($"    ! Error: {ws.Error}");
            }
        }

        if (report.Warnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (var w in report.Warnings)
            {
                sb.AppendLine($"  - [{w.WorkspaceId}] {w.Code}: {w.Message}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static JsonSerializerOptions CreateJsonOptions(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
