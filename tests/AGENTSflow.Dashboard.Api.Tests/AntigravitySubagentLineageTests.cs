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

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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

        Assert.Equal(2, heads.Count);
        Assert.Equal("busy", heads[0].State);
        Assert.Equal(2, heads[0].ActiveSubAgentCount);
        Assert.NotNull(heads[0].ActiveSubAgentsByModel);
        Assert.Equal(2, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
        Assert.Equal("idle", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);
    }

    [Fact]
    public async Task KilledSubagent_IsNotCountedAndParentStaysStandby()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-2).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-killed', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 1, 'argon-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-killed", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task ForeignRootDescendants_AreExcludedFromSubAgentCounts()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-root', 'NEXTi Project Chat', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-child', 'Auto Subtask', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-root');
            INSERT INTO conversation_summaries VALUES ('foreign-grandchild', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'foreign-child');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-child", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-grandchild", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);
        Assert.Empty(heads[0].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task GrandchildSubagent_IsAttributedToOpusRootEvenThroughIdleChild()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-2).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                last_modified_time TEXT,
                source TEXT,
                not_fully_idle NUMERIC,
                killed NUMERIC,
                parent_conversation_id TEXT
            );
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 'false', 'false', 'opus-root');
            INSERT INTO conversation_summaries VALUES ('opus-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 'true', 'false', 'opus-child');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-root", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-grandchild", "claude-sonnet-5-5-medium");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", heads[0].State);
        Assert.Equal(0, heads[0].ActiveSubAgentCount);

        Assert.Equal("busy", heads[1].State);
        Assert.Equal(1, heads[1].ActiveSubAgentCount);
        Assert.NotNull(heads[1].ActiveSubAgentsByModel);
        Assert.Equal(1, heads[1].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
    }

    [Fact]
    public async Task HumanMonitorWithEightDayOldIdleOpusHead_RoutesHydrogenSubagentsToGeminiCarbonCard()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var eightDaysAgoIso = now.AddDays(-8).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('human-mon', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-old', 'AiSwarmX Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('h1', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('h2', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-old", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h1", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "h2", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal(2, heads.Count);
        Assert.Equal("busy", heads[0].State);
        Assert.Equal(2, heads[0].ActiveSubAgentCount);
        Assert.Equal(2, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);

        Assert.Equal("standby", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);
        Assert.Empty(heads[1].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task OpusHeadSpawningHydrogenHelper_RoutesHydrogenToGeminiCarbonNotOpusFallback()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('opus-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-hydrogen', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'opus-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-root", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-hydrogen", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal(2, heads.Count);
        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);

        Assert.Equal("standby", heads[1].State);
        Assert.Equal(0, heads[1].ActiveSubAgentCount);
        Assert.Empty(heads[1].ActiveSubAgentsByModel!);
    }

    [Fact]
    public async Task EmptyMobaHeads_CountsHumanMonitorSubagentsAndExcludesForeignDescendants()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('human-mon', 'AGENTSflow Monitor', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('human-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            INSERT INTO conversation_summaries VALUES ('foreign-root', 'Other Repo', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('foreign-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'foreign-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-sub", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "foreign-sub", "gemini-4-hydrogen-xhigh");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", heads[0].State);
        Assert.Equal(1, heads[0].ActiveSubAgentCount);
        Assert.Equal(1, heads[0].ActiveSubAgentsByModel!["Gemini 4 Hydrogen"]);
    }

    [Fact]
    public void ResolveRootAncestorId_TerminatesSafelyOnCycles()
    {
        var parentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["node-a"] = "node-b",
            ["node-b"] = "node-a",
        };

        var root = AntigravityMonitorProvider.ResolveRootAncestorId("node-a", parentById);
        Assert.Equal("node-b", root);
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
