using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.Scheduler.Core.Runners;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private KanbanSyncStatusInfo? ReadKanbanSyncStatus(ResolvedDashboardPaths paths)
    {
        string? dbPath;
        try
        {
            var configuredSchedulerDb = _schedulerOptionsMonitor?.CurrentValue.SwarmBusDbPath;
            dbPath = !string.IsNullOrWhiteSpace(configuredSchedulerDb)
                ? Path.GetFullPath(configuredSchedulerDb)
                : paths.SwarmBusDbPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            return null;
        }

        var parentDir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
        if (string.IsNullOrWhiteSpace(parentDir) ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(dbPath, parentDir, maxBytes: 256L * 1024 * 1024))
        {
            return null;
        }

        var rawJson = SwarmBusReadOnlyInspector.TryReadMetaValue(dbPath, KanbanSyncConstants.MetaKeyLastKanbanSync);
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        try
        {
            var summary = JsonSerializer.Deserialize<KanbanSyncLastSummary>(rawJson, SchedulerReportFormatter.CompactJsonOptions);
            if (summary is null)
            {
                return null;
            }

            return new KanbanSyncStatusInfo(
                LastSyncAtUtc: summary.LastSyncAtUtc,
                Ok: summary.Ok,
                DryRun: summary.DryRun,
                UpdatedCount: summary.UpdatedCount,
                AddedCount: summary.AddedCount,
                WarningCount: summary.WarningCount,
                Warnings: (summary.Warnings ?? [])
                    .Where(static w => w is not null)
                    .Select(static w => new KanbanSyncWarningInfo(
                        w.WorkspaceId,
                        w.GitHubRepository,
                        w.Code,
                        w.Message,
                        w.InProgressCount,
                        w.WipThreshold))
                    .ToList(),
                Workspaces: (summary.Workspaces ?? [])
                    .Where(static ws => ws is not null)
                    .Select(static ws => new KanbanWorkspaceSyncStatusInfo(
                        ws.WorkspaceId,
                        ws.DisplayName,
                        ws.GitHubRepository,
                        ws.Ok,
                        ws.UpdatedCount,
                        ws.InProgressCount,
                        ws.Error))
                    .ToList());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
