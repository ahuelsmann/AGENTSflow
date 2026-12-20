using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;
using FakeCommandRunner = AGENTSflow.Dashboard.Api.Tests.PipelineAndWorktreeProviderTests.FakeCommandRunner;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 finding C1: worktrees are only flagged stale when git verifies the branch as merged
/// (or its upstream is gone); unverifiable merge state fails closed to "active" with IsStatusUnknown.
/// </summary>
public sealed class WorktreeMergeCheckRegressionTests
{
    private const string MainHead = "72a78bd01ae219358776e665444550a1353ea2b2";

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

        // A gone upstream without ahead commits is evidence that does not depend on the merge check.
        var gone = Assert.Single(worktrees, w => w.Branch == "feat/gone-upstream");
        Assert.Equal("stale", gone.Status);
        Assert.False(gone.IsStatusUnknown);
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
        string mergedBranches)
    {
        return new FakeCommandRunner((fileName, args) =>
        {
            if (fileName != "git")
            {
                return new CommandResult(1, string.Empty, "unexpected");
            }

            if (args.Contains("worktree"))
            {
                return new CommandResult(0, porcelain, string.Empty);
            }

            if (args.Contains("refs/heads/main"))
            {
                return mergeCheck == MergeCheck.BaseRefMissing
                    ? new CommandResult(0, string.Empty, string.Empty)
                    : new CommandResult(0, "origin/main", string.Empty);
            }

            if (args.Contains("--merged"))
            {
                return mergeCheck == MergeCheck.MergedCommandFails
                    ? new CommandResult(128, mergedBranches, "fatal: malformed object name origin/main")
                    : new CommandResult(0, args.Contains("-r") ? string.Empty : mergedBranches, string.Empty);
            }

            if (args.Contains("for-each-ref") && args.Contains("refs/heads"))
            {
                return new CommandResult(0, branchRefs, string.Empty);
            }

            if (args.Contains("status") && args.Contains("--porcelain"))
            {
                return new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });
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
}
