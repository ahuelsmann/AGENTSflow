using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class AntigravitySubagentLineageTests
{
    [Fact]
    public async Task OnlyFreshNotFullyIdleUnkilledSubagents_AreCountedAndMarkIdleParentBusy()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var parentOldIso = now.AddMinutes(-20).ToString("O");
        var subRecentIso = now.AddMinutes(-2).ToString("O");
        var subStaleIso = now.AddHours(-13).ToString("O");

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{parentOldIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-bg-cmd', '', 'CASCADE_RUN_STATUS_IDLE', '{subRecentIso}', '', 1, 0, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-zero-ts', 'Investigating test failure', 'CASCADE_RUN_STATUS_IDLE', '0001-01-01 00:00:00+00:00', '', 1, 0, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-stale-crash', '', 'CASCADE_RUN_STATUS_IDLE', '{subStaleIso}', '', 1, 0, 'argon-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-bg-cmd", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-zero-ts", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-stale-crash", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("unavailable", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);
    }

    [Fact]
    public async Task KilledAndForeignOrOrphanDescendants_AreExcludedFromSubAgentCounts()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 0, 1, '');
            INSERT INTO conversation_summaries VALUES ('sub-killed-idle', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 1, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-killed-running', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 1, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('foreign-root', 'NEXTi Project Chat', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-child', 'Auto Subtask', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-root');
            INSERT INTO conversation_summaries VALUES ('foreign-grandchild', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'foreign-child');
            INSERT INTO conversation_summaries VALUES ('foreign-cli-root', 'Other Repo', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', 'CORTEX_TRAJECTORY_SOURCE_CLI', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-cli-untitled', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', 'CORTEX_TRAJECTORY_SOURCE_CLI', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-cli-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-cli-root');
            INSERT INTO conversation_summaries VALUES ('orphan-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'deleted-parent');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        foreach (var id in new[] { "sub-killed-idle", "sub-killed-running", "foreign-child", "foreign-grandchild", "foreign-cli-untitled", "foreign-cli-child", "orphan-grandchild" })
        {
            await WriteModelTranscriptAsync(fx.AntigravityHomePath, id, "gemini-4-hydrogen-xhigh");
        }

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("idle", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task HumanMonitorWithIdleOpusHead_RoutesHydrogenToCarbonAndClaudeToFallbackAndExcludesForeignDescendants()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var eightDaysAgoIso = now.AddDays(-8).ToString("O");

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('human-mon', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-old', 'AiSwarmX Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('h1', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('h2', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('h-claude', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('foreign-cli', 'Other Repo', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', 'CORTEX_TRAJECTORY_SOURCE_CLI', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-cli-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-cli');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-old", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h1", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h2", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h-claude", "claude-sonnet-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-cli-sub", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(2, heads[0].ActiveSubAgentCount);
        Assert.Equal(2, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.False(heads[0].ActiveSubAgentsByModel!.ContainsKey("Claude Sonnet 5.6"));

        Assert.Equal("busy", heads[1].State);
        Assert.Equal(1, heads[1].ActiveSubAgentCount);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.6"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IdleOpusReserve_IsUnavailableWithReason_AndNotCountedOnline(bool withSummariesDb)
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);
        if (withSummariesDb)
        {
            CreateSummariesDb(fx.AntigravityHomePath, string.Empty);
        }

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("idle", heads[0].State);
        Assert.Equal("unavailable", heads[1].State);
        Assert.Contains("Claude Opus 5.5, not the approved 5.6", heads[1].Source.Notice, StringComparison.Ordinal);
        Assert.Equal("ok", heads[1].Source.Status);

        var summary = DashboardSnapshotService.ComputeActiveAgentsSummary(heads);
        Assert.Equal(2, summary.StandingMonitorsTotal);
        Assert.Equal(1, summary.StandingMonitorsOnline);
    }

    [Fact]
    public async Task OpusSpawningHydrogenRoutesToCarbon_AndEmptyHeadsCountHumanMonitorOnly()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('opus-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-hydrogen', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'opus-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-root", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-hydrogen", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("standby", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('human-mon', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('human-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('moba-cli-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', 'CORTEX_TRAJECTORY_SOURCE_CLI', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('moba-cli-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'moba-cli-root');
            INSERT INTO conversation_summaries VALUES ('opus-cli-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', 'CORTEX_TRAJECTORY_SOURCE_CLI', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-cli-claude', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'opus-cli-root');
            INSERT INTO conversation_summaries VALUES ('foreign-root', 'Other Repo', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-root');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "moba-cli-child", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-cli-claude", "claude-sonnet-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-sub", "gemini-4-hydrogen-xhigh");

        var emptyHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", emptyHeads[0].State);
        Assert.Equal(2, emptyHeads[0].ActiveSubAgentCount);
        Assert.Equal(2, emptyHeads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("busy", emptyHeads[1].State);
        Assert.Equal(1, emptyHeads[1].ActiveSubAgentCount);
        Assert.Equal(1, emptyHeads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.6"]);
    }

    [Fact]
    public async Task GrandchildLineage_HandlesSelectedLegacyAndConflictingTranscriptAttribution()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var idleRootIso = now.AddMinutes(-5).ToString("O");
        var eightDaysAgoIso = now.AddDays(-8).ToString("O");

        // Selected + unselected Carbon root, plus selected + unselected Opus root, with conflicting Carbon transcript tag
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-selected', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{idleRootIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('argon-legacy', 'MOBAi Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-selected', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-legacy', 'MOBAi Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('legacy-argon-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, 'argon-legacy');
            INSERT INTO conversation_summaries VALUES ('legacy-argon-claude', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'legacy-argon-child');
            INSERT INTO conversation_summaries VALUES ('legacy-opus-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, 'opus-legacy');
            INSERT INTO conversation_summaries VALUES ('legacy-opus-claude', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'legacy-opus-child');
            """);

        var argonLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "argon-selected", ".system_generated", "logs");
        Directory.CreateDirectory(argonLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(argonLogsDir, "transcript.jsonl"),
            "{\"model\":\"gemini-4-carbon-medium\"}\n{\"tool\":\"read\",\"conversationId\":\"legacy-opus-claude\"}\n");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-selected", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-argon-claude", "claude-sonnet-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-opus-claude", "claude-sonnet-5-6-medium");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);

        Assert.Equal("busy", heads[1].State);
        Assert.Equal(2, heads[1].ActiveSubAgentCount);
        Assert.Equal(2, heads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.6"]);
    }

    [Fact]
    public async Task ActiveClaudeHostFallback_RoutesOpusSonnetHaikuToFallbackAndKeepsCarbonOutOfBusy()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var fifteenDaysAgoIso = now.AddDays(-15).ToString("O");
        var futureResetIso = now.AddHours(4).ToString("O");

        // Scenario A: Human monitor ('AGENTSflow Monitor') running on Claude Opus 5.6 with Gemini quota 0% + 15d-old Opus head + Opus/Sonnet/Haiku subagents
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('human-mon', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-old', 'AiSwarmX Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{fifteenDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-opus', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('sub-sonnet', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('sub-haiku', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            """);

        var humanLogs = Path.Combine(fx.AntigravityHomePath, "brain", "human-mon", ".system_generated", "logs");
        Directory.CreateDirectory(humanLogs);
        await File.WriteAllTextAsync(
            Path.Combine(humanLogs, "transcript.jsonl"),
            "{\"model\":\"gemini-4-carbon-medium\"}\n{\"model\":\"claude-opus-5-6-medium\"}\n");
        await File.WriteAllTextAsync(
            Path.Combine(humanLogs, "transcript_full.jsonl"),
            "{\"step\":1,\"content\":\"{\\\"gemini-4-carbon-medium\\\":{\\\"quota_remaining\\\":\\\"0%\\\",\\\"quota_resets\\\":\\\"" +
            futureResetIso +
            "\\\"},\\\"claude-opus-5-6-medium\\\":{\\\"quota_remaining\\\":\\\"85%\\\",\\\"quota_resets\\\":\\\"" +
            futureResetIso +
            "\\\"}}\"}\n");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-old", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-opus", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-sonnet", "claude-sonnet-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-haiku", "claude-haiku-4-5-20251001");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("rate_limited", heads[0].State);
        Assert.NotNull(heads[0].RateLimitResetLabel);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);

        Assert.Equal("busy", heads[1].State);
        Assert.Equal(3, heads[1].ActiveSubAgentCount);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Opus 5.6"]);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.6"]);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Haiku 4.5"]);
        Assert.Equal(now.AddMinutes(-1), heads[1].LastActivityUtc);

        // Scenario B: Standing Argon head running on Claude Opus 5.6 without subagents and without quota entry -> Carbon stays standby, Fallback becomes busy
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "claude-opus-5-6-medium");

        var standingFallbackHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", standingFallbackHeads[0].State);
        Assert.Equal("Gemini 4 Neon", standingFallbackHeads[0].Model);
        Assert.Equal(0, standingFallbackHeads[0].ActiveSubAgentCount);

        Assert.Equal("busy", standingFallbackHeads[1].State);
        Assert.Equal("Claude Opus 5.6", standingFallbackHeads[1].Model);
        Assert.Equal(now.AddMinutes(-1), standingFallbackHeads[1].LastActivityUtc);
    }

    [Fact]
    public async Task UnknownModelAndStaleHost_FailClosedToCarbonAndIdleSafely()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var staleIso = now.AddMinutes(-30).ToString("O");

        // 1. Subagents without transcript or with unrecognized model fail closed to Gemini 4 Carbon;
        //    running human monitor without transcript fails closed without falsely promoting either card.
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('human-no-model', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-missing', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'human-no-model');
            INSERT INTO conversation_summaries VALUES ('sub-unknown', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'human-no-model');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-unknown", "experimental-unknown-v1");

        var failClosedHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", failClosedHeads[0].State);
        Assert.Equal(2, failClosedHeads[0].ActiveSubAgentCount);
        Assert.Equal("unavailable", failClosedHeads[1].State);
        Assert.Equal(0, failClosedHeads[1].ActiveSubAgentCount);

        // 2. Standing Argon head RUNNING without transcript fails closed to Carbon busy;
        //    stale Argon head RUNNING on Claude (> threshold) does not falsely keep Fallback busy.
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-unknown', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            """);

        var argonUnknownHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("busy", argonUnknownHeads[0].State);
        Assert.Equal("unavailable", argonUnknownHeads[1].State);

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-stale-claude', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{staleIso}', '', 1, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-stale-claude", "claude-opus-5-6-medium");

        var staleClaudeHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("standby", staleClaudeHeads[0].State);
        Assert.Equal("unavailable", staleClaudeHeads[1].State);
    }

    [Fact]
    public async Task HostFallbackEdgeCases_EnforceContainmentPrecedenceForeignIsolationAndZeroTrustRegression()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var freshHumanIso = now.AddSeconds(-10).ToString("O");
        var runningOpusIso = now.AddMinutes(-1).ToString("O");
        var staleIso = now.AddMinutes(-30).ToString("O");

        // 1. Standing Opus IDLE (with newer 5s timestamp) + fresh Sonnet fallback (10s ago) ->
        //    Model AND LastActivityUtc both come from the active Sonnet fallback;
        //    separate Argon RUNNING with missing transcript stays out of busy while confirmed fallback is active.
        var idleOpusNewerIso = now.AddSeconds(-5).ToString("O");
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-no-tx', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{runningOpusIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-idle', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{idleOpusNewerIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('human-sonnet', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-idle", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-sonnet", "claude-sonnet-5-6-medium");

        var sonnetFallbackHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("standby", sonnetFallbackHeads[0].State);
        Assert.Equal("busy", sonnetFallbackHeads[1].State);
        Assert.Equal("Claude Sonnet 5.6", sonnetFallbackHeads[1].Model);
        Assert.Equal(now.AddSeconds(-10), sonnetFallbackHeads[1].LastActivityUtc);

        // 1b. Unknown-model subagent during confirmed Claude fallback: stays idle (without quota) or rate_limited (with 0% Carbon quota)
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('human-opus', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-missing-model', '', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-opus');
            """);
        var humanOpusLogs = Path.Combine(fx.AntigravityHomePath, "brain", "human-opus", ".system_generated", "logs");
        Directory.CreateDirectory(humanOpusLogs);
        await File.WriteAllTextAsync(Path.Combine(humanOpusLogs, "transcript.jsonl"), "{\"model\":\"claude-opus-5-6-medium\"}\n");
        var idleWithUnknownSubHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("idle", idleWithUnknownSubHeads[0].State);
        Assert.Equal("busy", idleWithUnknownSubHeads[1].State);

        var futureResetIso = now.AddHours(3).ToString("O");
        await File.WriteAllTextAsync(
            Path.Combine(humanOpusLogs, "transcript_full.jsonl"),
            "{\"step\":1,\"content\":\"{\\\"gemini-4-carbon-medium\\\":{\\\"quota_remaining\\\":\\\"0%\\\",\\\"quota_resets\\\":\\\"" +
            futureResetIso +
            "\\\"}}\"}\n");
        var pausedWithUnknownSubHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("rate_limited", pausedWithUnknownSubHeads[0].State);
        Assert.NotNull(pausedWithUnknownSubHeads[0].RateLimitResetLabel);
        Assert.Equal("busy", pausedWithUnknownSubHeads[1].State);

        // 2. Both Opus head (1m ago) and human fallback (10s ago) running -> MaxTimestamp & model both come from fresher 10s Sonnet session;
        //    stale Opus RUNNING (30m ago) also does NOT override fresh Sonnet fallback.
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('opus-fresh-run', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_RUNNING', '{runningOpusIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('human-sonnet', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-fresh-run", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-sonnet", "claude-sonnet-5-6-medium");

        var freshOpusVsFresherSonnet = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("busy", freshOpusVsFresherSonnet[1].State);
        Assert.Equal("Claude Sonnet 5.6", freshOpusVsFresherSonnet[1].Model);
        Assert.Equal(now.AddSeconds(-10), freshOpusVsFresherSonnet[1].LastActivityUtc);

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('opus-stale-run', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_RUNNING', '{staleIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('human-sonnet', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-stale-run", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-sonnet", "claude-sonnet-5-6-medium");

        var staleOpusVsFreshSonnet = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("busy", staleOpusVsFreshSonnet[1].State);
        Assert.Equal("Claude Sonnet 5.6", staleOpusVsFreshSonnet[1].Model);
        Assert.Equal(now.AddSeconds(-10), staleOpusVsFreshSonnet[1].LastActivityUtc);

        // 3. Stale Argon RUNNING on Claude (30m ago) with idle Opus head -> Opus stays standby (not idle)
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-stale', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{staleIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-standby', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{staleIso}', '', 0, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-stale", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-standby", "claude-opus-5-6-medium");

        var staleArgonIdleOpus = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("standby", staleArgonIdleOpus[0].State);
        Assert.Equal("standby", staleArgonIdleOpus[1].State);

        // 4. Foreign child named 'AGENTSflow Monitor', ambiguous tokens ('claudeless-v1', 'notcarbon-v1', 'llama-3-120b'),
        //    traversal ID, and stale/killed #81 Claude subagents
        var outsideLogs = Path.Combine(fx.RootPath, "outside", ".system_generated", "logs");
        Directory.CreateDirectory(outsideLogs);
        await File.WriteAllTextAsync(Path.Combine(outsideLogs, "transcript.jsonl"), "{\"model\":\"claude-opus-5-6-medium\"}\n");

        var thirteenHoursAgoIso = now.AddHours(-13).ToString("O");
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('foreign-root', 'Other Repo', 'CASCADE_RUN_STATUS_IDLE', '{freshHumanIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-human-child', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'foreign-root');
            INSERT INTO conversation_summaries VALUES ('human-ok', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('argon-notcarbon', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-claudeless', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('sub-notcarbon', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('sub-llama120b', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES (' padded-id ', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('trailing-dot.', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('../../outside', 'AGENTSflow #85', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('sub-stale-claude', 'AGENTSflow #86', 'CASCADE_RUN_STATUS_IDLE', '{thirteenHoursAgoIso}', '', 1, 0, 'human-ok');
            INSERT INTO conversation_summaries VALUES ('sub-killed-claude', 'AGENTSflow #86', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '', 1, 1, 'human-ok');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-human-child", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-ok", "claudeless-v1");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-notcarbon", "notcarbon-v1");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-claudeless", "claudeless-v1");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-notcarbon", "notcarbon-v1");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-llama120b", "llama-3-120b");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-stale-claude", "claude-opus-5-6-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-killed-claude", "claude-opus-5-6-medium");

        var hardenedHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        // Neither foreign child, claudeless-v1, traversal ID, stale (>12h), nor killed Claude subagent activates Fallback
        Assert.Equal("unavailable", hardenedHeads[1].State);
        Assert.Equal(0, hardenedHeads[1].ActiveSubAgentCount);
        Assert.Empty(hardenedHeads[1].ActiveSubAgentsByModel!);

        // claudeless-v1, notcarbon-v1, llama-3-120b fail closed on Carbon; traversal ID '../../outside' is completely excluded
        Assert.Equal(3, hardenedHeads[0].ActiveSubAgentCount);
        Assert.Equal(1, hardenedHeads[0].ActiveSubAgentsByModel!["claudeless-v1"]);
        Assert.Equal(1, hardenedHeads[0].ActiveSubAgentsByModel!["notcarbon-v1"]);
        Assert.Equal(1, hardenedHeads[0].ActiveSubAgentsByModel!["llama-3-120b"]);
        Assert.DoesNotContain(hardenedHeads[0].ActiveSubAgents ?? [], s => s.ConversationId == "../../outside");
        Assert.False(hardenedHeads[0].ActiveSubAgentsByModel!.ContainsKey("Claude Opus 5.6"));
        Assert.False(hardenedHeads[0].ActiveSubAgentsByModel!.ContainsKey("GPT-OSS 120B"));
        Assert.Equal(("solar-v1", "Creative"), SubAgentModelCatalog.Normalize("solar-v1"));
        Assert.Equal(("sonnet5preview", "Creative"), SubAgentModelCatalog.Normalize("sonnet5preview"));
        Assert.Equal(("astral-v1", "Creative"), SubAgentModelCatalog.Normalize("astral-v1"));
        Assert.Equal("Gemini 4 Neon", AntigravityMonitorProvider.FormatAntigravityModel("Orchestrator (Neon)", "fallback"));

        // Claude SQLite HTTP 429 on standing Argon whose transcript model is Claude must NOT pause Carbon
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-claude-429', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{freshHumanIso}', '', 0, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-claude-429", "claude-opus-5-6-medium");
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversations", "argon-claude-429.db"), """
            CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, step_payload BLOB);
            INSERT INTO steps VALUES (1, 17, CAST('RESOURCE_EXHAUSTED (code 429)' AS BLOB));
            """);
        var claude429Heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("standby", claude429Heads[0].State);
        Assert.Null(claude429Heads[0].RateLimitResetLabel);
        var summary = SubAgentModelCatalog.BuildSummaryList(hardenedHeads);
        Assert.Equal(0, summary.First(s => s.Model == "Claude Opus 5.6").Count);
        Assert.Equal(0, summary.First(s => s.Model == "GPT-OSS 120B").Count);
        Assert.Equal(0, summary.First(s => s.Model == "GPT-6.2-sol").Count);

        // 5. Legacy schema without parent_conversation_id ignores AGENTSflow Monitor as host fallback
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
            DROP TABLE IF EXISTS conversation_summaries;
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                last_modified_time TEXT,
                source TEXT
            );
            INSERT INTO conversation_summaries VALUES ('legacy-human', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_RUNNING', '{freshHumanIso}', '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-human", "claude-opus-5-6-medium");

        var legacyHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("unavailable", legacyHeads[1].State);

        // #81 Zero-Trust correlation: stale/killed Claude subagents never attach to issue #86
        var issue86 = new ActiveIssueInfo(
            Number: 86,
            ItemKind: "Issue",
            Title: "Subagent attribution",
            Url: "https://github.com/ahuelsmann/AGENTSflow/issues/86",
            GitHubState: "OPEN",
            KanbanStatus: "In progress",
            Priority: "P1",
            Area: "Dashboard",
            IssueType: "Bug",
            RiskClass: "M",
            Writer: "Antigravity (P3 Gemini 4 Carbon)",
            LockedAreas: [],
            UpdatedAtUtc: now,
            LinkedPullRequests: [],
            LinkedIssues: [],
            Participants:
            [
                new TaskParticipantInfo("Writer", "Antigravity", "Writer", "P3", "Gemini 4 Carbon", "Assigned", "Kanban Writer")
            ],
            BoardDriftReason: null,
            WorkspaceId: "agentsflow",
            ProjectDisplayName: "AGENTSflow");
        var pipeline = new PipelineResponse(now, "ahuelsmann/AGENTSflow", [], [], [issue86], true, null, null, new SourceHealth("ok", now));
        var monitors = new MonitorsResponse(now, hardenedHeads, new SourceHealth("ok", now));
        var hygiene = new HygieneResponse(now, [], [], 0, new SourceHealth("ok", now));
        var correlated = SubagentCorrelationService.CorrelatePipeline(pipeline, monitors, hygiene, null, null, "agentsflow", now);
        Assert.Null(correlated.ActiveIssues[0].ActiveSubAgents);
    }

    [Fact]
    public void LineageAndFreshnessHelpers_EnforceCycleSafetyEightHopsAndActivityCutoff()
    {
        var parentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["node-a"] = "node-b",
            ["node-b"] = "node-a",
        };
        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("node-a", parentById, out _));

        var chain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 9; i++)
        {
            chain[$"hop-{i}"] = i == 1 ? "root-0" : $"hop-{i - 1}";
        }
        var knownIds = new HashSet<string>(chain.Keys, StringComparer.OrdinalIgnoreCase) { "root-0" };
        Assert.True(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-8", chain, out var resolvedEight, knownIds));
        Assert.Equal("root-0", resolvedEight);
        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-9", chain, out _, knownIds));
        knownIds.Remove("root-0");
        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-8", chain, out _, knownIds));

        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddMinutes(-5).ToString("O"), now, TimeSpan.FromMinutes(5)));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddMinutes(-5).AddSeconds(-1).ToString("O"), now, TimeSpan.FromMinutes(5)));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "", now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "not-a-timestamp", now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_RUNNING", true, true, now.ToString("O"), now));
    }

    [Fact]
    public async Task NovaAndNeonHeads_SurfaceActiveAndRecentSubAgents_ExcludeUnrelatedAndIgnore19dIdleFallback()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 17, 19, 30, 0, TimeSpan.Zero);
        var activeIso = now.AddSeconds(-30).ToString("O");
        var recentIso = now.AddMinutes(-5).ToString("O");
        var staleChildIso = now.AddMinutes(-11).ToString("O");
        var nineteenDaysAgoIso = now.AddDays(-19).ToString("O");

        // 1. 'Nova' root with running child, 5m-recent idle child, 11m-old idle child, killed child,
        //    unrelated chat ('Google AI Ultra Familienfreigabe'), and 19d-old IDLE Opus fallback.
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('24047663-nova', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-running', 'AGENTSflow #97', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, '24047663-nova');
            INSERT INTO conversation_summaries VALUES ('sub-recent', 'MOBAflow #321', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '24047663-nova');
            INSERT INTO conversation_summaries VALUES ('sub-too-old', 'MOBAflow #320', 'CASCADE_RUN_STATUS_IDLE', '{staleChildIso}', '', 0, 0, '24047663-nova');
            INSERT INTO conversation_summaries VALUES ('sub-killed', 'AGENTSflow #97', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 1, '24047663-nova');
            INSERT INTO conversation_summaries VALUES ('unrelated-chat', 'Google AI Ultra Familienfreigabe', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('unrelated-sub', '', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'unrelated-chat');
            INSERT INTO conversation_summaries VALUES ('opus-19d-idle', 'AiSwarmX Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{nineteenDaysAgoIso}', '', 0, 0, '');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "24047663-nova", "gemini-4-neon");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-running", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-recent", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-too-old", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-killed", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "unrelated-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-19d-idle", "claude-opus-5-6-medium");
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversations", "opus-19d-idle.db"), """
            CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER, step_payload BLOB);
            INSERT INTO steps VALUES (1, 17, CAST('RESOURCE_EXHAUSTED (code 429)' AS BLOB));
            """);

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("Gemini 4 Neon", heads[0].DisplayName);
        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSessionCount);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].RecentSubAgentCount);
        Assert.NotNull(heads[0].ActiveSubAgents);
        Assert.Equal(2, heads[0].ActiveSubAgents!.Count);

        var runningSub = Assert.Single(heads[0].ActiveSubAgents!, s => s.ConversationId == "sub-running");
        Assert.Equal("Active", runningSub.Status);
        Assert.Equal("agentsflow", runningSub.WorkspaceId);
        Assert.Equal(97, runningSub.IssueNumber);

        var recentSub = Assert.Single(heads[0].ActiveSubAgents!, s => s.ConversationId == "sub-recent");
        Assert.Equal("Recent", recentSub.Status);
        Assert.Equal("mobaflow", recentSub.WorkspaceId);
        Assert.Equal(321, recentSub.IssueNumber);

        Assert.DoesNotContain(heads[0].ActiveSubAgents!, s => s.ConversationId is "sub-too-old" or "sub-killed" or "unrelated-sub");

        // 19d-old IDLE Opus fallback (even with old HTTP 429 in its DB) must show the unavailable seat with 0 active sessions
        Assert.Equal("unavailable", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSessionCount);
        Assert.Null(heads[1].LastActivityUtc);
        Assert.Null(heads[1].RateLimitResetLabel);

        // 2. Custom-titled root whose transcript references exact known repo path is included;
        //    sibling checkout prefix ('...-unrelated'), bare repo slug prose, and unrelated chat remain excluded
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('custom-workspace-root', 'Dashboard Audit Session', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('custom-child', 'Nucleora #12', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'custom-workspace-root');
            INSERT INTO conversation_summaries VALUES ('sibling-prefix-root', 'Other Repo Fork', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sibling-prefix-sub', '', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'sibling-prefix-root');
            INSERT INTO conversation_summaries VALUES ('space-copy-root', 'Copy Repo Chat', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('space-copy-sub', '', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'space-copy-root');
            INSERT INTO conversation_summaries VALUES ('slug-prose-root', 'Reviewing OSS Docs', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('slug-prose-sub', '', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'slug-prose-root');
            INSERT INTO conversation_summaries VALUES ('foreign-no-path', 'Private Holiday Chat', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-no-path-sub', '', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'foreign-no-path');
            """);
        var customLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "custom-workspace-root", ".system_generated", "logs");
        Directory.CreateDirectory(customLogsDir);
        var escapedRepoPath = fx.AgentsFlowPath.Replace("\\", "\\\\");
        await File.WriteAllTextAsync(
            Path.Combine(customLogsDir, "transcript.jsonl"),
            $"{{\"model\":\"gemini-4-neon\",\"cwd\":\"{escapedRepoPath}\"}}\n");
        var siblingLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "sibling-prefix-root", ".system_generated", "logs");
        Directory.CreateDirectory(siblingLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(siblingLogsDir, "transcript.jsonl"),
            $"{{\"model\":\"gemini-4-neon\",\"cwd\":\"{escapedRepoPath}-unrelated\"}}\n");
        var spaceCopyLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "space-copy-root", ".system_generated", "logs");
        Directory.CreateDirectory(spaceCopyLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(spaceCopyLogsDir, "transcript.jsonl"),
            $"{{\"model\":\"gemini-4-neon\",\"cwd\":\"{escapedRepoPath} Copy\"}}\n");
        var slugLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "slug-prose-root", ".system_generated", "logs");
        Directory.CreateDirectory(slugLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(slugLogsDir, "transcript.jsonl"),
            "{\"model\":\"gemini-4-neon\",\"text\":\"Looked at ahuelsmann/AGENTSflow README\"}\n");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "custom-child", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sibling-prefix-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "space-copy-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "slug-prose-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-no-path-sub", "gemini-4-hydrogen-xhigh");

        var workspaceHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal(1, workspaceHeads[0].ActiveSubAgentCount);
        var nucleoraSub = Assert.Single(workspaceHeads[0].ActiveSubAgents!);
        Assert.Equal("custom-child", nucleoraSub.ConversationId);
        Assert.Equal("nucleora", nucleoraSub.WorkspaceId);
        Assert.Equal(12, nucleoraSub.IssueNumber);
    }

    [Fact]
    public async Task TranscriptWorkspaceMatching_PreservesBackslashSegmentsBeginningWithEscapeLetters_RunnerAdminAndNew()
    {
        const string escapedWindowsJson =
            """{"model":"gemini-4-neon","cwd":"C:\\Users\\runneradmin\\repos\\new\\test\\b\\f\\AGENTSflow"}""";
        var unescaped = AntigravityMonitorProvider.UnescapeJsonFragment(escapedWindowsJson);
        Assert.Contains(@"C:\Users\runneradmin\repos\new\test\b\f\AGENTSflow", unescaped, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", unescaped, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", unescaped, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", unescaped, StringComparison.Ordinal);

        using var fx = new TempDashboardFixture();
        var runnerLikeRepoPath = Path.Combine(fx.RootPath, "Users", "runneradmin", "new", "test", "AGENTSflow");
        Directory.CreateDirectory(runnerLikeRepoPath);
        var now = new DateTimeOffset(2026, 12, 21, 8, 30, 0, TimeSpan.Zero);
        var activeIso = now.AddSeconds(-20).ToString("O");

        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('runner-root', 'Runner Admin Session', 'CASCADE_RUN_STATUS_IDLE', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('runner-child', 'Nucleora #18', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'runner-root');
            INSERT INTO conversation_summaries VALUES ('sibling-root', 'Runner Admin Sibling', 'CASCADE_RUN_STATUS_IDLE', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sibling-child', 'Nucleora #19', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'sibling-root');
            """);

        var runnerLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "runner-root", ".system_generated", "logs");
        Directory.CreateDirectory(runnerLogsDir);
        var jsonCwd = @"C:\Users\runneradmin\new\test\AGENTSflow".Replace("\\", "\\\\");
        var actualEscapedPath = runnerLikeRepoPath.Replace("\\", "\\\\");
        await File.WriteAllTextAsync(
            Path.Combine(runnerLogsDir, "transcript.jsonl"),
            $"{{\"model\":\"gemini-4-neon\",\"cwd\":\"{actualEscapedPath}\",\"note\":\"{jsonCwd}\"}}\n");
        var siblingLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "sibling-root", ".system_generated", "logs");
        Directory.CreateDirectory(siblingLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(siblingLogsDir, "transcript.jsonl"),
            $"{{\"model\":\"gemini-4-neon\",\"cwd\":\"{actualEscapedPath}-unrelated\"}}\n");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "runner-child", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sibling-child", "gemini-4-hydrogen-xhigh");

        var paths = new ResolvedDashboardPaths(
            runnerLikeRepoPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(paths, CancellationToken.None);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        var matched = Assert.Single(heads[0].ActiveSubAgents!);
        Assert.Equal("runner-child", matched.ConversationId);
        Assert.Equal("nucleora", matched.WorkspaceId);
        Assert.Equal(18, matched.IssueNumber);
    }

    [Fact]
    public async Task RootConversation_StaysActiveWithinHeartbeatWindowAndReturnsToStandbyAfterExpiry()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 28, 22, 0, 0, TimeSpan.Zero);

        // 1. 45s after last turn (between tool calls) -> stays busy ("Active")
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{now.AddSeconds(-45):O}', '', 0, 0, '');
            """);
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "nova-root", "gemini-4-neon");

        var freshHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("busy", freshHeads[0].State);
        Assert.Equal("unavailable", freshHeads[1].State);

        // 2. 115s after last turn -> still within 120s active heartbeat window
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{now.AddSeconds(-115):O}', '', 0, 0, '');
            """);
        var edgeHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("busy", edgeHeads[0].State);

        // 3. 125s after last turn (past 120s window, not_fully_idle = 0) -> returns cleanly to standby
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{now.AddSeconds(-125):O}', '', 0, 0, '');
            """);
        var standbyHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("standby", standbyHeads[0].State);

        // 4. Killed root even 10s ago is never marked busy
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{now.AddSeconds(-10):O}', '', 0, 1, '');
            """);
        var killedHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);
        Assert.Equal("idle", killedHeads[0].State);
    }

    private static void CreateSummariesDb(string antigravityHomePath, string insertSql)
    {
        TempDashboardFixture.CreateSqliteDb(Path.Combine(antigravityHomePath, "conversation_summaries.db"), $"""
            DROP TABLE IF EXISTS conversation_summaries;
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                last_modified_time TEXT,
                source TEXT,
                not_fully_idle INTEGER,
                killed INTEGER,
                parent_conversation_id TEXT
            );
            {insertSql}
            """);
    }

    private static ResolvedDashboardPaths CreatePaths(TempDashboardFixture fx)
    {
        return new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);
    }

    private static async Task WriteModelTranscriptAsync(string antigravityHomePath, string conversationId, string model)
    {
        var logsDir = Path.Combine(antigravityHomePath, "brain", conversationId, ".system_generated", "logs");
        Directory.CreateDirectory(logsDir);
        await File.WriteAllTextAsync(Path.Combine(logsDir, "transcript.jsonl"), $"{{\"model\":\"{model}\"}}\n");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
