using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class ReviewFindingsProviderTests
{
    [Fact]
    public void SanitizeModelName_NormalizesCanonicalFrontierFamilies_AndAvoidsGuessingSpecificModelsFromBareNames()
    {
        Assert.Equal("GPT-6.2 Sol", ReviewFindingsProvider.SanitizeModelName("gpt-6.2-sol"));
        Assert.Equal("OpenAI Codex", ReviewFindingsProvider.SanitizeModelName("codex-auto-review", "codex"));
        Assert.Equal("GPT-6.3 Astra", ReviewFindingsProvider.SanitizeModelName("gpt-6.3-astra"));
        Assert.Equal("GPT-6.3 Astra", ReviewFindingsProvider.SanitizeModelName("gpt-6.2-astra"));
        Assert.Equal("GPT-OSS 120B", ReviewFindingsProvider.SanitizeModelName("gpt-oss-120b"));
        Assert.Equal("GPT-OSS 120B", ReviewFindingsProvider.SanitizeModelName("antigravity-gpt-oss-120b"));
        Assert.Equal("Claude Opus 5.5", ReviewFindingsProvider.SanitizeModelName("claude-opus-5-5"));
        Assert.Equal("Claude Opus 5.5", ReviewFindingsProvider.SanitizeModelName("<synthetic>", "claude-opus-p1-final"));
        Assert.Equal("Claude Fable 5.2 (Deprecated)", ReviewFindingsProvider.SanitizeModelName("Claude Fable 5.2"));
        Assert.Equal("Gemini 4 Neon", ReviewFindingsProvider.SanitizeModelName("gemini-4-argon"));
        Assert.Equal("Gemini 4 Neon", ReviewFindingsProvider.SanitizeModelName("gemini-4-carbon"));
        Assert.Equal("Gemini", ReviewFindingsProvider.SanitizeModelName(null, "antigravity-gemini"));
        Assert.Equal("Claude", ReviewFindingsProvider.SanitizeModelName("claude"));
        Assert.Equal("Unknown Model", ReviewFindingsProvider.SanitizeModelName("maintainer", null));
        Assert.Equal("Unknown Model", ReviewFindingsProvider.SanitizeModelName("<synthetic>", null));

        Assert.True(ReviewFindingsProvider.IsPassVerdict("VERDICT: PASS\nNo High or Medium findings found."));
        Assert.False(ReviewFindingsProvider.IsPassVerdict("VERDICT: FAIL\nNo High or Medium findings were resolved."));
    }

    [Fact]
    public async Task GetFindingsAsync_AggregatesSourcesWithAccurateAttribution_ExcludesWriterSessions_AndRejectsFalsePasses()
    {
        using var fx = new TempDashboardFixture();
        var swarmDbPath = Path.Combine(fx.RootPath, "appdata", "swarm-bus-v2.db");
        var now = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);

        var store = new SwarmBusStore(swarmDbPath, new SwarmBusStoreOptions { TimeProvider = new FixedTimeProvider(now.AddMinutes(-20)) });
        await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus-p1-final",
            To: "all",
            Topic: "review-changes",
            Body: "P1 final #137 CHANGES.\n- Medium: Z21 assignment list is not refreshed after undo/redo.\n- Low: Subscriber exceptions swallowed in Raise.",
            IssueNumber: 137,
            WorkspaceId: "mobaflow"));

        var passStore = new SwarmBusStore(swarmDbPath, new SwarmBusStoreOptions { TimeProvider = new FixedTimeProvider(now.AddMinutes(-5)) });
        await passStore.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus-p1-final",
            To: "all",
            Topic: "review-pass",
            Body: "P1 final #137 round 2: PASS. Both Mediums are fixed and tested.",
            IssueNumber: 137,
            WorkspaceId: "mobaflow"));

        await passStore.SendMessageAsync(new SwarmSendRequest(
            From: "gemini-4-carbon",
            To: "all",
            Topic: "review-findings",
            Body: "P2 read-only code review for MOBAflow #38:\n1. [High] Non-atomic state mutation in RestoreState leaves partial sites.\n2. [Medium] Uncaught ArgumentException in QuickLoadAsync.",
            IssueNumber: 38,
            WorkspaceId: "mobaflow"));

        // Sender fallback ("reviewer-bot" -> Unknown Model -> reads "Reviewed-By: GPT-6.2 Sol")
        await passStore.SendMessageAsync(new SwarmSendRequest(
            From: "reviewer-bot",
            To: "all",
            Topic: "review-changes",
            Body: "Reviewed-By: GPT-6.2 Sol\nVerdict #55: Claude Opus 5.5 note verified, remaining issue:\n- Medium: All tests pass locally, but cache lock contention still leaks stale state.",
            IssueNumber: 55,
            WorkspaceId: "mobaflow"));

        // Non-verdict noise ("bypass" topic, "Release build: PASS", "Sol: PASS, Opus: pending", "Previous verdict: PASS")
        var followUpStore = new SwarmBusStore(swarmDbPath, new SwarmBusStoreOptions { TimeProvider = new FixedTimeProvider(now.AddMinutes(-1)) });
        await followUpStore.SendMessageAsync(new SwarmSendRequest(
            From: "gpt-6.2-sol",
            To: "all",
            Topic: "review-bypass",
            Body: "Note on #55:\nRelease build: PASS\nSol: PASS, Opus: pending\nPrevious verdict: PASS",
            IssueNumber: 55,
            WorkspaceId: "mobaflow"));

        await passStore.ReviewFindingAsync(new ReviewFindingRequest(
            Action: "record",
            Repo: "example/MOBAflow",
            IssueNumber: 85,
            ModelFamily: "GPT-6.2 Sol",
            Role: "P2 Architecture Reviewer",
            Severity: "high",
            Category: "Security",
            Summary: "Enforce physical containment before opening JSONL review ledger files.",
            Status: "open",
            Round: 1,
            WorkspaceId: "mobaflow"));

        // Codex read-only review (Astra) + unfinished second turn (must NOT steal completed turn) + root non-object JSON
        var codexSessionDir = Path.Combine(fx.CodexHomePath, "sessions", "2026", "12", "09");
        Directory.CreateDirectory(codexSessionDir);
        var codexWt = Path.Combine(fx.RootPath, "MOBAflow-wt", "issue-85-review-findings");
        await File.WriteAllLinesAsync(Path.Combine(codexSessionDir, "rollout-85.jsonl"), [
            "[123]",
            "\"scalar\"",
            JsonSerializer.Serialize(new { type = 123, payload = new { broken = true } }),
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { cwd = codexWt, model_provider = "openai" } }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = "turn-1", model = "gpt-6.3-astra", sandbox_policy = new { type = "read-only" } } }),
            JsonSerializer.Serialize(new
            {
                type = "event_msg",
                timestamp = now.AddMinutes(-2).ToString("O"),
                payload = new
                {
                    type = "task_complete",
                    turn_id = "turn-1",
                    last_agent_message = "**P2 verdict — Changes required.**\n### Medium\n- **Thread safety gap in snapshot cache.** Refresh path needs synchronization.\n### Nit\n- **Minor label wording polish.**"
                }
            }),
            JsonSerializer.Serialize(new
            {
                type = "event_msg",
                timestamp = now.AddMinutes(-1).ToString("O"),
                payload = new
                {
                    type = "task_complete",
                    turn_id = "unmatched-turn",
                    last_agent_message = "VERDICT: PASS\nNo High or Medium findings found."
                }
            }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = "turn-2", model = "gpt-6.2-sol", sandbox_policy = new { type = "read-only" } } })
        ]);

        // Write-capable Codex writer session in #55 worktree MUST be excluded!
        var writerWt55 = Path.Combine(fx.RootPath, "MOBAflow-wt", "issue-55-lock-fix");
        await File.WriteAllLinesAsync(Path.Combine(codexSessionDir, "rollout-55-writer.jsonl"), [
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { cwd = writerWt55, model_provider = "openai" } }),
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = "w-1", model = "gpt-6.2-sol", sandbox_policy = new { type = "workspace-write" } } }),
            JsonSerializer.Serialize(new
            {
                type = "event_msg",
                timestamp = now.ToString("O"),
                payload = new { type = "task_complete", turn_id = "w-1", last_agent_message = "VERDICT: PASS\nFixed all issues." }
            })
        ]);

        // Claude read-only review for #39 + Claude writer handoff for #55 (must be excluded!)
        var claudeProjectDir = Path.Combine(fx.ClaudeHomePath, "projects", "test-proj");
        Directory.CreateDirectory(claudeProjectDir);
        var claudeWt = Path.Combine(fx.RootPath, "MOBAflow-wt", "issue-39-visual-polish");
        await File.WriteAllLinesAsync(Path.Combine(claudeProjectDir, "claude-39.jsonl"), [
            JsonSerializer.Serialize(new { cwd = claudeWt }),
            JsonSerializer.Serialize(new
            {
                type = "assistant",
                timestamp = now.AddMinutes(-10).ToString("O"),
                message = new
                {
                    model = "claude-opus-5-5",
                    content = new[]
                    {
                        new
                        {
                            type = "text",
                            text = "## Verdict: FINDINGS (not PASS)\n### High\n- **Save compatibility regression on v1 worlds.** Existing saves fail restore.\n### Low\n- **Camera clamp margin can clip tooltip.**"
                        }
                    }
                }
            })
        ]);

        await File.WriteAllLinesAsync(Path.Combine(claudeProjectDir, "claude-55-writer.jsonl"), [
            JsonSerializer.Serialize(new { cwd = writerWt55 }),
            JsonSerializer.Serialize(new
            {
                type = "assistant",
                timestamp = now.ToString("O"),
                message = new
                {
                    model = "claude-opus-5-5",
                    content = new[] { new { type = "text", text = "Fixed M1-M3 findings and verified PASS. Ready for review." } }
                }
            })
        ]);

        // Mock git log closing #39 + trailer on #40, plus Revert "Closes #55" & bare "(#55)" which must NOT close #55
        var seenGitLogArgs = new List<IReadOnlyList<string>>();
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "git" && args.Contains("log"))
            {
                seenGitLogArgs.Add(args);
                var recordSep = '\u001E';
                var unitSep = '\u001F';
                var gitOutput =
                    $"abc1234567890{unitSep}2026-12-09T19:55:00Z{unitSep}feat(polish): visual calm & bounds (Closes #39){unitSep}{recordSep}" +
                    $"rev1234567890{unitSep}2026-12-09T19:58:00Z{unitSep}Revert \"fix: something (Closes #55)\"{unitSep}{recordSep}" +
                    $"rev2345678901{unitSep}2026-12-09T19:59:00Z{unitSep}revert: undo fix (Closes #55){unitSep}{recordSep}" +
                    $"badts12345678{unitSep}not-a-timestamp{unitSep}fix: undated commit (Closes #55){unitSep}{recordSep}" +
                    $"bbb1234567890{unitSep}2026-12-09T19:54:00Z{unitSep}chore: partial slice (#55){unitSep}{recordSep}" +
                    $"def9876543210{unitSep}2026-12-09T19:50:00Z{unitSep}feat(ui): inspector upgrades (Closes #40){unitSep}Review-Finding: Gemini 4 Carbon | Medium | UI/UX | fixed | Prevent duplicate context card flicker on empty tile.{recordSep}";
                return new CommandResult(0, gitOutput, string.Empty);
            }

            return new CommandResult(1, string.Empty, "unexpected");
        });

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            GitHubRepository = "example/MOBAflow",
            WorkspaceId = "mobaflow",
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = swarmDbPath
        };
        var provider = new ReviewFindingsProvider(runner, new FixedTimeProvider(now));

        var snapshot = await provider.GetFindingsAsync(options, options.ResolvePaths(), swarmBus: null, CancellationToken.None);

        Assert.Equal("ok", snapshot.Source.Status);
        Assert.Equal(6, snapshot.Issues.Count);

        var issue55 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 55);
        Assert.Equal(1, issue55.OpenCount); // Writer sessions, Revert, bypass topic, and Release build: PASS must NOT close #55!
        Assert.Contains("GPT-6.2 Sol", issue55.ModelFamilies); // Resolved from Reviewed-By header!
        Assert.DoesNotContain("Claude Opus 5.5", issue55.ModelFamilies);

        var issue85 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 85);
        Assert.Equal(3, issue85.TotalCount);
        Assert.Contains("GPT-6.2 Sol", issue85.ModelFamilies);
        Assert.Contains("GPT-6.3 Astra", issue85.ModelFamilies); // Unfinished turn-2 Sol did not overwrite turn-1 Astra!

        var issue137 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 137);
        Assert.Equal(2, issue137.FixedCount);
        Assert.Equal(0, issue137.OpenCount);

        var issue39 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 39);
        Assert.Equal(2, issue39.FixedCount);
        Assert.NotEmpty(seenGitLogArgs);
        Assert.All(seenGitLogArgs, args => Assert.Equal("--no-optional-locks", args[0]));
    }

    [Fact]
    public async Task GetFindingsAsync_ReadsLedgersBeyond1000Lines_AndEnforcesPerIssueCap()
    {
        using var fx = new TempDashboardFixture();
        var swarmDbPath = Path.Combine(fx.RootPath, "appdata", "swarm-bus-v2.db");
        Directory.CreateDirectory(Path.GetDirectoryName(swarmDbPath)!);

        var ledgerPath = SwarmBusStore.ResolveReviewFindingsLedgerPath(swarmDbPath);
        var lines = new List<string> { "{not-valid-json" };
        var now = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 1050; i++)
        {
            lines.Add(JsonSerializer.Serialize(new ReviewFindingRecord(
                Id: $"rf-{i:D4}",
                Repo: "example/MOBAflow",
                IssueNumber: i <= 1025 ? 99 : 100,
                ModelFamily: "GPT-6.2 Sol",
                Role: "Cross-Family Reviewer",
                Severity: i <= 3 || i == 1050 ? "high" : "low",
                Category: "Testing",
                Summary: $"Bounded finding #{i:D4} verifying >1000 line streaming & cap.",
                Status: "open",
                Round: 1,
                TimestampUtc: now.AddMinutes(-i),
                WorkspaceId: "mobaflow")));
        }

        await File.WriteAllLinesAsync(ledgerPath, lines);

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((_, _) => new CommandResult(1, string.Empty, "no git"));
        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            GitHubRepository = "example/MOBAflow",
            WorkspaceId = "mobaflow",
            ClaudeHomePath = Path.Combine(fx.RootPath, "missing-claude"),
            CodexHomePath = Path.Combine(fx.RootPath, "missing-codex"),
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = swarmDbPath
        };
        var provider = new ReviewFindingsProvider(runner, new FixedTimeProvider(now));

        var snapshot = await provider.GetFindingsAsync(options, options.ResolvePaths(), swarmBus: null, CancellationToken.None);
        var issue99 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 99);
        Assert.Equal(ReviewFindingsProvider.MaxFindingsPerIssue, issue99.TotalCount);
        Assert.Equal(3, issue99.HighCount);

        var issue100 = Assert.Single(snapshot.Issues, i => i.IssueNumber == 100);
        Assert.Equal(ReviewFindingsProvider.MaxFindingsPerIssue, issue100.TotalCount);
        Assert.Equal(1, issue100.HighCount);
    }

    [Fact]
    public async Task ReviewFindingsEndpoint_ReturnsOkAndAttachesFindingsToSnapshot()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "CHANGELOG.md"), "# Changelog\n\n## [4.10.0] - 2026-12-09\n");

        var swarmDbPath = Path.Combine(fx.RootPath, "appdata", "swarm-bus-v2.db");
        var store = new SwarmBusStore(swarmDbPath);
        await store.ReviewFindingAsync(new ReviewFindingRequest(
            Action: "record",
            Repo: "example/MOBAflow",
            IssueNumber: 47,
            ModelFamily: "Claude Opus 5.5",
            Severity: "medium",
            Category: "Architecture",
            Summary: "Ensure workspace isolation before reading board state.",
            Status: "open",
            Round: 1,
            WorkspaceId: "mobaflow"));

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && args.Contains("pr")) return new CommandResult(0, "[]", string.Empty);
            if (fileName == "gh" && (args.Contains("project") || args.Contains("graphql"))) return new CommandResult(1, string.Empty, "no scope");
            if (fileName == "git" && args.Contains("worktree")) return new CommandResult(0, string.Empty, string.Empty);
            return new CommandResult(1, string.Empty, "none");
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:GitHubRepository"] = "example/MOBAflow",
                        ["Dashboard:WorkspaceId"] = "mobaflow",
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath,
                        ["Dashboard:SwarmBusDbPath"] = swarmDbPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var res = await client.GetAsync("/api/review-findings");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<ReviewFindingsResponse>();
        Assert.NotNull(body);
        Assert.Equal(1, body.Summary.TotalFindings);
        var issue47 = Assert.Single(body.Issues);
        Assert.Equal(47, issue47.IssueNumber);
        Assert.Contains("Claude Opus 5.5", issue47.ModelFamilies);
    }

    private sealed class FixedTimeProvider(DateTimeOffset fixedNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => fixedNow;
    }
}
