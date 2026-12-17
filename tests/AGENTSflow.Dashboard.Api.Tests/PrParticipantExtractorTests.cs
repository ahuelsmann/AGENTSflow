using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class PrParticipantExtractorTests
{
    [Fact]
    public void Extract_IdentifiesWriterCooCompanionSpecialistsFinalReviewerAndCrossFamilyVerifiers()
    {
        var branch = "claude/rf09-contracts-lane";
        var body = """
            ## Summary
            RF-09 slice 2 of 3. Risk class M.
            🤖 Generated with [Claude Code](https://claude.com/claude-code)
            """;

        var comments = new List<PrCommentInput>
        {
            new("ahuelsmann", "**Go (COO, 2026-11-18 20:20 UTC)** for the corrected design note after P2 companion review."),
            new("chatgpt-codex-connector", "<!-- codex-review-state:v1 {\"code_review\":{\"has_any_findings\":false}} -->\nCodex Review: Didn't find any major issues."),
            new("ahuelsmann", "Head of UI/UX (Gemini 4 Argon) reviewed navigation clarity and layout."),
            new("ahuelsmann", "Head of AI Strategy aligned orchestration model routing."),
            new("ahuelsmann", "Final review (P1, fresh session): clean with no remaining findings."),
            new("ahuelsmann", "Cross-family verification (P2, Technical Director/Codex) on bb9b047c: PASS, no findings."),
            new("ahuelsmann", "Cross-family verification (P3, Gemini Argon): PASS, zero findings."),
            new("ahuelsmann", "COO gate: reviews clean, arming auto-merge.")
        };

        var participants = PrParticipantExtractor.Extract(branch, body, comments);

        Assert.Contains(participants, p => p.Role == "Writer" && p.Profile == "Architect" && p.Model == "Claude Opus 5.5");
        Assert.Contains(participants, p => p.Role == "COO (Steering & Gate)" && p.Profile == "Architect" && p.Status == "Approved");
        Assert.Contains(participants, p => p.Role == "Companion / Auto-Review" && p.Profile == "Systems" && p.Status == "PASS");
        Assert.Contains(participants, p => p.Role == "Companion Reviewer" && p.Profile == "Systems");
        Assert.Contains(participants, p => p.Role == "UI/UX Specialist" && p.Profile == "Creative" && p.Model == "Gemini 4 Neon");
        Assert.Contains(participants, p => p.Role == "Head of AI Strategy" && p.Profile == "Creative" && p.Model == "Gemini 4 Neon");
        Assert.Contains(participants, p => p.Role == "Final Reviewer" && p.Profile == "Architect" && p.Model == "Claude Opus 5.5" && p.Status == "PASS");
        Assert.Contains(participants, p => p.Role == "Cross-Family Verifier (TD/CPM)" && p.Profile == "Systems" && p.Model == "Sol 6.2" && p.Status == "PASS");
        Assert.Contains(participants, p => p.Role == "Cross-Family Verifier" && p.Profile == "Creative" && p.Model == "Gemini 4 Neon" && p.Status == "PASS");
    }

    [Fact]
    public void Extract_DetectsCodexRateLimitAndBlockedModelGate()
    {
        var participants = PrParticipantExtractor.Extract(
            "codex/strategy-mobaflow-kanban-board",
            "## Intent (Class L)",
            [
                new("chatgpt-codex-connector", "You have reached your Codex usage limits for code reviews."),
                new("ahuelsmann", "## Model gate: BLOCKED")
            ]);

        Assert.Contains(participants, p => p.Role == "Writer" && p.Profile == "Systems" && p.Model == "GPT-6 Astra");
        Assert.Contains(participants, p => p.Role == "Companion / Auto-Review" && p.Status == "Quota Limit");
        Assert.Contains(participants, p => p.Role == "Final Reviewer" && p.Status == "Blocked");
    }

    [Fact]
    public void Extract_UsesExplicitSliceHeaderWriterProfileEvenWhenTemplateMentionsP1ToP4()
    {
        var body = """
            ## Slice header

            - Issue: #451
            - Risk class (H/M/L): L
            - Locked areas: `.editorconfig`, `AGENTS.md`, `plans/451-formatting-baseline.md`
            - Writer: P4 slice builder (Claude)
            - Companion / review profiles (P1-P4, or none for class L): none (class L)

            🤖 Generated with [Claude Code](https://claude.com/claude-code)
            """;

        var participants = PrParticipantExtractor.Extract("claude/rf10-rules", body, []);

        var writer = Assert.Single(participants, p => p.Role == "Writer");
        Assert.Equal("Builder", writer.Profile);
        Assert.Equal("Claude Sonnet 5.5", writer.Model);
        Assert.Equal("Claude Code", writer.Tool);
        Assert.Equal("Slice Header", writer.EvidenceSource);
    }

    [Fact]
    public void ParseKanbanParticipants_ExpandsQuorumSwarmIntoWriterReviewerAndCompanion()
    {
        var participants = PrParticipantExtractor.ParseKanbanParticipants(
            "Antigravity (P3 Gemini 4 Argon + P1 Claude Opus 5.5) + Codex (P2 GPT-6.2 Sol)");

        Assert.Equal(3, participants.Count);
        Assert.Contains(participants, p => p.Role == "Writer" && p.Tool == "Antigravity" && p.Profile == "Creative" && p.Model == "Gemini 4 Neon" && p.Status == "Assigned");
        Assert.Contains(participants, p => p.Role == "Final Reviewer (Quorum)" && p.Tool == "Antigravity" && p.Profile == "Architect" && p.Model == "Claude Opus 5.5" && p.Status == "Assigned");
        Assert.Contains(participants, p => p.Role == "Quorum TD / Companion" && p.Tool == "ChatGPT Codex" && p.Profile == "Systems" && p.Model == "GPT-6.2 Sol" && p.Status == "Assigned");
    }

    [Fact]
    public void Extract_AttributesDecoupledModelFamiliesAndPreservesUnknownAndPriorityTokens()
    {
        // Decoupled: Google Gemini 4 Carbon acting in Architect final review MUST NOT become Claude Opus 5.5.
        var decoupled = PrParticipantExtractor.Extract(
            "codex/decoupled-architect-review",
            """
            - Priority: P2
            - Risk class: M
            """,
            [
                new("reviewer-user", "Final review (Architect, Gemini 4 Carbon): PASS, zero findings."),
                new("anon-user", "Final review (Systems): PASS.")
            ]);

        Assert.Contains(decoupled, p =>
            p.Role == "Final Reviewer" &&
            p.Profile == "Architect" &&
            p.Tool == "Antigravity" &&
            p.Model == "Gemini 4 Neon" &&
            p.Status == "PASS");

        // Canonical role without model/tool preserves Unknown rather than fabricating Claude/Codex.
        Assert.Contains(decoupled, p =>
            p.Role == "Cross-Family Verifier (TD/CPM)" &&
            p.Profile == "Systems" &&
            p.Tool == "Unknown" &&
            p.Model == "Unknown Model");

        // Priority: P2 must NOT turn Codex writer into Systems when header specifies Builder, and decoupled Quorum keeps model family intact.
        var quorum = PrParticipantExtractor.ParseKanbanParticipants(
            "Codex (Architect GPT-6.2 Sol) + Antigravity (Systems Gemini 4 Carbon), Priority: P2");
        Assert.Contains(quorum, p =>
            p.Role == "Writer" &&
            p.Tool == "ChatGPT Codex" &&
            p.Profile == "Architect" &&
            p.Model == "GPT-6.2 Sol");
        Assert.Contains(quorum, p =>
            p.Role == "Quorum TD / Companion" &&
            p.Tool == "Antigravity" &&
            p.Profile == "Systems" &&
            p.Model == "Gemini 4 Neon");
    }

    [Fact]
    public void Extract_FixesWriterModelSpoofingCompanionFamilyAndNegatedPassAndMarkdownPriority()
    {
        var participants = PrParticipantExtractor.Extract(
            "feature/decoupled-slice",
            """
            - Priority: **P2**
            - Writer: Antigravity (Architect · Claude Opus 5.5)
            """,
            [
                new("reviewer-a", "Systems companion (Claude Opus 5.5): PASS"),
                new("reviewer-b", "Architect companion (GPT-6.2 Sol): Reviewed"),
                new("reviewer-c", "Final review (Architect, GPT-6.2 Sol): NOT PASS — P1 finding remaining."),
                new("reviewer-d", "Systems companion: Reviewed")
            ]);

        // Writer resolves explicit Claude Opus 5.5 hosted in Antigravity, NOT Gemini 4 Argon.
        Assert.Contains(participants, p =>
            p.Role == "Writer" &&
            p.Tool == "Antigravity" &&
            p.Profile == "Architect" &&
            p.Model == "Claude Opus 5.5");

        // Companion comments derive family from stated model or Unknown, never hardcoded from role.
        Assert.Contains(participants, p =>
            p.Role == "Companion Reviewer" &&
            p.Profile == "Systems" &&
            p.Tool == "Claude Code" &&
            p.Model == "Claude Opus 5.5" &&
            p.Status == "PASS");
        Assert.Contains(participants, p =>
            p.Role == "Companion Reviewer" &&
            p.Profile == "Architect" &&
            p.Tool == "ChatGPT Codex" &&
            p.Model == "Sol 6.2");
        Assert.Contains(participants, p =>
            p.Role == "Companion Reviewer" &&
            p.Profile == "Systems" &&
            p.Tool == "Unknown" &&
            p.Model == "Unknown Model");

        // NOT PASS MUST NOT appear as PASS.
        Assert.Contains(participants, p =>
            p.Role == "Final Reviewer" &&
            p.Profile == "Architect" &&
            p.Model == "Sol 6.2" &&
            p.Status != "PASS");

        // Markdown Priority: **P2** + unstated model preserves Unknown Model without matching Systems from Priority.
        var decoupledKanban = PrParticipantExtractor.ParseKanbanParticipants(
            "Antigravity (Architect) + Codex (Creative), Priority: **P2**");
        Assert.Contains(decoupledKanban, p => p.Role == "Writer" && p.Profile == "Architect" && p.Model == "Unknown Model");
        Assert.Contains(decoupledKanban, p => p.Profile == "Creative" && p.Model == "Unknown Model");
        Assert.DoesNotContain(decoupledKanban, p => p.Profile == "Systems");

        // Round 3 edge cases:
        // 1) Model-less canonical Writer: Architect on claude/ branch preserves Unknown Model.
        // 2) Model-less P2 companion preserves Unknown Model.
        // 3) Markdown NOT **PASS** and unverified NEVER turn into PASS.
        var round3Participants = PrParticipantExtractor.Extract(
            "claude/model-less-canonical",
            "- Writer: Architect",
            [
                new("reviewer-e", "P2 companion: Reviewed"),
                new("reviewer-f", "Final review (Architect, GPT-6.2 Sol): NOT **PASS** — unverified finding.")
            ]);
        Assert.Contains(round3Participants, p => p.Role == "Writer" && p.Profile == "Architect" && p.Model == "Unknown Model");
        Assert.Contains(round3Participants, p => p.Role == "Companion Reviewer" && p.Profile == "Systems" && p.Model == "Unknown Model");
        Assert.Contains(round3Participants, p => p.Role == "Final Reviewer" && p.Profile == "Architect" && p.Status != "PASS");

        // 4) Model placed BEFORE parentheses in Kanban Quorum normalizes legacy Carbon to Gemini 4 Neon.
        var modelBeforeParens = PrParticipantExtractor.ParseKanbanParticipants(
            "GPT-6.2 Sol (Architect) + Gemini 4 Carbon (Creative)");
        Assert.Contains(modelBeforeParens, p => p.Role == "Writer" && p.Profile == "Architect" && p.Model == "GPT-6.2 Sol");
        Assert.Contains(modelBeforeParens, p => p.Profile == "Creative" && p.Model == "Gemini 4 Neon");

        // Round 4/6 edge cases:
        // 1) Companion in multi-sentence / markdown-punctuated comment does NOT inherit Final review's model or PASS.
        // 2) Legacy multiline heading ending in ':' before '**PASS**' retains PASS status.
        // 3) __NOT__ **PASS** / __NOT__ __PASS__ NEVER parse as PASS.
        var round4Participants = PrParticipantExtractor.Extract(
            "feature/r4",
            "- Writer: Codex (Systems · GPT-6.3 Astra)",
            [
                new("multi-reviewer", "P2 companion: **Reviewed!** Final review (Architect, Claude Opus 5.5): PASS"),
                new("multiline-legacy", "Final review (P1, Claude Opus 5.5):\n**PASS** — zero findings."),
                new("neg-reviewer", "Final review (Systems, GPT-6.2 Sol): __NOT__ **PASS** — finding."),
                new("neg-reviewer-2", "Cross-family verification (Creative, Gemini 4 Carbon): __NOT__ __PASS__"),
                new("formatted-followon", "P2 companion:\n**Final review (Architect, Claude Opus 5.5):** PASS"),
                new("heading-followon", "Systems companion:\n### **Final review (Creative, Gemini 4 Carbon):** PASS")
            ]);
        Assert.DoesNotContain(round4Participants, p =>
            p.Role == "Companion Reviewer" &&
            (p.Model == "Claude Opus 5.5" || p.Model == "Gemini 4 Neon" || p.Model == "Gemini 4 Carbon"));
        Assert.Contains(round4Participants, p =>
            p.Role == "Companion Reviewer" &&
            p.Profile == "Systems" &&
            p.Model == "Unknown Model" &&
            p.Status == "Reviewed");
        Assert.Contains(round4Participants, p =>
            p.Role == "Final Reviewer" &&
            p.Profile == "Architect" &&
            p.Model == "Claude Opus 5.5" &&
            p.Status == "PASS");
        Assert.Contains(round4Participants, p =>
            p.Role == "Cross-Family Verifier (TD/CPM)" &&
            p.Profile == "Systems" &&
            p.Status != "PASS");
        Assert.Contains(round4Participants, p =>
            p.Role == "Cross-Family Verifier" &&
            p.Profile == "Creative" &&
            p.Status != "PASS");
    }
}
