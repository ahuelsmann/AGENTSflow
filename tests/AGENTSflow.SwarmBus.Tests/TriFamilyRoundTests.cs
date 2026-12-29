using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Mcp;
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
            SolStatus: "pass", OpusStatus: "ACTIVE", GeminiStatus: "findings",
            WriterFamilies: ["Anthropic"],
            SolModel: "gpt-6.2-sol",
            RiskClass: "M"));

        // Partial update keeps the other fields.
        var partial = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "codex", GeminiStatus: "pass",
            WriterFamilies: ["Anthropic"],
            GeminiModel: "gemini-4-carbon-medium",
            RiskClass: "M"));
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
        Assert.Null(res.ProjectState.LastAuditSha);
        Assert.Null(res.ProjectState.LastAuditAtUtc);
    }

    [Fact]
    public async Task AuditingPhaseAndLastAuditMetadataRoundTripAndPersistAcrossUpdates()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var auditing = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "antigravity-gemini",
            LifecyclePhase: "AUDITING",
            RoundNumber: 1,
            SolStatus: "active",
            OpusStatus: "active",
            GeminiStatus: "active"));
        Assert.Equal("auditing", auditing.ProjectState!.LifecyclePhase);
        Assert.Null(auditing.ProjectState.LastAuditSha);
        Assert.Null(auditing.ProjectState.LastAuditAtUtc);

        // Entering auditing from review PASS must reset omitted family statuses to pending (never leak review PASS).
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "claude-opus",
            LifecyclePhase: "review",
            SolStatus: "pass",
            OpusStatus: "active",
            GeminiStatus: "pass",
            WriterFamilies: ["Anthropic"],
            SolModel: "gpt-6.2-sol",
            GeminiModel: "gemini-4-carbon-medium",
            RiskClass: "M"));
        var enteredAudit = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "antigravity-gemini",
            LifecyclePhase: "auditing"));
        Assert.Equal("auditing", enteredAudit.ProjectState!.LifecyclePhase);
        Assert.Equal("pending", enteredAudit.ProjectState.SolRoundStatus);
        Assert.Equal("pending", enteredAudit.ProjectState.OpusRoundStatus);
        Assert.Equal("pending", enteredAudit.ProjectState.GeminiRoundStatus);

        // Partial updates while already in auditing preserve peer family statuses.
        var partialAudit = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "codex",
            LifecyclePhase: "auditing",
            SolStatus: "pass",
            SolModel: "gpt-6.2-sol"));
        Assert.Equal("pass", partialAudit.ProjectState!.SolRoundStatus);
        Assert.Equal("pending", partialAudit.ProjectState.OpusRoundStatus);

        var stamped = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "antigravity-gemini",
            LifecyclePhase: "done",
            SolStatus: "pass",
            OpusStatus: "pass",
            GeminiStatus: "pass",
            LastAuditSha: "591760B",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5",
            GeminiModel: "gemini-4-carbon-medium"));
        Assert.Equal("done", stamped.ProjectState!.LifecyclePhase);
        Assert.Equal("591760b", stamped.ProjectState.LastAuditSha);
        Assert.NotNull(stamped.ProjectState.LastAuditAtUtc);

        var explicitTimestamp = new DateTimeOffset(2026, 12, 6, 21, 30, 0, TimeSpan.Zero);
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "codex", LifecyclePhase: "auditing"));
        var explicitUpdate = await store.ClaimProjectTurnAsync(new ProjectTurnClaimRequest(
            "agentsflow",
            "codex",
            LifecyclePhase: "done",
            SolStatus: "pass",
            OpusStatus: "pass",
            GeminiStatus: "pass",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5",
            GeminiModel: "gemini-4-carbon-medium",
            LastAuditSha: "7d1234b000000000000000000000000000000000",
            LastAuditAtUtc: explicitTimestamp));
        Assert.Equal("7d1234b000000000000000000000000000000000", explicitUpdate.ProjectState!.LastAuditSha);
        Assert.Equal(explicitTimestamp, explicitUpdate.ProjectState.LastAuditAtUtc);

        // Subsequent partial updates without audit fields preserve the recorded audit checkpoint.
        var followUp = await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "claude-opus", LifecyclePhase: "plan"));
        Assert.Equal("plan", followUp.ProjectState!.LifecyclePhase);
        Assert.Equal("7d1234b000000000000000000000000000000000", followUp.ProjectState.LastAuditSha);
        Assert.Equal(explicitTimestamp, followUp.ProjectState.LastAuditAtUtc);
    }

    [Theory]
    [InlineData("not-a-sha")]
    [InlineData("abc123")]
    [InlineData("--exec=evil")]
    public async Task InvalidLastAuditShaIsRejected(string badSha)
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "antigravity-gemini", LastAuditSha: badSha)));
    }

    [Fact]
    public async Task ProjectSyncPassVerdict_EnforcesWriterIndependenceAndMinimumTierFloor()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        _ = await store.ClaimProjectTurnAsync(new ProjectTurnClaimRequest("agentsflow", "claude-opus"));

        // Missing writer_families -> rejected before persisting
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "codex", LifecyclePhase: "review", SolStatus: "pass", SolModel: "gpt-6.2-sol", RiskClass: "M")));

        // Same-family writer cannot record PASS
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "claude-opus", LifecyclePhase: "review", OpusStatus: "pass", WriterFamilies: ["Anthropic"], OpusModel: "claude-opus-5-5", RiskClass: "M")));

        // Builder-tier model cannot record PASS in review or audit
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "antigravity-gemini", LifecyclePhase: "review", GeminiStatus: "pass", WriterFamilies: ["Anthropic"], GeminiModel: "gemini-4-hydrogen-xhigh", RiskClass: "M")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest("agentsflow", "claude-opus", LifecyclePhase: "auditing", OpusStatus: "pass", OpusModel: "claude-sonnet-5-6")));

        // LastAuditSha cannot bypass writer_families during review, stamp without a new PASS,
        // or let one Frontier model confirm multiple family seats during auditing.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "claude-opus",
                LifecyclePhase: "review",
                SolStatus: "pass",
                OpusStatus: "pass",
                GeminiStatus: "pass",
                LastAuditSha: "deadbeef1234567",
                ReviewerModel: "claude-opus-5-5")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "system-auditor",
                LifecyclePhase: "done",
                LastAuditSha: "deadbeef1234567")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "claude-opus",
                LifecyclePhase: "auditing",
                SolStatus: "pass",
                OpusStatus: "pass",
                GeminiStatus: "pass",
                ReviewerModel: "claude-opus-5-5")));

        // Direct review -> done transition with last_audit_sha cannot bypass writer_families via auditing path.
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow", "claude-opus", LifecyclePhase: "review"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "claude-opus",
                LifecyclePhase: "done",
                SolStatus: "pass",
                OpusStatus: "pass",
                GeminiStatus: "pass",
                SolModel: "gpt-6.2-sol",
                OpusModel: "claude-opus-5-5",
                GeminiModel: "gemini-4-carbon-medium",
                LastAuditSha: "deadbeef1234567")));

        // First audit SHA (when LastAuditSha is still null) MUST NOT reuse earlier partial PASS verdicts;
        // all three fresh Frontier PASS verdicts are required in the SHA-stamping call.
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "system-auditor",
            LifecyclePhase: "auditing",
            SolStatus: "pass",
            OpusStatus: "pass",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "system-auditor",
                LifecyclePhase: "auditing",
                GeminiStatus: "pass",
                GeminiModel: "gemini-4-carbon-medium",
                LastAuditSha: "0000000fffffff")));

        // Stamping a new audit SHA in auditing MUST NOT reuse prior SHA's PASS statuses when only 1 seat passes.
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            "agentsflow",
            "system-auditor",
            LifecyclePhase: "auditing",
            SolStatus: "pass",
            OpusStatus: "pass",
            GeminiStatus: "pass",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5",
            GeminiModel: "gemini-4-carbon-medium",
            LastAuditSha: "aaaaaaa1111111"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "agentsflow",
                "codex",
                LifecyclePhase: "auditing",
                SolStatus: "pass",
                SolModel: "gpt-6.2-sol",
                LastAuditSha: "bbbbbbb2222222")));

        // Reset back to plan/pending check on fresh workspace for unmutated state assertion.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateProjectStateAsync(
            new ProjectStateUpdateRequest(
                "mobaflow",
                "codex",
                LifecyclePhase: "review",
                SolStatus: "pass",
                SolModel: "gpt-6.2-sol",
                RiskClass: "M")));
        var freshState = (await store.GetProjectSyncAsync("mobaflow")).ProjectState;
        Assert.Null(freshState);
    }

    [Fact]
    public async Task CliRunner_ProjectSyncAndReviewClaim_ForwardGovernanceAndModelFlags()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        using var syncOut = new StringWriter();
        using var syncErr = new StringWriter();
        // Non-default RiskClass 'H' + --reviewer-model / --reviewer-family forwarding WITHOUT --sol-model precedence.
        Assert.NotEqual(0, await CliRunner.RunAsync(
            store,
            [
                "project-sync", "--action", "update", "--workspace-id", "agentsflow", "--agent", "codex",
                "--lifecycle-phase", "review", "--round-number", "2",
                "--sol-status", "pass", "--reviewer-family", "Google", "--reviewer-model", "gpt-6.2-sol",
                "--writer-families", "Anthropic", "--risk-class", "H"
            ],
            syncOut,
            syncErr,
            CancellationToken.None));

        var syncExit = await CliRunner.RunAsync(
            store,
            [
                "project-sync", "--action", "update", "--workspace-id", "agentsflow", "--agent", "codex",
                "--lifecycle-phase", "review", "--round-number", "2",
                "--sol-status", "pass", "--reviewer-family", "OpenAI", "--reviewer-model", "gpt-6.2-sol",
                "--writer-families", "Anthropic", "--risk-class", "H"
            ],
            syncOut,
            syncErr,
            CancellationToken.None);
        Assert.Equal(0, syncExit);
        Assert.Equal("pass", (await store.GetProjectSyncAsync("agentsflow")).ProjectState!.SolRoundStatus);

        using var auditErr = new StringWriter();
        using var auditOut = new StringWriter();
        Assert.Equal(0, await CliRunner.RunAsync(store, ["project-sync", "--action", "update", "--workspace-id", "agentsflow", "--agent", "system-auditor", "--lifecycle-phase", "auditing"], auditOut, auditErr, CancellationToken.None));
        Assert.Equal(0, await CliRunner.RunAsync(
            store,
            [
                "project-sync", "--action", "update", "--workspace-id", "agentsflow", "--agent", "system-auditor",
                "--lifecycle-phase", "done",
                "--sol-status", "pass", "--opus-status", "pass", "--gemini-status", "pass",
                "--sol-model", "gpt-6.2-sol", "--opus-model", "claude-opus-5-5", "--gemini-model", "gemini-4-carbon-medium",
                "--last-audit-sha", "0123456789abcdef0123456789abcdef01234567"
            ],
            auditOut,
            auditErr,
            CancellationToken.None));
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", (await store.GetProjectSyncAsync("agentsflow")).ProjectState!.LastAuditSha);

        const string headSha = "0123456789abcdef0123456789abcdef01234567";
        using var claimOut = new StringWriter();
        using var claimErr = new StringWriter();
        Assert.Equal(0, await CliRunner.RunAsync(
            store,
            ["review-claim", "--action", "claim", "--workspace-id", "agentsflow", "--agent", "codex", "--pr-number", "96", "--head-sha", headSha, "--role", "final"],
            claimOut,
            claimErr,
            CancellationToken.None));

        // Mismatched --reviewer-family must reject even when --reviewer-model matches non-writer family.
        using var badCompleteOut = new StringWriter();
        using var badCompleteErr = new StringWriter();
        Assert.NotEqual(0, await CliRunner.RunAsync(
            store,
            [
                "review-claim", "--action", "complete", "--workspace-id", "agentsflow", "--agent", "codex",
                "--pr-number", "96", "--head-sha", headSha, "--role", "final",
                "--verdict", "pass", "--writer-families", "Anthropic", "--reviewer-family", "Google", "--reviewer-model", "gpt-6.2-sol", "--risk-class", "H"
            ],
            badCompleteOut,
            badCompleteErr,
            CancellationToken.None));

        using var completeOut = new StringWriter();
        using var completeErr = new StringWriter();
        var completeExit = await CliRunner.RunAsync(
            store,
            [
                "review-claim", "--action", "complete", "--workspace-id", "agentsflow", "--agent", "codex",
                "--pr-number", "96", "--head-sha", headSha, "--role", "final",
                "--verdict", "pass", "--writer-families", "Anthropic", "--reviewer-family", "OpenAI", "--reviewer-model", "gpt-6.2-sol", "--risk-class", "H"
            ],
            completeOut,
            completeErr,
            CancellationToken.None);
        Assert.Equal(0, completeExit);
        var listed = await store.ReviewClaimAsync(new ReviewClaimRequest(Action: "list", WorkspaceId: "agentsflow", PrNumber: 96, HeadSha: headSha));
        var completed = Assert.Single(listed.Claims!);
        Assert.True(completed.SignOffVerified);
        Assert.Equal("gpt-6.2-sol", completed.ReviewerModel);
        Assert.Equal("H", completed.RiskClass);
    }
}
