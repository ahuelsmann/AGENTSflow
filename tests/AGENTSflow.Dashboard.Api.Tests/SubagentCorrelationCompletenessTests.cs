using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SubagentCorrelationCompletenessTests
{
    [Theory]
    [InlineData("MOBAflow CI Flake Fix Engineer", "Investigating `fix/35-ci-flake` in worktree.", "mobaflow", 35)]
    [InlineData("MOBAflow CI Flake Fix Engineer", "Investigating flaky test (Refs #35) on CI.", "mobaflow", 35)]
    [InlineData("SwarmBus Core Specialist", "Implement AGENTSflow in C:\\Repo\\MOBAdev-wt\\issue-77-core\\src.", "agentsflow", 77)]
    [InlineData("Telemetry Specialist", "Work on ahuelsmann/AGENTSflow branch feat/80-second-accurate-live-telemetry.", "agentsflow", 80)]
    public void AntigravityMonitorProvider_CorrelatesPromptAndWorktreeReferencesWithoutIssueNumberInTitle(
        string title,
        string promptText,
        string expectedWorkspace,
        int expectedIssue)
    {
        var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(title, promptText);
        Assert.Equal(expectedWorkspace, workspaceId);
        Assert.Equal(expectedIssue, issueNumber);
    }

    [Fact]
    public void AntigravityMonitorProvider_DoesNotCrossAttachConflictingWorkspaceIssueSlug()
    {
        var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
            "MOBAflow Telemetry Engineer",
            "Coordinate with agentsflow-issue-80 while reviewing telemetry.");

        Assert.Equal("mobaflow", workspaceId);
        Assert.Null(issueNumber);
    }

    [Fact]
    public async Task AntigravityMonitorProvider_ReadsBeyond16KbSystemPromptToCorrelateSubagent()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-1).ToString("O");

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
            INSERT INTO conversation_summaries VALUES ('sub-35-long', 'MOBAflow CI Flake Fix Engineer', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 0, 'argon-root');
            """);

        await WriteTranscriptAsync(fx.AntigravityHomePath, "argon-root", "{\"model\":\"gemini-4-carbon-medium\"}\n");
        var padding = new string('x', 24 * 1024);
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-35-long",
            $"{{\"step_index\":0,\"content\":\"<skills>{padding}</skills>\\nFix `fix/35-ci-flake` (Refs #35).\"}}\n{{\"model\":\"gemini-4-hydrogen-xhigh\"}}\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(paths, CancellationToken.None);

        var sub = Assert.Single(heads[0].ActiveSubAgents!);
        Assert.Equal("mobaflow", sub.WorkspaceId);
        Assert.Equal(35, sub.IssueNumber);
    }

    [Fact]
    public void SubagentCorrelationService_CorrelatesSessionActivityAndMonitorRoleWithoutIssueNumberField()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var source = new SourceHealth("ok", now);

        var monitors = new MonitorsResponse(
            now,
            [
                new MonitorInfo(
                    Id: "antigravity-monitor",
                    DisplayName: "Gemini 4 Carbon",
                    Role: "System Context",
                    Profile: "P3",
                    Tool: "Antigravity",
                    State: "busy",
                    Model: "Gemini 4 Carbon",
                    LastActivityUtc: now,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: 1,
                    AutomationStatus: null,
                    Source: source,
                    ActiveSubAgentCount: 1,
                    ActiveSubAgentsByModel: new Dictionary<string, int> { ["Gemini 4 Hydrogen"] = 1 },
                    ActiveSubAgents:
                    [
                        new ActiveSubAgentInfo(
                            ConversationId: "sub-role-only",
                            ShortId: "sub-role",
                            Model: "Gemini 4 Hydrogen",
                            Profile: "P4",
                            Role: "MOBAflow CI Flake Fix Engineer (Refs #35)",
                            Status: "Active",
                            WorkspaceId: "mobaflow",
                            IssueNumber: null)
                    ])
            ],
            source);

        var swarmBus = new SwarmBusResponse(
            now,
            0,
            0,
            [],
            [],
            source,
            Sessions:
            [
                new SwarmBusSessionInfo(
                    WorkspaceId: "agentsflow",
                    Agent: "codex-worker",
                    SessionId: "sess-77",
                    Tool: "codex-cli",
                    Model: "gpt-6.2-sol",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Working in issue-77-swarm-bus worktree",
                    IssueNumber: null,
                    Branch: null,
                    RegisteredAtUtc: now.AddMinutes(-2),
                    UpdatedAtUtc: now,
                    ActivityExpiresUtc: now.AddMinutes(10))
            ]);

        var pipeline = new PipelineResponse(
            now,
            "all",
            [],
            [],
            [
                CreateIssue(35, "mobaflow"),
                CreateIssue(77, "agentsflow")
            ],
            true,
            null,
            null,
            source);

        var correlated = SubagentCorrelationService.CorrelatePipeline(
            pipeline,
            monitors,
            new HygieneResponse(now, [], [], 0, source),
            swarmBus,
            multiWorkspace: null,
            defaultWorkspaceId: "mobaflow",
            now: now);

        Assert.Single(correlated.ActiveIssues[0].ActiveSubAgents!);
        Assert.Equal(35, correlated.ActiveIssues[0].ActiveSubAgents![0].IssueNumber);
        Assert.Single(correlated.ActiveIssues[1].ActiveSubAgents!);
        Assert.Equal("sess-77", correlated.ActiveIssues[1].ActiveSubAgents![0].ConversationId);
    }

    [Fact]
    public async Task SubagentProvenance_RoutesStatusBarFluent2To599WithoutDisturbing476Or142()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var activeIso = now.AddMinutes(-1).ToString("O");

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
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('327063b2-1111-4111-8111-327063b20001', 'StatusBar Fluent 2', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'nova-root');
            INSERT INTO conversation_summaries VALUES ('hydrogen-142-sub', 'AGENTSflow #142', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'nova-root');
            """);

        await WriteTranscriptAsync(fx.AntigravityHomePath, "nova-root", "{\"model\":\"gemini-4-neon\"}\n");
        var wt476 = $"{fx.MobaFlowPath.Replace('\\', '/')}-wt/docs-476";
        var wt142 = $"{fx.AgentsFlowPath.Replace('\\', '/')}-wt/142";
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "327063b2-1111-4111-8111-327063b20001",
            string.Join('\n', [
                "{\"step_index\":0,\"type\":\"GENERIC\",\"content\":\"SwarmBus context: Lotse on MOBAflow #476, Hydrogen on AGENTSflow #142.\"}",
                "{\"step_index\":1,\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\",\"content\":\"Implement StatusBar Fluent 2 for MOBAflow #599 in fix/issue-599-statusbar-fluent2.\"}",
                "{\"step_index\":2,\"type\":\"CORTEX_STEP_TYPE_CODE_ACTION\",\"content\":\"" + wt476 + " abc1234 [docs/476-s5-sample-and-docs]\\n" + wt142 + " def5678 [feat/142]\"}",
                "{\"model\":\"gemini-4-hydrogen-xhigh\"}"
            ]) + "\n");
        await WriteTranscriptAsync(fx.AntigravityHomePath, "hydrogen-142-sub", "{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");

        var paths = CreatePaths(fx);
        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(paths, CancellationToken.None);

        var sub599 = Assert.Single(heads[0].ActiveSubAgents!, s => s.ShortId == "327063b2");
        Assert.Equal("mobaflow", sub599.WorkspaceId);
        Assert.Equal(599, sub599.IssueNumber);

        var sub142 = Assert.Single(heads[0].ActiveSubAgents!, s => s.ConversationId == "hydrogen-142-sub");
        Assert.Equal("agentsflow", sub142.WorkspaceId);
        Assert.Equal(142, sub142.IssueNumber);

        var source = new SourceHealth("ok", now);
        var swarmBus = new SwarmBusResponse(
            now, 0, 0, [], [], source,
            Sessions:
            [
                new SwarmBusSessionInfo(
                    WorkspaceId: "mobaflow",
                    Agent: "lotse",
                    SessionId: "lotse-476",
                    Tool: "Claude Code",
                    Model: "claude-opus-5-6",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Reviewing MOBAflow #476",
                    IssueNumber: 476,
                    Branch: "docs/476-s5-sample-and-docs",
                    RegisteredAtUtc: now.AddMinutes(-5),
                    UpdatedAtUtc: now,
                    ActivityExpiresUtc: now.AddMinutes(10))
            ]);
        var pipeline = new PipelineResponse(
            now, "all", [], [],
            [CreateIssue(599, "mobaflow"), CreateIssue(476, "mobaflow"), CreateIssue(142, "agentsflow")],
            true, null, null, source);

        var correlated = SubagentCorrelationService.CorrelatePipeline(
            pipeline,
            new MonitorsResponse(now, heads, source),
            new HygieneResponse(now, [], [], 0, source),
            swarmBus,
            multiWorkspace: null,
            defaultWorkspaceId: "mobaflow",
            now: now);

        var issue599 = Assert.Single(correlated.ActiveIssues, i => i.Number == 599 && i.WorkspaceId == "mobaflow");
        Assert.Equal(["327063b2"], issue599.ActiveSubAgents!.Select(s => s.ShortId));

        var issue476 = Assert.Single(correlated.ActiveIssues, i => i.Number == 476 && i.WorkspaceId == "mobaflow");
        Assert.DoesNotContain(issue476.ActiveSubAgents ?? [], s => s.ShortId == "327063b2");
        Assert.Contains(issue476.ActiveSubAgents ?? [], s => s.ConversationId == "lotse-476");

        var issue142 = Assert.Single(correlated.ActiveIssues, i => i.Number == 142 && i.WorkspaceId == "agentsflow");
        Assert.Equal(["hydrogen-142-sub"], issue142.ActiveSubAgents!.Select(s => s.ConversationId));
    }

    [Fact]
    public async Task SubagentExpiration_ControlledClockTransitionsActiveToRecentToInactiveIncludingAbandoned52mActivity()
    {
        using var fx = new TempDashboardFixture();
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var clock = new AdvanceableTimeProvider(t0);
        var provider = new AntigravityMonitorProvider(clock);
        var paths = CreatePaths(fx);

        void WriteSummaryRows(string sub1Status, int sub1NotFullyIdle, DateTimeOffset activityUtc)
        {
            var iso = activityUtc.ToString("O");
            var rootIso = t0.ToString("O");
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
                INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{rootIso}', '', 0, 0, '');
                INSERT INTO conversation_summaries VALUES ('327063b2-sub', 'MOBAflow #599', '{sub1Status}', '{iso}', '', {sub1NotFullyIdle}, 0, 'nova-root');
                INSERT INTO conversation_summaries VALUES ('aca87798-sub', 'MOBAflow #598', 'CASCADE_RUN_STATUS_RUNNING', '{iso}', '', 1, 0, 'nova-root');
                """);
        }

        await WriteTranscriptAsync(fx.AntigravityHomePath, "nova-root", "{\"model\":\"gemini-4-neon\"}\n");
        await WriteTranscriptAsync(fx.AntigravityHomePath, "327063b2-sub", "{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");
        await WriteTranscriptAsync(fx.AntigravityHomePath, "aca87798-sub", "{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");

        // 1. t0 + 2m: both running -> Active
        WriteSummaryRows("CASCADE_RUN_STATUS_RUNNING", 1, t0);
        clock.Advance(TimeSpan.FromMinutes(2));
        var activeHeads = await provider.GetMonitorsAsync(paths, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal("busy", activeHeads[0].State);
        Assert.Equal(2, activeHeads[0].ActiveSubAgentCount);
        Assert.All(activeHeads[0].ActiveSubAgents!, s => Assert.Equal("Active", s.Status));

        // 2. t0 + 3m activity: 327063b2 goes IDLE while aca87798 stalls in RUNNING; at t0 + 8m (5m age) -> Recent + Active
        var activityTime = t0.AddMinutes(3);
        WriteSummaryRows("CASCADE_RUN_STATUS_IDLE", 0, activityTime);
        clock.Advance(TimeSpan.FromMinutes(6)); // t0 + 8m
        var recentHeads = await provider.GetMonitorsAsync(paths, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal(1, recentHeads[0].ActiveSubAgentCount);
        Assert.Equal(1, recentHeads[0].RecentSubAgentCount);
        Assert.Equal(2, recentHeads[0].ActiveSubAgents!.Count);
        Assert.Equal("Recent", Assert.Single(recentHeads[0].ActiveSubAgents!, s => s.ShortId == "327063b2").Status);
        Assert.Equal("Active", Assert.Single(recentHeads[0].ActiveSubAgents!, s => s.ShortId == "aca87798").Status);

        // 3. t0 + 13m + 1s (10m01s after activity): both expire to inactive
        clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));
        var expiredHeads = await provider.GetMonitorsAsync(paths, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal("standby", expiredHeads[0].State);
        Assert.Equal(0, expiredHeads[0].ActiveSubAgentCount);
        Assert.Empty(expiredHeads[0].ActiveSubAgents ?? []);

        // 4. t0 + 55m (52m-old activity): never resurrects as Active or Recent
        clock.Advance(TimeSpan.FromMinutes(42));
        var longIdleHeads = await provider.GetMonitorsAsync(paths, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.Equal("standby", longIdleHeads[0].State);
        Assert.Equal(0, longIdleHeads[0].ActiveSubAgentCount);
        Assert.Empty(longIdleHeads[0].ActiveSubAgents ?? []);
    }

    private static ResolvedDashboardPaths CreatePaths(TempDashboardFixture fx) =>
        new(fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

    private static ActiveIssueInfo CreateIssue(int number, string workspaceId) =>
        new(
            Number: number,
            ItemKind: "Issue",
            Title: $"Issue #{number}",
            Url: $"https://github.com/example/{workspaceId}/issues/{number}",
            GitHubState: "OPEN",
            KanbanStatus: "In progress",
            Priority: "P1",
            Area: "telemetry",
            IssueType: "Feature",
            RiskClass: "M",
            Writer: "P3",
            LockedAreas: [],
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            LinkedPullRequests: [],
            LinkedIssues: [],
            Participants: [],
            BoardDriftReason: null,
            WorkspaceId: workspaceId);

    private static async Task WriteTranscriptAsync(string homePath, string id, string content)
    {
        var dir = Path.Combine(homePath, "brain", id, ".system_generated", "logs");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "transcript.jsonl"), content);
    }

    [Fact]
    public async Task CodexMonitorProvider_UnnamedWorkersSharingCwdAndPrefix_GetDistinctNonPromptRoles()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var updatedUnix = now.AddSeconds(-30).ToUnixTimeSeconds();
        var repoCwd = Path.Combine(fx.MobaFlowPath, "very-long-worktree-folder-name-that-would-otherwise-exceed-56-chars-easily").Replace("'", "''");
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.CodexHomePath, "state_5.sqlite"), $"""
            CREATE TABLE threads (
                id TEXT PRIMARY KEY,
                name TEXT,
                title TEXT,
                model TEXT,
                cwd TEXT,
                updated_at INTEGER NOT NULL,
                archived INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO threads (id, name, title, model, cwd, updated_at, archived)
            VALUES
                ('workerab-1111', NULL, NULL, 'gpt-6.2-sol', '{repoCwd}', {updatedUnix}, 0),
                ('workerab-2222', NULL, 'Secret prompt-derived thread title MOBAflow #599', 'gpt-6.2-sol', '{repoCwd}', {updatedUnix}, 0);
            """);

        var sessionsDayDir = Path.Combine(fx.CodexHomePath, "sessions", "2026", "12", "20");
        Directory.CreateDirectory(sessionsDayDir);
        var metaLine = System.Text.Json.JsonSerializer.Serialize(new
        {
            timestamp = "2026-12-20T11:59:00Z",
            type = "session_meta",
            payload = new { cwd = repoCwd }
        });
        var rolloutJsonl = string.Join(
            '\n',
            metaLine,
            """{"timestamp":"2026-12-20T11:59:05Z","type":"event_msg","payload":{"type":"user_message","message":"Private prompt text for MOBAflow #599"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(sessionsDayDir, "rollout-2026-12-20T11-59-00-workerab-1111.jsonl"),
            rolloutJsonl);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var monitor = await new CodexMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorAsync(paths, CancellationToken.None);

        var subAgents = Assert.IsAssignableFrom<IReadOnlyList<ActiveSubAgentInfo>>(monitor.ActiveSubAgents);
        Assert.Equal(2, subAgents.Count);
        Assert.NotEqual(subAgents[0].Role, subAgents[1].Role);
        var worker1 = Assert.Single(subAgents, s => s.ConversationId == "workerab-1111");
        Assert.Equal("mobaflow", worker1.WorkspaceId);
        Assert.Equal(599, worker1.IssueNumber);
        Assert.DoesNotContain("Private prompt text", worker1.Role, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#1111", worker1.Role, StringComparison.Ordinal);
        Assert.True(worker1.Role.Length <= 35, $"Expected role <= 35 chars so round-table keeps ID suffix, got '{worker1.Role}' ({worker1.Role.Length}).");

        var worker2 = Assert.Single(subAgents, s => s.ConversationId == "workerab-2222");
        Assert.Equal("mobaflow", worker2.WorkspaceId);
        Assert.Equal(599, worker2.IssueNumber);
        Assert.DoesNotContain("Secret prompt-derived", worker2.Role, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#2222", worker2.Role, StringComparison.Ordinal);
        Assert.True(worker2.Role.Length <= 35, $"Expected role <= 35 chars so round-table keeps ID suffix, got '{worker2.Role}' ({worker2.Role.Length}).");
    }

    [Fact]
    public async Task SubagentCorrelationService_DoesNotReparseConflictingCodexFolderFromGeneratedRole()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var updatedUnix = now.AddSeconds(-20).ToUnixTimeSeconds();
        var conflictCwd = Path.Combine(fx.RootPath, "agentsflow-issue-98").Replace("'", "''");
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.CodexHomePath, "state_5.sqlite"), $"""
            CREATE TABLE threads (
                id TEXT PRIMARY KEY,
                name TEXT,
                title TEXT,
                model TEXT,
                cwd TEXT,
                updated_at INTEGER NOT NULL,
                archived INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO threads (id, name, title, model, cwd, updated_at, archived)
            VALUES
                ('codex-conflict-0098', NULL, 'MOBAflow review', 'gpt-6.2-sol', '{conflictCwd}', {updatedUnix}, 0),
                ('codex-formatted-0098', NULL, 'Long introductory description exceeding fifty-six characters for MOBAflow Refs **#98** review', 'gpt-6.2-sol', '{fx.MobaFlowPath.Replace("'", "''")}', {updatedUnix}, 0);
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var codex = await new CodexMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorAsync(paths, CancellationToken.None);
        var subAgents = Assert.IsAssignableFrom<IReadOnlyList<ActiveSubAgentInfo>>(codex.ActiveSubAgents);
        var conflictSub = Assert.Single(subAgents, s => s.ConversationId == "codex-conflict-0098");
        Assert.Contains("agentsflow-issue-98", conflictSub.Role, StringComparison.Ordinal);
        Assert.Null(conflictSub.IssueNumber);

        var formattedSub = Assert.Single(subAgents, s => s.ConversationId == "codex-formatted-0098");
        Assert.Equal("mobaflow", formattedSub.WorkspaceId);
        Assert.Equal(98, formattedSub.IssueNumber);

        var source = new SourceHealth("ok", now);
        var pipeline = new PipelineResponse(
            now,
            "all",
            [],
            [],
            [
                CreateIssue(98, "mobaflow"),
                CreateIssue(98, "agentsflow")
            ],
            true,
            null,
            null,
            source);

        var monitors = new MonitorsResponse(now, [codex], source, null);
        var hygiene = new HygieneResponse(now, [], [], 0, source);
        var correlated = SubagentCorrelationService.CorrelatePipeline(
            pipeline, monitors, hygiene, swarmBus: null, multiWorkspace: null, "mobaflow", now);

        Assert.All(correlated.ActiveIssues, issue =>
            Assert.DoesNotContain(issue.ActiveSubAgents ?? [], a => a.ConversationId == "codex-conflict-0098"));
        var mobaIssue98 = Assert.Single(correlated.ActiveIssues, i => i.WorkspaceId == "mobaflow" && i.Number == 98);
        Assert.Contains(mobaIssue98.ActiveSubAgents ?? [], a => a.ConversationId == "codex-formatted-0098");
    }

    [Fact]
    public async Task CodexMonitorProvider_DeduplicatesExecWrapperAndReviewSubagentPair()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 20, 18, 1, 0, TimeSpan.Zero);
        var updatedUnix = now.AddMinutes(-3).ToUnixTimeSeconds();
        var repoEscaped = fx.AgentsFlowPath.Replace("'", "''");
        var sessionsDir = Path.Combine(fx.CodexHomePath, "sessions", "2026", "12", "20");
        Directory.CreateDirectory(sessionsDir);

        var rolloutPair1A = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a29457-705f-7000-8000-000000000001.jsonl");
        var rolloutPair1B = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a29457-7b2f-7000-8000-000000000002.jsonl");
        var rolloutPair2A = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a2945c-f6d6-7000-8000-000000000001.jsonl");
        var rolloutPair2B = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a2945c-fe06-7000-8000-000000000002.jsonl");
        var rolloutNonRootReview = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a2945e-2222-7000-8000-000000000002.jsonl");
        var rolloutConflictChild = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a2945f-2222-7000-8000-000000000002.jsonl");
        var rolloutWorkerA = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a29500-1111-7000-8000-000000000003.jsonl");
        var rolloutWorkerB = Path.Combine(sessionsDir, "rollout-2026-12-20T18-00-00-01a29500-2222-7000-8000-000000000004.jsonl");
        await File.WriteAllTextAsync(rolloutPair1A, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a29457-705f-7000-8000-000000000001\",\"session_id\":\"01a29457-705f-7000-8000-000000000001\",\"model\":\"gpt-6.2-sol\"}}\n");
        var largeInstructions = new string('B', 40 * 1024);
        await File.WriteAllTextAsync(
            rolloutPair1B,
            "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a29457-7b2f-7000-8000-000000000002\",\"session_id\":\"01a29457-705f-7000-8000-000000000001\",\"base_instructions\":\"" +
            largeInstructions +
            "\",\"parent_thread_id\":\"01a29457-705f-7000-8000-000000000001\",\"source\":{\"subagent\":\"review\"}}}\n");
        await File.WriteAllTextAsync(rolloutPair2A, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a2945c-f6d6-7000-8000-000000000001\",\"model\":\"gpt-6.2-sol\"}}\n");
        await File.WriteAllTextAsync(rolloutPair2B, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a2945c-fe06-7000-8000-000000000002\",\"parent_thread_id\":\"01a2945c-f6d6-7000-8000-000000000001\",\"source\":{\"subagent\":\"review\"}}}\n");
        await File.WriteAllTextAsync(rolloutNonRootReview, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a2945e-2222-7000-8000-000000000002\",\"session_id\":\"01a2945e-0000-7000-8000-000000000001\",\"parent_thread_id\":\"01a2945e-1111-7000-8000-000000000001\",\"source\":{\"subagent\":\"review\"}}}\n");
        await File.WriteAllTextAsync(rolloutConflictChild, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a2945f-2222-7000-8000-000000000002\",\"parent_thread_id\":\"01a2945f-1111-7000-8000-000000000001\",\"source\":{\"subagent\":\"review\"}}}\n");
        await File.WriteAllTextAsync(rolloutWorkerA, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a29500-1111-7000-8000-000000000003\",\"model\":\"gpt-6.2-sol\"}}\n");
        await File.WriteAllTextAsync(rolloutWorkerB, "{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a29500-2222-7000-8000-000000000004\",\"model\":\"gpt-6.2-sol\"}}\n");
        var expiredWrapperUnix = now.AddMinutes(-15).ToUnixTimeSeconds();
        var staleChildUnix = now.AddSeconds(-150).ToUnixTimeSeconds();
        var activeWrapperUnix = now.AddSeconds(-30).ToUnixTimeSeconds();

        const string reviewSubagentJson = """{"subagent":"review"}""";
        const string platoSpawnJson = """{"subagent":{"thread_spawn":{"parent_thread_id":"01a29400-0000-7000-8000-000000000000","depth":1,"agent_nickname":"Plato"}}}""";
        const string arendtSpawnJson = """{"subagent":{"thread_spawn":{"parent_thread_id":"01a29400-0000-7000-8000-000000000000","depth":1,"agent_nickname":"Arendt"}}}""";

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.CodexHomePath, "state_5.sqlite"), $"""
            CREATE TABLE threads (
                id TEXT PRIMARY KEY,
                name TEXT,
                title TEXT,
                model TEXT,
                cwd TEXT,
                rollout_path TEXT,
                source TEXT,
                updated_at INTEGER NOT NULL,
                archived INTEGER NOT NULL DEFAULT 0
            );
            INSERT INTO threads (id, name, title, model, cwd, rollout_path, source, updated_at, archived)
            VALUES
                ('01a29400-0000-7000-8000-000000000000', 'GPT-6.2 Sol', 'AGENTSflow Council', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'cli', {updatedUnix}, 0),
                ('01a29457-9999-7000-8000-000000000099', NULL, 'Review AGENTSflow #98', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'exec', {updatedUnix}, 0),
                ('01a29457-705f-7000-8000-000000000001', NULL, 'Review AGENTSflow #98', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutPair1A.Replace("'", "''")}', 'exec', {expiredWrapperUnix}, 0),
                ('01a29457-7b2f-7000-8000-000000000002', NULL, 'Review generic diff', NULL, '{repoEscaped}', '{rolloutPair1B.Replace("'", "''")}', '{reviewSubagentJson}', {updatedUnix}, 0),
                ('01a2945c-f6d6-7000-8000-000000000001', NULL, 'Review another diff', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutPair2A.Replace("'", "''")}', 'exec', {activeWrapperUnix}, 0),
                ('01a2945c-fe06-7000-8000-000000000002', NULL, 'Review another diff', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutPair2B.Replace("'", "''")}', '{reviewSubagentJson}', {staleChildUnix}, 0),
                ('01a2945d-1000-7000-8000-000000000001', NULL, '', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'exec', {updatedUnix}, 0),
                ('01a2945d-2000-7000-8000-000000000002', NULL, '', 'gpt-6.2-sol', '{repoEscaped}', NULL, '{reviewSubagentJson}', {updatedUnix}, 0),
                ('01a2945e-0000-7000-8000-000000000001', NULL, 'Unrelated root exec', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'exec', {updatedUnix}, 0),
                ('01a2945e-2222-7000-8000-000000000002', NULL, 'Sub-thread review', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutNonRootReview.Replace("'", "''")}', '{reviewSubagentJson}', {updatedUnix}, 0),
                ('01a2945f-1111-7000-8000-000000000001', NULL, 'MOBAflow #17', 'gpt-6.2-sol', NULL, NULL, 'exec', {updatedUnix}, 0),
                ('01a2945f-2222-7000-8000-000000000002', NULL, 'Issue #42', 'gpt-6.2-sol', NULL, '{rolloutConflictChild.Replace("'", "''")}', '{reviewSubagentJson}', {updatedUnix}, 0),
                ('01a29500-1111-7000-8000-000000000003', 'Plato', 'Subagent slice A', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutWorkerA.Replace("'", "''")}', '{platoSpawnJson}', {updatedUnix}, 0),
                ('01a29500-2222-7000-8000-000000000004', 'Arendt', 'Subagent slice B', 'gpt-6.2-sol', '{repoEscaped}', '{rolloutWorkerB.Replace("'", "''")}', '{arendtSpawnJson}', {updatedUnix}, 0),
                ('01a29600-1111-7000-8000-aaaa00000007', NULL, 'UUIDv7 colliding worker A', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'exec', {updatedUnix}, 0),
                ('01a29600-2222-7000-8000-bbbb00000007', NULL, 'UUIDv7 colliding worker B', 'gpt-6.2-sol', '{repoEscaped}', NULL, 'exec', {updatedUnix}, 0);
            """);

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var codex = await new CodexMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorAsync(paths, CancellationToken.None);

        // Three parent_thread_id-verified pairs collapse 2->1 each; unverified exec/review stay separate;
        // non-root review preserves unrelated root exec + two UUIDv7 colliding workers = 12 (never 15),
        // while Active-only aggregates count only pair2 (1 Active) and keep the 11 Recent threads separate (M1).
        Assert.Equal(1, codex.ActiveSubAgentCount);
        Assert.Equal(11, codex.RecentSubAgentCount);
        var subs = Assert.IsAssignableFrom<IReadOnlyList<ActiveSubAgentInfo>>(codex.ActiveSubAgents);
        Assert.Equal(12, subs.Count);
        Assert.Equal(12, subs.Select(s => s.Role).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Single(subs, s => s.ConversationId == "01a29457-9999-7000-8000-000000000099");
        Assert.Single(subs, s => s.ConversationId == "01a2945d-1000-7000-8000-000000000001");
        Assert.Single(subs, s => s.ConversationId == "01a2945d-2000-7000-8000-000000000002");
        Assert.Single(subs, s => s.ConversationId == "01a2945e-0000-7000-8000-000000000001");
        Assert.Single(subs, s => s.ConversationId == "01a2945e-2222-7000-8000-000000000002");
        var pair1 = Assert.Single(subs, s => s.ConversationId == "01a29457-7b2f-7000-8000-000000000002");
        Assert.Equal("GPT-6.2-sol", pair1.Model);
        Assert.Equal("agentsflow", pair1.WorkspaceId);
        Assert.Equal(98, pair1.IssueNumber);
        var pair2 = Assert.Single(subs, s => s.ShortId == "01a2945c");
        Assert.Equal("Active", pair2.Status);
        var conflictChild = Assert.Single(subs, s => s.ConversationId == "01a2945f-2222-7000-8000-000000000002");
        Assert.Equal(42, conflictChild.IssueNumber);
        Assert.Null(conflictChild.WorkspaceId);
        Assert.Single(subs, s => s.Role.Contains("Plato", StringComparison.Ordinal));
        Assert.Single(subs, s => s.Role.Contains("Arendt", StringComparison.Ordinal));
        Assert.Equal(1, Assert.Single(codex.ActiveSubAgentsByModel!).Value);
    }

    [Fact]
    public void AntigravityMonitorProvider_UnscopedScratchSubagentWithMobaiSwarmBusBoilerplate_ReturnsNullWorkspace()
    {
        var transcript = string.Join('\n', [
            "{\"step_index\":0,\"type\":\"GENERIC\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\nLazy:\\nbus_status\\n</mcp_servers>\\n<user_rules>Default family: MOBAflow, MONEYflow, AGENTSflow, Civitas. Legacy DB: C:\\\\Users\\\\andre\\\\AppData\\\\Local\\\\MOBAdev\\\\swarm-bus-v2.db (workspace_id=\\\"mobaflow\\\").</user_rules>\"}",
            "{\"step_index\":1,\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\n</mcp_servers>\\nCommand Working Directory: C:\\\\Users\\\\andre\\\\.gemini\\\\antigravity\\\\brain\\\\abc12345\\\\scratch\\nRun a quick Python benchmark for GPU memory via mobai-swarm-bus (MOBAdev host).\"}",
            "{\"model\":\"gemini-4-hydrogen-xhigh\"}"
        ]);

        var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
            "Scratch GPU Benchmark",
            transcript);

        Assert.Null(workspaceId);
        Assert.Null(issueNumber);
    }

    [Fact]
    public void AntigravityMonitorProvider_ScratchSubagentWorkingOnCivitasColabTrellis_AttributesToCivitas()
    {
        var transcript = string.Join('\n', [
            "{\"step_index\":0,\"type\":\"GENERIC\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\n</mcp_servers>\\n<user_rules>MOBAflow · MONEYflow · AGENTSflow · Civitas · Nucleora (MOBAdev).</user_rules>\"}",
            "{\"step_index\":1,\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\n</mcp_servers>\\nCommand Working Directory: C:\\\\Users\\\\andre\\\\.gemini\\\\antigravity\\\\brain\\\\trellis01\\\\scratch\\nRun the Colab Pro TRELLIS 3D asset generation pipeline for Civitas buildings and export GLB previews.\"}",
            "{\"model\":\"gemini-4-hydrogen-xhigh\"}"
        ]);

        var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
            "Colab Pro TRELLIS Job",
            transcript);

        Assert.Equal("civitas", workspaceId);
        Assert.Null(issueNumber);
    }

    [Fact]
    public async Task AntigravityMonitorProvider_EndToEnd_DoesNotMisattributeScratchSubagentsToMobaFlow()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);
        var activeIso = now.AddMinutes(-1).ToString("O");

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
            INSERT INTO conversation_summaries VALUES ('nova-root', 'Nova', 'CASCADE_RUN_STATUS_IDLE', '{activeIso}', '', 1, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-scratch-unscoped', 'Colab Pro Diagnostics', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'nova-root');
            INSERT INTO conversation_summaries VALUES ('sub-scratch-civitas', 'Colab TRELLIS Asset Job', 'CASCADE_RUN_STATUS_RUNNING', '{activeIso}', '', 1, 0, 'nova-root');
            """);

        await WriteTranscriptAsync(fx.AntigravityHomePath, "nova-root", "{\"model\":\"gemini-4-neon\"}\n");
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-scratch-unscoped",
            string.Join('\n', [
                "{\"step_index\":0,\"type\":\"GENERIC\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\n</mcp_servers>\\nSwarm context: MOBAflow #101, MOBAdev host.\"}",
                "{\"step_index\":1,\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\",\"content\":\"Check Colab runtime in scratch directory. MCP: mobai-swarm-bus. Family: MOBAflow, MONEYflow, AGENTSflow, Civitas.\"}",
                "{\"model\":\"gemini-4-hydrogen-xhigh\"}"
            ]) + "\n");
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-scratch-civitas",
            string.Join('\n', [
                "{\"step_index\":0,\"type\":\"GENERIC\",\"content\":\"<mcp_servers>\\n# mobai-swarm-bus\\n</mcp_servers>\\n<user_rules>MOBAflow · MOBAdev rules</user_rules>\"}",
                "{\"step_index\":1,\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\",\"content\":\"Generate Civitas medieval mill GLB via Colab Pro TRELLIS in scratch.\"}",
                "{\"model\":\"gemini-4-hydrogen-xhigh\"}"
            ]) + "\n");

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(CreatePaths(fx), CancellationToken.None);

        var unscoped = Assert.Single(heads[0].ActiveSubAgents!, s => s.ConversationId == "sub-scratch-unscoped");
        Assert.Null(unscoped.WorkspaceId);
        Assert.Null(unscoped.IssueNumber);

        var civitas = Assert.Single(heads[0].ActiveSubAgents!, s => s.ConversationId == "sub-scratch-civitas");
        Assert.Equal("civitas", civitas.WorkspaceId);
        Assert.Null(civitas.IssueNumber);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AdvanceableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
