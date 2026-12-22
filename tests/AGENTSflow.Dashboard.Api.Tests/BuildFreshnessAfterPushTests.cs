using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Issue #98 (review finding 2): after a push from this machine, <c>update by push</c> is only local evidence. A global
/// <c>pushInsteadOf</c> or a separate push URL can send the push elsewhere, so the new tip stays unknown until a fetch
/// or GitHub itself shows it on the canonical remote.
/// </summary>
public sealed class BuildFreshnessAfterPushTests
{
    private const string FetchedSha = "1111111111111111111111111111111111111111";
    private const string PushedSha = "2222222222222222222222222222222222222222";
    private const string CanonicalUrl = "https://github.com/ahuelsmann/AGENTSflow.git";
    private static readonly DateTime BaseUtc = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PushFromVerifiedTip_StaysUnknownUntilTheNewTipIsFetchedFromTheCanonicalRemote(bool packedRefs)
    {
        using var fx = new TempDashboardFixture();
        WriteRepo(fx, FetchedSha, packedRefs);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"));
        WriteFetchHead(fx, FetchedSha, CanonicalUrl);
        var buildSha = FetchedSha;
        using var service = CreateService(fx, () => buildSha);
        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));

        // The push may have been redirected by configuration outside this repository.
        buildSha = PushedSha;
        WriteRepo(fx, PushedSha, packedRefs);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update by push"));
        Assert.Equal("unknown", await GetStatusAsync(service, fx));

        // Asking again must not turn the unproven tip into a remembered one.
        Assert.Equal("unknown", await GetStatusAsync(service, fx));

        WriteFetchHead(fx, PushedSha, CanonicalUrl);
        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));
    }

    [Fact]
    public async Task PushedTip_IsUpToDateAsSoonAsGitHubReportsItAsMain()
    {
        using var fx = CreatePushedRepo();
        using var service = CreateService(fx, () => PushedSha, GitHub(PushedSha));

        var result = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);

        Assert.Equal("up_to_date", result.Status);
        Assert.Equal("2222222", result.MainCommitShort);
        Assert.NotNull(result.MainFetchedAtUtc);
    }

    [Theory]
    [InlineData("ahead\n3\n", "behind", 3)]
    [InlineData("behind\n0\n", "ahead", 0)]
    [InlineData("diverged\n2\n", "unknown", null)]
    public async Task DifferentMainOnGitHub_IsReportedFromGitHubsComparison(string comparison, string status, int? behind)
    {
        // Local data still claims that the build is main.
        using var fx = CreateFetchedRepo();
        using var service = CreateService(fx, () => FetchedSha, GitHub(PushedSha, comparison));

        var result = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);

        Assert.Equal(status, result.Status);
        Assert.Equal(behind, result.CommitsBehind);
        Assert.Equal("2222222", result.MainCommitShort);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ahead\n")]
    [InlineData("ahead\n0\n")]
    [InlineData("surprise\n1\n")]
    public async Task ComparisonWithoutUsableAnswer_DoesNotFallBackToAnOutdatedLocalMain(string? comparison)
    {
        using var fx = CreateFetchedRepo();
        using var service = CreateService(fx, () => FetchedSha, GitHub(PushedSha, comparison));

        Assert.Equal("unknown", await GetStatusAsync(service, fx));
    }

    [Fact]
    public async Task UnpushedBuild_UsesLocalHistoryWhenItsMainMatchesGitHub()
    {
        using var fx = CreateFetchedRepo();
        using var service = CreateService(fx, () => PushedSha, GitHub(FetchedSha));

        Assert.Equal("behind", await GetStatusAsync(service, fx));
    }

    [Fact]
    public async Task UnpushedBuild_IgnoresALocalMainThatOnlySharesTheShortShaWithGitHub()
    {
        // The same seven leading characters, but another commit.
        var gitHubMain = FetchedSha[..7] + new string('9', 33);
        using var fx = CreateFetchedRepo();
        using var service = CreateService(fx, () => PushedSha, GitHub(gitHubMain));

        Assert.Equal("unknown", await GetStatusAsync(service, fx));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null\n")]
    [InlineData("2222222\n")]
    public async Task UnusableMainAnswer_FallsBackToTheFetchedState(string mainAnswer)
    {
        using var fx = CreateFetchedRepo();
        using var service = CreateService(fx, () => FetchedSha, GitHub(mainAnswer));

        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));
    }

    private static TempDashboardFixture CreateFetchedRepo()
    {
        var fx = new TempDashboardFixture();
        WriteRepo(fx, FetchedSha, packedRefs: false);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"));
        WriteFetchHead(fx, FetchedSha, CanonicalUrl);
        return fx;
    }

    private static TempDashboardFixture CreatePushedRepo()
    {
        var fx = CreateFetchedRepo();
        WriteRepo(fx, PushedSha, packedRefs: false);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update by push"));
        return fx;
    }

    /// <summary>Answers only the exact canonical queries, so a wrong host or repository fails the test.</summary>
    private static Func<IReadOnlyList<string>, CommandResult> GitHub(string mainAnswer, string? comparison = null) => args =>
    {
        const string Api = "api --hostname github.com repos/ahuelsmann/AGENTSflow/";
        var command = string.Join(' ', args);
        if (command == Api + "git/ref/heads/main --jq .object.sha")
        {
            return new CommandResult(0, mainAnswer, string.Empty);
        }

        return comparison is not null && command == $"{Api}compare/{FetchedSha}...{PushedSha} --jq .status,.ahead_by"
            ? new CommandResult(0, comparison, string.Empty)
            : new CommandResult(1, string.Empty, "gh: Not Found (HTTP 404)");
    };

    private static async Task<string> GetStatusAsync(DashboardSnapshotService service, TempDashboardFixture fx) =>
        (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status;

    private static string GitPath(TempDashboardFixture fx, params string[] parts)
    {
        var path = Path.Combine([fx.AgentsFlowPath, ".git", .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static void WriteRepo(
        TempDashboardFixture fx,
        string mainSha,
        bool packedRefs)
    {
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, ".git", "refs"));
        File.WriteAllText(GitPath(fx, "HEAD"), "ref: refs/heads/main\n");
        var config = GitPath(fx, "config");
        File.WriteAllText(
            config,
            $"[remote \"origin\"]\n\turl = {CanonicalUrl}\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        File.SetLastWriteTimeUtc(config, BaseUtc);
        var refFile = packedRefs ? GitPath(fx, "packed-refs") : GitPath(fx, "refs", "remotes", "origin", "main");
        File.WriteAllText(
            refFile,
            packedRefs ? $"# pack-refs with: peeled fully-peeled sorted \n{mainSha} refs/remotes/origin/main\n" : $"{mainSha}\n");
        File.SetLastWriteTimeUtc(refFile, BaseUtc.AddMinutes(3));
    }

    private static string Line(string oldSha, string newSha, int minute, string action) =>
        $"{oldSha} {newSha} Dev <d@example.com> {new DateTimeOffset(BaseUtc.AddMinutes(minute)).ToUnixTimeSeconds()} +0000\t{action}";

    private static void WriteReflog(TempDashboardFixture fx, params (string Sha, string Action)[] entries)
    {
        var previous = new string('0', 40);
        var lines = new List<string>();
        foreach (var (sha, action) in entries)
        {
            lines.Add(Line(previous, sha, lines.Count + 1, action));
            previous = sha;
        }

        WriteReflogLines(fx, [.. lines]);
    }

    private static void WriteReflogLines(TempDashboardFixture fx, params string[] lines) =>
        File.WriteAllText(GitPath(fx, "logs", "refs", "remotes", "origin", "main"), string.Join('\n', lines) + "\n");

    private static void WriteFetchHead(TempDashboardFixture fx, string sha, string url) =>
        File.WriteAllText(GitPath(fx, "FETCH_HEAD"), $"{sha}\t\tbranch 'main' of {url}\n");

    private static DashboardSnapshotService CreateService(
        TempDashboardFixture fx,
        Func<string> buildSha,
        Func<IReadOnlyList<string>, CommandResult>? gitHub = null)
    {
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
            fileName == "gh"
                ? gitHub?.Invoke(args) ?? new CommandResult(1, string.Empty, "offline")
                : new CommandResult(0, args.Contains("cat-file") ? "commit\n" : args.Contains("--count") ? "1\n" : "0\n", string.Empty));
        return new DashboardSnapshotService(
            new FixedOptionsMonitor(new DashboardOptions
            {
                AgentsFlowRepoPath = fx.AgentsFlowPath,
                MobaFlowRepoPath = fx.MobaFlowPath,
                ClaudeHomePath = fx.ClaudeHomePath,
                CodexHomePath = fx.CodexHomePath,
                AntigravityHomePath = fx.AntigravityHomePath,
                GeminiConfigPath = fx.GeminiConfigPath,
                SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db")
            }),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(runner),
            new WorktreeProvider(runner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(runner),
            commandRunner: runner,
            buildCommitResolver: buildSha);
    }

    private sealed class FixedOptionsMonitor(DashboardOptions value) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => value;
        public DashboardOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }
}
