using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.FlowDeck;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

[Collection("EnvVarTests")]
public sealed class FlowDeckAdaptersAndGuardTests
{
    // The first Node.js start on a cold Windows CI runner took 2 to 5 seconds, sometimes more than 8.
    private static readonly TimeSpan ProcessStartTimeout = TimeSpan.FromSeconds(45);

    [Fact]
    public void WorktreeBoundaryGuard_AcceptsIsolatedGitFileWorktree_AndRejectsPrimaryCheckoutJunctionsAndBadSlugs()
    {
        using var fx = new TempBusFixture();
        var repoRoot = Path.Combine(fx.RootPath, "repo");
        Directory.CreateDirectory(repoRoot);
        Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));

        // 1. Primary checkout at repoRoot (.git is a directory) -> rejected as isolated worktree
        Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateIsolatedWorktree(
            repoRoot,
            repoRoot,
            out _,
            out _,
            out var rootErr));
        Assert.NotNull(rootErr);

        // 2. Valid isolated worktree: <repoRoot>/artifacts/worktrees/70-slice-5 with .git FILE -> accepted
        var validWorktree = Path.Combine(repoRoot, "artifacts", "worktrees", "70-slice-5");
        Directory.CreateDirectory(validWorktree);
        File.WriteAllText(Path.Combine(validWorktree, ".git"), "gitdir: ../../../.git/worktrees/70-slice-5\n");

        var (validatedPath, slug) = FlowDeckWorktreeBoundaryGuard.EnsureIsolatedWorktree(validWorktree, repoRoot);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(validWorktree)), validatedPath);
        Assert.Equal("70-slice-5", slug);

        // Single-argument overload infers <repoRoot> and validates identically
        var (inferredPath, inferredSlug) = FlowDeckWorktreeBoundaryGuard.EnsureIsolatedWorktree(validWorktree);
        Assert.Equal(validatedPath, inferredPath);
        Assert.Equal("70-slice-5", inferredSlug);

        // 3. Worktree directory whose .git is a DIRECTORY (primary checkout clone) -> strictly refused!
        var primaryInWorktrees = Path.Combine(repoRoot, "artifacts", "worktrees", "fake-primary");
        Directory.CreateDirectory(Path.Combine(primaryInWorktrees, ".git"));
        Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateIsolatedWorktree(
            primaryInWorktrees,
            repoRoot,
            out _,
            out _,
            out var primaryErr));
        Assert.Contains("primary checkout", primaryErr!, StringComparison.OrdinalIgnoreCase);

        // 4. Null, empty, NUL, and invalid worktree slugs -> rejected
        Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateWorkingDirectory(null, null, out _, out _));
        Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateWorkingDirectory("   ", null, out _, out _));
        Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateWorkingDirectory(repoRoot + "\0bad", null, out _, out _));

        foreach (var badSlug in new[] { "UPPERCASE", "-leading-dash", "has_underscore", new string('a', 65) })
        {
            Assert.False(FlowDeckWorktreeBoundaryGuard.IsValidWorktreeSlug(badSlug));
            var badDir = Path.Combine(repoRoot, "artifacts", "worktrees", badSlug);
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, ".git"), "gitdir: ../../../.git/worktrees/x\n");
            Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateIsolatedWorktree(badDir, repoRoot, out _, out _, out _));
        }

        // 5. Reparse point (directory junction/symlink) on target or ancestor -> rejected
        var outsideDir = Path.Combine(fx.RootPath, "outside-target");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, ".git"), "gitdir: /elsewhere\n");

        var junctionWorktree = Path.Combine(repoRoot, "artifacts", "worktrees", "junction-wt");
        if (TryCreateDirectoryLinkOrAssertOnWindows(junctionWorktree, outsideDir))
        {
            Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateIsolatedWorktree(
                junctionWorktree,
                repoRoot,
                out _,
                out _,
                out var junctionErr));
            Assert.Contains("reparse point", junctionErr!, StringComparison.OrdinalIgnoreCase);

            Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateWorkingDirectory(
                junctionWorktree,
                repoRoot,
                out _,
                out _));
        }

        var junctionRepoRoot = Path.Combine(fx.RootPath, "junction-repo-root");
        if (TryCreateDirectoryLinkOrAssertOnWindows(junctionRepoRoot, repoRoot))
        {
            var wtViaLinkedRoot = Path.Combine(junctionRepoRoot, "artifacts", "worktrees", "70-slice-5");
            Assert.False(FlowDeckWorktreeBoundaryGuard.TryValidateIsolatedWorktree(
                wtViaLinkedRoot,
                junctionRepoRoot,
                out _,
                out _,
                out _));
        }
    }

    [Fact]
    public void EnvironmentScrubber_AndModelAllowlist_EnforceZeroEuroBudgetAndBanClaudeFable()
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ANTHROPIC_API_KEY"] = "dummy-anthropic-marker",
            ["openai_api_key"] = "dummy-openai-marker",
            ["Gemini_Api_Key"] = "dummy-gemini-marker",
            ["GOOGLE_API_KEY"] = "dummy-google-marker",
            ["PATH"] = "/usr/bin",
            ["AGENTSFLOW_SWARM_WORKSPACE"] = "agentsflow",
        };

        var removed = FlowDeckProcessEnvironmentScrubber.Scrub(env);
        Assert.Equal(4, removed);
        Assert.Equal(2, env.Count);
        Assert.True(env.ContainsKey("PATH"));
        Assert.True(env.ContainsKey("AGENTSFLOW_SWARM_WORKSPACE"));

        // Verify all 8 approved models succeed
        Assert.Equal(8, FlowDeckModelAllowlist.ApprovedModels.Count);
        foreach (var approved in new[]
                 {
                     "gpt-6.2-sol",
                     "GPT-6.3 Astra",
                     "claude-opus-5-6",
                     "Claude Sonnet 5.6",
                     "claude-haiku-4-5",
                     "Gemini 4 Neon",
                     "gemini-4-hydrogen-xhigh",
                     "gpt-oss-120b",
                 })
        {
            var spec = FlowDeckModelAllowlist.EnsureAllowed(approved);
            Assert.False(string.IsNullOrWhiteSpace(spec.CanonicalId));
        }

        // Legacy Gemini 4 Carbon and Neon variant identifiers normalize onto Gemini 4 Neon (never forbidden)
        foreach (var neonAlias in new[]
                 {
                     "Gemini 4 Carbon",
                     "gemini-4-carbon-medium",
                     "gemini-4-carbon",
                     "Gemini 4 Argon",
                     "gemini-4-argon",
                     "gemini-4-neon",
                     "gemini-pro-orchestrator-neon",
                     "Orchestrator (Neon)",
                 })
        {
            var neonSpec = FlowDeckModelAllowlist.EnsureAllowed(neonAlias);
            Assert.Equal("gemini-4-neon", neonSpec.CanonicalId);
            Assert.Equal("Gemini 4 Neon", neonSpec.DisplayName);
            Assert.Equal("gemini", neonSpec.Family);
        }

        // Legacy GPT-6.2 Astra identifiers normalize onto canonical GPT-6.3 Astra
        foreach (var legacyAstra in new[] { "GPT-6.2 Astra", "gpt-6.2-astra", "GPT-6.2-astra" })
        {
            var astraSpec = FlowDeckModelAllowlist.EnsureAllowed(legacyAstra);
            Assert.Equal("gpt-6.3-astra", astraSpec.CanonicalId);
            Assert.Equal("GPT-6.3 Astra", astraSpec.DisplayName);
            Assert.Equal("openai", astraSpec.Family);
        }

        // Superseded Claude 5.5 identifiers normalize onto the 5.6 models
        foreach (var (legacyClaude, expectedId) in new[]
                 {
                     ("Opus 5.5", "claude-opus-5-6"),
                     ("Claude Opus 5.5", "claude-opus-5-6"),
                     ("Antigravity Opus 5.5", "claude-opus-5-6"),
                     ("claude-opus-5-5", "claude-opus-5-6"),
                     ("Sonnet 5.5", "claude-sonnet-5-6"),
                     ("Claude Sonnet 5.5", "claude-sonnet-5-6"),
                     ("claude-sonnet-5-5", "claude-sonnet-5-6"),
                 })
        {
            Assert.Equal(expectedId, FlowDeckModelAllowlist.EnsureAllowed(legacyClaude).CanonicalId);
        }

        // Prohibited (ONLY Claude Fable 5.2) & legacy GPT superseded models must throw ArgumentException
        foreach (var banned in new[]
                 {
                     "Claude Fable 5.2",
                     "claude-fable-5-2",
                     "GPT-6 Astra",
                     "GPT-6.1 Sol",
                 })
        {
            Assert.Throws<ArgumentException>(() => FlowDeckModelAllowlist.EnsureAllowed(banned));
        }
    }

    [Fact]
    public async Task ClaudeAndCodexAdapters_StreamNdjson_TolerateMalformedLines_PassPromptViaStdin_AndScrubApiKeys()
    {
        using var fx = new TempBusFixture();
        var (repoRoot, worktreePath) = CreateIsolatedWorktreeFixture(fx.RootPath, "70-cli-stream");

        var fakeClaudeMjs = Path.Combine(fx.RootPath, "fake-claude.mjs");
        await File.WriteAllTextAsync(fakeClaudeMjs, """
            let stdinText = '';
            process.stdin.setEncoding('utf8');
            for await (const chunk of process.stdin) {
              stdinText += chunk;
            }
            const leakedKeys = ['ANTHROPIC_API_KEY', 'OPENAI_API_KEY', 'GEMINI_API_KEY', 'GOOGLE_API_KEY']
              .filter(k => Object.keys(process.env).some(ek => ek.toUpperCase() === k && process.env[ek]));
            console.log(JSON.stringify({
              type: 'system',
              subtype: 'init',
              args: process.argv.slice(2),
              leakedKeys
            }));
            console.log('<<<MALFORMED_NDJSON_LINE_NOT_VALID_JSON>>>');
            console.log(JSON.stringify({
              type: 'assistant',
              message: { content: [{ type: 'tool_use', name: 'Read', input: { file_path: 'README.md' } }] }
            }));
            console.log(JSON.stringify({
              type: 'user',
              message: { content: [{ type: 'tool_result', content: 'ok' }] }
            }));
            console.log(JSON.stringify({
              type: 'stream_event',
              event: { delta: { type: 'text_delta', text: 'Reviewed: ' + stdinText.trim() } }
            }));
            console.log(JSON.stringify({
              type: 'result',
              subtype: 'success',
              is_error: false,
              result: 'Reviewed: ' + stdinText.trim()
            }));
            """);

        var fakeCodexMjs = Path.Combine(fx.RootPath, "fake-codex.mjs");
        await File.WriteAllTextAsync(fakeCodexMjs, """
            let stdinText = '';
            process.stdin.setEncoding('utf8');
            for await (const chunk of process.stdin) {
              stdinText += chunk;
            }
            const leakedKeys = ['ANTHROPIC_API_KEY', 'OPENAI_API_KEY', 'GEMINI_API_KEY', 'GOOGLE_API_KEY']
              .filter(k => Object.keys(process.env).some(ek => ek.toUpperCase() === k && process.env[ek]));
            console.log(JSON.stringify({ type: 'thread.started', args: process.argv.slice(2), leakedKeys }));
            console.log('{truncated_bad_jsonl');
            console.log(JSON.stringify({ type: 'item.started', item: { type: 'command_execution', command: 'rg foo' } }));
            console.log(JSON.stringify({ type: 'item.completed', item: { type: 'command_execution', exit_code: 0 } }));
            console.log(JSON.stringify({ type: 'item.completed', item: { type: 'agent_message', text: 'Codex plan: ' + stdinText.length } }));
            """);

        var savedAnthropic = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        var savedOpenAi = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        var savedGemini = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        var savedGoogle = Environment.GetEnvironmentVariable("GOOGLE_API_KEY");

        try
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "parent-env-anthropic-dummy");
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", "parent-env-openai-dummy");
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", "parent-env-gemini-dummy");
            Environment.SetEnvironmentVariable("GOOGLE_API_KEY", "parent-env-google-dummy");

            // 1. Verify ClaudeStreamJsonTurnAdapter
            var claudeAdapter = new ClaudeStreamJsonTurnAdapter(new ClaudeStreamJsonTurnAdapterOptions
            {
                ExecutablePath = fakeClaudeMjs,
                ExtraEnvironment = new Dictionary<string, string?>
                {
                    ["anthropic_api_key"] = "extra-env-attempt",
                },
            });

            var claudeEvents = new List<AgentTurnEvent>();
            var claudeRes = await claudeAdapter.ExecuteTurnAsync(
                new AgentTurnRequest(
                    TurnId: "turn-claude-1",
                    ThreadId: "thr-1",
                    WorkspaceId: "agentsflow",
                    TargetAgentId: "claude-opus",
                    Mode: "review",
                    PromptMarkdown: "Check concurrency invariants",
                    WorkingDirectory: worktreePath,
                    RepositoryRootPath: repoRoot,
                    Model: "Opus 5.6",
                    RequireIsolatedWorktree: true),
                (ev, _) =>
                {
                    claudeEvents.Add(ev);
                    return ValueTask.CompletedTask;
                });

            Assert.Equal("completed", claudeRes.Status);
            Assert.Equal(0, claudeRes.ExitCode);
            Assert.Equal("Reviewed: Check concurrency invariants", claudeRes.SummaryMarkdown);

            // Verify malformed line produced an error event without crashing subsequent tool_call/tool_result/text_delta
            Assert.Contains(claudeEvents, static e => e.Kind == "error" && e.PayloadJson.Contains("Malformed NDJSON", StringComparison.Ordinal));
            Assert.Contains(claudeEvents, static e => e.Kind == "tool_call");
            Assert.Contains(claudeEvents, static e => e.Kind == "tool_result");
            Assert.Contains(claudeEvents, static e => e.Kind == "text_delta");

            // Verify CLI flags and zero leaked *_API_KEY env vars inside child process
            var initStatus = Assert.Single(claudeEvents, static e => e.Kind == "status" && e.PayloadJson.Contains("\"subtype\":\"init\"", StringComparison.Ordinal));
            using (var initDoc = JsonDocument.Parse(initStatus.PayloadJson))
            {
                Assert.Empty(initDoc.RootElement.GetProperty("leakedKeys").EnumerateArray());
                var passedArgs = initDoc.RootElement.GetProperty("args").EnumerateArray().Select(static x => x.GetString()!).ToArray();
                Assert.Equal(ClaudeStreamJsonTurnAdapter.BuildCliArguments("claude-opus-5-6"), passedArgs);
            }

            // 2. Verify CodexExecTurnAdapter with large stdin prompt (exceeding Windows 32 KiB argv limit!)
            var largePrompt = "Plan architecture slice:\n" + new string('P', 40_000);
            var codexAdapter = new CodexExecTurnAdapter(new CodexExecTurnAdapterOptions
            {
                ExecutablePath = fakeCodexMjs,
                ExtraEnvironment = new Dictionary<string, string?>
                {
                    ["OPENAI_API_KEY"] = "extra-env-openai-attempt",
                },
            });

            var codexEvents = new List<AgentTurnEvent>();
            var codexRes = await codexAdapter.ExecuteTurnAsync(
                new AgentTurnRequest(
                    TurnId: "turn-codex-1",
                    ThreadId: "thr-1",
                    WorkspaceId: "agentsflow",
                    TargetAgentId: "codex",
                    Mode: "plan",
                    PromptMarkdown: largePrompt,
                    WorkingDirectory: worktreePath,
                    RepositoryRootPath: repoRoot,
                    Model: "GPT-6.3 Astra",
                    RequireIsolatedWorktree: true),
                (ev, _) =>
                {
                    codexEvents.Add(ev);
                    return ValueTask.CompletedTask;
                });

            Assert.Equal("completed", codexRes.Status);
            Assert.Equal(0, codexRes.ExitCode);
            Assert.Equal($"Codex plan: {largePrompt.Length}", codexRes.SummaryMarkdown);
            Assert.Contains(codexEvents, static e => e.Kind == "error" && e.PayloadJson.Contains("Malformed JSONL", StringComparison.Ordinal));
            Assert.Contains(codexEvents, static e => e.Kind == "tool_call");
            Assert.Contains(codexEvents, static e => e.Kind == "tool_result");

            var codexInit = Assert.Single(codexEvents, static e => e.Kind == "status" && e.PayloadJson.Contains("thread.started", StringComparison.Ordinal));
            using var codexDoc = JsonDocument.Parse(codexInit.PayloadJson);
            Assert.Empty(codexDoc.RootElement.GetProperty("leakedKeys").EnumerateArray());
            var codexArgs = codexDoc.RootElement.GetProperty("args").EnumerateArray().Select(static x => x.GetString()!).ToArray();
            Assert.Equal(["exec", "--json", "--sandbox", "read-only", "-m", "gpt-6.3-astra", "-"], codexArgs);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", savedAnthropic);
            Environment.SetEnvironmentVariable("OPENAI_API_KEY", savedOpenAi);
            Environment.SetEnvironmentVariable("GEMINI_API_KEY", savedGemini);
            Environment.SetEnvironmentVariable("GOOGLE_API_KEY", savedGoogle);
        }
    }

    [Fact]
    public async Task Cancellation_KillsEntireChildAndGrandchildProcessTree()
    {
        using var fx = new TempBusFixture();
        var (repoRoot, worktreePath) = CreateIsolatedWorktreeFixture(fx.RootPath, "70-cancel-tree");

        var treeScriptPath = Path.Combine(fx.RootPath, "fake-tree-claude.mjs");
        await File.WriteAllTextAsync(treeScriptPath, """
            import { spawn } from 'node:child_process';
            process.stdin.resume();
            const child = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000);'], {
              stdio: 'ignore'
            });
            console.log(JSON.stringify({
              type: 'system',
              parentPid: process.pid,
              grandchildPid: child.pid
            }));
            await new Promise(resolve => setTimeout(resolve, 60000));
            """);

        var adapter = new ClaudeStreamJsonTurnAdapter(new ClaudeStreamJsonTurnAdapterOptions
        {
            ExecutablePath = treeScriptPath,
        });

        using var cts = new CancellationTokenSource(ProcessStartTimeout * 2);
        var pidsReported = new TaskCompletionSource<(int ParentPid, int GrandchildPid)>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = adapter.ExecuteTurnAsync(
            new AgentTurnRequest(
                TurnId: "turn-cancel-1",
                ThreadId: "thr-cancel",
                WorkspaceId: "agentsflow",
                TargetAgentId: "claude-opus",
                Mode: "review",
                PromptMarkdown: "Long running turn",
                WorkingDirectory: worktreePath,
                RepositoryRootPath: repoRoot,
                RequireIsolatedWorktree: true),
            (ev, _) =>
            {
                using var doc = JsonDocument.Parse(ev.PayloadJson);
                if (doc.RootElement.TryGetProperty("grandchildPid", out var gcProp))
                {
                    pidsReported.TrySetResult((
                        doc.RootElement.GetProperty("parentPid").GetInt32(),
                        gcProp.GetInt32()));
                }

                return ValueTask.CompletedTask;
            },
            cts.Token);

        var (parentPid, grandchildPid) = await pidsReported.Task.WaitAsync(ProcessStartTimeout);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);

        // Both child and grandchild processes must exit promptly after Kill(entireProcessTree: true).
        await WaitForProcessExitAsync(parentPid, TimeSpan.FromSeconds(5));
        await WaitForProcessExitAsync(grandchildPid, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Cancellation_WhenProcessExitsConcurrentlyWithEof_StillThrowsOperationCanceledException()
    {
        using var fx = new TempBusFixture();
        var (repoRoot, worktreePath) = CreateIsolatedWorktreeFixture(fx.RootPath, "70-cancel-eof-race");

        var exitEarlyScriptPath = Path.Combine(fx.RootPath, "fake-exit-early.mjs");
        await File.WriteAllTextAsync(exitEarlyScriptPath, """
            console.log(JSON.stringify({ type: 'system', pid: process.pid }));
            process.exit(1);
            """);

        foreach (var adapter in new IAgentTurnAdapter[]
                 {
                     new ClaudeStreamJsonTurnAdapter(new ClaudeStreamJsonTurnAdapterOptions { ExecutablePath = exitEarlyScriptPath }),
                     new CodexExecTurnAdapter(new CodexExecTurnAdapterOptions { ExecutablePath = exitEarlyScriptPath }),
                 })
        {
            using var cts = new CancellationTokenSource(ProcessStartTimeout * 2);
            var pidSeen = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseEvent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var runTask = adapter.ExecuteTurnAsync(
                new AgentTurnRequest(
                    TurnId: $"turn-eof-{adapter.AdapterId}",
                    ThreadId: "thr-eof-race",
                    WorkspaceId: "agentsflow",
                    TargetAgentId: adapter.AdapterId,
                    Mode: "review",
                    PromptMarkdown: "Trigger exit-vs-cancel race",
                    WorkingDirectory: worktreePath,
                    RepositoryRootPath: repoRoot,
                    RequireIsolatedWorktree: true),
                async (ev, _) =>
                {
                    using var doc = JsonDocument.Parse(ev.PayloadJson);
                    if (doc.RootElement.TryGetProperty("pid", out var pidProp))
                    {
                        pidSeen.TrySetResult(pidProp.GetInt32());
                        await releaseEvent.Task;
                    }
                },
                cts.Token);

            var pid = await pidSeen.Task.WaitAsync(ProcessStartTimeout);
            await WaitForProcessExitAsync(pid, TimeSpan.FromSeconds(5));
            await cts.CancelAsync();
            releaseEvent.TrySetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
        }
    }

    [Fact]
    public async Task Coordinator_EnforcesGlobalSemaphore3Cap_PerFamilyCap1_CoalescesEvents_AndFinalizesAggregateExceptions()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var readModel = new SqliteSwarmBusReadModel();
        var (repoRoot, worktreePath) = CreateIsolatedWorktreeFixture(fx.RootPath, "70-coord");

        // 1. Verify AntigravityStatusTurnAdapter coarse non-streaming dispatch
        var agyAdapter = new AntigravityStatusTurnAdapter(store);
        Assert.False(agyAdapter.Capabilities.Streaming);

        // 2. Verify global SemaphoreSlim(3, 3) cap across 5 distinct families + per-family cap of 1
        var activeGlobal = 0;
        var maxObservedGlobal = 0;
        var activeSameFamily = 0;
        var maxObservedSameFamily = 0;
        var enteredCount = 0;
        var threeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var adapters = new ConcurrentDictionary<string, IAgentTurnAdapter>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i <= 5; i++)
        {
            var family = $"family-{i}";
            adapters[$"agent-{i}"] = new DelegateTurnAdapter($"adapter-{i}", family, async (req, onEvent, ct) =>
            {
                var nowActive = Interlocked.Increment(ref activeGlobal);
                UpdateMax(ref maxObservedGlobal, nowActive);
                if (Interlocked.Increment(ref enteredCount) == 3)
                {
                    threeEntered.TrySetResult();
                }

                try
                {
                    await releaseGate.Task.WaitAsync(ct);
                    await onEvent(new AgentTurnEvent("text_delta", "{\"text\":\"ok\"}", $"done-{req.TargetAgentId}"), ct);
                    return new AgentTurnResult("completed", 0, $"done-{req.TargetAgentId}");
                }
                finally
                {
                    Interlocked.Decrement(ref activeGlobal);
                }
            });
        }

        adapters["same-fam-agent"] = new DelegateTurnAdapter("same-fam", "claude", async (_, _, ct) =>
        {
            var famNow = Interlocked.Increment(ref activeSameFamily);
            UpdateMax(ref maxObservedSameFamily, famNow);
            try
            {
                await Task.Delay(80, ct);
                return new AgentTurnResult("completed", 0, "serial-ok");
            }
            finally
            {
                Interlocked.Decrement(ref activeSameFamily);
            }
        });

        adapters["agg-fault-agent"] = new DelegateTurnAdapter("agg-fault", "fault-fam", async (_, onEvent, ct) =>
        {
            // Emit many tiny deltas to exercise 4 KiB coalescing before throwing AggregateException
            for (var chunk = 0; chunk < 10; chunk++)
            {
                await onEvent(new AgentTurnEvent("text_delta", "{}", new string('x', 600)), ct);
            }

            throw new AggregateException(
                new InvalidOperationException("Simulated stream fault 1"),
                new IOException("Simulated stream fault 2"));
        });

        adapters["antigravity-gemini"] = agyAdapter;

        await using var coordinator = new FlowDeckTurnCoordinator(
            () => store,
            target => adapters.GetValueOrDefault(target),
            new FlowDeckTurnCoordinatorOptions
            {
                MaxGlobalConcurrentTurns = 3,
                MaxConcurrentTurnsPerFamily = 1,
                EventFlushInterval = TimeSpan.FromMilliseconds(200),
                EventFlushByteThreshold = 4 * 1024,
            });

        var dispatched = new List<FlowDeckTurnDispatchResult>();
        for (var i = 1; i <= 5; i++)
        {
            dispatched.Add(await coordinator.DispatchTurnAsync(new FlowDeckTurnDispatchCommand(
                CommandId: $"cmd-cap-{i}",
                TargetAgentId: $"agent-{i}",
                Mode: "review",
                PromptMarkdown: $"Review item {i}",
                WorkingDirectory: worktreePath,
                WorkspaceId: "agentsflow",
                ThreadId: $"thr-cap-{i}",
                RepositoryRootPath: repoRoot,
                RequireIsolatedWorktree: true)));
        }

        await threeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);
        Assert.Equal(3, Volatile.Read(ref activeGlobal));
        Assert.Equal(0, coordinator.GlobalAvailableSlots);

        releaseGate.SetResult();
        foreach (var d in dispatched)
        {
            var finished = await coordinator.WaitForTurnAsync(d.AgentTurn.Id, TimeSpan.FromSeconds(5));
            Assert.NotNull(finished);
            Assert.Equal("completed", finished!.Status);
        }

        Assert.Equal(3, maxObservedGlobal);

        // Verify per-family cap == 1 when two turns share family "claude"
        var fam1 = await coordinator.DispatchTurnAsync(new FlowDeckTurnDispatchCommand(
            CommandId: "cmd-fam-1",
            TargetAgentId: "same-fam-agent",
            Mode: "plan",
            PromptMarkdown: "Plan A",
            WorkingDirectory: worktreePath,
            WorkspaceId: "agentsflow",
            ThreadId: "thr-fam",
            RepositoryRootPath: repoRoot,
            RequireIsolatedWorktree: true));
        var fam2 = await coordinator.DispatchTurnAsync(new FlowDeckTurnDispatchCommand(
            CommandId: "cmd-fam-2",
            TargetAgentId: "same-fam-agent",
            Mode: "plan",
            PromptMarkdown: "Plan B",
            WorkingDirectory: worktreePath,
            WorkspaceId: "agentsflow",
            ThreadId: "thr-fam",
            RepositoryRootPath: repoRoot,
            RequireIsolatedWorktree: true));

        await coordinator.WaitForTurnAsync(fam1.AgentTurn.Id, TimeSpan.FromSeconds(5));
        await coordinator.WaitForTurnAsync(fam2.AgentTurn.Id, TimeSpan.FromSeconds(5));
        Assert.Equal(1, maxObservedSameFamily);

        // Verify AggregateException finalizes turn as "failed" in finally and coalesces 10x600B deltas (<10 DB rows!)
        var faultDispatch = await coordinator.DispatchTurnAsync(new FlowDeckTurnDispatchCommand(
            CommandId: "cmd-agg-fault",
            TargetAgentId: "agg-fault-agent",
            Mode: "review",
            PromptMarkdown: "Trigger aggregate fault",
            WorkingDirectory: worktreePath,
            WorkspaceId: "agentsflow",
            ThreadId: "thr-fault",
            RepositoryRootPath: repoRoot,
            RequireIsolatedWorktree: true));

        var finalizedFault = await coordinator.WaitForTurnAsync(faultDispatch.AgentTurn.Id, TimeSpan.FromSeconds(5));
        Assert.NotNull(finalizedFault);
        Assert.Equal("failed", finalizedFault!.Status);

        var faultEvents = readModel.GetFlowDeckThreadEvents(fx.DbPath, "thr-fault", afterSeq: 0);
        var textDeltaEvents = faultEvents.Events.Where(static e => e.Kind == "text_delta").ToList();
        Assert.InRange(textDeltaEvents.Count, 1, 3); // 10 deltas coalesced down to <=3 flushes!
        Assert.Contains(faultEvents.Events, static e => e.Kind == "error");

        // Verify Antigravity coarse adapter through coordinator
        var agyDispatch = await coordinator.DispatchTurnAsync(new FlowDeckTurnDispatchCommand(
            CommandId: "cmd-agy-1",
            TargetAgentId: "antigravity-gemini",
            Mode: "plan",
            PromptMarkdown: "UI layout plan",
            WorkingDirectory: worktreePath,
            WorkspaceId: "agentsflow",
            ThreadId: "thr-agy",
            RepositoryRootPath: repoRoot,
            RequireIsolatedWorktree: true));

        var agyFinal = await coordinator.WaitForTurnAsync(agyDispatch.AgentTurn.Id, TimeSpan.FromSeconds(5));
        Assert.NotNull(agyFinal);
        Assert.Equal("completed", agyFinal!.Status);
        Assert.Contains("Dispatched plan request", agyFinal.SummaryMd, StringComparison.Ordinal);
    }

    private static (string RepoRoot, string WorktreePath) CreateIsolatedWorktreeFixture(string rootPath, string slug)
    {
        var repoRoot = Path.Combine(rootPath, $"repo-{slug}");
        var wtPath = Path.Combine(repoRoot, "artifacts", "worktrees", slug);
        Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));
        Directory.CreateDirectory(wtPath);
        File.WriteAllText(Path.Combine(wtPath, ".git"), $"gitdir: ../../../.git/worktrees/{slug}\n");
        return (repoRoot, wtPath);
    }

    private static async Task WaitForProcessExitAsync(int pid, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (proc.HasExited)
                {
                    return;
                }
            }
            catch (ArgumentException)
            {
                return;
            }

            await Task.Delay(40);
        }

        using var check = Process.GetProcessById(pid);
        Assert.True(check.HasExited, $"Expected process {pid} to be terminated after tree-kill.");
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (candidate <= current || Interlocked.CompareExchange(ref target, candidate, current) == current)
            {
                return;
            }
        }
    }

    private static bool TryCreateDirectoryLinkOrAssertOnWindows(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetPath);
            using var proc = Process.Start(psi)!;
            _ = proc.StandardOutput.ReadToEnd();
            _ = proc.StandardError.ReadToEnd();
            proc.WaitForExit(10_000);
            var ok = Directory.Exists(linkPath) && (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) != 0;
            Assert.True(ok, $"Expected mklink /J '{linkPath}' -> '{targetPath}' to succeed on Windows.");
            return true;
        }

        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private sealed class DelegateTurnAdapter(
        string adapterId,
        string family,
        Func<AgentTurnRequest, Func<AgentTurnEvent, CancellationToken, ValueTask>, CancellationToken, Task<AgentTurnResult>> handler)
        : IAgentTurnAdapter
    {
        public string AdapterId => adapterId;

        public string Family => family;

        public AgentTurnCapabilities Capabilities { get; } = new(
            Streaming: true,
            SupportsCancellation: true,
            SupportsIsolatedWorktree: true,
            SupportedModes: FlowDeckModelAllowlist.AllowedSlice5Modes);

        public Task<AgentTurnResult> ExecuteTurnAsync(
            AgentTurnRequest request,
            Func<AgentTurnEvent, CancellationToken, ValueTask> onEvent,
            CancellationToken cancellationToken = default) =>
            handler(request, onEvent, cancellationToken);
    }
}
