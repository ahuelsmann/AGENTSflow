using AGENTSflow.Scheduler.Core.KanbanSync;

namespace AGENTSflow.Scheduler.Core.Options;

/// <summary>
/// Shared configuration options governing routine daily audit, SwarmBus maintenance, and Kanban board sync execution.
/// </summary>
public sealed class RoutineSchedulerOptions
{
    public const string SectionName = "RoutineScheduler";
    public const int DefaultDailyAuditIntervalMinutes = 1440;
    public const int DefaultMaintenanceIntervalMinutes = 360;
    public const int DefaultKanbanSyncIntervalMinutes = 15;
    public const int DefaultStaleUnreadThresholdHours = 24;
    public const int DefaultStuckHandoffThresholdMinutes = 30;

    /// <summary>
    /// Enables or disables background execution in hosted services.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Enables or disables automated GitHub ProjectV2 Kanban synchronization (#92).
    /// </summary>
    public bool KanbanSyncEnabled { get; set; } = true;

    /// <summary>
    /// Interval in minutes between automated Kanban board reconciliation passes.
    /// </summary>
    public int KanbanSyncIntervalMinutes { get; set; } = DefaultKanbanSyncIntervalMinutes;

    /// <summary>
    /// Optional explicit workspace definitions for Kanban synchronization; falls back to <c>swarm.config.json</c>.
    /// </summary>
    public KanbanWorkspaceConfig[] KanbanWorkspaces { get; set; } = [];

    /// <summary>
    /// Interval in minutes between automated daily audit passes.
    /// </summary>
    public int DailyAuditIntervalMinutes { get; set; } = DefaultDailyAuditIntervalMinutes;

    /// <summary>
    /// Interval in minutes between automated SwarmBus retention pruning passes.
    /// </summary>
    public int MaintenanceIntervalMinutes { get; set; } = DefaultMaintenanceIntervalMinutes;

    /// <summary>
    /// When true, runs an initial maintenance and audit pass immediately after startup.
    /// </summary>
    public bool RunOnStartup { get; set; }

    /// <summary>
    /// When true, prevents mutating SwarmBus operations (pruning or state persistence).
    /// </summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Configured local workspace repository directories to inspect during daily audits.
    /// </summary>
    public string[] WorkspacePaths { get; set; } = [];

    /// <summary>
    /// Optional explicit path to the SwarmBus SQLite database (<c>swarm-bus-v2.db</c>).
    /// </summary>
    public string? SwarmBusDbPath { get; set; }

    /// <summary>
    /// Age threshold in hours above which unread SwarmBus messages are flagged as communication backlog.
    /// </summary>
    public int StaleUnreadThresholdHours { get; set; } = DefaultStaleUnreadThresholdHours;

    /// <summary>
    /// Optional age threshold in hours for acknowledging stale unread SwarmBus messages during maintenance.
    /// </summary>
    public int? AckStaleAfterHours { get; set; }

    /// <summary>
    /// When true, allows <see cref="AckStaleAfterHours"/> to also acknowledge high/urgent priority messages.
    /// </summary>
    public bool IncludeHighPriorityInStaleAck { get; set; }

    /// <summary>
    /// Enables or disables the deterministic stuck-handoff watchdog evaluator (0 AI tokens, read-only).
    /// </summary>
    public bool EnableStuckHandoffWatchdog { get; set; } = true;

    /// <summary>
    /// Age threshold in minutes above which unread, unacked SwarmBus messages are flagged as stuck handoffs.
    /// </summary>
    public int StuckHandoffThresholdMinutes { get; set; } = DefaultStuckHandoffThresholdMinutes;

    /// <summary>
    /// When true (default) and <see cref="DryRun"/> is false, records compact routine summaries in SwarmBus metadata.
    /// </summary>
    public bool RecordSummaryToSwarmBus { get; set; } = true;
}
