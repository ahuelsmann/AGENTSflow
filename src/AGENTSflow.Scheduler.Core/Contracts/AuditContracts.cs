using System.Text.Json.Serialization;

namespace AGENTSflow.Scheduler.Core.Contracts;

/// <summary>
/// Severity level for an operational finding emitted by <c>DailyAuditRunner</c>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AuditSeverity>))]
public enum AuditSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// Single structured finding produced during a daily audit check.
/// </summary>
public sealed record AuditFinding(
    AuditSeverity Severity,
    string Code,
    string Scope,
    string Message);

/// <summary>
/// Grouped stale unread message summary for the SwarmBus Communication-Stau check.
/// </summary>
public sealed record StaleUnreadRecipientSummary(
    string WorkspaceId,
    string Recipient,
    int Count,
    DateTimeOffset OldestCreatedAtUtc,
    string? SampleTopic = null);

/// <summary>
/// Per-workspace audit results covering <c>CHANGELOG.md</c>, version parity, git hygiene, docs integrity, and audit cadence.
/// </summary>
public sealed record WorkspaceAuditResult(
    string WorkspaceId,
    string WorkspacePath,
    bool DirectoryExists,
    bool ChangelogExists,
    string? ChangelogVersion,
    string? PropsVersion,
    bool GitAvailable,
    bool IsDirty,
    int DirtyFileCount,
    int ExtraWorktreeCount,
    int PrunableWorktreeCount,
    int DirtyWorktreeCount,
    int? CommitsSinceLastAudit,
    bool AuditDue,
    string Status,
    IReadOnlyList<AuditFinding> Findings,
    bool ReadmeExists = true,
    bool DocsDirectoryExists = true,
    int BrokenDocLinkCount = 0,
    IReadOnlyList<string>? BrokenDocLinks = null,
    int? CommitsSinceLastDocUpdate = null,
    bool DocsStale = false);

/// <summary>
/// Aggregated SwarmBus diagnostics and Communication-Stau telemetry captured during a daily audit check.
/// </summary>
public sealed record SwarmBusAuditSummary(
    string DatabasePath,
    bool DatabaseExists,
    int UserVersion,
    int MigrationsTableVersion,
    int SupportedVersion,
    bool SchemaConsistent,
    int ActiveLockCount,
    int UnreadInboxCount,
    string SourceStatus,
    string? Notice = null,
    int StaleUnreadCount = 0,
    int StaleUnreadThresholdHours = 24,
    IReadOnlyList<StaleUnreadRecipientSummary>? StaleUnreadBreakdown = null);

/// <summary>
/// Complete structured report returned by <c>DailyAuditRunner</c>.
/// </summary>
public sealed record DailyAuditReport(
    DateTimeOffset GeneratedAtUtc,
    string OverallStatus,
    bool DryRun,
    IReadOnlyList<WorkspaceAuditResult> Workspaces,
    SwarmBusAuditSummary SwarmBus,
    IReadOnlyList<AuditFinding> Findings,
    IReadOnlyList<string> RecommendedActions)
{
    [JsonIgnore]
    public bool HasWarningsOrErrors =>
        Findings.Any(static f => f.Severity is AuditSeverity.Warning or AuditSeverity.Error);
}
