using System.Globalization;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    // Same grace period as -WorktreeGraceHours in scripts/Invoke-RepoHygiene.ps1.
    private static readonly TimeSpan NewBranchGracePeriod = TimeSpan.FromHours(6);

    /// <param name="NewBranches">Subset of <paramref name="MergedBranches"/> that has no commits of its own yet.</param>
    internal sealed record BranchMergeState(
        bool MergeCheckSucceeded,
        IReadOnlySet<string> MergedBranches,
        IReadOnlySet<string> NewBranches);

    private async Task<BranchMergeState> ReadLocalBranchMergeStateAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return NoMergeState(mergeCheckSucceeded: false);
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
            return NoMergeState(mergeCheckSucceeded: true);
        }

        var baseRef = baseRefTask.Result;
        if (string.IsNullOrWhiteSpace(baseRef))
        {
            return NoMergeState(mergeCheckSucceeded: false);
        }

        var (mergedOk, mergedBranches) = await ReadMergedBranchNamesAsync(
            repoPath,
            baseRef,
            remoteBranches: false,
            cancellationToken).ConfigureAwait(false);

        if (!mergedOk)
        {
            return NoMergeState(mergeCheckSucceeded: false);
        }

        var newBranches = await FindNewBranchesAsync(
            repoPath,
            baseRef,
            nonMainBranches.Where(mergedBranches.Contains),
            cancellationToken).ConfigureAwait(false);
        return new BranchMergeState(true, mergedBranches, newBranches);
    }

    private static BranchMergeState NoMergeState(bool mergeCheckSucceeded) => new(
        mergeCheckSucceeded,
        new HashSet<string>(StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// <c>git branch --merged</c> also lists branches that were just created and have no commits of their own.
    /// A branch counts as new when its newest reflog entry is its creation and it either still sits on the
    /// integration tip or was created within the grace period. Missing evidence never makes a branch new.
    /// </summary>
    private async Task<HashSet<string>> FindNewBranchesAsync(
        string repoPath,
        string baseRef,
        IEnumerable<string> mergedLocalBranches,
        CancellationToken cancellationToken)
    {
        var newBranches = new HashSet<string>(StringComparer.Ordinal);
        var candidates = mergedLocalBranches.ToList();
        if (candidates.Count == 0)
        {
            return newBranches;
        }

        var baseResult = await RunReadOnlyGitAsync(
            repoPath,
            ["rev-parse", "--verify", "--quiet", $"{baseRef}^{{commit}}"],
            TimeSpan.FromSeconds(4),
            cancellationToken).ConfigureAwait(false);
        var baseTip = baseResult.Succeeded ? baseResult.StdOut.Trim() : string.Empty;
        var createdAfter = DateTimeOffset.UtcNow.Subtract(NewBranchGracePeriod).ToUnixTimeSeconds();

        using var gate = new SemaphoreSlim(6, 6);
        var checks = candidates.Select(async branch =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var reflog = await RunReadOnlyGitAsync(
                    repoPath,
                    ["reflog", "show", "-n", "1", "--date=unix", "--format=%H%x09%gd%x09%gs", $"refs/heads/{branch}", "--"],
                    TimeSpan.FromSeconds(4),
                    cancellationToken).ConfigureAwait(false);
                return reflog.Succeeded && IsNewBranchReflogEntry(reflog.StdOut, baseTip, createdAfter);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(checks).ConfigureAwait(false);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (results[i])
            {
                newBranches.Add(candidates[i]);
            }
        }

        return newBranches;
    }

    /// <summary>Parses one <c>%H TAB %gd TAB %gs</c> line, e.g. <c>sha, feat/x@{1797952583}, branch: Created from main</c>.</summary>
    internal static bool IsNewBranchReflogEntry(string reflogLine, string baseTip, long createdAfterUnixSeconds)
    {
        var parts = reflogLine.Trim().Split('\t', 3);
        if (parts.Length != 3 || !parts[2].StartsWith("branch: Created from ", StringComparison.Ordinal))
        {
            return false;
        }

        if (baseTip.Length > 0 && string.Equals(parts[0], baseTip, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var selector = parts[1];
        var open = selector.LastIndexOf("@{", StringComparison.Ordinal);
        return open >= 0 &&
               selector.EndsWith('}') &&
               long.TryParse(selector.AsSpan(open + 2, selector.Length - open - 3), NumberStyles.None, CultureInfo.InvariantCulture, out var createdAt) &&
               createdAt >= createdAfterUnixSeconds;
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
