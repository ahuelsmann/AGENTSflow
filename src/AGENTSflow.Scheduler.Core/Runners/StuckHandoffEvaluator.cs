using System.Globalization;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;

namespace AGENTSflow.Scheduler.Core.Runners;

/// <summary>
/// Pure, deterministic stuck-handoff watchdog evaluator (0 AI tokens, 0 DB/network I/O, <c>wake: false</c>).
/// Flags unread, unacknowledged SwarmBus handoff messages older than
/// <see cref="RoutineSchedulerOptions.StuckHandoffThresholdMinutes"/> and emits stable
/// <c>watchdog-stuck-{messageId}</c> deduplication keys for at-most-once escalation across restarts.
/// </summary>
public static class StuckHandoffEvaluator
{
    public const string WatchdogSenderId = "agentsflow-watchdog";
    public const string DeduplicationKeyPrefix = "watchdog-stuck-";

    private static readonly HashSet<string> ManualWakeRecipients = new(StringComparer.OrdinalIgnoreCase)
    {
        "antigravity-gemini",
        "antigravity-opus",
        "antigravity",
        "nova",
        "all"
    };

    private static readonly HashSet<string> NonActionableSinkRecipients = new(StringComparer.OrdinalIgnoreCase)
    {
        "watchdog",
        "system",
        WatchdogSenderId
    };

    private static readonly HashSet<string> NonActionableBroadcastTopics = new(StringComparer.OrdinalIgnoreCase)
    {
        "heartbeat",
        "keepalive",
        "ping",
        "fyi",
        "routine-summary"
    };

    /// <summary>
    /// Builds the deterministic deduplication key <c>watchdog-stuck-{messageId}</c>.
    /// </summary>
    public static string BuildDeduplicationKey(long messageId) =>
        string.Create(CultureInfo.InvariantCulture, $"{DeduplicationKeyPrefix}{messageId}");

    /// <summary>
    /// Returns <c>true</c> when <paramref name="recipient"/> requires a manual human/UI wake
    /// (Antigravity recipients or <c>all</c> broadcasts).
    /// </summary>
    public static bool IsManualWakeRecipient(string? recipient) =>
        !string.IsNullOrWhiteSpace(recipient) &&
        ManualWakeRecipients.Contains(recipient.Trim());

    /// <summary>
    /// Evaluates read-model message snapshots against the configured stuck-handoff threshold.
    /// </summary>
    public static IReadOnlyList<StuckHandoffAlert> Evaluate(
        IReadOnlyList<SwarmBusMessageSnapshot>? messages,
        DateTimeOffset nowUtc,
        RoutineSchedulerOptions? options = null,
        IReadOnlySet<string>? alreadyEscalatedKeys = null)
    {
        if (messages is null || messages.Count == 0)
        {
            return [];
        }

        return EvaluateCore(
            messages.Select(static m => new CandidateMessage(
                m.Id,
                m.CreatedAtUtc,
                m.Sender,
                m.Recipient,
                m.Topic,
                m.IssueNumber,
                m.Status,
                m.AckedAtUtc,
                m.WorkspaceId)),
            nowUtc,
            options,
            alreadyEscalatedKeys);
    }

    /// <summary>
    /// Evaluates SwarmBus inbox/store message envelopes against the configured stuck-handoff threshold.
    /// </summary>
    public static IReadOnlyList<StuckHandoffAlert> Evaluate(
        IReadOnlyList<SwarmMessageEnvelope>? messages,
        DateTimeOffset nowUtc,
        RoutineSchedulerOptions? options = null,
        IReadOnlySet<string>? alreadyEscalatedKeys = null)
    {
        if (messages is null || messages.Count == 0)
        {
            return [];
        }

        return EvaluateCore(
            messages.Select(static m => new CandidateMessage(
                m.Id,
                m.CreatedAtUtc,
                m.Sender,
                m.Recipient,
                m.Topic,
                m.IssueNumber,
                m.Status,
                m.AckedAtUtc,
                m.WorkspaceId)),
            nowUtc,
            options,
            alreadyEscalatedKeys);
    }

    /// <summary>
    /// Extracts deterministic <c>watchdog-stuck-{messageId}</c> deduplication keys from persisted
    /// <c>agentsflow-watchdog</c> messages (by <c>Topic</c> or <c>ReplyToId</c>) so escalations remain at-most-once across restarts.
    /// </summary>
    public static IReadOnlySet<string> ExtractEscalatedKeys(IReadOnlyList<SwarmBusMessageSnapshot>? messages) =>
        ExtractEscalatedKeysCore(messages?.Select(static m => (m.Sender, m.Topic, m.ReplyToId)));

    /// <summary>
    /// Extracts deterministic <c>watchdog-stuck-{messageId}</c> deduplication keys from persisted
    /// <c>agentsflow-watchdog</c> message envelopes.
    /// </summary>
    public static IReadOnlySet<string> ExtractEscalatedKeys(IReadOnlyList<SwarmMessageEnvelope>? messages) =>
        ExtractEscalatedKeysCore(messages?.Select(static m => (m.Sender, m.Topic, m.ReplyToId)));

