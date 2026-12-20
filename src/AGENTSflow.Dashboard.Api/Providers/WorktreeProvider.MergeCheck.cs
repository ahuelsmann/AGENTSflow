namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    internal sealed record BranchMergeState(
        bool MergeCheckSucceeded,
        IReadOnlySet<string> MergedBranches);

    private async Task<BranchMergeState> ReadLocalBranchMergeStateAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return new BranchMergeState(false, new HashSet<string>(StringComparer.Ordinal));
        }

        var refsTask = RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)", "refs/heads"],
            TimeSpan.FromSeconds(8),
            cancellationToken);
        var baseRefTask = ResolveIntegrationBaseRefAsync(repoPath, cancellationToken);

        await Task.WhenAll(refsTask, baseRefTask).ConfigureAwait(false);

        var nonMainBranches = new List<string>();
        var refsResult = refsTask.Result;
        if (refsResult.Succeeded)
        {
            var normalized = refsResult.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var name = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "main", StringComparison.Ordinal))
                {
                    continue;
                }

                nonMainBranches.Add(name);
            }
        }

        if (nonMainBranches.Count == 0 && refsResult.Succeeded)
        {
            return new BranchMergeState(true, new HashSet<string>(StringComparer.Ordinal));
        }

        var baseRef = baseRefTask.Result;
        if (string.IsNullOrWhiteSpace(baseRef))
        {
            return new BranchMergeState(false, new HashSet<string>(StringComparer.Ordinal));
        }

        var (mergedOk, mergedBranches) = await ReadMergedBranchNamesAsync(
            repoPath,
            baseRef,
            remoteBranches: false,
            cancellationToken).ConfigureAwait(false);

        return new BranchMergeState(mergedOk, mergedBranches);
    }

    private async Task<string?> ResolveIntegrationBaseRefAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunReadOnlyGitAsync(
            repoPath,
            [
                "for-each-ref",
                "--format=%(refname)",
                "refs/remotes/origin/main",
                "refs/remotes/github/main",
                "refs/heads/main"
            ],
            TimeSpan.FromSeconds(4),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
        {
            return null;
        }

        var available = new HashSet<string>(StringComparer.Ordinal);
        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var refName = rawLine.Trim();
            if (!string.IsNullOrWhiteSpace(refName))
            {
                available.Add(refName);
            }
        }

        if (available.Contains("refs/remotes/origin/main")) return "refs/remotes/origin/main";
        if (available.Contains("refs/remotes/github/main")) return "refs/remotes/github/main";
        return available.Contains("refs/heads/main") ? "refs/heads/main" : null;
    }

    private async Task<(bool Succeeded, HashSet<string> Branches)> ReadMergedBranchNamesAsync(
        string repoPath,
        string baseRef,
        bool remoteBranches,
        CancellationToken cancellationToken)
    {
        var args = remoteBranches
            ? new[] { "branch", "-r", "--merged", baseRef, "--format=%(refname:short)" }
            : new[] { "branch", "--merged", baseRef, "--format=%(refname:short)" };

        var result = await RunReadOnlyGitAsync(
            repoPath,
            args,
            TimeSpan.FromSeconds(6),
            cancellationToken).ConfigureAwait(false);

        var branches = new HashSet<string>(StringComparer.Ordinal);
        if (!result.Succeeded)
        {
            return (false, branches);
        }

        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = rawLine.Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                branches.Add(name);
            }
        }

        return (true, branches);
    }
}
