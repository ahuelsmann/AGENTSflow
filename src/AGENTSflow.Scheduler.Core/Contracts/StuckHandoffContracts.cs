namespace AGENTSflow.Scheduler.Core.Contracts;

/// <summary>
/// Deterministic, zero-token alert describing an unread, unacknowledged SwarmBus handoff message
/// that has exceeded <c>StuckHandoffThresholdMinutes</c>.
/// </summary>
public sealed record StuckHandoffAlert(
    long MessageId,
    string WorkspaceId,
    string Sender,
    string Recipient,
    string Topic,
    int? IssueNumber,
    int AgeMinutes,
    bool RequiresManualWake,
    string DeduplicationKey);
