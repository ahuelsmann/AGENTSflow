using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class StuckHandoffEvaluatorTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Evaluate_UnderAndAtExactThreshold_ReturnsEmpty()
    {
        var messages = new[]
        {
            CreateMessage(id: 1, ageMinutes: 5, sender: "codex", recipient: "antigravity-gemini"),
            CreateMessage(id: 2, ageMinutes: 29, sender: "codex", recipient: "antigravity-gemini"),
            CreateMessage(id: 3, ageMinutes: 30, sender: "claude-opus", recipient: "antigravity-opus")
        };

        var alerts = StuckHandoffEvaluator.Evaluate(messages, NowUtc);

        Assert.Empty(alerts);
    }

    [Fact]
    public void Evaluate_OverThreshold_FlagsAlertWithExpectedMetadata()
    {
        var messages = new[]
        {
            CreateMessage(
                id: 101,
                ageMinutes: 42,
                sender: "codex",
                recipient: "antigravity-gemini",
                topic: "review-request",
                issueNumber: 106,
                workspaceId: "mobadev")
        };

        var alerts = StuckHandoffEvaluator.Evaluate(messages, NowUtc);

        var alert = Assert.Single(alerts);
        Assert.Equal(101, alert.MessageId);
        Assert.Equal("agentsflow", alert.WorkspaceId);
        Assert.Equal("codex", alert.Sender);
        Assert.Equal("antigravity-gemini", alert.Recipient);
        Assert.Equal("review-request", alert.Topic);
        Assert.Equal(106, alert.IssueNumber);
        Assert.Equal(42, alert.AgeMinutes);
        Assert.True(alert.RequiresManualWake);
        Assert.Equal("watchdog-stuck-101", alert.DeduplicationKey);
    }

    [Fact]
    public void Evaluate_IgnoresAlreadyAckedOrNonNullAckedAtMessages()
    {
        var messages = new[]
        {
            CreateMessage(id: 10, ageMinutes: 60, status: "acked", ackedAtUtc: NowUtc.AddMinutes(-10)),
            CreateMessage(id: 11, ageMinutes: 60, status: "acked", ackedAtUtc: null),
            CreateMessage(id: 12, ageMinutes: 60, status: "unread", ackedAtUtc: NowUtc.AddMinutes(-5)),
            CreateMessage(id: 13, ageMinutes: 45, status: "unread", ackedAtUtc: null, recipient: "codex")
        };

        var alerts = StuckHandoffEvaluator.Evaluate(messages, NowUtc);

        var alert = Assert.Single(alerts);
        Assert.Equal(13, alert.MessageId);
        Assert.False(alert.RequiresManualWake);
    }

    [Fact]
    public void Evaluate_IgnoresWatchdogSelfMessagesAndNonActionableBroadcasts()
    {
        var messages = new[]
        {
            CreateMessage(id: 20, ageMinutes: 90, sender: "agentsflow-watchdog", recipient: "antigravity-gemini"),
            CreateMessage(id: 21, ageMinutes: 90, sender: "AGENTSFLOW-WATCHDOG", recipient: "all"),
            CreateMessage(id: 22, ageMinutes: 90, sender: "codex", recipient: "watchdog"),
            CreateMessage(id: 23, ageMinutes: 90, sender: "codex", recipient: "system"),
            CreateMessage(id: 24, ageMinutes: 90, sender: "codex", recipient: "all", topic: "heartbeat"),
            CreateMessage(id: 25, ageMinutes: 90, sender: "codex", recipient: "all", topic: "fyi"),
            CreateMessage(id: 28, ageMinutes: 90, sender: "codex", recipient: "antigravity-gemini", topic: "fyi"),
            CreateMessage(id: 26, ageMinutes: 90, sender: "codex", recipient: "   ", topic: "handoff"),
            CreateMessage(id: 27, ageMinutes: 50, sender: "codex", recipient: "all", topic: "release-handoff")
        };

        var alerts = StuckHandoffEvaluator.Evaluate(messages, NowUtc);

        var alert = Assert.Single(alerts);
        Assert.Equal(27, alert.MessageId);
        Assert.True(alert.RequiresManualWake);
    }

    [Theory]
    [InlineData("antigravity-gemini", true)]
    [InlineData("ANTIGRAVITY-OPUS", true)]
    [InlineData("all", true)]
    [InlineData("codex", false)]
    [InlineData("claude-opus", false)]
    [InlineData("claude-opus-worker", false)]
    public void Evaluate_ClassifiesRequiresManualWakeByRecipient(string recipient, bool expectedManualWake)
    {
        var messages = new[]
        {
            CreateMessage(id: 30, ageMinutes: 35, recipient: recipient)
        };

        var alert = Assert.Single(StuckHandoffEvaluator.Evaluate(messages, NowUtc));
        Assert.Equal(expectedManualWake, alert.RequiresManualWake);
    }

    [Fact]
    public void Evaluate_DeduplicationKeyIsStableAndSuppressesAlreadyEscalatedAndDuplicates()
    {
        var msg = CreateMessage(id: 555, ageMinutes: 48, recipient: "antigravity-gemini");
        var firstPass = StuckHandoffEvaluator.Evaluate([msg, msg], NowUtc);

        var alert = Assert.Single(firstPass);
        Assert.Equal("watchdog-stuck-555", alert.DeduplicationKey);
        Assert.Equal(StuckHandoffEvaluator.BuildDeduplicationKey(555), alert.DeduplicationKey);

        var escalatedKeys = new HashSet<string>(StringComparer.Ordinal) { alert.DeduplicationKey };
        var secondPassAfterRestart = StuckHandoffEvaluator.Evaluate([msg], NowUtc.AddMinutes(15), alreadyEscalatedKeys: escalatedKeys);

        Assert.Empty(secondPassAfterRestart);

        var persistedWatchdogRows = new[]
        {
            msg,
            CreateMessage(
                id: 556,
                ageMinutes: 5,
                sender: StuckHandoffEvaluator.WatchdogSenderId,
                recipient: "all",
                topic: alert.DeduplicationKey)
        };
        var recoveredKeys = StuckHandoffEvaluator.ExtractEscalatedKeys(persistedWatchdogRows);
        Assert.Contains("watchdog-stuck-555", recoveredKeys);
        Assert.Empty(StuckHandoffEvaluator.Evaluate(persistedWatchdogRows, NowUtc.AddMinutes(15), alreadyEscalatedKeys: recoveredKeys));
    }

    [Fact]
    public void Evaluate_WhenWatchdogDisabled_ReturnsEmpty()
    {
        var messages = new[]
        {
            CreateMessage(id: 40, ageMinutes: 120, recipient: "antigravity-gemini")
        };

        var options = new RoutineSchedulerOptions
        {
            EnableStuckHandoffWatchdog = false,
            StuckHandoffThresholdMinutes = 5
        };

        Assert.Empty(StuckHandoffEvaluator.Evaluate(messages, NowUtc, options));
    }

    [Fact]
    public void Evaluate_HandlesCustomThresholdOrderingEdgeCasesAndEnvelopeOverload()
    {
        var options = new RoutineSchedulerOptions { StuckHandoffThresholdMinutes = 15 };
        var snapshots = new[]
        {
            CreateMessage(id: 1, ageMinutes: 15, recipient: "codex"),
            CreateMessage(id: 2, ageMinutes: 20, recipient: "codex"),
            CreateMessage(id: 3, ageMinutes: 45, recipient: "antigravity-gemini"),
            CreateMessage(id: 4, ageMinutes: -5, recipient: "antigravity-gemini"),
            new SwarmBusMessageSnapshot(
                Id: 5,
                CreatedAtUtc: DateTimeOffset.MinValue,
                Sender: "codex",
                Recipient: "antigravity-gemini",
                Topic: "handoff",
                Body: "corrupt timestamp",
                PrNumber: null,
                IssueNumber: null,
                Priority: "normal",
                ReplyToId: null,
                Status: "unread",
                AckedBy: null,
                WorkspaceId: null)
        };

        var snapshotAlerts = StuckHandoffEvaluator.Evaluate(snapshots, NowUtc, options);
        Assert.Equal([3L, 2L], snapshotAlerts.Select(static a => a.MessageId));

        var envelopes = new[]
        {
            new SwarmMessageEnvelope(
                Id: 2,
                CreatedAtUtc: NowUtc.AddMinutes(-20),
                Sender: "antigravity-gemini",
                Recipient: "codex",
                Topic: "handoff",
                Body: "Ready",
                IssueNumber: 99,
                Status: "unread",
                WorkspaceId: "agentsflow"),
            new SwarmMessageEnvelope(
                Id: 3,
                CreatedAtUtc: NowUtc.AddMinutes(-45),
                Sender: "codex",
                Recipient: "antigravity-gemini",
                Topic: "review-pass",
                Body: "Done",
                IssueNumber: 106,
                Status: "unread",
                WorkspaceId: "agentsflow")
        };

        var envelopeAlerts = StuckHandoffEvaluator.Evaluate(envelopes, NowUtc, options);
        Assert.Equal([3L, 2L], envelopeAlerts.Select(static a => a.MessageId));
        Assert.Empty(StuckHandoffEvaluator.Evaluate((IReadOnlyList<SwarmBusMessageSnapshot>?)null, NowUtc, options));
        Assert.Empty(StuckHandoffEvaluator.Evaluate((IReadOnlyList<SwarmMessageEnvelope>?)null, NowUtc, options));
    }

    private static SwarmBusMessageSnapshot CreateMessage(
        long id,
        int ageMinutes,
        string sender = "codex",
        string recipient = "antigravity-gemini",
        string topic = "handoff",
        int? issueNumber = null,
        string status = "unread",
        DateTimeOffset? ackedAtUtc = null,
        string? workspaceId = "agentsflow") =>
        new(
            Id: id,
            CreatedAtUtc: NowUtc.AddMinutes(-ageMinutes),
            Sender: sender,
            Recipient: recipient,
            Topic: topic,
            Body: "Body",
            PrNumber: null,
            IssueNumber: issueNumber,
            Priority: "normal",
            ReplyToId: null,
            Status: status,
            AckedBy: null,
            WorkspaceId: workspaceId,
            AckedAtUtc: ackedAtUtc);
}
