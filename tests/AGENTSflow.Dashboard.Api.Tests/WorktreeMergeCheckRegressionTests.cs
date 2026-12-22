using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;
using FakeCommandRunner = AGENTSflow.Dashboard.Api.Tests.PipelineAndWorktreeProviderTests.FakeCommandRunner;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 finding C1: worktrees and branches are only flagged stale when git verifies positive
/// integration ancestry (<c>--merged</c>); deleted upstream (<c>[gone]</c>) without merge proof or unverifiable merge
/// state fails closed to "active".
/// </summary>
public sealed class WorktreeMergeCheckRegressionTests
{
    private const string MainHead = "72a78bd01ae219358776e665444550a1353ea2b2";
    private const string ZeroOid = "0000000000000000000000000000000000000000";

    [Fact]
    public async Task WorktreeProvider_UnmergedBranchWithoutPr_StaysActiveWhileVerifiedMergedBranchIsStale()
    {
        using var fx = new TempDashboardFixture();
        var unmergedPath = CreateVerifiableWorktree(fx, "unmerged-work");
        var mergedPath = CreateVerifiableWorktree(fx, "merged-work");
        var porcelain = BuildPorcelain(
            fx,
            (unmergedPath, "b45e901211111111111111111111111111111111", "refs/heads/feat/unmerged-work"),
            (mergedPath, "a12e606311111111111111111111111111111111", "refs/heads/feat/merged-work"));

        var runner = CreateRunner(
            porcelain,
            branchRefs: "main|\nfeat/unmerged-work|\nfeat/merged-work|",
            mergeCheck: MergeCheck.Succeeds,
            mergedBranches: "feat/merged-work");

        var (worktrees, health) = await new WorktreeProvider(runner)
            .GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);

        Assert.Equal("ok", health.Status);
        var unmerged = Assert.Single(worktrees, w => w.Branch == "feat/unmerged-work");
        Assert.Equal("active", unmerged.Status);
        Assert.False(unmerged.IsStatusUnknown);
        Assert.False(unmerged.IsDirty);
        Assert.Null(unmerged.LinkedPrNumber);

