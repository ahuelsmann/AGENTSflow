using System.Globalization;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private const string CanonicalRepositoryApiPath = "repos/ahuelsmann/AGENTSflow";
    private static readonly TimeSpan GitHubFreshnessTimeout = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Asks GitHub for the current main commit, because local Git data cannot show where a push went. Local data is the
    /// fallback when GitHub does not answer. Once GitHub has named main, local data for another commit is not used.
    /// </summary>
    internal async Task<BuildFreshnessInfo> ComputeBuildFreshnessAsync(
        string? agentsFlowRepoPath,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? approvedRoots = null)
    {
        var buildSha = NormalizeCommitSha(_buildCommitResolver());
        var mainSha = buildSha is { Length: 40 }
            ? await ReadGitHubMainShaAsync(cancellationToken).ConfigureAwait(false)
            : null;
        if (mainSha is null)
        {
            return await ComputeLocalBuildFreshnessAsync(
                agentsFlowRepoPath,
                approvedRoots,
                requiredMainSha: null,
                cancellationToken).ConfigureAwait(false);
        }

        var observedUtc = _timeProvider.GetUtcNow();
        var comparison = string.Equals(buildSha, mainSha, StringComparison.Ordinal)
            ? ("up_to_date", 0)
            : await CompareWithGitHubMainAsync(buildSha!, mainSha, cancellationToken).ConfigureAwait(false);
        if (comparison is var (status, commitsBehind))
        {
            return new BuildFreshnessInfo(
                status,
                ToShortSha(buildSha),
                ToShortSha(mainSha),
                CommitsBehind: status == "unknown" ? null : commitsBehind,
                CheckedAtUtc: observedUtc,
                MainFetchedAtUtc: observedUtc);
        }

        // GitHub does not know the build commit (for example a local build that was never pushed).
        // Local history may answer only for exactly the main commit that GitHub named.
        var local = await ComputeLocalBuildFreshnessAsync(
            agentsFlowRepoPath,
            approvedRoots,
            requiredMainSha: mainSha,
            cancellationToken).ConfigureAwait(false);
        return local.Status != "unknown"
            ? local with { MainFetchedAtUtc = observedUtc }
            : new BuildFreshnessInfo(
                "unknown",
                ToShortSha(buildSha),
                ToShortSha(mainSha),
                CheckedAtUtc: observedUtc,
                MainFetchedAtUtc: observedUtc);
    }

    private async Task<string?> ReadGitHubMainShaAsync(CancellationToken cancellationToken)
    {
        var output = await RunGitHubFreshnessQueryAsync("git/ref/heads/main", ".object.sha", cancellationToken).ConfigureAwait(false);
        return NormalizeCommitSha(output) is { Length: 40 } sha ? sha : null;
    }

    /// <summary>Returns null when GitHub gives no usable answer.</summary>
    private async Task<(string Status, int CommitsBehind)?> CompareWithGitHubMainAsync(
        string buildSha,
        string mainSha,
        CancellationToken cancellationToken)
    {
        var output = await RunGitHubFreshnessQueryAsync(
            $"compare/{buildSha}...{mainSha}",
            ".status,.ahead_by",
            cancellationToken).ConfigureAwait(false);
        var lines = output?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        if (lines.Length != 2 || !int.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mainAheadBy))
        {
            return null;
        }

        // GitHub describes main relative to the build, so "ahead" means that the build is behind.
        return lines[0] switch
        {
            "ahead" when mainAheadBy > 0 => ("behind", mainAheadBy),
            "behind" => ("ahead", 0),
            "diverged" => ("unknown", 0),
            _ => null
        };
    }

    private async Task<string?> RunGitHubFreshnessQueryAsync(string resource, string jq, CancellationToken cancellationToken)
    {
        // The explicit host keeps a GH_HOST setting from redirecting the question to another server.
        var result = await _commandRunner.RunAsync(
            "gh",
            ["api", "--hostname", "github.com", $"{CanonicalRepositoryApiPath}/{resource}", "--jq", jq],
            workingDirectory: null,
            GitHubFreshnessTimeout,
            cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? result.StdOut : null;
    }
}
