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
            INSERT INTO conversation_summaries VALUES ('sub-killed-idle', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 1, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-killed-running', '', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 1, 'argon-root');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-killed-idle", "gemini-4-hydrogen-xhigh");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "sub-killed-running", "gemini-4-hydrogen-xhigh");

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
    public void ResolveRootAncestorId_TerminatesSafelyOnCyclesAndEnforcesEightHopBoundary()
    {
        var parentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["node-a"] = "node-b",
            ["node-b"] = "node-a",
        };

        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("node-a", parentById, out var cycleRoot));
        Assert.Equal("node-b", cycleRoot);
        Assert.Equal("node-b", AntigravityMonitorProvider.ResolveRootAncestorId("node-a", parentById));

        var chain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 9; i++)
        {
            chain[$"hop-{i}"] = i == 1 ? "root-0" : $"hop-{i - 1}";
        }

        Assert.True(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-8", chain, out var resolvedEight));
        Assert.Equal("root-0", resolvedEight);
        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-9", chain, out _));

        var knownIds = new HashSet<string>(chain.Keys, StringComparer.OrdinalIgnoreCase) { "root-0" };
        Assert.True(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-8", chain, out _, knownIds));
        knownIds.Remove("root-0");
        Assert.False(AntigravityMonitorProvider.TryResolveRootAncestorId("hop-8", chain, out _, knownIds));
    }

    [Fact]
    public void IsConversationActive_EnforcesTwelveHourBoundaryAndMissingTimestampRules()
    {
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);

        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddHours(-12).ToString("O"), now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, now.AddHours(-12).AddSeconds(-1).ToString("O"), now));
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "", now));
        Assert.True(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_IDLE", true, false, "not-a-timestamp", now));
        Assert.False(AntigravityMonitorProvider.IsConversationActive("CASCADE_RUN_STATUS_RUNNING", true, true, now.ToString("O"), now));
    }

    [Fact]
    public async Task HumanMonitorSpawningClaudeSubagent_RoutesToCarbonWhenArgonHeadMissing_AndCarbonClaudeGrandchildStaysOnCarbon()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");
        var eightDaysAgoIso = now.AddDays(-8).ToString("O");

        // Case 1: Human monitor spawns Claude subagent while 8d-old Opus Fallback exists and no Argon Head exists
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
            INSERT INTO conversation_summaries VALUES ('human-claude-sub', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'human-mon');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-old", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "human-claude-sub", "claude-sonnet-5-5-medium");

        var headsNoArgon = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", headsNoArgon[0].State);
        Assert.Equal(1, headsNoArgon[0].ActiveSubAgentCount);
        Assert.Equal(1, headsNoArgon[0].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
        Assert.Equal("standby", headsNoArgon[1].State);
        Assert.Equal(0, headsNoArgon[1].ActiveSubAgentCount);

        // Case 2: Both Argon and Opus heads exist; Claude grandchild under Argon stays on Argon (not defaulted to Opus)
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('argon-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('argon-claude-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'argon-child');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-root", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-root", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-claude-grandchild", "claude-sonnet-5-5-medium");

        var headsBoth = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", headsBoth[0].State);
        Assert.Equal(1, headsBoth[0].ActiveSubAgentCount);
        Assert.Equal(1, headsBoth[0].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
        Assert.Equal("standby", headsBoth[1].State);
        Assert.Equal(0, headsBoth[1].ActiveSubAgentCount);

        // Case 3: Older non-selected Carbon root with active Claude grandchild stays on Carbon when newer Carbon + Opus heads exist
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('argon-selected', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('argon-legacy', 'MOBAi Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-root', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('legacy-argon-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, 'argon-legacy');
            INSERT INTO conversation_summaries VALUES ('legacy-argon-claude-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'legacy-argon-child');
            """);

        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "argon-selected", "gemini-4-carbon-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-argon-claude-grandchild", "claude-sonnet-5-5-medium");

        var headsLegacyCarbon = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("busy", headsLegacyCarbon[0].State);
        Assert.Equal(1, headsLegacyCarbon[0].ActiveSubAgentCount);
        Assert.Equal(1, headsLegacyCarbon[0].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
        Assert.Equal("standby", headsLegacyCarbon[1].State);
        Assert.Equal(0, headsLegacyCarbon[1].ActiveSubAgentCount);

        // Case 4: Broken parent chain (missing parent row) is excluded; older unselected Opus root with conflicting Carbon transcript routes to Opus
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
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
            INSERT INTO conversation_summaries VALUES ('argon-selected', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-selected', 'AGENTSflow Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('opus-legacy', 'MOBAi Antigravity Opus', 'CASCADE_RUN_STATUS_IDLE', '{eightDaysAgoIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('legacy-opus-child', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, 'opus-legacy');
            INSERT INTO conversation_summaries VALUES ('legacy-opus-claude-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'legacy-opus-child');
            INSERT INTO conversation_summaries VALUES ('orphan-foreign-grandchild', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'deleted-foreign-parent');
            """);

        var argonLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "argon-selected", ".system_generated", "logs");
        Directory.CreateDirectory(argonLogsDir);
        await File.WriteAllTextAsync(
            Path.Combine(argonLogsDir, "transcript.jsonl"),
            "{\"model\":\"gemini-4-carbon-medium\"}\n{\"tool\":\"read\",\"conversationId\":\"legacy-opus-claude-grandchild\"}\n");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "opus-selected", "claude-opus-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "legacy-opus-claude-grandchild", "claude-sonnet-5-5-medium");
        await WriteModelTranscriptAsync(fx.AntigravityHomePath, "orphan-foreign-grandchild", "gemini-4-hydrogen-xhigh");

        var headsLegacyOpusAndOrphan = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        Assert.Equal("standby", headsLegacyOpusAndOrphan[0].State);
        Assert.Equal(0, headsLegacyOpusAndOrphan[0].ActiveSubAgentCount);
        Assert.Equal("busy", headsLegacyOpusAndOrphan[1].State);
        Assert.Equal(1, headsLegacyOpusAndOrphan[1].ActiveSubAgentCount);
        Assert.Equal(1, headsLegacyOpusAndOrphan[1].ActiveSubAgentsByModel!["Claude Sonnet 5.5"]);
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
