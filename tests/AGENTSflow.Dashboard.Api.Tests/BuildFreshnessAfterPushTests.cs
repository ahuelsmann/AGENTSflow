using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 (review finding 2): a push from this machine moves <c>origin/main</c> without a new
/// FETCH_HEAD, and the version badge must not fall back to "unknown" because of that.
/// </summary>
public sealed class BuildFreshnessAfterPushTests
{
    private const string FetchedSha = "1111111111111111111111111111111111111111";
    private const string PushedSha = "2222222222222222222222222222222222222222";
    private const string PushedAgainSha = "3333333333333333333333333333333333333333";
    private const string OtherSha = "4444444444444444444444444444444444444444";
    private const string CanonicalUrl = "https://github.com/ahuelsmann/AGENTSflow.git";
    private const string ForkUrl = "https://github.com/contributor/AGENTSflow.git";
    private static readonly DateTime BaseUtc = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PushOnTopOfFetchedTip_IsVerified(bool packedRefs)
    {
        using var fx = new TempDashboardFixture();
        WriteRepo(fx, PushedAgainSha, packedRefs: packedRefs);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update by push"), (PushedAgainSha, "update by push"));
        WriteFetchHead(fx, FetchedSha, CanonicalUrl);
        using var service = CreateService(fx, PushedAgainSha);

        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));

        // A later fetch of another branch replaces FETCH_HEAD; the tip verified above stays verified.
        WriteFetchHead(fx, OtherSha, CanonicalUrl);
        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));
    }

    [Fact]
    public async Task PushOnTopOfRememberedTip_IsVerifiedWithoutMatchingFetchHead()
    {
        using var fx = new TempDashboardFixture();
        WriteRepo(fx, FetchedSha);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"));
        WriteFetchHead(fx, FetchedSha, CanonicalUrl);
        using var service = CreateService(fx, PushedSha);
        _ = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);

        WriteFetchHead(fx, OtherSha, CanonicalUrl);
        WriteRepo(fx, PushedSha);
        WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update by push"));

        Assert.Equal("up_to_date", await GetStatusAsync(service, fx));
    }

    [Theory]
    [InlineData("no verified base")]
    [InlineData("base from a fork")]
    [InlineData("separate push url")]
    [InlineData("config changed after push")]
    [InlineData("local update-ref")]
    [InlineData("local update-ref below push")]
    [InlineData("push on unknown base")]
    public async Task PushWithoutProof_StaysUnknown(string scenario)
    {
        using var fx = new TempDashboardFixture();
        WriteRepo(
            fx,
            PushedSha,
            extraRemoteConfig: scenario == "separate push url" ? $"\tpushurl = {ForkUrl}\n" : string.Empty,
            configUtc: scenario == "config changed after push" ? BaseUtc.AddMinutes(30) : BaseUtc);
        switch (scenario)
        {
            case "local update-ref":
                WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update-ref"));
                break;
            case "local update-ref below push":
                WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (OtherSha, "update-ref"), (PushedSha, "update by push"));
                break;
            case "push on unknown base":
                WriteReflogLines(fx, Line(OtherSha, PushedSha, 1, "update by push"));
                break;
            default:
                WriteReflog(fx, (FetchedSha, "fetch origin: fast-forward"), (PushedSha, "update by push"));
                break;
        }

        WriteFetchHead(
            fx,
            scenario == "no verified base" ? OtherSha : FetchedSha,
            scenario == "base from a fork" ? ForkUrl : CanonicalUrl);
        using var service = CreateService(fx, PushedSha);

        Assert.Equal("unknown", await GetStatusAsync(service, fx));
    }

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
        bool packedRefs = false,
        string extraRemoteConfig = "",
        DateTime? configUtc = null)
    {
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, ".git", "objects"));
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, ".git", "refs"));
        File.WriteAllText(GitPath(fx, "HEAD"), "ref: refs/heads/main\n");
        var config = GitPath(fx, "config");
        File.WriteAllText(
            config,
            $"[remote \"origin\"]\n\turl = {CanonicalUrl}\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n{extraRemoteConfig}");
        File.SetLastWriteTimeUtc(config, configUtc ?? BaseUtc);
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

    private static DashboardSnapshotService CreateService(TempDashboardFixture fx, string buildSha)
    {
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner(static (_, args) =>
            new CommandResult(0, args.Contains("cat-file") ? "commit\n" : "0\n", string.Empty));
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
            buildCommitResolver: () => buildSha);
    }

    private sealed class FixedOptionsMonitor(DashboardOptions value) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => value;
        public DashboardOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }
}
