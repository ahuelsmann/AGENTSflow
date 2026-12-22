using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    public async Task<(IReadOnlyList<BranchHygieneInfo> Branches, int StaleLocalCount, int StaleRemoteCount)> GetBranchHygieneAsync(
        ResolvedDashboardPaths paths,
        IReadOnlyList<PullRequestInfo> openPullRequests,
        CancellationToken cancellationToken)
    {
        var openPrByBranch = openPullRequests
            .Where(p => !string.IsNullOrWhiteSpace(p.Branch))
            .GroupBy(p => p.Branch, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Number, StringComparer.Ordinal);

        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sameRepo = !string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) &&
            !string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath) &&
            PathsEqualIgnoringTrailingSeparator(Path.GetFullPath(paths.MobaFlowRepoPath), Path.GetFullPath(paths.AgentsFlowRepoPath), pathComparison);

        var primaryLabel = sameRepo ? "AGENTSflow" : ResolvePrimaryWorkspaceLabel(paths);
        var flowLocalTask = ReadLocalBranchesAsync(paths.MobaFlowRepoPath, primaryLabel, openPrByBranch, cancellationToken);
        var flowRemoteTask = ReadRemoteOriginBranchesAsync(paths.MobaFlowRepoPath, primaryLabel, openPrByBranch, cancellationToken);
        var devLocalTask = sameRepo
            ? Task.FromResult(new List<BranchHygieneInfo>())
            : ReadLocalBranchesAsync(paths.AgentsFlowRepoPath, "AGENTSflow", openPrByBranch: null, cancellationToken);

        await Task.WhenAll(flowLocalTask, flowRemoteTask, devLocalTask).ConfigureAwait(false);

        var all = new List<BranchHygieneInfo>();
        all.AddRange(flowLocalTask.Result);
        all.AddRange(flowRemoteTask.Result);
        all.AddRange(devLocalTask.Result);

        var sorted = all
            .OrderBy(b => b.Status == "stale" ? 0 : 1)
            .ThenBy(b => b.Scope == "local" ? 0 : 1)
            .ThenBy(b => b.Repository, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var staleLocalCount = sorted.Count(b => b.Status == "stale" && b.Scope == "local");
        var staleRemoteCount = sorted.Count(b => b.Status == "stale" && b.Scope == "remote");
        return (sorted, staleLocalCount, staleRemoteCount);
    }

    private async Task<List<BranchHygieneInfo>> ReadLocalBranchesAsync(
        string repoPath,
        string repositoryLabel,
        IReadOnlyDictionary<string, int>? openPrByBranch,
        CancellationToken cancellationToken)
    {
        var list = new List<BranchHygieneInfo>();
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return list;
        }

        var result = await RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)|%(upstream:track)", "refs/heads"],
            TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return list;
        }

        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var candidates = new List<(string Name, bool UpstreamGone)>();
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('|', 2);
            var name = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "main", StringComparison.Ordinal))
            {
                continue;
            }

            var track = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            var upstreamGone = track.Contains("[gone]", StringComparison.OrdinalIgnoreCase);
            candidates.Add((name, upstreamGone));
        }

        var needsMergeCheck = candidates.Any(c =>
            !string.Equals(c.Name, "claude/review-from-start", StringComparison.Ordinal) &&
            (openPrByBranch is null || !openPrByBranch.ContainsKey(c.Name)));

        HashSet<string>? mergedBranches = null;
        HashSet<string>? newBranches = null;
        if (needsMergeCheck)
        {
            var (baseRef, baseTip) = await ResolveIntegrationBaseRefAsync(repoPath, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(baseRef))
            {
                var (mergedOk, resolvedMerged) = await ReadMergedBranchNamesAsync(
                    repoPath, baseRef, remoteBranches: false, cancellationToken).ConfigureAwait(false);
                if (mergedOk)
                {
                    mergedBranches = resolvedMerged;
                    newBranches = await FindNewBranchesAsync(
                        repoPath,
                        baseTip,
                        candidates.Select(static c => c.Name).Where(resolvedMerged.Contains),
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        foreach (var c in candidates)
        {
            var isMerged = mergedBranches is not null && mergedBranches.Contains(c.Name);
            var (status, linkedPr) = ClassifyBranchStatus(c.Name, openPrByBranch, isMerged);
            if (status == "stale" && newBranches?.Contains(c.Name) == true)
            {
                status = "new";
            }

            list.Add(new BranchHygieneInfo(
                Repository: repositoryLabel,
                Name: c.Name,
                Scope: "local",
                Status: status,
                UpstreamGone: c.UpstreamGone,
                LinkedPrNumber: linkedPr));
        }

        return list;
    }

    private async Task<List<BranchHygieneInfo>> ReadRemoteOriginBranchesAsync(
        string repoPath,
        string repositoryLabel,
        IReadOnlyDictionary<string, int> openPrByBranch,
        CancellationToken cancellationToken)
    {
        var list = new List<BranchHygieneInfo>();
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return list;
        }

        var result = await RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)", "refs/remotes/origin"],
            TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return list;
        }

        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var candidates = new List<(string RawName, string BranchName)>();
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var rawName = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(rawName) ||
                string.Equals(rawName, "origin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawName, "origin/HEAD", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawName, "origin/main", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var branchName = rawName.StartsWith("origin/", StringComparison.OrdinalIgnoreCase)
                ? rawName["origin/".Length..]
                : rawName;

            if (string.IsNullOrWhiteSpace(branchName) ||
                string.Equals(branchName, "main", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            candidates.Add((rawName, branchName));
        }

        var needsMergeCheck = candidates.Any(c =>
            !string.Equals(c.BranchName, "claude/review-from-start", StringComparison.Ordinal) &&
            !openPrByBranch.ContainsKey(c.BranchName));

        HashSet<string>? mergedRemoteBranches = null;
        if (needsMergeCheck)
        {
            var (baseRef, _) = await ResolveIntegrationBaseRefAsync(repoPath, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(baseRef))
            {
                var (mergedOk, resolvedMerged) = await ReadMergedBranchNamesAsync(
                    repoPath, baseRef, remoteBranches: true, cancellationToken).ConfigureAwait(false);
                if (mergedOk)
                {
                    mergedRemoteBranches = resolvedMerged;
                }
            }
        }

        foreach (var c in candidates)
        {
            var isMerged = mergedRemoteBranches is not null && mergedRemoteBranches.Contains(c.RawName);
            var (status, linkedPr) = ClassifyBranchStatus(c.BranchName, openPrByBranch, isMerged);
            list.Add(new BranchHygieneInfo(
                Repository: repositoryLabel,
                Name: c.BranchName,
                Scope: "remote",
                Status: status,
                UpstreamGone: false,
                LinkedPrNumber: linkedPr));
        }

        return list;
    }

    private static (string Status, int? LinkedPr) ClassifyBranchStatus(
        string branchName,
        IReadOnlyDictionary<string, int>? openPrByBranch,
        bool isMerged)
    {
        if (openPrByBranch is not null && openPrByBranch.TryGetValue(branchName, out var prNumber))
        {
            return ("active", prNumber);
        }

        if (string.Equals(branchName, "claude/review-from-start", StringComparison.Ordinal))
        {
            return ("active", null);
        }

        return isMerged
            ? ("stale", null)
            : ("active", null);
    }
}
