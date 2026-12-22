using System.Reflection;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Providers;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly record struct ResolvedCandidateRef(
        string FullRefName,
        string Oid,
        DateTimeOffset ObservedUtc,
        bool IsCanonicalFetchHead,
        int FetchHeadOrder,
        bool HasTrustworthyTimestamp);

    private (bool LookupSucceeded, List<ResolvedCandidateRef> Candidates) ResolveCanonicalMainCandidateRefsFromHandles(
        string verifiedGitDir,
        string verifiedCommonGitDir)
    {
        var configPath = Path.Combine(verifiedCommonGitDir, "config");
        if (!TryReadContainedTextFile(configPath, verifiedCommonGitDir, 256 * 1024, out var configContent, out var configLastWriteUtc) ||
            IsUnsafeGitConfigContent(configContent))
        {
            return (false, []);
        }

        var (firstUrlByRemote, orderedRemotes, fetchSpecsByRemote) = ParseRemoteConfigSections(configContent);
        var eligibleRemotes = new List<string>(orderedRemotes.Count);
        foreach (var remoteName in orderedRemotes)
        {
            if (!IsCanonicalAgentsFlowRemoteUrl(firstUrlByRemote[remoteName]))
            {
                continue;
            }

            if (!AreCandidateRemoteMainRefContained(verifiedCommonGitDir, remoteName))
            {
                return (false, []);
            }

            if (fetchSpecsByRemote.TryGetValue(remoteName, out var specs) &&
                HasValidMainFetchRefspec(specs, remoteName))
            {
                eligibleRemotes.Add(remoteName);
            }
        }

        if (eligibleRemotes.Count == 0)
        {
            return (true, []);
        }

        if (!TryReadCombinedFetchHeadUrls(
                verifiedGitDir,
                verifiedCommonGitDir,
                out var fetchHeadOk,
                out var fetchHeadUrlsBySha,
                out var fetchHeadLastOrderBySha,
                out var fetchHeadTotalLines,
                out var fetchHeadLastWriteUtc) ||
            !fetchHeadOk)
        {
            return (false, []);
        }

        var cloneOrigin = TryReadCloneOriginFromHeadLog(verifiedCommonGitDir);
        var candidates = new List<ResolvedCandidateRef>(eligibleRemotes.Count);
        foreach (var remoteName in eligibleRemotes)
        {
            var fullRef = $"refs/remotes/{remoteName}/main";
            if (!TryResolveDirectRefOidFromHandles(verifiedCommonGitDir, fullRef, out var refOk, out var oid, out var refLastWriteUtc, out var isFromPackedRefs) || !refOk)
            {
                return (false, []);
            }

            if (string.IsNullOrEmpty(oid))
            {
                continue;
            }

            if (!VerifyCanonicalTrackingProvenance(
                    verifiedCommonGitDir,
                    fullRef,
                    oid,
                    refLastWriteUtc,
                    isFromPackedRefs,
                    configLastWriteUtc,
                    configContent.Contains("pushurl", StringComparison.OrdinalIgnoreCase),
                    fetchHeadUrlsBySha,
                    fetchHeadLastOrderBySha,
                    fetchHeadTotalLines,
                    fetchHeadLastWriteUtc,
                    cloneOrigin,
                    out var observedUtc,
                    out var isCanonicalFetchHead,
                    out var fetchHeadOrder,
                    out var hasTrustworthyTimestamp))
            {
                return (false, []);
            }

            candidates.Add(new ResolvedCandidateRef(fullRef, oid, observedUtc, isCanonicalFetchHead, fetchHeadOrder, hasTrustworthyTimestamp));
        }

        return (true, candidates);
    }

    private static bool TryReadCombinedFetchHeadUrls(
        string verifiedGitDir,
        string verifiedCommonGitDir,
        out bool readOk,
        out Dictionary<string, List<string>> urlsBySha,
        out Dictionary<string, int> lastOrderBySha,
        out int totalLines,
        out DateTimeOffset fetchHeadLastWriteUtc)
    {
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(verifiedGitDir, verifiedCommonGitDir, pathComparison))
        {
            return TryReadCanonicalFetchHeadUrls(
                verifiedGitDir,
                0,
                out readOk,
                out urlsBySha,
                out lastOrderBySha,
                out totalLines,
                out fetchHeadLastWriteUtc);
        }

        if (!TryReadCanonicalFetchHeadUrls(
                verifiedGitDir,
                0,
                out var wtOk,
                out var wtUrls,
                out var wtOrders,
                out var wtLines,
                out var wtWriteUtc) || !wtOk ||
            !TryReadCanonicalFetchHeadUrls(
                verifiedCommonGitDir,
                0,
                out var commonOk,
                out var commonUrls,
                out var commonOrders,
                out var commonLines,
                out var commonWriteUtc) || !commonOk)
        {
            readOk = false;
            urlsBySha = [];
            lastOrderBySha = [];
            totalLines = 0;
            fetchHeadLastWriteUtc = DateTimeOffset.MinValue;
            return false;
        }

        readOk = true;
        urlsBySha = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        lastOrderBySha = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        totalLines = wtLines + commonLines;
        fetchHeadLastWriteUtc = wtWriteUtc > commonWriteUtc ? wtWriteUtc : commonWriteUtc;

        var worktreeIsNewer = wtWriteUtc >= commonWriteUtc;
        var first = (urls: worktreeIsNewer ? commonUrls : wtUrls, orders: worktreeIsNewer ? commonOrders : wtOrders);
        var second = (urls: worktreeIsNewer ? wtUrls : commonUrls, orders: worktreeIsNewer ? wtOrders : commonOrders);
        foreach (var (urls, orders) in new[] { (first.urls, first.orders, 0), (second.urls, second.orders, 1_000_000) }.Select(x => (x.urls, x.orders)))
        {
            foreach (var kv in urls)
            {
                if (!urlsBySha.TryGetValue(kv.Key, out var merged))
                {
                    merged = [];
                    urlsBySha[kv.Key] = merged;
                }

                merged.AddRange(kv.Value);
            }
        }

        foreach (var kv in first.orders) lastOrderBySha[kv.Key] = kv.Value;
        foreach (var kv in second.orders) lastOrderBySha[kv.Key] = kv.Value + 1_000_000;
        return true;
    }

    private static bool TryReadCanonicalFetchHeadUrls(
        string gitRootDir,
        int orderOffset,
        out bool readOk,
        out Dictionary<string, List<string>> urlsBySha,
        out Dictionary<string, int> lastOrderBySha,
        out int totalLines,
        out DateTimeOffset fetchHeadLastWriteUtc)
    {
        readOk = true;
        urlsBySha = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        lastOrderBySha = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        totalLines = 0;
        fetchHeadLastWriteUtc = DateTimeOffset.MinValue;
        var fetchHeadPath = Path.Combine(gitRootDir, "FETCH_HEAD");
        if (!Path.Exists(fetchHeadPath))
        {
            return true;
        }

        if (!TryReadContainedTextFile(fetchHeadPath, gitRootDir, 1024 * 1024, out var content, out fetchHeadLastWriteUtc))
        {
            readOk = false;
            return false;
        }

        var lineOrder = orderOffset;
        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            totalLines++;
            var m = FetchHeadMainLineRegex().Match(rawLine);
            if (!m.Success)
            {
                lineOrder++;
                continue;
            }

            var sha = m.Groups["sha"].Value.ToLowerInvariant();
            var url = m.Groups["url"].Value.Trim();
            if (!urlsBySha.TryGetValue(sha, out var list))
            {
                list = [];
                urlsBySha[sha] = list;
            }

            list.Add(url);
            lastOrderBySha[sha] = lineOrder++;
        }

        return true;
    }

    private static DateTimeOffset? ResolveWinnerFetchedAtUtc(
        IEnumerable<(string RefName, string Sha, DateTimeOffset ObservedUtc, bool IsCanonicalFetchHead, int FetchHeadOrder, bool HasTrustworthyTimestamp)> candidates,
        string winnerSha)
    {
        DateTimeOffset? newest = null;
        foreach (var c in candidates)
        {
            if (string.Equals(c.Sha, winnerSha, StringComparison.OrdinalIgnoreCase) &&
                c.HasTrustworthyTimestamp &&
                c.ObservedUtc > DateTimeOffset.MinValue &&
                (newest is null || c.ObservedUtc > newest.Value))
            {
                newest = c.ObservedUtc;
            }
        }

        return newest;
    }

    private async Task<(bool LookupSucceeded, string? RefName, string? Sha, DateTimeOffset? FetchedAtUtc)> ResolveDescendantMainRefAsync(
        string isolatedGitDir,
        string verifiedObjectsDir,
        IReadOnlyList<ResolvedCandidateRef> rawCandidates,
        CancellationToken cancellationToken)
    {
        var peeled = new List<(string RefName, string Sha, DateTimeOffset ObservedUtc, bool IsCanonicalFetchHead, int FetchHeadOrder, bool HasTrustworthyTimestamp)>(rawCandidates.Count);
        foreach (var item in rawCandidates)
        {
            var objType = await RunBuildFreshnessOdbGitAsync(
                isolatedGitDir,
                verifiedObjectsDir,
                ["cat-file", "-t", item.Oid],
                cancellationToken).ConfigureAwait(false);
            if (!objType.Succeeded)
            {
                return (false, null, null, null);
            }

            var kind = objType.StdOut.Trim();
            if (string.Equals(kind, "commit", StringComparison.OrdinalIgnoreCase))
            {
                peeled.Add((item.FullRefName, item.Oid, item.ObservedUtc, item.IsCanonicalFetchHead, item.FetchHeadOrder, item.HasTrustworthyTimestamp));
                continue;
            }

            if (string.Equals(kind, "tag", StringComparison.OrdinalIgnoreCase))
            {
                var commitRes = await RunBuildFreshnessOdbGitAsync(
                    isolatedGitDir,
                    verifiedObjectsDir,
                    ["rev-parse", "--verify", "--quiet", $"{item.Oid}^{{commit}}"],
                    cancellationToken).ConfigureAwait(false);
                var commitSha = commitRes.Succeeded ? NormalizeCommitSha(commitRes.StdOut) : null;
                if (commitSha is not { Length: 40 })
                {
                    return (false, null, null, null);
                }

                peeled.Add((item.FullRefName, commitSha, item.ObservedUtc, item.IsCanonicalFetchHead, item.FetchHeadOrder, item.HasTrustworthyTimestamp));
                continue;
            }

            return (false, null, null, null);
        }

        if (peeled.Count == 0)
        {
            return (true, null, null, null);
        }

        if (peeled.Select(static p => p.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            return (true, peeled[0].RefName, peeled[0].Sha, ResolveWinnerFetchedAtUtc(peeled, peeled[0].Sha));
        }

        // If any disagreeing candidate lacks a trustworthy per-ref fetch timestamp (e.g. packed ref tied only to a
        // multi-line FETCH_HEAD), compare strictly by `--append` FETCH_HEAD order when all belong to FETCH_HEAD,
        // otherwise refuse to guess between unordered tips (`unknown`).
        if (peeled.Any(static p => !p.HasTrustworthyTimestamp))
        {
            if (peeled.All(static p => p.IsCanonicalFetchHead && p.FetchHeadOrder >= 0))
            {
                var maxOrder = peeled.Max(static p => p.FetchHeadOrder);
                var newestOrder = peeled.Where(p => p.FetchHeadOrder == maxOrder).ToList();
                if (newestOrder.Select(static p => p.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                {
                    return (true, newestOrder[0].RefName, newestOrder[0].Sha, ResolveWinnerFetchedAtUtc(newestOrder, newestOrder[0].Sha));
                }
            }

            return (true, null, null, null);
        }

        // Compare strict recency across ALL verified candidates first; use FETCH_HEAD order only to break ties
        // when candidates cannot be distinguished by recency (within 50ms of maxObserved).
        var maxObserved = peeled.Max(static p => p.ObservedUtc);
        var exactNewest = peeled.Where(p => p.ObservedUtc >= maxObserved.AddMilliseconds(-50)).ToList();
        List<(string RefName, string Sha, DateTimeOffset ObservedUtc, bool IsCanonicalFetchHead, int FetchHeadOrder, bool HasTrustworthyTimestamp)> latestWindow;
        if (exactNewest.Select(static p => p.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            latestWindow = exactNewest;
        }
        else if (exactNewest.All(static p => p.IsCanonicalFetchHead && p.FetchHeadOrder >= 0))
        {
            var maxOrder = exactNewest.Max(static p => p.FetchHeadOrder);
            latestWindow = exactNewest.Where(p => p.FetchHeadOrder == maxOrder).ToList();
        }
        else
        {
            latestWindow = exactNewest;
        }

        if (latestWindow.Select(static p => p.Sha).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            return (true, latestWindow[0].RefName, latestWindow[0].Sha, ResolveWinnerFetchedAtUtc(latestWindow, latestWindow[0].Sha));
        }

        for (var i = 0; i < latestWindow.Count; i++)
        {
            var candidate = latestWindow[i];
            var descendsFromAll = true;
            for (var j = 0; j < latestWindow.Count; j++)
            {
                if (i == j || string.Equals(latestWindow[j].Sha, candidate.Sha, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isAnc = await RunBuildFreshnessOdbGitAsync(
                    isolatedGitDir,
                    verifiedObjectsDir,
                    ["merge-base", "--is-ancestor", latestWindow[j].Sha, candidate.Sha],
                    cancellationToken).ConfigureAwait(false);
                if (!isAnc.Succeeded)
                {
                    descendsFromAll = false;
                    break;
                }
            }

            if (descendsFromAll)
            {
                return (true, candidate.RefName, candidate.Sha, ResolveWinnerFetchedAtUtc(latestWindow, candidate.Sha));
            }
        }

        return (true, null, null, null);
    }

    private static string CreateIsolatedOdbGitDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"agentsflow-freshness-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "refs"));
        File.WriteAllText(Path.Combine(dir, "HEAD"), "ref: refs/heads/main\n");
        return dir;
    }

    private Task<CommandResult> RunBuildFreshnessOdbGitAsync(
        string isolatedGitDir, string verifiedObjectsDir, IReadOnlyList<string> gitSubArgs, CancellationToken cancellationToken)
    {
        var args = new List<string>(10 + gitSubArgs.Count)
        {
            "--no-optional-locks", "--no-replace-objects",
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=", "-c", "core.commitGraph=false",
            "--git-dir", isolatedGitDir
        };
        args.AddRange(gitSubArgs);
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_OBJECT_DIRECTORY"] = verifiedObjectsDir,
            ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = string.Empty,
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_NO_REPLACE_OBJECTS"] = "1",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_CONFIG_COUNT"] = "0"
        };
        return _commandRunner.RunAsync("git", args, workingDirectory: null, timeout: TimeSpan.FromSeconds(3), env, cancellationToken);
    }

    internal static string? ResolveAssemblyBuildCommitSha()
    {
        var info = typeof(DashboardSnapshotService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) return null;
        var plusIndex = info.IndexOf('+', StringComparison.Ordinal);
        return plusIndex < 0 || plusIndex == info.Length - 1 ? null : NormalizeCommitSha(info[(plusIndex + 1)..]);
    }

    private static string? NormalizeCommitSha(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = CommitShaRegex().Match(raw.Trim());
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    private static string? ToShortSha(string? sha) =>
        string.IsNullOrEmpty(sha) ? null : sha.Length > 7 ? sha[..7] : sha;

    [GeneratedRegex("^(?<sha>[0-9a-f]{40})\\t[^\\t]*\\tbranch\\s+'main'\\s+of\\s+(?<url>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FetchHeadMainLineRegex();

    [GeneratedRegex("^[0-9a-f]{7,40}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommitShaRegex();
}
