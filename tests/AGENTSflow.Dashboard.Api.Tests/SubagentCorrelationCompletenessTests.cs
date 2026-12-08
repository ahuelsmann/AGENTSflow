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

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
