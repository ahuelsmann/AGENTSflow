using System.Diagnostics;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// End-to-end pwsh tests for the #71 (RF-01) safety fixes in <c>scripts/Invoke-RepoHygiene.ps1</c> and
/// <c>scripts/Invoke-SwarmWatchdog.ps1</c>. Each test runs a copy of the script against throw-away Git repositories
/// and a sandboxed <c>%LOCALAPPDATA%</c>, with GitHub/DNS/node calls mocked in the harness.
/// </summary>
public sealed class SafetyScriptTests
{
    [Fact]
    public void RepoHygiene_PrunesOnlySha_VerifiedIntegratedBranchesAndWorktrees()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null || !GitAvailable())
        {
            return;
        }

        using var sandbox = new ScriptSandbox("hygiene");
        var scriptPath = sandbox.CopyScript("Invoke-RepoHygiene.ps1");
        var git = new GitRunner(sandbox.GitConfigPath);

        var remote = Path.Combine(sandbox.Root, "remote.git");
        var flow = Path.Combine(sandbox.Root, "MOBAflow");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(flow);
        git.Run(remote, "init", "--bare", "-b", "main");
        git.Run(flow, "init", "-b", "main");
        git.Commit(flow, "base.txt", "base");
        git.Run(flow, "remote", "add", "origin", remote);
        git.Run(flow, "push", "origin", "main");

        // Genuinely merged (ancestry): fast-forwarded into main.
        git.Run(flow, "checkout", "-b", "feature/merged");
        git.Commit(flow, "merged.txt", "merged");
        git.Run(flow, "checkout", "main");
        git.Run(flow, "merge", "--ff-only", "feature/merged");

        // Patch-equivalent only (cherry-picked onto main under a different SHA): NOT ancestry-integrated -> preserved.
        git.Run(flow, "checkout", "-b", "feature/cherry");
        git.Commit(flow, "cherry.txt", "cherry");
        git.Run(flow, "checkout", "main");
        // Diverge main first so the cherry-pick gets a different parent (and therefore a different SHA);
        // otherwise a same-second cherry-pick can recreate the byte-identical commit.
        git.Commit(flow, "main-only.txt", "main diverges");
        git.Run(flow, "cherry-pick", "feature/cherry");
        Assert.NotEqual(
            git.Run(flow, "rev-parse", "feature/cherry").Trim(),
            git.Run(flow, "rev-parse", "HEAD").Trim());

        // Clean worktree whose branch head is merged into main -> removable.
        git.Run(flow, "checkout", "-b", "feature/wt-merged");
        git.Commit(flow, "wt-merged.txt", "wt-merged");
        git.Run(flow, "checkout", "main");
        git.Run(flow, "merge", "--ff-only", "feature/wt-merged");
        git.Run(flow, "push", "origin", "main");
        var mergedWorktree = Path.Combine(sandbox.Root, "wt-merged");
        git.Run(flow, "worktree", "add", mergedWorktree, "feature/wt-merged");

        // Reuses a historical merged PR branch name, but its CURRENT commit is not on main -> must survive.
        git.Run(flow, "checkout", "-b", "feature/reused");
        git.Commit(flow, "reused.txt", "new unmerged work");
        var reusedSha = git.Run(flow, "rev-parse", "HEAD").Trim();

        // Matches the legacy pr<N> tag pattern of a merged PR, but carries unmerged work -> must survive.
        git.Run(flow, "checkout", "-b", "pr12", "main");
        git.Commit(flow, "pr12.txt", "unmerged pr12");
        var pr12Sha = git.Run(flow, "rev-parse", "HEAD").Trim();
        git.Run(flow, "checkout", "main");

        // Clean worktree with an old merged branch name/tag but an unmerged head -> must survive.
        var unmergedWorktree = Path.Combine(sandbox.Root, "wt13");
        git.Run(flow, "worktree", "add", "-b", "wt13", unmergedWorktree, "main");
        git.Commit(unmergedWorktree, "wt13.txt", "unmerged wt13");

        var harness = """
            function Resolve-DnsName { return [pscustomobject]@{ Name = 'github.com' } }
            function gh {
              $joined = $args -join ' '
              $global:LASTEXITCODE = 0
              if ($joined -match '--state merged') {
                return '[{"number":12,"headRefName":"feature/reused","headRefOid":"' + $env:REUSED_SHA + '"},{"number":13,"headRefName":"wt13"},{"number":14,"headRefName":"pr12","headRefOid":"' + $env:PR12_SHA + '"}]'
              }
              return '[]'
            }
            & $env:TARGET_SCRIPT -MobaFlowPath $env:FLOW_PATH -AgentsFlowPath $env:AGENTS_PATH -WorktreeGraceHours 0 -Json
            exit 0
            """;

        var result = sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["FLOW_PATH"] = flow,
            ["AGENTS_PATH"] = Path.Combine(sandbox.Root, "AGENTSflow-absent"),
            ["REUSED_SHA"] = reusedSha,
            ["PR12_SHA"] = pr12Sha,
            ["GIT_CONFIG_GLOBAL"] = sandbox.GitConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("GeneratedAtUtc", result.StdOut, StringComparison.Ordinal);

        var branches = git.Run(flow, "for-each-ref", "--format=%(refname:short)", "refs/heads")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Preserved: unmerged work that only shares a name/tag with merged PRs.
        Assert.Contains("feature/reused", branches);
        Assert.Contains("pr12", branches);
        Assert.Contains("wt13", branches);
        Assert.Equal(reusedSha, git.Run(flow, "rev-parse", "refs/heads/feature/reused").Trim());
        Assert.Equal(pr12Sha, git.Run(flow, "rev-parse", "refs/heads/pr12").Trim());
        Assert.True(Directory.Exists(unmergedWorktree), result.StdOut);
        Assert.True(File.Exists(Path.Combine(unmergedWorktree, "wt13.txt")));

        // Preserved: patch-equivalence (git cherry) is no longer accepted as integration proof.
        Assert.Contains("feature/cherry", branches);

        // Pruned: genuinely integrated heads (strict ancestry only), deleted via 'git branch -d'.
        Assert.DoesNotContain("feature/merged", branches);
        Assert.DoesNotContain("feature/wt-merged", branches);
        Assert.False(Directory.Exists(mergedWorktree), result.StdOut);
        Assert.Contains("main", branches);

        Assert.Contains("ancestor-of-origin/main", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("patch-equivalent", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("merged-pr-match", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("merged-pr-tag", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void RepoHygiene_PreservesPatchEquivalentBranchWithLocalMergeResolution_DetachedWorktree_AndLaggingLocalMain()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null || !GitAvailable())
        {
            return;
        }

        using var sandbox = new ScriptSandbox("hygiene-strict");
        var scriptPath = sandbox.CopyScript("Invoke-RepoHygiene.ps1");
        var git = new GitRunner(sandbox.GitConfigPath);

        var remote = Path.Combine(sandbox.Root, "remote.git");
        var flow = Path.Combine(sandbox.Root, "MOBAflow");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(flow);
        git.Run(remote, "init", "--bare", "-b", "main");
        git.Run(flow, "init", "-b", "main");
        git.Commit(flow, "base.txt", "base");
        git.Run(flow, "remote", "add", "origin", remote);

        // feature/evil-merge: a commit cherry-picked onto main (patch-equivalent), PLUS a local merge of a side branch
        // (itself patch-equivalent to main) whose merge commit adds content that exists nowhere on main. 'git cherry'
        // skips merge commits and reports only '-' lines, so the old proof would have pruned the branch and lost
        // the merge resolution.
        git.Run(flow, "checkout", "-b", "feature/evil-merge");
        git.Commit(flow, "feature.txt", "feature work");
        git.Run(flow, "checkout", "-b", "side", "main");
        git.Commit(flow, "side.txt", "side work");
        git.Run(flow, "checkout", "main");
        git.Commit(flow, "main-only.txt", "main diverges");
        git.Run(flow, "cherry-pick", "feature/evil-merge");
        git.Run(flow, "cherry-pick", "side");
        git.Run(flow, "checkout", "feature/evil-merge");
        git.Run(flow, "merge", "--no-ff", "--no-commit", "side");
        File.WriteAllText(Path.Combine(flow, "resolution.txt"), "local merge resolution that main never received\n");
        git.Run(flow, "add", "--", "resolution.txt");
        git.Run(flow, "commit", "-m", "local merge resolution");
        var evilMergeSha = git.Run(flow, "rev-parse", "HEAD").Trim();
        var cherryOutput = git.Run(flow, "cherry", "main", "feature/evil-merge");
        Assert.NotEmpty(cherryOutput.Trim());
        Assert.DoesNotContain("+", cherryOutput, StringComparison.Ordinal); // Proves the old proof would have pruned it.
        git.Run(flow, "checkout", "main");
        git.Run(flow, "branch", "-D", "side"); // Test setup only; the side commit stays reachable via the merge.
        git.Run(flow, "push", "origin", "main");

        // Detached worktree at an integrated SHA (ancestor of origin/main) -> must be preserved (detached-head).
        var integratedSha = git.Run(flow, "rev-parse", "main~1").Trim();
        var detachedWorktree = Path.Combine(sandbox.Root, "wt-detached");
        git.Run(flow, "worktree", "add", "--detach", detachedWorktree, integratedSha);

        // feature/remote-only is integrated into origin/main, but local main lags behind -> preserved until local
        // main fast-forwards (git branch -d judges "merged" against the local repository).
        git.Run(flow, "checkout", "-b", "feature/remote-only");
        git.Commit(flow, "remote-only.txt", "remote only");
        var remoteOnlySha = git.Run(flow, "rev-parse", "HEAD").Trim();
        git.Run(flow, "push", "origin", "feature/remote-only:main");
        git.Run(flow, "checkout", "main");

        var harness = """
            function Resolve-DnsName { return [pscustomobject]@{ Name = 'github.com' } }
            function gh { $global:LASTEXITCODE = 0; return '[]' }
            & $env:TARGET_SCRIPT -MobaFlowPath $env:FLOW_PATH -AgentsFlowPath $env:AGENTS_PATH -WorktreeGraceHours 0 -Json
            exit 0
            """;

        var result = sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["FLOW_PATH"] = flow,
            ["AGENTS_PATH"] = Path.Combine(sandbox.Root, "AGENTSflow-absent"),
            ["GIT_CONFIG_GLOBAL"] = sandbox.GitConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(remoteOnlySha, git.Run(flow, "rev-parse", "refs/remotes/origin/main").Trim());

        // Patch-equivalent commit + local merge resolution: preserved with its exact SHA.
        Assert.Equal(evilMergeSha, git.Run(flow, "rev-parse", "refs/heads/feature/evil-merge").Trim());
        Assert.Contains("unmerged-local-branch", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("patch-equivalent", result.StdOut, StringComparison.Ordinal);

        // Detached worktree: still registered and on disk.
        Assert.True(Directory.Exists(detachedWorktree), result.StdOut);
        Assert.Contains(
            "wt-detached",
            git.Run(flow, "worktree", "list", "--porcelain"),
            StringComparison.Ordinal);
        Assert.Contains("detached-head", result.StdOut, StringComparison.Ordinal);

        // Integrated on origin/main but not yet on local main: preserved.
        Assert.Equal(remoteOnlySha, git.Run(flow, "rev-parse", "refs/heads/feature/remote-only").Trim());
        Assert.Contains("local-main-behind-remote", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void RepoHygiene_PreservesFreshWorktreeAtMainTipWithoutOwnCommits()
    {
        using var sandbox = new ScriptSandbox("hygiene-fresh");
        var result = RunFreshWorktreeScenario(sandbox, out var flow, out var git, out var worktrees, graceHours: 0, ageWorktrees: true);
        if (result is null)
        {
            return;
        }

        Assert.Equal(0, result.Value.ExitCode);
        // Fresh: created from origin/main, nothing committed -> preserved even without any grace period and with old mtimes.
        Assert.True(Directory.Exists(worktrees.Fresh), result.Value.StdOut);
        Assert.Contains("fresh/work", git.Run(flow, "for-each-ref", "--format=%(refname:short)", "refs/heads"), StringComparison.Ordinal);
        Assert.Contains("fresh-at-main-tip", result.Value.StdOut, StringComparison.Ordinal);
        // Old, clean worktree with its own commits that are merged into main is still removed.
        Assert.False(Directory.Exists(worktrees.Delivered), result.Value.StdOut);
    }

    [Fact]
    public void RepoHygiene_PreservesRecentlyActiveIntegratedWorktreeWithinGracePeriod()
    {
        using var sandbox = new ScriptSandbox("hygiene-fresh");
        var result = RunFreshWorktreeScenario(sandbox, out _, out _, out var worktrees, graceHours: 6, ageWorktrees: false);
        if (result is null)
        {
            return;
        }

        Assert.Equal(0, result.Value.ExitCode);
        Assert.True(Directory.Exists(worktrees.Delivered), result.Value.StdOut);
        Assert.Contains("recently-active-within-6h", result.Value.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void RepoHygiene_RemovesOldCleanIntegratedWorktreeWithOwnMergedCommitsAfterGracePeriod()
    {
        using var sandbox = new ScriptSandbox("hygiene-fresh");
        var result = RunFreshWorktreeScenario(sandbox, out _, out _, out var worktrees, graceHours: 6, ageWorktrees: true);
        if (result is null)
        {
            return;
        }

        Assert.Equal(0, result.Value.ExitCode);
        Assert.False(Directory.Exists(worktrees.Delivered), result.Value.StdOut);
        Assert.True(Directory.Exists(worktrees.Fresh), result.Value.StdOut);
    }

    private static (int ExitCode, string StdOut)? RunFreshWorktreeScenario(
        ScriptSandbox sandbox,
        out string flow,
        out GitRunner git,
        out (string Fresh, string Delivered) worktrees,
        double graceHours,
        bool ageWorktrees)
    {
        flow = string.Empty;
        git = null!;
        worktrees = default;
        var pwsh = ResolvePwshPath();
        if (pwsh is null || !GitAvailable())
        {
            return null;
        }

        var scriptPath = sandbox.CopyScript("Invoke-RepoHygiene.ps1");
        git = new GitRunner(sandbox.GitConfigPath);
        var remote = Path.Combine(sandbox.Root, "remote.git");
        flow = Path.Combine(sandbox.Root, "MOBAflow");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(flow);
        git.Run(remote, "init", "--bare", "-b", "main");
        git.Run(flow, "init", "-b", "main");
        git.Commit(flow, "base.txt", "base");
        git.Run(flow, "remote", "add", "origin", remote);
        git.Run(flow, "push", "origin", "main");

        // Delivered: own commit, fast-forwarded into main (HEAD == main tip, but the branch has commits of its own).
        var delivered = Path.Combine(sandbox.Root, "wt-delivered");
        git.Run(flow, "worktree", "add", "-b", "delivered/work", delivered, "main");
        git.Commit(delivered, "delivered.txt", "delivered");
        git.Run(flow, "merge", "--ff-only", "delivered/work");
        git.Run(flow, "push", "origin", "main");

        // Fresh: created from the (new) main tip, nothing committed yet.
        var fresh = Path.Combine(sandbox.Root, "wt-fresh");
        git.Run(flow, "worktree", "add", "-b", "fresh/work", fresh, "main");

        if (ageWorktrees)
        {
            var old = DateTime.UtcNow.AddDays(-3);
            foreach (var root in new[] { delivered, fresh, Path.Combine(flow, ".git", "worktrees") })
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                             .Where(e => !e.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}objects", StringComparison.Ordinal)))
                {
                    if (Directory.Exists(entry)) Directory.SetLastWriteTimeUtc(entry, old);
                    else File.SetLastWriteTimeUtc(entry, old);
                }

                Directory.SetLastWriteTimeUtc(root, old);
            }
        }

        worktrees = (fresh, delivered);
        var harness = """
            function Resolve-DnsName { return [pscustomobject]@{ Name = 'github.com' } }
            function gh { $global:LASTEXITCODE = 0; return '[]' }
            & $env:TARGET_SCRIPT -MobaFlowPath $env:FLOW_PATH -AgentsFlowPath $env:AGENTS_PATH -WorktreeGraceHours $env:GRACE_HOURS -Json
            exit 0
            """;
        return sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["FLOW_PATH"] = flow,
            ["AGENTS_PATH"] = Path.Combine(sandbox.Root, "AGENTSflow-absent"),
            ["GRACE_HOURS"] = graceHours.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["GIT_CONFIG_GLOBAL"] = sandbox.GitConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        });
    }

    [Fact]
    public void RepoHygiene_PreservesEverythingWhenNoRemoteMainExists()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null || !GitAvailable())
        {
            return;
        }

        using var sandbox = new ScriptSandbox("hygiene-noremote");
        var scriptPath = sandbox.CopyScript("Invoke-RepoHygiene.ps1");
        var git = new GitRunner(sandbox.GitConfigPath);
        var flow = Path.Combine(sandbox.Root, "MOBAflow");
        Directory.CreateDirectory(flow);
        git.Run(flow, "init", "-b", "main");
        git.Commit(flow, "base.txt", "base");
        git.Run(flow, "branch", "feature/ancestor-of-local-main");

        var harness = """
            function Resolve-DnsName { return $null }
            function gh { $global:LASTEXITCODE = 1; return $null }
            & $env:TARGET_SCRIPT -MobaFlowPath $env:FLOW_PATH -AgentsFlowPath $env:AGENTS_PATH -WorktreeGraceHours 0 -Json
            exit 0
            """;

        var result = sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["FLOW_PATH"] = flow,
            ["AGENTS_PATH"] = Path.Combine(sandbox.Root, "AGENTSflow-absent"),
            ["GIT_CONFIG_GLOBAL"] = sandbox.GitConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("feature/ancestor-of-local-main", git.Run(flow, "for-each-ref", "--format=%(refname:short)", "refs/heads"), StringComparison.Ordinal);
        Assert.Contains("no-remote-main-ref", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void SwarmWatchdog_FailsClosedWithoutDotNetSwarmBusCliAndNeverTouchesLegacyNodeBus()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        using var sandbox = new ScriptSandbox("watchdog");
        var scriptPath = sandbox.CopyScript("Invoke-SwarmWatchdog.ps1");
        var busDir = Path.Combine(sandbox.Root, "bus");
        Directory.CreateDirectory(busDir);
        File.WriteAllText(Path.Combine(busDir, "mobai-swarm-bus.mjs"), "// legacy v1 bus stub\n");
        var localAppData = Path.Combine(sandbox.Root, "localappdata");
        Directory.CreateDirectory(localAppData);
        var markerPath = Path.Combine(sandbox.Root, "side-effects.log");

        var harness = """
            function node { Add-Content -LiteralPath $env:MARKER_PATH -Value ('NODE ' + ($args -join ' ')); $global:LASTEXITCODE = 0 }
            function gh { Add-Content -LiteralPath $env:MARKER_PATH -Value ('GH ' + ($args -join ' ')); $global:LASTEXITCODE = 1; return $null }
            function Invoke-RestMethod { Add-Content -LiteralPath $env:MARKER_PATH -Value 'REST'; throw 'offline' }
            & $env:TARGET_SCRIPT -SkipHygiene -SyncQueue -DispatchEvents -AutoHealBoard -Json
            exit $LASTEXITCODE
            """;

        var result = sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["LOCALAPPDATA"] = localAppData,
            ["MARKER_PATH"] = markerPath,
            // Previously either variable forced the Node v1 fallback; it must no longer have that effect.
            ["AGENTSFLOW_SWARM_BUS_DB"] = Path.Combine(sandbox.Root, "legacy", "swarm-bus.db"),
            ["MOBADEV_SWARM_BUS_DB"] = Path.Combine(sandbox.Root, "legacy", "swarm-bus.db")
        });

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("AGENTSflow.SwarmBus.Mcp.exe", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("\"FailClosed\": true", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ERROR:", result.StdOut, StringComparison.Ordinal);

        // Fail-closed happens before ANY side effect: no node/gh/REST calls, no bus database created.
        Assert.False(File.Exists(markerPath), File.Exists(markerPath) ? File.ReadAllText(markerPath) : string.Empty);
        Assert.Empty(Directory.EnumerateFiles(sandbox.Root, "swarm-bus*.db", SearchOption.AllDirectories));

        var alertLog = Path.Combine(localAppData, "AGENTSflow", "watchdog-alerts.log");
        Assert.True(File.Exists(alertLog));
        Assert.Contains("SwarmBusCliMissing", File.ReadAllText(alertLog), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing", "SwarmBusCliMissing")]
    [InlineData("corrupt", "SwarmBusCliUnhealthy")]
    [InlineData("nonzero", "SwarmBusCliUnhealthy")]
    public void SwarmWatchdog_FailsClosedBeforeResetEventStateHygieneAndBoardActions(string cliVariant, string expectedAlert)
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        if (cliVariant == "nonzero" && !OperatingSystem.IsWindows())
        {
            return; // Uses the always-present whoami.exe as a valid binary that rejects the CLI arguments.
        }

        using var sandbox = new ScriptSandbox($"watchdog-{cliVariant}");
        var scriptPath = sandbox.CopyScript("Invoke-SwarmWatchdog.ps1");
        var markerPath = Path.Combine(sandbox.Root, "side-effects.log");

        // Stand-in hygiene script next to the watchdog: running it at all is a detectable side effect.
        File.WriteAllText(
            Path.Combine(sandbox.Root, "scripts", "Invoke-RepoHygiene.ps1"),
            "Add-Content -LiteralPath $env:MARKER_PATH -Value 'HYGIENE'\n'{}'\n");

        var localAppData = Path.Combine(sandbox.Root, "localappdata");
        var stateDir = Path.Combine(localAppData, "AGENTSflow");
        Directory.CreateDirectory(stateDir);
        var statePath = Path.Combine(stateDir, "watchdog-state.json");
        var originalState = $"{{\"CiOrSonarFailed:pr-1\":\"{DateTimeOffset.UtcNow:O}\"}}";
        File.WriteAllText(statePath, originalState);
        var originalStateBytes = File.ReadAllBytes(statePath);

        var publishedExe = Path.Combine(stateDir, "bin", "AGENTSflow.SwarmBus.Mcp", "AGENTSflow.SwarmBus.Mcp.exe");
        switch (cliVariant)
        {
            case "corrupt":
                Directory.CreateDirectory(Path.GetDirectoryName(publishedExe)!);
                File.WriteAllBytes(publishedExe, [0x4D, 0x5A, 0x00, 0x13, 0x37, 0xDE, 0xAD, 0xBE, 0xEF]);
                break;
            case "nonzero":
                Directory.CreateDirectory(Path.GetDirectoryName(publishedExe)!);
                File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), publishedExe);
                break;
        }

        var harness = """
            function node { Add-Content -LiteralPath $env:MARKER_PATH -Value ('NODE ' + ($args -join ' ')); $global:LASTEXITCODE = 0 }
            function gh { Add-Content -LiteralPath $env:MARKER_PATH -Value ('GH ' + ($args -join ' ')); $global:LASTEXITCODE = 1; return $null }
            function Invoke-RestMethod { Add-Content -LiteralPath $env:MARKER_PATH -Value 'REST'; throw 'offline' }
            & $env:TARGET_SCRIPT -ResetEventState -SyncQueue -DispatchEvents -AutoHealBoard -Json
            exit $LASTEXITCODE
            """;

        var result = sandbox.RunHarness(pwsh, scriptPath, harness, new Dictionary<string, string>
        {
            ["LOCALAPPDATA"] = localAppData,
            ["MARKER_PATH"] = markerPath,
            ["AGENTSFLOW_SWARM_BUS_V2_DB"] = Path.Combine(sandbox.Root, "probe", "swarm-bus-v2.db")
        });

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("\"FailClosed\": true", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("ERROR:", result.StdOut, StringComparison.Ordinal);

        // -ResetEventState did NOT run: the existing dedup state is byte-for-byte untouched.
        Assert.Equal(originalStateBytes, File.ReadAllBytes(statePath));

        // Hygiene, gh board calls, REST and node never ran.
        Assert.False(File.Exists(markerPath), File.Exists(markerPath) ? File.ReadAllText(markerPath) : string.Empty);

        var alertLog = Path.Combine(stateDir, "watchdog-alerts.log");
        Assert.True(File.Exists(alertLog));
        Assert.Contains(expectedAlert, File.ReadAllText(alertLog), StringComparison.Ordinal);
    }

    [Fact]
    public void SwarmWatchdog_ScriptNoLongerReferencesLegacyNodeBusInvocationOrRf30()
    {
        var script = File.ReadAllText(Path.Combine(ScriptSandbox.FindRepoRoot(), "scripts", "Invoke-SwarmWatchdog.ps1"));

        Assert.DoesNotContain("$nodeCmd", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--no-warnings", script, StringComparison.Ordinal);
        Assert.DoesNotContain("-eq 452", script, StringComparison.Ordinal);
        Assert.DoesNotContain("rf30OpenInProgress", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AGENTSflow.SwarmBus.Mcp.exe", script, StringComparison.Ordinal);
        Assert.Contains("AiSwarmX.SwarmBus.Mcp.exe", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ClaudeEphemeralWorker_BlocksPrimaryGitCheckoutAndAllowsIsolatedWorktree()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null || !GitAvailable())
        {
            return;
        }

        using var sandbox = new ScriptSandbox("ephemeral-guard");
        var scriptPath = sandbox.CopyScript("Invoke-ClaudeEphemeralWorker.ps1");
        var git = new GitRunner(sandbox.GitConfigPath);

        var primaryRepo = Path.Combine(sandbox.Root, "CustomPrimary");
        Directory.CreateDirectory(primaryRepo);
        git.Run(primaryRepo, "init", "-b", "main");
        git.Commit(primaryRepo, "README.md", "init");

        var worktreePath = Path.Combine(primaryRepo, "artifacts", "worktrees", "slice-1");
        git.Run(primaryRepo, "worktree", "add", "-b", "feat/slice-1", worktreePath, "main");

        var blockHarness = """
            try {
                & $env:TARGET_SCRIPT -Prompt 'test' -Mode ScopedFix -WorkingDirectory $env:PRIMARY_DIR
                Write-Output 'UNEXPECTED_ALLOWED'
                exit 1
            }
            catch {
                Write-Output ('BLOCKED:' + $_.Exception.Message)
                exit 0
            }
            """;

        var blocked = sandbox.RunHarness(pwsh, scriptPath, blockHarness, new Dictionary<string, string>
        {
            ["PRIMARY_DIR"] = primaryRepo
        });
        Assert.Equal(0, blocked.ExitCode);
        Assert.Contains("BLOCKED:Refusing ScopedFix directly in primary checkout", blocked.StdOut, StringComparison.Ordinal);

        // Inside the worktree (.git is a file, not a directory), the primary-checkout guard passes and invokes claude.
        var mockBinDir = Path.Combine(sandbox.Root, "mockbin");
        Directory.CreateDirectory(mockBinDir);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(mockBinDir, "claude.cmd"), "@echo off\r\necho MOCK_CLAUDE_OK\r\nexit /b 0\r\n");
        }
        else
        {
            var shPath = Path.Combine(mockBinDir, "claude");
            File.WriteAllText(shPath, "#!/bin/sh\necho MOCK_CLAUDE_OK\nexit 0\n");
            File.SetUnixFileMode(shPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var worktreeHarness = """
            function Invoke-RestMethod { throw 'offline' }
            $env:PATH = "$env:MOCK_BIN" + [System.IO.Path]::PathSeparator + $env:PATH
            & $env:TARGET_SCRIPT -Prompt 'test' -Mode ScopedFix -WorkingDirectory $env:WT_DIR -Json
            exit $LASTEXITCODE
            """;

        var allowed = sandbox.RunHarness(pwsh, scriptPath, worktreeHarness, new Dictionary<string, string>
        {
            ["WT_DIR"] = worktreePath,
            ["MOCK_BIN"] = mockBinDir,
            ["LOCALAPPDATA"] = Path.Combine(sandbox.Root, "localappdata"),
            ["USERPROFILE"] = Path.Combine(sandbox.Root, "userprofile")
        });
        Assert.Equal(0, allowed.ExitCode);
        Assert.Contains("MOCK_CLAUDE_OK", allowed.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void StartProjectMasters_SupportsDynamicStarterWorkspacesAndRejectsUnknownProject()
    {
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        using var sandbox = new ScriptSandbox("project-masters");
        var scriptPath = sandbox.CopyScript("Start-ProjectMasters.ps1");
        var reposRoot = Path.Combine(sandbox.Root, "repos");
        var myProjectDir = Path.Combine(reposRoot, "MyProject");
        Directory.CreateDirectory(myProjectDir);

        var starterPath = Path.Combine(ScriptSandbox.FindRepoRoot(), "presets", "starter.swarm.json");
        var localConfig = Path.Combine(sandbox.Root, "swarm.config.json");
        File.Copy(starterPath, localConfig, overwrite: true);

        var dryRunHarness = """
            & $env:TARGET_SCRIPT -Project 'my-project' -Tool Claude -DryRun
            exit $LASTEXITCODE
            """;
        var okResult = sandbox.RunHarness(pwsh, scriptPath, dryRunHarness, new Dictionary<string, string>
        {
            ["SWARM_REPOS_ROOT"] = reposRoot
        });
        Assert.Equal(0, okResult.ExitCode);
        Assert.Contains("MyProject · Claude", okResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("[DryRun] 1 tab(s) planned", okResult.StdOut, StringComparison.Ordinal);

        var badProjHarness = """
            try {
                & $env:TARGET_SCRIPT -Project 'non-existent' -DryRun
                exit 1
            }
            catch {
                Write-Output ('REJECTED:' + $_.Exception.Message)
                exit 0
            }
            """;
        var badResult = sandbox.RunHarness(pwsh, scriptPath, badProjHarness, new Dictionary<string, string>
        {
            ["SWARM_REPOS_ROOT"] = reposRoot
        });
        Assert.Equal(0, badResult.ExitCode);
        Assert.Contains("REJECTED:Unknown project 'non-existent'", badResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AllPowerShellScripts_ContainNoHardcodedPersonalHandlesOrLocalPaths()
    {
        var scriptsDir = Path.Combine(ScriptSandbox.FindRepoRoot(), "scripts");
        string[] forbidden = ["ahuelsmann", @"C:\Repo", "C:/Repo", @"C:\Users", "C:/Users"];

        foreach (var scriptFile in Directory.EnumerateFiles(scriptsDir, "*.ps1"))
        {
            var text = File.ReadAllText(scriptFile);
            foreach (var token in forbidden)
            {
                Assert.False(
                    text.Contains(token, StringComparison.OrdinalIgnoreCase),
                    $"Script '{Path.GetFileName(scriptFile)}' must not contain '{token}'.");
            }
        }
    }

    private static bool GitAvailable()
    {
        try
        {
            using var probe = Process.Start(new ProcessStartInfo("git", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            return probe is not null && probe.WaitForExit(10_000) && probe.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolvePwshPath()
    {
        foreach (var candidate in new[] { "pwsh.exe", "pwsh" })
        {
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(candidate, "-NoProfile -Command \"exit 0\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                });
                if (probe is not null && probe.WaitForExit(10_000) && probe.ExitCode == 0)
                {
                    return candidate;
                }
            }
            catch
            {
                // Continue probing.
            }
        }

        return null;
    }

    private sealed class GitRunner(string gitConfigPath)
    {
        private int _counter;

        public string Run(string workingDirectory, params string[] args)
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            ApplyIsolatedGitEnvironment(psi, gitConfigPath);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.WaitForExit(60_000), $"git {string.Join(' ', args)} timed out");
            var stdout = stdoutTask.GetAwaiter().GetResult();
            Assert.True(proc.ExitCode == 0, $"git {string.Join(' ', args)} failed ({proc.ExitCode}): {stderr}");
            return stdout;
        }

        public void Commit(string repo, string fileName, string content)
        {
            File.WriteAllText(Path.Combine(repo, fileName), $"{content}\n");
            Run(repo, "add", "--", fileName);
            Run(repo, "commit", "-m", $"{content} #{Interlocked.Increment(ref _counter)}");
        }
    }

    private static void ApplyIsolatedGitEnvironment(ProcessStartInfo psi, string gitConfigPath)
    {
        psi.Environment["GIT_CONFIG_GLOBAL"] = gitConfigPath;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_AUTHOR_NAME"] = "Hygiene Test";
        psi.Environment["GIT_AUTHOR_EMAIL"] = "hygiene-test@example.invalid";
        psi.Environment["GIT_COMMITTER_NAME"] = "Hygiene Test";
        psi.Environment["GIT_COMMITTER_EMAIL"] = "hygiene-test@example.invalid";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
    }

    private sealed class ScriptSandbox : IDisposable
    {
        public string Root { get; }
        public string GitConfigPath { get; }

        public ScriptSandbox(string label)
        {
            Root = Path.Combine(Path.GetTempPath(), $"agentsflow-{label}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(Root, "scripts"));
            GitConfigPath = Path.Combine(Root, "isolated.gitconfig");
            File.WriteAllText(GitConfigPath, "[core]\n\tautocrlf = false\n[commit]\n\tgpgsign = false\n[init]\n\tdefaultBranch = main\n");
        }

        public string CopyScript(string scriptName)
        {
            var target = Path.Combine(Root, "scripts", scriptName);
            File.Copy(Path.Combine(FindRepoRoot(), "scripts", scriptName), target, overwrite: true);
            return target;
        }

        public (int ExitCode, string StdOut) RunHarness(
            string pwsh,
            string scriptPath,
            string harnessBody,
            IReadOnlyDictionary<string, string> environment)
        {
            var harnessPath = Path.Combine(Root, $"harness-{Guid.NewGuid():N}.ps1");
            File.WriteAllText(harnessPath, harnessBody);
            var psi = new ProcessStartInfo(pwsh)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = Root
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(harnessPath);
            psi.Environment["TARGET_SCRIPT"] = scriptPath;
            ApplyIsolatedGitEnvironment(psi, GitConfigPath);
            foreach (var (key, value) in environment)
            {
                psi.Environment[key] = value;
            }

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pwsh.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.WaitForExit(120_000), $"pwsh timed out: {stderr}");
            return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult() + "\n" + stderr);
        }

        public static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTSflow.slnx")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root.");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal); // Git object files are read-only.
                    }

                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup for Windows temp handles.
            }
        }
    }
}
