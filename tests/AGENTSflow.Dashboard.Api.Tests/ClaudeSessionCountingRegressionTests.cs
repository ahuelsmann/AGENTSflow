using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 finding 1 / C3: named Claude sessions (for example "Lotse") count for the Claude card when
/// their cwd sits in a configured repository or its sibling "&lt;repo&gt;-wt" worktree folder, and a fresh SwarmBus
/// heartbeat marks the Claude card active even without a busy session file.
/// </summary>
public sealed class ClaudeSessionCountingRegressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ClaudeMonitorProvider_NamedSessionsInRepoOrSiblingWorktreeFolder_AreCountedAndForeignSessionsIgnored()
    {
        using var fx = new TempDashboardFixture();
        var sessionsDir = Path.Combine(fx.ClaudeHomePath, "sessions");
        Directory.CreateDirectory(sessionsDir);

        WriteSession(sessionsDir, "11111111-1111-1111-1111-111111111111", "Lotse", "busy",
            Path.Combine(fx.MobaFlowPath, "src"), Now.AddSeconds(-20));
        WriteSession(sessionsDir, "22222222-2222-2222-2222-222222222222", "Lotse Review", "idle",
            Path.Combine(fx.MobaFlowPath + "-wt", "fix-issue-98"), Now.AddMinutes(-1));
        // Busy sessions outside every configured repository must neither count as sessions nor as sub-agents.
        WriteSession(sessionsDir, "33333333-3333-3333-3333-333333333333", "Private Notes", "busy",
            Path.Combine(fx.RootPath, "Unrelated"), Now.AddSeconds(-10));
        WriteSession(sessionsDir, "44444444-4444-4444-4444-444444444444", "Lookalike", "busy",
            Path.Combine(fx.MobaFlowPath + "-wtx", "other"), Now.AddSeconds(-5));

        var monitor = await new ClaudeMonitorProvider(new FixedTimeProvider(Now))
            .GetMonitorAsync(CreatePaths(fx), TimeSpan.FromMinutes(5), CancellationToken.None);

        Assert.Equal(2, monitor.ActiveSessionCount);
        Assert.Equal("busy", monitor.State);
        Assert.Equal(0, monitor.ActiveSubAgentCount);
        Assert.Equal(Now.AddSeconds(-20), monitor.LastActivityUtc);
    }

    [Fact]
    public void ClaudeMonitorProvider_IsPathUnderConfiguredWorkspace_MatchesRepoAndWorktreeSiblingOnPathBoundaries()
    {
        using var fx = new TempDashboardFixture();
        var paths = CreatePaths(fx);

        Assert.True(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(fx.MobaFlowPath, paths));
        Assert.True(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(Path.Combine(fx.MobaFlowPath, "src", "App"), paths));
        Assert.True(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(Path.Combine(fx.MobaFlowPath + "-wt", "fix-1"), paths));
        Assert.True(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(Path.Combine(fx.AgentsFlowPath + "-wt", "fix-2"), paths));
        // Monitored sibling product checkouts and their worktree folders next to the configured repositories.
        Assert.True(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(Path.Combine(fx.RootPath, "Civitas-wt", "feat-x"), paths));

        Assert.False(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(fx.MobaFlowPath + "-wtx", paths));
        Assert.False(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(fx.MobaFlowPath + "Other", paths));
        Assert.False(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(Path.Combine(fx.RootPath, "Unrelated"), paths));
        Assert.False(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(string.Empty, paths));
        Assert.False(ClaudeMonitorProvider.IsPathUnderConfiguredWorkspace(null, paths));
    }

    [Fact]
    public async Task ClaudeMonitorProvider_FreshSwarmBusHeartbeatWithoutSessionFiles_MakesClaudeCardBusy()
    {
        using var fx = new TempDashboardFixture();
        var provider = new ClaudeMonitorProvider(new FixedTimeProvider(Now));
        var paths = CreatePaths(fx);

        var baseline = await provider.GetMonitorAsync(paths, TimeSpan.FromMinutes(5), swarmBusSessions: null, CancellationToken.None);
        Assert.Equal("idle", baseline.State);

        var heartbeat = CreateHeartbeat("lotse", "Claude Code", "building", Now.AddSeconds(-30), Now.AddMinutes(4));
        var monitor = await provider.GetMonitorAsync(paths, TimeSpan.FromMinutes(5), [heartbeat], CancellationToken.None);

        Assert.Equal("busy", monitor.State);
        Assert.Equal(1, monitor.ActiveSessionCount);
        Assert.Equal(Now.AddSeconds(-30), monitor.LastActivityUtc);
        Assert.Equal("Claude Opus 5.6", monitor.Model);
    }

    [Fact]
    public async Task ClaudeMonitorProvider_FreshSwarmBusHeartbeat_PromotesIdleWorkspaceSessionToBusy()
    {
        using var fx = new TempDashboardFixture();
        var sessionsDir = Path.Combine(fx.ClaudeHomePath, "sessions");
        Directory.CreateDirectory(sessionsDir);
        WriteSession(sessionsDir, "55555555-5555-5555-5555-555555555555", "Lotse", "idle",
            Path.Combine(fx.MobaFlowPath + "-wt", "fix-issue-98"), Now.AddMinutes(-3));

        var provider = new ClaudeMonitorProvider(new FixedTimeProvider(Now));
        var paths = CreatePaths(fx);

        var idle = await provider.GetMonitorAsync(paths, TimeSpan.FromMinutes(5), swarmBusSessions: null, CancellationToken.None);
        Assert.Equal(1, idle.ActiveSessionCount);
        Assert.NotEqual("busy", idle.State);

        var heartbeat = CreateHeartbeat("claude-opus", "Claude Code", "testing", Now.AddSeconds(-15), Now.AddMinutes(2));
        var busy = await provider.GetMonitorAsync(paths, TimeSpan.FromMinutes(5), [heartbeat], CancellationToken.None);

        Assert.Equal("busy", busy.State);
        Assert.Equal(1, busy.ActiveSessionCount);
        Assert.Equal(Now.AddSeconds(-15), busy.LastActivityUtc);
    }

    [Fact]
    public async Task ClaudeMonitorProvider_IdleExpiredOrForeignHeartbeats_DoNotMakeClaudeCardBusy()
    {
        using var fx = new TempDashboardFixture();
        var provider = new ClaudeMonitorProvider(new FixedTimeProvider(Now));
        var paths = CreatePaths(fx);

        IReadOnlyList<SwarmBusSessionInfo> ignored =
        [
            CreateHeartbeat("lotse", "Claude Code", "idle", Now.AddSeconds(-10), Now.AddMinutes(4)),
            CreateHeartbeat("claude-opus", "Claude Code", "building", Now.AddSeconds(-10), Now.AddSeconds(-1)),
            CreateHeartbeat("claude-opus", "Claude Code", "building", Now.AddMinutes(-30), Now.AddMinutes(4)),
            CreateHeartbeat("codex-sol", "Codex", "building", Now.AddSeconds(-10), Now.AddMinutes(4)),
            CreateHeartbeat("AiSwarmX Monitor", "Claude Code", "building", Now.AddSeconds(-10), Now.AddMinutes(4))
        ];

        var monitor = await provider.GetMonitorAsync(paths, TimeSpan.FromMinutes(5), ignored, CancellationToken.None);

        Assert.Equal("idle", monitor.State);
        Assert.Equal(0, monitor.ActiveSessionCount);
    }

    private static SwarmBusSessionInfo CreateHeartbeat(
        string agent,
        string tool,
        string state,
        DateTimeOffset updatedAtUtc,
        DateTimeOffset? activityExpiresUtc) => new(
            WorkspaceId: "agentsflow",
            Agent: agent,
            SessionId: $"{agent}-session",
            Tool: tool,
            Model: "claude-opus-5-6",
            State: state,
            EffectiveState: state,
            Activity: "Issue #98 regression tests",
            IssueNumber: 98,
            Branch: "fix/issue-98-dashboard-audit-fixes",
            RegisteredAtUtc: updatedAtUtc.AddMinutes(-10),
            UpdatedAtUtc: updatedAtUtc,
            ActivityExpiresUtc: activityExpiresUtc);

    private static void WriteSession(
        string sessionsDir,
        string sessionId,
        string name,
        string status,
        string cwd,
        DateTimeOffset updatedAtUtc)
    {
        var escapedCwd = cwd.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(sessionsDir, $"{sessionId}.json"),
            $$"""{ "sessionId": "{{sessionId}}", "name": "{{name}}", "status": "{{status}}", "cwd": "{{escapedCwd}}", "updatedAt": {{updatedAtUtc.ToUnixTimeMilliseconds()}} }""");
    }

    private static ResolvedDashboardPaths CreatePaths(TempDashboardFixture fx) => new(
        fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
        fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
