using System.Diagnostics;
using System.Globalization;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    // Same grace period as -WorktreeGraceHours in scripts/Invoke-RepoHygiene.ps1.
    private static readonly TimeSpan NewBranchGracePeriod = TimeSpan.FromHours(6);

    // A branch without own commits has a single reflog line, so larger files need not be read.
    private const int MaxNewBranchReflogBytes = 4096;
    private static readonly TimeSpan NewBranchLookupBudget = TimeSpan.FromSeconds(1);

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

        var (baseRef, baseTip) = baseRefTask.Result;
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
            baseTip,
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
    /// A branch counts as new when its only reflog entry is its creation and it either still sits on the integration
    /// tip or was created within the grace period. Missing evidence never makes a branch new.
    /// The reflog files are read directly: no git process per branch, and one time budget for all branches together.
    /// </summary>
    private static async Task<HashSet<string>> FindNewBranchesAsync(
        string repoPath,
        string baseTip,
        IEnumerable<string> mergedLocalBranches,
        CancellationToken cancellationToken)
    {
        var newBranches = new HashSet<string>(StringComparer.Ordinal);
        if (ResolveExpectedCommonGitDir(repoPath) is not { } commonGitDir)
        {
            return newBranches;
        }

        var createdAfter = DateTimeOffset.UtcNow.Subtract(NewBranchGracePeriod).ToUnixTimeSeconds();
        var elapsed = Stopwatch.StartNew();
        foreach (var branch in mergedLocalBranches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > NewBranchLookupBudget)
            {
                break;
            }

            var reflogPath = Path.Combine(commonGitDir, "logs", "refs", "heads", branch.Replace('/', Path.DirectorySeparatorChar));
            if (!PathWhitelistGuard.IsAllowedContainedFilePath(reflogPath, commonGitDir, MaxNewBranchReflogBytes))
            {
                continue;
            }

            try
            {
                var reflog = await File.ReadAllTextAsync(reflogPath, cancellationToken).ConfigureAwait(false);
                if (IsNewBranchReflog(reflog, baseTip, createdAfter))
                {
                    newBranches.Add(branch);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // No readable evidence: the branch keeps its verified "merged" state.
            }
        }

        return newBranches;
    }

    /// <summary>
    /// Checks a whole reflog file. Git starts a new file with <c>old new name &lt;mail&gt; unixtime zone TAB message</c>
    /// when it creates a branch, so any second line means that the branch has moved since.
    /// </summary>
    internal static bool IsNewBranchReflog(string reflog, string baseTip, long createdAfterUnixSeconds)
    {
        var line = reflog.TrimEnd('\r', '\n');
        var tab = line.IndexOf('\t', StringComparison.Ordinal);
        if (tab < 0 ||
            line.Contains('\n', StringComparison.Ordinal) ||
            !line.AsSpan(tab + 1).StartsWith("branch: Created from ", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return false;
        }

        return (baseTip.Length > 0 && string.Equals(parts[1], baseTip, StringComparison.OrdinalIgnoreCase)) ||
               (long.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var createdAt) &&
                createdAt >= createdAfterUnixSeconds);
    }

    private async Task<(string? RefName, string Tip)> ResolveIntegrationBaseRefAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunReadOnlyGitAsync(
            repoPath,
            [
                "for-each-ref",
                "--format=%(refname) %(objectname)",
                "refs/remotes/origin/main",
                "refs/remotes/github/main",
                "refs/heads/main"
            ],
            TimeSpan.FromSeconds(4),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
        {
            return (null, string.Empty);
        }

        var available = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split(' ', 2);
            if (parts[0].Length > 0)
            {
                available[parts[0]] = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            }
        }

        foreach (var refName in new[] { "refs/remotes/origin/main", "refs/remotes/github/main", "refs/heads/main" })
        {
            if (available.TryGetValue(refName, out var tip))
            {
                return (refName, tip);
            }
        }

        return (null, string.Empty);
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
