using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class CodexSubagentTests
{
    [Fact]
    public async Task CodexMonitorProvider_ExposesActiveAndRecentSubAgentsWithParsedProjectAndIssue()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.CodexHomePath, "state_5.sqlite");
        var now = DateTimeOffset.UtcNow;
        var activeEpoch = now.AddSeconds(-20).ToUnixTimeSeconds();
        var recentEpoch = now.AddMinutes(-4).ToUnixTimeSeconds();

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE threads (id TEXT PRIMARY KEY, name TEXT, model TEXT, archived INTEGER, updated_at INTEGER);
            INSERT INTO threads VALUES ('t-standing', 'GPT-6.2 Sol', 'gpt-6.2-sol', 0, {activeEpoch});
            INSERT INTO threads VALUES ('sub-civitas-63', 'AGENTSflow Civitas #63 Async/Parallelism & Galaxy Demo Engineer', 'gpt-6.3-astra', 0, {activeEpoch});
            INSERT INTO threads VALUES ('sub-mobaflow-321', 'MOBAflow #321 TrackPlan Bench', 'gpt-6.3-astra', 0, {activeEpoch});
            INSERT INTO threads VALUES ('sub-recent-91', 'AGENTSflow #91 Declutter Review', 'gpt-6.2-sol', 0, {recentEpoch});
            INSERT INTO threads VALUES ('foreign-nexti-12', 'NEXTi #12 Unrelated Repo Login', 'gpt-6.2-sol', 0, {activeEpoch});
            """);

        var provider = new CodexMonitorProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var monitor = await provider.GetMonitorAsync(paths, CancellationToken.None);

        Assert.Equal(2, monitor.ActiveSubAgentCount);
        Assert.Equal(1, monitor.RecentSubAgentCount);
        Assert.Equal(2, monitor.ActiveSubAgentsByModel!["GPT-6.3-astra"]);
        Assert.False(monitor.ActiveSubAgentsByModel.ContainsKey("GPT-6.2-sol"));
        Assert.NotNull(monitor.ActiveSubAgents);
        Assert.Equal(3, monitor.ActiveSubAgents!.Count);
        Assert.DoesNotContain(monitor.ActiveSubAgents, s => s.ConversationId == "foreign-nexti-12");

        var summary = AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService.ComputeActiveAgentsSummary([monitor]);
        Assert.Equal(2, summary.ActiveSubAgentsTotal);
        Assert.Equal(1, summary.RecentSubAgentsTotal);
        Assert.Equal(2, Assert.Single(summary.SubAgentsByModel!, m => m.Model == "GPT-6.3-astra").Count);
        Assert.Equal(0, summary.SubAgentsByModel!.First(m => m.Model == "GPT-6.2-sol").Count);

        var activeSub = Assert.Single(monitor.ActiveSubAgents, s => s.ConversationId == "sub-civitas-63");
        Assert.Equal("GPT-6.3-astra", activeSub.Model);
        Assert.Equal("Builder", activeSub.Profile);
        Assert.Equal("civitas", activeSub.WorkspaceId);
        Assert.Equal(63, activeSub.IssueNumber);
        Assert.Equal("Active", activeSub.Status);
        Assert.Equal("Codex", activeSub.EvidenceSource);

        var namedMobaWorker = Assert.Single(monitor.ActiveSubAgents, s => s.ConversationId == "sub-mobaflow-321");
        Assert.Equal("mobaflow", namedMobaWorker.WorkspaceId);
        Assert.Equal(321, namedMobaWorker.IssueNumber);
        Assert.Equal("Active", namedMobaWorker.Status);

        var recentSub = Assert.Single(monitor.ActiveSubAgents, s => s.ConversationId == "sub-recent-91");
        Assert.Equal("GPT-6.2-sol", recentSub.Model);
        Assert.Equal("agentsflow", recentSub.WorkspaceId);
        Assert.Equal(91, recentSub.IssueNumber);
        Assert.Equal("Recent", recentSub.Status);
    }

    [Fact]
    public async Task CodexMonitorProvider_DoesNotPromoteIssueScopedAgentsflowWorkerToStandingMonitorWhenStandingMissing()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.CodexHomePath, "state_5.sqlite");
        var activeEpoch = DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeSeconds();

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE threads (id TEXT PRIMARY KEY, name TEXT, model TEXT, archived INTEGER, updated_at INTEGER);
            INSERT INTO threads VALUES ('sub-agentsflow-91', 'AGENTSflow #91 Declutter Review', 'gpt-6.3-astra', 0, {activeEpoch});
            """);

        var provider = new CodexMonitorProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var monitor = await provider.GetMonitorAsync(paths, CancellationToken.None);

        Assert.Equal(1, monitor.ActiveSubAgentCount);
        var worker = Assert.Single(monitor.ActiveSubAgents!);
        Assert.Equal("sub-agentsflow-91", worker.ConversationId);
        Assert.Equal("agentsflow", worker.WorkspaceId);
        Assert.Equal(91, worker.IssueNumber);
    }

    [Theory]
    [InlineData(300, 300, "standby", 0, 0)]
    [InlineData(300, 15, "busy", 1, 1)]
    [InlineData(15, 15, "busy", 1, 2)]
    public async Task CodexMonitorProvider_WithoutStandingThread_OnlyActiveWorkersMakeTheCardBusy(
        int firstAgeSeconds,
        int secondAgeSeconds,
        string expectedState,
        int expectedSessions,
        int expectedActiveSubAgents)
    {
        using var fx = new TempDashboardFixture();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.CodexHomePath, "state_5.sqlite"), $"""
            CREATE TABLE threads (id TEXT PRIMARY KEY, name TEXT, model TEXT, archived INTEGER, updated_at INTEGER);
            INSERT INTO threads VALUES ('sub-a', 'AGENTSflow #91 Review', 'gpt-6.3-astra', 0, {now - firstAgeSeconds});
            INSERT INTO threads VALUES ('sub-b', 'AGENTSflow #98 Review', 'gpt-6.3-astra', 0, {now - secondAgeSeconds});
            """);
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var monitor = await new CodexMonitorProvider().GetMonitorAsync(paths, CancellationToken.None);

        Assert.Equal(expectedState, monitor.State);
        Assert.Equal(expectedSessions, monitor.ActiveSessionCount);
        Assert.Equal(expectedActiveSubAgents, monitor.ActiveSubAgentCount);
        Assert.Equal(2, monitor.ActiveSubAgents!.Count);
    }
}
