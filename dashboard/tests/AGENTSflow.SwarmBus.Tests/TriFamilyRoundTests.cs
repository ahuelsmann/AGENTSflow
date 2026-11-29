using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class TriFamilyRoundTests
{
    [Fact]
    public async Task ProjectStateDefaultsToPlanRoundOnePending()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var res = await store.ClaimProjectTurnAsync(new ProjectTurnClaimRequest("agentsflow", "claude-opus"));

        var state = res.ProjectState!;
        Assert.Equal("plan", state.LifecyclePhase);
        Assert.Equal(1, state.RoundNumber);
        Assert.Equal("pending", state.SolRoundStatus);
        Assert.Equal("pending", state.OpusRoundStatus);
        Assert.Equal("pending", state.GeminiRoundStatus);
    }

    [Fact]
    public async Task UpdateRoundFieldsAreMergedAndPersistedAcrossLeadClaims()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "claude-opus",
            LifecyclePhase: "review", RoundNumber: 2,
            SolStatus: "pass", OpusStatus: "ACTIVE", GeminiStatus: "findings"));

        // Partial update keeps the other fields.
        var partial = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "codex", GeminiStatus: "pass"));
        Assert.Equal("review", partial.ProjectState!.LifecyclePhase);
        Assert.Equal(2, partial.ProjectState.RoundNumber);
        Assert.Equal("pass", partial.ProjectState.SolRoundStatus);
        Assert.Equal("active", partial.ProjectState.OpusRoundStatus);
        Assert.Equal("pass", partial.ProjectState.GeminiRoundStatus);

        // Lead claims without round fields do not reset the round.
        var claim = await store.ClaimProjectTurnAsync(new ProjectTurnClaimRequest("agentsflow", "antigravity-gemini"));
        Assert.Equal("review", claim.ProjectState!.LifecyclePhase);
        Assert.Equal(2, claim.ProjectState.RoundNumber);

        var listed = await store.ListProjectStatesAsync("agentsflow");
        Assert.Equal(2, listed.Projects.Single().RoundNumber);
        Assert.Equal("pass", listed.Projects.Single().SolRoundStatus);
    }

    [Theory]
    [InlineData("bogus", null, null)]
    [InlineData(null, "bogus", null)]
    [InlineData(null, null, "bogus")]
    public async Task InvalidRoundValuesAreRejected(string? phase, string? solStatus, string? geminiStatus)
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "claude-opus", LifecyclePhase: phase, SolStatus: solStatus, GeminiStatus: geminiStatus)));
    }

    [Fact]
    public async Task RoundNumberBelowOneIsRejected()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "claude-opus", RoundNumber: 0)));
    }

    [Fact]
    public async Task LegacyProjectStateTableIsMigratedWithRoundColumns()
    {
        using var fx = new TempBusFixture();
        TempBusFixture.ExecuteRawSql(fx.DbPath, """
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL
            );
            INSERT INTO project_state (workspace_id, active_goal, updated_at_utc, updated_by)
            VALUES ('agentsflow', 'Legacy goal', '2026-11-01T00:00:00.0000000+00:00', 'codex');
            """);

        var store = fx.CreateStore();
        var res = await store.GetProjectSyncAsync("agentsflow");

        Assert.Equal("Legacy goal", res.ProjectState!.ActiveGoal);
        Assert.Equal("plan", res.ProjectState.LifecyclePhase);
        Assert.Equal(1, res.ProjectState.RoundNumber);
        Assert.Equal("pending", res.ProjectState.SolRoundStatus);
    }
}