        var merged = Assert.Single(worktrees, w => w.Branch == "feat/merged-work");
        Assert.Equal("stale", merged.Status);
        Assert.False(merged.IsStatusUnknown);
    }

    [Fact]
    public async Task WorktreeProvider_BranchWithoutOwnCommits_IsNewAndNeverCountedAsStale()
    {
        using var fx = new TempDashboardFixture();
        const string doneHead = "a12e606311111111111111111111111111111111";
        var porcelain = BuildPorcelain(
            fx,
            (CreateVerifiableWorktree(fx, "fresh"), MainHead, "refs/heads/fix/fresh"),
            (CreateVerifiableWorktree(fx, "done"), doneHead, "refs/heads/fix/done"));

        var runner = CreateRunner(
            porcelain,
            branchRefs: "main|\nfix/fresh|\nfix/done|",
            mergeCheck: MergeCheck.Succeeds,
            mergedBranches: "fix/fresh\nfix/done",
            targetRepoPath: fx.MobaFlowPath);
        WriteReflog(fx, "fix/fresh", $"{ZeroOid} {MainHead} Dev <d@example.com> 1700000000 +0000\tbranch: Created from origin/main\n");
        WriteReflog(
            fx,
            "fix/done",
            $"{ZeroOid} {MainHead} Dev <d@example.com> 1700000000 +0000\tbranch: Created from origin/main\n" +
            $"{MainHead} {doneHead} Dev <d@example.com> 1700000100 +0000\tcommit: done\n");
        var provider = new WorktreeProvider(runner);

        var (worktrees, _) = await provider.GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);
        Assert.Equal("new", Assert.Single(worktrees, w => w.Branch == "fix/fresh").Status);
        Assert.Equal("stale", Assert.Single(worktrees, w => w.Branch == "fix/done").Status);

        var (branches, staleLocalCount, _) = await provider.GetBranchHygieneAsync(CreatePaths(fx), [], CancellationToken.None);
        Assert.Equal("new", Assert.Single(branches, b => b.Name == "fix/fresh").Status);
        Assert.Equal(1, staleLocalCount);
    }

    [Fact]
    public async Task WorktreeProvider_ManyMergedBranches_FindsNewOnesWithoutAGitProcessPerBranch()
    {
        async Task<int> CountGitCallsAsync(int branchCount)
        {
            using var fx = new TempDashboardFixture();
            Directory.CreateDirectory(Path.Combine(fx.MobaFlowPath, ".git"));
            var names = Enumerable.Range(0, branchCount).Select(static i => $"fix/b{i}").ToList();
            foreach (var name in names)
            {
                WriteReflog(fx, name, $"{ZeroOid} {MainHead} Dev <d@example.com> 1700000000 +0000\tbranch: Created from origin/main\n");
            }

            var gitCalls = 0;
            var runner = CreateRunner(
                BuildPorcelain(fx),
                branchRefs: "main|\n" + string.Join('\n', names.Select(static n => n + "|")),
                mergeCheck: MergeCheck.Succeeds,
                mergedBranches: string.Join('\n', names),
                targetRepoPath: fx.MobaFlowPath,
                onCall: () => Interlocked.Increment(ref gitCalls));
            var provider = new WorktreeProvider(runner);

            await provider.GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);
            var (branches, staleLocalCount, _) = await provider.GetBranchHygieneAsync(CreatePaths(fx), [], CancellationToken.None);

            Assert.Equal(branchCount, branches.Count);
            Assert.Contains(branches, static b => b.Status == "new");
            Assert.Equal(branchCount, staleLocalCount + branches.Count(static b => b.Status == "new"));
            return gitCalls;
        }

        Assert.Equal(await CountGitCallsAsync(1), await CountGitCallsAsync(300));
    }

    private const string CreatedOnTip = "0 tip D <d@e.f> 100 +0000\tbranch: Created from origin/main\n";

    [Fact]
    public async Task FindNewBranches_BudgetInterruptsARunningReadAndSkipsTheRest()
    {
        var opened = new List<string>();
        var result = await WorktreeProvider.FindNewBranchesAsync(
            ["fast", "hangs", "never-reached"],
            "tip",
            branch =>
            {
                opened.Add(branch);
                return branch == "hangs" ? new NeverCompletingStream() : TextStream(CreatedOnTip);
            },
            TimeSpan.FromSeconds(2),
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(["fast"], result);
        Assert.Equal(["fast", "hangs"], opened);
    }

    [Fact]
    public async Task FindNewBranches_CallerCancellation_IsNotSwallowedAsBudget()
    {
        using var caller = new CancellationTokenSource();
        var lookup = WorktreeProvider.FindNewBranchesAsync(
            ["hangs"], "tip", static _ => new NeverCompletingStream(), TimeSpan.FromMinutes(5), caller.Token);

        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task FindNewBranches_StopsReadingAboveTheByteLimitEvenWhenTheFileGrewAfterTheSizeCheck()
    {
        // A creation line padded past 4096 bytes: it would count as new if the whole content were read.
        using var grown = TextStream(CreatedOnTip.TrimEnd('\n') + new string('x', 100_000));
        using var atLimit = TextStream(CreatedOnTip.TrimEnd('\n').PadRight(4096, 'x'));

        var result = await WorktreeProvider.FindNewBranchesAsync(
            ["grown", "at-limit"],
            "tip",
            branch => branch == "grown" ? new PositionTrackingStream(grown) : atLimit,
            TimeSpan.FromMinutes(5),
            CancellationToken.None);

        Assert.Equal(["at-limit"], result);
        Assert.Equal(4097, PositionTrackingStream.LastBytesRead);
    }

    [Theory]
    [InlineData("0 tip D <d@e.f> 100 +0000\tbranch: Created from origin/main\n", true)] // old, but still on the tip of main
    [InlineData("0 other D <d@e.f> 1000 +0000\tbranch: Created from origin/main\n", true)] // main moved on, in the grace period
    [InlineData("0 other D <d@e.f> 999 +0000\tbranch: Created from origin/main\n", false)] // unused beyond the grace period
    [InlineData("0 tip D <d@e.f> 2000 +0000\tcommit: work\n", false)]
    [InlineData("0 a D <d@e.f> 2000 +0000\tbranch: Created from x\na tip D <d@e.f> 2001 +0000\tmerge origin/main: Fast-forward\n", false)]
    [InlineData("0 other D <d@e.f> x +0000\tbranch: Created from origin/main\n", false)]
    [InlineData("0 tip\tbranch: Created from origin/main\n", false)]
    [InlineData("", false)]
    public void IsNewBranchReflog_RequiresCreationAsOnlyEntryPlusTipOrGracePeriod(string reflog, bool expected)
    {
        Assert.Equal(expected, WorktreeProvider.IsNewBranchReflog(reflog, "tip", createdAfterUnixSeconds: 1000));
    }

    [Theory]
    [InlineData(MergeCheck.MergedCommandFails)]
    [InlineData(MergeCheck.BaseRefMissing)]
    public async Task WorktreeProvider_MergeCheckFailure_FailsClosedToActiveWithUnknownStatus(MergeCheck failureMode)
    {
        using var fx = new TempDashboardFixture();
        var unverifiedPath = CreateVerifiableWorktree(fx, "unverified");
        var gonePath = CreateVerifiableWorktree(fx, "gone-upstream");
        var porcelain = BuildPorcelain(
            fx,
            (unverifiedPath, "b45e901211111111111111111111111111111111", "refs/heads/feat/unverified"),
            (gonePath, "c45e901211111111111111111111111111111111", "refs/heads/feat/gone-upstream"));

        var runner = CreateRunner(
            porcelain,
            branchRefs: "main|\nfeat/unverified|\nfeat/gone-upstream|[gone]",
            mergeCheck: failureMode,
            // Even if a broken merge check printed the branch, a failed exit code must not be trusted.
            mergedBranches: "feat/unverified");

        var (worktrees, _) = await new WorktreeProvider(runner)
            .GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);

        // The git status check succeeds for this worktree, so IsStatusUnknown can only come from the failed merge check
        // and must survive the dirty-flag pass.
        var unverified = Assert.Single(worktrees, w => w.Branch == "feat/unverified");
        Assert.Equal("active", unverified.Status);
        Assert.True(unverified.IsStatusUnknown);
        Assert.False(unverified.IsDirty);

        // Even with [gone] upstream, a failed merge check must fail closed to "active" + IsStatusUnknown.
        var gone = Assert.Single(worktrees, w => w.Branch == "feat/gone-upstream");
        Assert.Equal("active", gone.Status);
        Assert.True(gone.IsStatusUnknown);
        Assert.False(gone.IsDirty);
    }

    [Fact]
    public async Task WorktreeProvider_CleanWorktreeWithDeletedUpstreamAndUnintegratedCommit_StaysActiveAndCaseSensitive()
    {
        using var fx = new TempDashboardFixture();
        var docs476Path = CreateVerifiableWorktree(fx, "docs-476");
        var fix584Path = CreateVerifiableWorktree(fx, "fix-584");
        var caseDistinctPath = CreateVerifiableWorktree(fx, "case-distinct");
        var mergedGonePath = CreateVerifiableWorktree(fx, "merged-gone");
        var porcelain = BuildPorcelain(
            fx,
            (docs476Path, "b45e901211111111111111111111111111111111", "refs/heads/docs/476-s5-sample-and-docs"),
            (fix584Path, "c45e901211111111111111111111111111111111", "refs/heads/fix/issue-584-z21-bc-parser-lean"),
            (caseDistinctPath, "d45e901211111111111111111111111111111111", "refs/heads/feat/Merged-Case"),
            (mergedGonePath, "e45e901211111111111111111111111111111111", "refs/heads/feat/merged-case"));

        var branchRefs = string.Join('\n', [
            "main|",
            "docs/476-s5-sample-and-docs|[gone]",
            "fix/issue-584-z21-bc-parser-lean|",
            "feat/Merged-Case|[gone]",
            "feat/merged-case|[gone]"
        ]);

        var runner = CreateRunner(
            porcelain,
            branchRefs: branchRefs,
            mergeCheck: MergeCheck.Succeeds,
            mergedBranches: "feat/merged-case",
            targetRepoPath: fx.MobaFlowPath);

        var provider = new WorktreeProvider(runner);
        var paths = CreatePaths(fx);

        var (worktrees, health) = await provider.GetWorktreesAsync(paths, [], CancellationToken.None);
        Assert.Equal("ok", health.Status);

        var docs476 = Assert.Single(worktrees, w => w.Branch == "docs/476-s5-sample-and-docs");
        Assert.Equal("active", docs476.Status);
        Assert.False(docs476.IsDirty);
        Assert.False(docs476.IsStatusUnknown);

        var fix584 = Assert.Single(worktrees, w => w.Branch == "fix/issue-584-z21-bc-parser-lean");
        Assert.Equal("active", fix584.Status);
        Assert.False(fix584.IsDirty);
        Assert.False(fix584.IsStatusUnknown);

        // Case-sensitive Git ref comparison must not conflate feat/Merged-Case with merged feat/merged-case.
        var caseDistinct = Assert.Single(worktrees, w => w.Branch == "feat/Merged-Case");
        Assert.Equal("active", caseDistinct.Status);
        Assert.False(caseDistinct.IsStatusUnknown);

        // Only the branch positively verified in git branch --merged is marked stale.
        var mergedGone = Assert.Single(worktrees, w => w.Branch == "feat/merged-case");
        Assert.Equal("stale", mergedGone.Status);
        Assert.False(mergedGone.IsStatusUnknown);

        var (branches, staleLocalCount, _) = await provider.GetBranchHygieneAsync(paths, [], CancellationToken.None);
        Assert.Equal(1, staleLocalCount);
        var docs476Branch = Assert.Single(branches, b => b.Name == "docs/476-s5-sample-and-docs" && b.Scope == "local");
        Assert.Equal("active", docs476Branch.Status);
        Assert.True(docs476Branch.UpstreamGone);

        var fix584Branch = Assert.Single(branches, b => b.Name == "fix/issue-584-z21-bc-parser-lean" && b.Scope == "local");
        Assert.Equal("active", fix584Branch.Status);

        var caseDistinctBranch = Assert.Single(branches, b => b.Name == "feat/Merged-Case" && b.Scope == "local");
        Assert.Equal("active", caseDistinctBranch.Status);

        var mergedGoneBranch = Assert.Single(branches, b => b.Name == "feat/merged-case" && b.Scope == "local");
        Assert.Equal("stale", mergedGoneBranch.Status);
    }

    [Theory]
    [InlineData(MergeCheck.Succeeds)]
    [InlineData(MergeCheck.MergedCommandFails)]
    public async Task WorktreeProvider_DetachedHeadWorktree_IsNeverMarkedMergedOrStale(MergeCheck mergeCheck)
    {
        using var fx = new TempDashboardFixture();
        var detachedPath = CreateVerifiableWorktree(fx, "detached-review");
        var porcelain = $"""
            worktree {ToPorcelainPath(fx.MobaFlowPath)}
            HEAD {MainHead}
            branch refs/heads/main

            worktree {ToPorcelainPath(detachedPath)}
            HEAD d45e901211111111111111111111111111111111
            detached
            """;

        var runner = CreateRunner(
            porcelain,
            branchRefs: "main|\nfeat/other|",
            mergeCheck: mergeCheck,
            mergedBranches: "feat/other\n(detached)");

        var (worktrees, _) = await new WorktreeProvider(runner)
            .GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);

        Assert.Equal(2, worktrees.Count);
        var detached = Assert.Single(worktrees, w => !w.IsMain);
        Assert.Equal("(detached)", detached.Branch);
        Assert.Equal("d45e9012", detached.HeadShort);
        Assert.Equal("active", detached.Status);
        Assert.False(detached.IsStatusUnknown);
    }

    [Fact]
    public async Task WorktreeProvider_ResolveIntegrationBaseRef_RequestsFullRefnamesAndResolvesRefsHeadsMain()
    {
        using var fx = new TempDashboardFixture();
        var featPath = CreateVerifiableWorktree(fx, "local-main-only");
        var porcelain = BuildPorcelain(
            fx,
            (featPath, "e45e901211111111111111111111111111111111", "refs/heads/feat/local-main-only"));

        var seenCommands = new List<IReadOnlyList<string>>();
        var runner = new FakeCommandRunner((fileName, args) =>
        {
            if (fileName != "git")
            {
                return new CommandResult(1, string.Empty, "unexpected");
            }

            seenCommands.Add(args);
            if (args.Contains("worktree"))
            {
                return new CommandResult(0, porcelain, string.Empty);
            }

            if (args.Contains("refs/heads/main") && args.Contains("--format=%(refname) %(objectname)"))
            {
                return new CommandResult(0, "refs/heads/main\n", string.Empty);
            }

            if (args.Contains("--merged"))
            {
                var baseRef = args[args.ToList().IndexOf("--merged") + 1];
                Assert.Equal("refs/heads/main", baseRef);
                return new CommandResult(0, args.Contains("-r") ? string.Empty : "feat/local-main-only\n", string.Empty);
            }

            if (args.Contains("for-each-ref") && args.Contains("refs/heads"))
            {
                return new CommandResult(0, "main|\nfeat/local-main-only|\n", string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var (worktrees, _) = await new WorktreeProvider(runner)
            .GetWorktreesAsync(CreatePaths(fx), [], CancellationToken.None);

        var wt = Assert.Single(worktrees, w => w.Branch == "feat/local-main-only");
        Assert.Equal("stale", wt.Status);
        Assert.Contains(seenCommands, c =>
            c.Contains("for-each-ref") &&
            c.Contains("--format=%(refname) %(objectname)") &&
            c.Contains("refs/remotes/origin/main") &&
            c.Contains("refs/remotes/github/main") &&
            c.Contains("refs/heads/main"));
    }

    public enum MergeCheck
    {
        Succeeds,
        MergedCommandFails,
        BaseRefMissing
    }

    private static FakeCommandRunner CreateRunner(
        string porcelain,
        string branchRefs,
        MergeCheck mergeCheck,
        string mergedBranches,
        string? targetRepoPath = null,
        Action? onCall = null)
    {
        return new FakeCommandRunner((fileName, args) =>
        {
            onCall?.Invoke();
            if (fileName != "git")
            {
                return new CommandResult(1, string.Empty, "unexpected");
            }

            if (targetRepoPath is not null)
            {
                var cIndex = args.ToList().IndexOf("-C");
                var repoArg = cIndex >= 0 && cIndex + 1 < args.Count ? args[cIndex + 1] : null;
                if (repoArg is not null && !string.Equals(repoArg, targetRepoPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Contains("for-each-ref") && args.Contains("refs/heads"))
                    {
                        return new CommandResult(0, "main|\n", string.Empty);
                    }

                    return new CommandResult(0, string.Empty, string.Empty);
                }
            }

            if (args.Contains("worktree"))
            {
                return new CommandResult(0, porcelain, string.Empty);
            }

            if (args.Contains("for-each-ref") && args.Contains("refs/heads/main"))
            {
                return mergeCheck == MergeCheck.BaseRefMissing
                    ? new CommandResult(0, string.Empty, string.Empty)
                    : new CommandResult(0, $"refs/remotes/origin/main {MainHead}\n", string.Empty);
            }

            if (args.Contains("--merged"))
            {
                return mergeCheck == MergeCheck.MergedCommandFails
                    ? new CommandResult(128, mergedBranches, "fatal: malformed object name refs/remotes/origin/main")
                    : new CommandResult(0, args.Contains("-r") ? string.Empty : mergedBranches, string.Empty);
            }

            if (args.Contains("for-each-ref") && args.Contains("refs/heads"))
            {
                // Like git: the upstream column is only printed when the format asks for it.
                var output = args.Any(static a => a.Contains("%(upstream:track)", StringComparison.Ordinal))
                    ? branchRefs
                    : string.Join('\n', branchRefs.Split('\n').Select(static line => line.Split('|')[0]));
                return new CommandResult(0, output, string.Empty);
            }

            if (args.Contains("status") && args.Contains("--porcelain"))
            {
                return new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });
    }

    private static void WriteReflog(TempDashboardFixture fx, string branch, string content)
    {
        var path = Path.Combine([fx.MobaFlowPath, ".git", "logs", "refs", "heads", .. branch.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string CreateVerifiableWorktree(TempDashboardFixture fx, string name)
    {
        var wtPath = Path.Combine(fx.MobaFlowPath, "artifacts", "worktrees", name);
        var wtGitDir = Path.Combine(fx.MobaFlowPath, ".git", "worktrees", name);
        Directory.CreateDirectory(wtPath);
        Directory.CreateDirectory(wtGitDir);
        File.WriteAllText(Path.Combine(wtPath, ".git"), $"gitdir: ../../../.git/worktrees/{name}\n");
        File.WriteAllText(Path.Combine(wtGitDir, "gitdir"), Path.Combine(wtPath, ".git") + "\n");
        File.WriteAllText(Path.Combine(wtGitDir, "commondir"), "../..\n");
        return wtPath;
    }

    private static string BuildPorcelain(
        TempDashboardFixture fx,
        params (string Path, string Head, string BranchRef)[] worktrees)
    {
        var stanzas = new List<string>
        {
            $"worktree {ToPorcelainPath(fx.MobaFlowPath)}\nHEAD {MainHead}\nbranch refs/heads/main"
        };
        stanzas.AddRange(worktrees.Select(w => $"worktree {ToPorcelainPath(w.Path)}\nHEAD {w.Head}\nbranch {w.BranchRef}"));
        return string.Join("\n\n", stanzas) + "\n";
    }

    private static string ToPorcelainPath(string path) => path.Replace('\\', '/');

    private static ResolvedDashboardPaths CreatePaths(TempDashboardFixture fx) => new(
        fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
        fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

    private static MemoryStream TextStream(string text) => new(System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>Ignores cancellation on purpose, like a stalled network drive.</summary>
    private sealed class NeverCompletingStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(new TaskCompletionSource<int>().Task);
    }

    private sealed class PositionTrackingStream(MemoryStream source) : MemoryStream
    {
        public static long LastBytesRead { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            LastBytesRead = source.Position;
            return read;
        }
    }
}
