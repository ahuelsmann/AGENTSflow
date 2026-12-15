using AGENTSflow.Scheduler.Core.KanbanSync;

namespace AGENTSflow.Scheduler.Core.Contracts;

/// <summary>
/// Structured summary returned by <c>SwarmBusMaintenanceRunner</c> after running or simulating byte-budgeted retention.
/// </summary>
public sealed record MaintenanceRunReport(
    DateTimeOffset ExecutedAtUtc,
    bool DryRun,
    string DatabasePath,
    bool DatabaseExists,
    int PrunedMessages,
    int PrunedTurns,
    int PrunedEvents,
    long RemainingMessageBytes,
    long RemainingFlowDeckBytes,
    long MessagesMaxBytes,
    long FlowDeckHistoryMaxBytes,
    bool IncrementalVacuumRan,
    string VacuumStatus,
    int SchemaVersion,
    bool SchemaConsistent,
    bool Ok,
    string? Error = null,
    int StaleMessagesCandidateCount = 0,
    int StaleMessagesAcked = 0,
    int? AckStaleHours = null);

/// <summary>
/// Combined outcome of a scheduled routine execution cycle (audit, maintenance, and/or Kanban sync).
/// </summary>
public sealed record RoutineCycleReport(
    DateTimeOffset ExecutedAtUtc,
    bool DryRun,
    DailyAuditReport? AuditReport,
    MaintenanceRunReport? MaintenanceReport,
    IReadOnlyList<string> NonFatalErrors,
    KanbanSyncRunReport? KanbanSyncReport = null);
