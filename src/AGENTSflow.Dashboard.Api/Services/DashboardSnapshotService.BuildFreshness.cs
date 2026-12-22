using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private static readonly TimeSpan BuildFreshnessCacheTtl = TimeSpan.FromSeconds(60);

    private readonly Lock _buildFreshnessGate = new();
    private BuildFreshnessInfo? _cachedBuildFreshness;
    private string? _cachedBuildFreshnessKey;
    private DateTimeOffset _buildFreshnessExpiresAt = DateTimeOffset.MinValue;
    private Task? _inflightBuildFreshnessTask;
    private CancellationTokenSource? _inflightBuildFreshnessCts;
    private string? _inflightBuildFreshnessKey;
    private long _buildFreshnessEpoch;
    private bool _buildFreshnessDisposed;
    private readonly Dictionary<string, VerifiedTrackingTip> _verifiedCanonicalMainTips = new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct VerifiedTrackingTip(
        string Oid,
        DateTimeOffset ConfigLastWriteUtc,
        DateTimeOffset ObservedUtc,
        bool HasTrustworthyTimestamp);

    internal Task? GetInflightBuildFreshnessTaskForTesting()
    {
        lock (_buildFreshnessGate)
        {
            return _inflightBuildFreshnessTask;
        }
    }

    private BuildFreshnessInfo GetOrRefreshBuildFreshnessNonBlocking(
        ResolvedDashboardPaths paths,
        bool forceRefresh,
        DateTimeOffset now)
    {
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var approvedRoots = CollectApprovedGitRoots(paths);
        var freshnessKey = BuildFreshnessCacheKey(paths.AgentsFlowRepoPath, approvedRoots);
        lock (_buildFreshnessGate)
        {
            var sameKey = string.Equals(_cachedBuildFreshnessKey, freshnessKey, pathComparison);
            if (!forceRefresh &&
                sameKey &&
                _cachedBuildFreshness is not null &&
                now < _buildFreshnessExpiresAt)
            {
                return _cachedBuildFreshness;
            }

            StartBackgroundBuildFreshnessRefreshLocked(paths.AgentsFlowRepoPath, approvedRoots, freshnessKey, pathComparison);
            if (sameKey && _cachedBuildFreshness is not null)
            {
                return _cachedBuildFreshness;
            }
        }

        var fallbackSha = ToShortSha(NormalizeCommitSha(_buildCommitResolver()));
        return new BuildFreshnessInfo("unknown", fallbackSha, CheckedAtUtc: now);
    }

    private static string BuildFreshnessCacheKey(string? agentsFlowRepoPath, IReadOnlyList<string> approvedRoots)
    {
        var repoPart = agentsFlowRepoPath?.Trim() ?? string.Empty;
        if (approvedRoots.Count == 0)
        {
            return repoPart;
        }

        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var normalizedRoots = approvedRoots
            .Select(static r => Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Distinct(pathComparer)
            .Order(pathComparer);
        return $"{repoPart}|{string.Join('|', normalizedRoots)}";
    }

    private void StartBackgroundBuildFreshnessRefreshLocked(
        string? agentsFlowRepoPath,
        IReadOnlyList<string> approvedRoots,
        string freshnessKey,
        StringComparison pathComparison)
    {
        if (_buildFreshnessDisposed ||
            (_inflightBuildFreshnessTask is { IsCompleted: false } &&
             string.Equals(_inflightBuildFreshnessKey, freshnessKey, pathComparison)))
        {
            return;
        }

        var previousCts = _inflightBuildFreshnessCts;
        var refreshCts = new CancellationTokenSource();
        _inflightBuildFreshnessCts = refreshCts;
        try
        {
            previousCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var epoch = ++_buildFreshnessEpoch;
        _inflightBuildFreshnessKey = freshnessKey;
        var task = Task.Run(async () =>
        {
            try
            {
                var fresh = await ComputeBuildFreshnessAsync(
                    agentsFlowRepoPath,
                    refreshCts.Token,
                    approvedRoots).ConfigureAwait(false);

                lock (_buildFreshnessGate)
                {
                    if (_buildFreshnessEpoch == epoch && !_buildFreshnessDisposed)
                    {
                        _cachedBuildFreshness = fresh;
                        _cachedBuildFreshnessKey = freshnessKey;
                        _buildFreshnessExpiresAt = _timeProvider.GetUtcNow().Add(BuildFreshnessCacheTtl);
                    }
                }
            }
            catch (OperationCanceledException) when (refreshCts.IsCancellationRequested)
            {
            }
            catch
            {
                // Background failure must clear any previously verified badge so stale freshness does not linger.
                var fallback = new BuildFreshnessInfo(
                    "unknown",
                    ToShortSha(NormalizeCommitSha(_buildCommitResolver())),
                    CheckedAtUtc: _timeProvider.GetUtcNow());
                lock (_buildFreshnessGate)
                {
                    if (_buildFreshnessEpoch == epoch && !_buildFreshnessDisposed)
                    {
                        _cachedBuildFreshness = fallback;
                        _cachedBuildFreshnessKey = freshnessKey;
                        _buildFreshnessExpiresAt = _timeProvider.GetUtcNow().Add(TimeSpan.FromSeconds(15));
                    }
                }
            }
            finally
            {
                lock (_buildFreshnessGate)
                {
                    if (_buildFreshnessEpoch == epoch)
                    {
                        _inflightBuildFreshnessKey = null;
                        if (ReferenceEquals(_inflightBuildFreshnessCts, refreshCts))
                        {
                            _inflightBuildFreshnessCts = null;
                        }
                    }
                }

                refreshCts.Dispose();
            }
        });
        _inflightBuildFreshnessTask = task;
    }

    private (CancellationTokenSource? Cts, Task? Task) DetachBuildFreshnessOnDispose()
    {
        lock (_buildFreshnessGate)
        {
            _buildFreshnessDisposed = true;
            _buildFreshnessEpoch++;
            var state = (_inflightBuildFreshnessCts, _inflightBuildFreshnessTask);
            return state;
        }
    }

    private static List<string> CollectApprovedGitRoots(ResolvedDashboardPaths paths)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath))
        {
            var trimmed = paths.AgentsFlowRepoPath.Trim();
            roots.Add(trimmed);
            var primary = TryResolveStandardWorktreePrimaryRoot(
                trimmed,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (primary is not null)
            {
                roots.Add(primary);
            }
        }

        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath))
        {
            roots.Add(paths.MobaFlowRepoPath.Trim());
        }

        if (paths.Workspaces is { Count: > 0 })
        {
            foreach (var ws in paths.Workspaces)
            {
                if (!string.IsNullOrWhiteSpace(ws.RepoPath))
                {
                    roots.Add(ws.RepoPath.Trim());
                }
            }
        }

        return roots;
    }

    private async Task<BuildFreshnessInfo> ComputeLocalBuildFreshnessAsync(
        string? agentsFlowRepoPath,
        IReadOnlyCollection<string>? approvedRoots,
        string? requiredMainSha,
        CancellationToken cancellationToken)
    {
        var buildSha = NormalizeCommitSha(_buildCommitResolver());
        var buildShort = ToShortSha(buildSha);
        if (string.IsNullOrEmpty(buildSha) ||
            string.IsNullOrWhiteSpace(agentsFlowRepoPath) ||
            !TryVerifyContainedGitMetadata(agentsFlowRepoPath, approvedRoots, out var verifiedGitDir, out var verifiedCommonGitDir) ||
            string.IsNullOrWhiteSpace(verifiedGitDir) ||
            string.IsNullOrWhiteSpace(verifiedCommonGitDir))
        {
            return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
        }

        // Resolve canonical tracking refs purely through contained C# file handles before touching any Git subprocess,
        // and isolate Git ODB commands inside a process-owned empty `--git-dir` pointing only at the verified `objects/`.
        var verifiedObjectsDir = Path.Combine(verifiedCommonGitDir, "objects");
        var (lookupOk, resolvedRefs) = ResolveCanonicalMainCandidateRefsFromHandles(verifiedGitDir, verifiedCommonGitDir);
        if (!lookupOk || resolvedRefs.Count == 0)
        {
            return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
        }

        var isolatedGitDir = CreateIsolatedOdbGitDir();
        var isolatedObjectsDir = Path.Combine(isolatedGitDir, "objects");
        try
        {
            var odbPrep = TryPrepareIsolatedOdb(
                isolatedGitDir,
                verifiedCommonGitDir,
                verifiedObjectsDir,
                isolatedObjectsDir,
                buildSha,
                resolvedRefs,
                cancellationToken);
            if (!odbPrep.Succeeded)
            {
                return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
            }

            string resolvedFullSha;
            if (!string.IsNullOrEmpty(odbPrep.ResolvedBuildSha))
            {
                resolvedFullSha = odbPrep.ResolvedBuildSha;
            }
            else if (buildSha.Length < 40)
            {
                var disambigResult = await RunBuildFreshnessOdbGitAsync(
                    isolatedGitDir,
                    isolatedObjectsDir,
                    ["rev-parse", "--disambiguate=" + buildSha],
                    cancellationToken).ConfigureAwait(false);
                var objectLines = disambigResult.Succeeded
                    ? disambigResult.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : [];
                if (objectLines.Length != 1)
                {
                    return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
                }

                var candidateSha = NormalizeCommitSha(objectLines[0]);
                if (candidateSha is null || candidateSha.Length != 40)
                {
                    return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
                }

                resolvedFullSha = candidateSha;
            }
            else
            {
                resolvedFullSha = buildSha;
            }

            var typeResult = await RunBuildFreshnessOdbGitAsync(
                isolatedGitDir,
                isolatedObjectsDir,
                ["cat-file", "-t", resolvedFullSha],
                cancellationToken).ConfigureAwait(false);
            if (!typeResult.Succeeded ||
                !string.Equals(typeResult.StdOut.Trim(), "commit", StringComparison.OrdinalIgnoreCase))
            {
                return new BuildFreshnessInfo("unknown", buildShort, CheckedAtUtc: _timeProvider.GetUtcNow());
            }

            buildSha = resolvedFullSha;
            buildShort = ToShortSha(buildSha);

            var (descOk, mainRef, mainSha, mainFetchedAtUtc) = await ResolveDescendantMainRefAsync(
                isolatedGitDir,
                isolatedObjectsDir,
                resolvedRefs,
                cancellationToken).ConfigureAwait(false);
            var mainShort = ToShortSha(mainSha);
            if (!descOk || string.IsNullOrEmpty(mainRef) || string.IsNullOrEmpty(mainSha) ||
                (requiredMainSha is not null && !string.Equals(mainSha, requiredMainSha, StringComparison.OrdinalIgnoreCase)))
            {
                return new BuildFreshnessInfo("unknown", buildShort, mainShort, CheckedAtUtc: _timeProvider.GetUtcNow(), MainFetchedAtUtc: mainFetchedAtUtc);
            }

            var status = "unknown";
            var commitsBehind = 0;
            if (string.Equals(buildSha, mainSha, StringComparison.OrdinalIgnoreCase))
            {
                status = "up_to_date";
            }
            else
            {
                var isBehindResult = await RunBuildFreshnessOdbGitAsync(
                    isolatedGitDir,
                    isolatedObjectsDir,
                    ["merge-base", "--is-ancestor", buildSha, mainSha],
                    cancellationToken).ConfigureAwait(false);

                if (isBehindResult.Succeeded)
                {
                    var behindResult = await RunBuildFreshnessOdbGitAsync(
                        isolatedGitDir,
                        isolatedObjectsDir,
                        ["rev-list", "--count", $"{buildSha}..{mainSha}"],
                        cancellationToken).ConfigureAwait(false);
                    if (behindResult.Succeeded &&
                        int.TryParse(behindResult.StdOut.Trim(), out var parsedBehind) &&
                        parsedBehind > 0)
                    {
                        status = "behind";
                        commitsBehind = parsedBehind;
                    }
                }
                else
                {
                    var isAheadResult = await RunBuildFreshnessOdbGitAsync(
                        isolatedGitDir,
                        isolatedObjectsDir,
                        ["merge-base", "--is-ancestor", mainSha, buildSha],
                        cancellationToken).ConfigureAwait(false);

                    if (isAheadResult.Succeeded)
                    {
                        status = "ahead";
                    }
                }
            }

            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (status != "unknown" &&
                (!TryVerifyContainedGitMetadata(agentsFlowRepoPath, approvedRoots, out var postGitDir, out var postCommonGitDir) ||
                 !string.Equals(postGitDir, verifiedGitDir, pathComparison) ||
                 !string.Equals(postCommonGitDir, verifiedCommonGitDir, pathComparison)))
            {
                return new BuildFreshnessInfo("unknown", buildShort, mainShort, CheckedAtUtc: _timeProvider.GetUtcNow(), MainFetchedAtUtc: mainFetchedAtUtc);
            }

            return status == "unknown"
                ? new BuildFreshnessInfo("unknown", buildShort, mainShort, CheckedAtUtc: _timeProvider.GetUtcNow(), MainFetchedAtUtc: mainFetchedAtUtc)
                : new BuildFreshnessInfo(status, buildShort, mainShort, CommitsBehind: commitsBehind, CheckedAtUtc: _timeProvider.GetUtcNow(), MainFetchedAtUtc: mainFetchedAtUtc);
        }
        finally
        {
            try
            {
                if (Directory.Exists(isolatedGitDir))
                {
                    Directory.Delete(isolatedGitDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of process-owned empty temporary git metadata dir.
            }
        }
    }
}
