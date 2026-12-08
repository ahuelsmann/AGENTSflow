using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Mcp;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class FinishWorkTests
{
    [Fact]
    public async Task FinishWork_ReleasesAgentLocksIdlesSessionUpdatesPhaseAndReleasesLeadAtomically()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        await store.StartWorkAsync(new SwarmStartWorkRequest(
            Agent: "codex",
            Paths: ["src/Core", "src/Mcp"],
            PrNumber: 78,
            WorkspaceId: "agentsflow"));
        await store.ClaimLocksAsync(new LockClaimRequest(
            Agent: "claude-opus",
            Paths: ["docs/architecture.md"],
            WorkspaceId: "agentsflow"));

        await store.ClaimProjectTurnAsync(new ProjectTurnClaimRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            ActiveGoal: "Issue #78",
            CurrentSlice: "Live telemetry",
            Tool: "codex-cli",
            Model: "gpt-6.2-sol",
            State: "building",
            Activity: "Implementing bus_finish_work",
            IssueNumber: 78,
            Branch: "feat/78-live-swarm-telemetry",
            LifecyclePhase: "implement"));

        clock.Advance(TimeSpan.FromMinutes(3));

        var result = await store.FinishWorkAsync(new SwarmFinishWorkRequest(
            Agent: "codex",
            WorkspaceId: "agentsflow",
            LifecyclePhase: "review",
            Decision: "Pillar 1 ready for review",
            SessionAction: "idle",
            ReleaseLead: true));

        Assert.True(result.Ok);
        Assert.Equal("agentsflow", result.WorkspaceId);
        Assert.Equal("codex", result.Agent);
        Assert.Equal(2, result.ReleasedLockCount);
        var remaining = Assert.Single(result.RemainingLocks);
        Assert.Equal("claude-opus", remaining.Agent);

        Assert.Equal("idle", result.SessionAction);
        Assert.True(result.SessionChanged);
        Assert.NotNull(result.Session);
        Assert.Equal("idle", result.Session!.State);
        Assert.Equal("idle", result.Session.EffectiveState);
        Assert.Null(result.Session.ActivityExpiresUtc);
        Assert.Null(result.Session.Activity);

        Assert.True(result.LeadReleased);
        Assert.True(result.ProjectStateUpdated);
        Assert.Equal("codex", result.PreviousLeadAgent);
        Assert.NotNull(result.ProjectState);
        Assert.Equal("review", result.ProjectState!.LifecyclePhase);
        Assert.False(result.ProjectState.IsLeadActive);
        Assert.Null(result.ProjectState.LeadAgent);
        Assert.Contains("Pillar 1 ready for review", result.ProjectState.Decisions);
    }

    [Fact]
    public async Task FinishWork_UnregistersSessionPreservesForeignLeadAndSupportsCli()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        store.ClaimProjectTurn(new ProjectTurnClaimRequest(
            WorkspaceId: "agentsflow",
            Agent: "claude-opus",
            ActiveGoal: "Orchestrate #78",
            LifecyclePhase: "implement"));

        store.UpsertSession(new AgentSessionUpsertRequest(
            WorkspaceId: "agentsflow",
            Agent: "subagent-78",
            Tool: "antigravity",
            Model: "Gemini 4 Hydrogen",
            State: "building",
            Activity: "Issue #78",
            IssueNumber: 78));
        store.ClaimLocks(new LockClaimRequest(
            Agent: "subagent-78",
            Paths: ["src/AGENTSflow.Dashboard.Api"],
            WorkspaceId: "agentsflow"));

        // Worker cleans up its own locks/session while foreign active lead protects workspace-wide project_state.
        var subResult = store.FinishWork(new SwarmFinishWorkRequest(
            Agent: "subagent-78",
            WorkspaceId: "agentsflow",
            LifecyclePhase: "done",
            Decision: "Should not overwrite foreign lead",
            SessionAction: "unregister",
            ReleaseLead: true));

        Assert.True(subResult.Ok);
        Assert.Equal(1, subResult.ReleasedLockCount);
        Assert.Empty(subResult.RemainingLocks);
        Assert.Equal("unregister", subResult.SessionAction);
        Assert.True(subResult.SessionChanged);
        Assert.Null(subResult.Session);
        Assert.False(subResult.LeadReleased);
        Assert.False(subResult.ProjectStateUpdated);
        Assert.Contains("lead_held_by_other", subResult.ProjectStateNotice);
        Assert.Equal("claude-opus", subResult.ProjectState!.LeadAgent);
        Assert.True(subResult.ProjectState.IsLeadActive);
        Assert.Equal("implement", subResult.ProjectState.LifecyclePhase);
        Assert.DoesNotContain("Should not overwrite foreign lead", subResult.ProjectState.Decisions);

        var sessionsAfter = store.ListSessions("agentsflow");
        Assert.DoesNotContain(sessionsAfter.Sessions, s => s.Agent == "subagent-78");

        // Once lead lease expires, CLI finish-work updates workspace project_state cleanly.
        clock.Advance(TimeSpan.FromMinutes(SwarmBusConstants.DefaultLeadTurnTtlMinutes + 1));
        store.ClaimLocks(new LockClaimRequest(
            Agent: "cli-worker",
            Paths: ["scripts/Install-SwarmGitHooks.ps1"],
            WorkspaceId: "agentsflow"));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await CliRunner.RunAsync(
            store,
            [
                "finish-work",
                "--agent", "cli-worker",
                "--workspace-id", "agentsflow",
                "--lifecycle-phase", "review",
                "--decision", "CLI finish-work verified"
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("projectStateUpdated").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("releasedLockCount").GetInt32());
        Assert.Equal("review", doc.RootElement.GetProperty("projectState").GetProperty("lifecyclePhase").GetString());
    }

    [Fact]
    public void FinishWork_RejectsInvalidLockFiltersAndPreservesExistingState()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        store.ClaimProjectTurn(new ProjectTurnClaimRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            ActiveGoal: "Guard #78",
            State: "building",
            LifecyclePhase: "implement"));
        store.ClaimLocks(new LockClaimRequest(
            Agent: "codex",
            Paths: ["src/AGENTSflow.SwarmBus.Core"],
            PrNumber: 78,
            WorkspaceId: "agentsflow"));

        Assert.Throws<ArgumentException>(() => store.FinishWork(new SwarmFinishWorkRequest(
            Agent: "codex",
            WorkspaceId: "agentsflow",
            Paths: [" "],
            LifecyclePhase: "done")));

        Assert.Throws<ArgumentOutOfRangeException>(() => store.FinishWork(new SwarmFinishWorkRequest(
            Agent: "codex",
            WorkspaceId: "agentsflow",
            PrNumber: 0,
            LifecyclePhase: "done")));

        var locksAfter = store.ListLocks("agentsflow");
        Assert.Single(locksAfter);
        var syncAfter = store.GetProjectSync("agentsflow", "codex");
        Assert.Equal("implement", syncAfter.ProjectState!.LifecyclePhase);
        Assert.True(syncAfter.ProjectState.IsLeadActive);
        var session = Assert.Single(syncAfter.Sessions);
        Assert.Equal("building", session.EffectiveState);

        // Stale run A (expected_session_id: "run-a") cannot tear down newer run B ("run-b").
        store.UpsertSession(new AgentSessionUpsertRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            SessionId: "run-b",
            State: "building"));
        var staleFinish = store.FinishWork(new SwarmFinishWorkRequest(
            Agent: "codex",
            WorkspaceId: "agentsflow",
            LifecyclePhase: "done",
            ExpectedSessionId: "run-a"));

        Assert.False(staleFinish.Ok);
        Assert.Equal(0, staleFinish.ReleasedLockCount);
        Assert.False(staleFinish.SessionChanged);
        Assert.False(staleFinish.ProjectStateUpdated);
        Assert.Equal("session_mismatch", staleFinish.ProjectStateNotice);
        Assert.Single(store.ListLocks("agentsflow"));
        Assert.Equal("building", store.ListSessions("agentsflow").Sessions[0].EffectiveState);
    }
}
