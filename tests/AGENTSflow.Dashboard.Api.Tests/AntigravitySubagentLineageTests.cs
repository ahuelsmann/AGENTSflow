using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class AntigravitySubagentLineageTests
{
    [Fact]
    public async Task NotFullyIdleUnkilledSubagents_AreCountedAndMarkIdleParentBusy()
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
        Assert.Equal(2, heads[0].ActiveSubAgentCount);
        Assert.Equal(2, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("idle", heads[1].State);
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

        Assert.Equal("standby", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task HumanMonitorWithIdleOpusHead_RoutesHydrogenAndClaudeToCarbonAndExcludesForeignDescendants()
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

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-old", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h1", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h2", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h-claude", "claude-sonnet-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-cli-sub", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(3, heads[0].ActiveSubAgentCount);
        Assert.Equal(2, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);

        Assert.Equal("standby", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);
        Assert.Empty(heads[1].ActiveSubAgentsByModel!);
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

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-root", "claude-opus-5-5-medium");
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
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-cli-claude", "claude-sonnet-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-sub", "gemini-4-hydrogen-xhigh");

        var emptyHeads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", emptyHeads[0].State);
        Assert.Equal(2, emptyHeads[0].ActiveSubAgentCount);
        Assert.Equal(2, emptyHeads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("busy", emptyHeads[1].State);
        Assert.Equal(1, emptyHeads[1].ActiveSubAgentCount);
        Assert.Equal(1, emptyHeads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
    }

    [Fact]
    public async Task GrandchildLineage_HandlesSelectedLegacyAndConflictingTranscriptAttribution()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var eightDaysAgoIso = now.AddDays(-8).ToString("O");

        // Selected + unselected Carbon root, plus selected + unselected Opus root, with conflicting Carbon transcript tag
        CreateSummariesDb(fx.AntigravityHomePath, $"""
            INSERT INTO conversation_summaries VALUES ('argon-selected', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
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
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-selected", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-argon-claude", "claude-sonnet-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-opus-claude", "claude-sonnet-5-5-medium");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);

        Assert.Equal("busy", heads[1].State);
        Assert.Equal(1, heads[1].ActiveSubAgentCount);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
    }

    [Fact]
    public void LineageAndFreshnessHelpers_EnforceCycleSafetyEightHopsAndTwelveHourCutoff()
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
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddHours(-12).ToString("O"), now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddHours(-12).AddSeconds(-1).ToString("O"), now));
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "", now));
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "not-a-timestamp", now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_RUNNING", true, true, now.ToString("O"), now));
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