    private static HashSet<string> ExtractEscalatedKeysCore(
        IEnumerable<(string Sender, string Topic, long? ReplyToId)>? messages)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (messages is null)
        {
            return keys;
        }

        foreach (var (sender, topic, replyToId) in messages)
        {
            if (!string.Equals(sender?.Trim(), WatchdogSenderId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (replyToId is > 0)
            {
                keys.Add(BuildDeduplicationKey(replyToId.Value));
            }

            var trimmedTopic = topic?.Trim() ?? string.Empty;
            if (trimmedTopic.StartsWith(DeduplicationKeyPrefix, StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(
                    trimmedTopic.AsSpan(DeduplicationKeyPrefix.Length),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedId) &&
                parsedId > 0)
            {
                keys.Add(BuildDeduplicationKey(parsedId));
            }
        }

        return keys;
    }

    private static IReadOnlyList<StuckHandoffAlert> EvaluateCore(
        IEnumerable<CandidateMessage> messages,
        DateTimeOffset nowUtc,
        RoutineSchedulerOptions? options,
        IReadOnlySet<string>? alreadyEscalatedKeys)
    {
        var effectiveOptions = options ?? new RoutineSchedulerOptions();
        if (!effectiveOptions.EnableStuckHandoffWatchdog)
        {
            return [];
        }

        var threshold = TimeSpan.FromMinutes(Math.Max(1, effectiveOptions.StuckHandoffThresholdMinutes));
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var alerts = new List<StuckHandoffAlert>();

        foreach (var msg in messages)
        {
            if (msg.Id <= 0 ||
                !IsUnreadAndUnacked(msg.Status, msg.AckedAtUtc) ||
                ShouldIgnoreMessage(msg.Sender, msg.Recipient, msg.Topic) ||
                msg.CreatedAtUtc == default ||
                msg.CreatedAtUtc == DateTimeOffset.MinValue)
            {
                continue;
            }

            var age = nowUtc - msg.CreatedAtUtc;
            if (age <= threshold)
            {
                continue;
            }

            var dedupKey = BuildDeduplicationKey(msg.Id);
            if ((alreadyEscalatedKeys is not null && alreadyEscalatedKeys.Contains(dedupKey)) ||
                !seenKeys.Add(dedupKey))
            {
                continue;
            }

            var recipient = msg.Recipient.Trim();
            var sender = string.IsNullOrWhiteSpace(msg.Sender) ? "unknown" : msg.Sender.Trim();
            var topic = string.IsNullOrWhiteSpace(msg.Topic) ? "handoff" : msg.Topic.Trim();
            var workspaceId = NormalizeWorkspaceId(msg.WorkspaceId);
            var ageMinutes = (int)Math.Floor(age.TotalMinutes);

            alerts.Add(new StuckHandoffAlert(
                MessageId: msg.Id,
                WorkspaceId: workspaceId,
                Sender: sender,
                Recipient: recipient,
                Topic: topic,
                IssueNumber: msg.IssueNumber,
                AgeMinutes: ageMinutes,
                RequiresManualWake: IsManualWakeRecipient(recipient),
                DeduplicationKey: dedupKey));
        }

        return alerts
            .OrderByDescending(static a => a.AgeMinutes)
            .ThenBy(static a => a.MessageId)
            .ToList();
    }

    private static bool IsUnreadAndUnacked(string? status, DateTimeOffset? ackedAtUtc) =>
        ackedAtUtc is null &&
        string.Equals(status?.Trim(), "unread", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldIgnoreMessage(string? sender, string? recipient, string? topic)
    {
        var trimmedSender = sender?.Trim();
        if (string.Equals(trimmedSender, WatchdogSenderId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var trimmedRecipient = recipient?.Trim();
        if (string.IsNullOrWhiteSpace(trimmedRecipient) ||
            NonActionableSinkRecipients.Contains(trimmedRecipient))
        {
            return true;
        }

        var trimmedTopic = topic?.Trim() ?? string.Empty;
        if (trimmedTopic.StartsWith(DeduplicationKeyPrefix, StringComparison.OrdinalIgnoreCase) ||
            NonActionableBroadcastTopics.Contains(trimmedTopic))
        {
            return true;
        }

        return false;
    }

    private static string NormalizeWorkspaceId(string? rawWorkspaceId)
    {
        var normalized = WorkspaceIdAliases.Normalize(rawWorkspaceId);
        return string.IsNullOrWhiteSpace(normalized)
            ? SwarmBusConstants.DefaultWorkspaceId
            : normalized;
    }

    private readonly record struct CandidateMessage(
        long Id,
        DateTimeOffset CreatedAtUtc,
        string Sender,
        string Recipient,
        string Topic,
        int? IssueNumber,
        string Status,
        DateTimeOffset? AckedAtUtc,
        string? WorkspaceId);
}
