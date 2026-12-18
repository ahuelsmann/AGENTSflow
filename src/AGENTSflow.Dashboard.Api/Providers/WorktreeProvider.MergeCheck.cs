namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    internal sealed record BranchMergeState(
        bool MergeCheckSucceeded,
        IReadOnlySet<string> MergedBranches,
        IReadOnlySet<string> GoneUpstreamBranches);

    private async Task<BranchMergeState> ReadLocalBranchMergeStateAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return new BranchMergeState(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        var refsTask = RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)|%(upstream:track)", "refs/heads"],
            TimeSpan.FromSeconds(8),
            cancellationToken);
        var baseRefTask = ResolveIntegrationBaseRefAsync(repoPath, cancellationToken);

        await Task.WhenAll(refsTask, baseRefTask).ConfigureAwait(false);

        var goneBranches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nonMainBranches = new List<string>();
        var refsResult = refsTask.Result;
        if (refsResult.Succeeded)
        {
            var normalized = refsResult.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split('|', 2);
                var name = parts[0].Trim();
                if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "main", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                nonMainBranches.Add(name);
                var track = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                if (IsGoneWithoutAhead(track))
                {
                    goneBranches.Add(name);
                }
            }
        }

        if (nonMainBranches.Count == 0 && refsResult.Succeeded)
        {
            return new BranchMergeState(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), goneBranches);
        }

        var baseRef = baseRefTask.Result;
        if (string.IsNullOrWhiteSpace(baseRef))
        {
            return new BranchMergeState(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase), goneBranches);
        }

        var (mergedOk, mergedBranches) = await ReadMergedBranchNamesAsync(
            repoPath,
            baseRef,
            remoteBranches: false,
            cancellationToken).ConfigureAwait(false);

        return new BranchMergeState(mergedOk, mergedBranches, goneBranches);
    }

    private async Task<string?> ResolveIntegrationBaseRefAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunReadOnlyGitAsync(
            repoPath,
            [
                "for-each-ref",
                "--format=%(refname:short)",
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

        var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var refName = rawLine.Trim();
            if (!string.IsNullOrWhiteSpace(refName))
            {
                available.Add(refName);
            }
        }

        if (available.Contains("origin/main")) return "origin/main";
        if (available.Contains("github/main")) return "github/main";
        return available.Contains("main") ? "main" : null;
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

        var branches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

    internal static bool IsGoneWithoutAhead(string? upstreamTrack)
    {
        if (string.IsNullOrWhiteSpace(upstreamTrack))
        {
            return false;
        }

        return upstreamTrack.Contains("[gone", StringComparison.OrdinalIgnoreCase) &&
               !upstreamTrack.Contains("ahead", StringComparison.OrdinalIgnoreCase);
    }
}
