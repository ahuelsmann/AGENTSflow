using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Regression tests for issue #98 finding A3: the local snapshot refresh runs outside the cache lock, concurrent
/// non-forced requests share one refresh, and the epoch guard keeps a stale in-flight refresh from overwriting a newer
/// cache generation.
/// </summary>
public sealed class SnapshotLocalRefreshRegressionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task DashboardSnapshotService_ConcurrentNonForcedRequests_ShareOneLocalRefresh()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        var service = CreateService(fx, worktrees);

        var requests = Enumerable.Range(0, 5)
            .Select(_ => Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None)))
            .ToArray();

        await worktrees.FirstListStarted.WaitAsync(TestTimeout);
        Assert.All(requests, r => Assert.False(r.IsCompleted));

        worktrees.OpenGate();
        var snapshots = await Task.WhenAll(requests).WaitAsync(TestTimeout);

        Assert.Equal(1, worktrees.ListCallCount);
        Assert.All(snapshots, s => Assert.Contains(s.Hygiene.Worktrees, w => w.Branch == "feat/generation-1"));
    }

    [Fact]
    public async Task DashboardSnapshotService_CachedRead_IsNotBlockedByInFlightForcedRefresh()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        var service = CreateService(fx, worktrees);

        var seeded = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Contains(seeded.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        worktrees.CloseGate();
        var forced = Task.Run(() => service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None));
        await worktrees.NextListStarted(expectedCallNumber: 2).WaitAsync(TestTimeout);

        // The forced refresh is parked inside git worktree list; a cached read must still be served immediately.
        var cached = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.False(forced.IsCompleted);
        Assert.Contains(cached.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        worktrees.OpenGate();
        var refreshed = await forced.WaitAsync(TestTimeout);
        Assert.Contains(refreshed.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
        Assert.Equal(2, worktrees.ListCallCount);
    }

    [Fact]
    public async Task DashboardSnapshotService_ConcurrentForcedRequests_ShareOneRefreshEvenWhenTheFirstCallerGivesUp()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        using var service = CreateService(fx, worktrees);
        using var firstCaller = new CancellationTokenSource();

        // Both calls join the shared refresh synchronously, before the first await.
        var first = service.GetSnapshotAsync(forceRefresh: true, firstCaller.Token);
        var second = service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None);
        await worktrees.FirstListStarted.WaitAsync(TestTimeout);

        await firstCaller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TestTimeout));
        Assert.False(second.IsCompleted);

        worktrees.OpenGate();
        var snapshot = await second.WaitAsync(TestTimeout);
        Assert.Contains(snapshot.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");
        Assert.Equal(1, worktrees.ListCallCount);

        // A later click starts a new refresh instead of reusing the finished one.
        var later = await service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Contains(later.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
    }

    [Fact]
    public async Task DashboardSnapshotService_ExpiredPoll_IsNotBlockedWhileForcedRefreshWaitsForGitHub()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        var gitHub = new GatedGitHubRunner();
        var clock = new OffsetTimeProvider();
        using var service = CreateService(fx, worktrees, timeProvider: clock, pipelineRunner: gitHub);
        await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);

        gitHub.Close();
        var forced = service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None);
        await gitHub.BlockedCallStarted.WaitAsync(TestTimeout);

        // The local cache has expired, so this poll needs the refresh lock itself.
        clock.Offset = TimeSpan.FromSeconds(601);
        var poll = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.False(forced.IsCompleted);
        Assert.Contains(poll.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");

        gitHub.Open();
        await forced.WaitAsync(TestTimeout);
        await service.WaitForBackgroundPipelineRefreshForTestingAsync().WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task DashboardSnapshotService_RefreshStartedBeforeInvalidation_DoesNotOverwriteNewerCacheGeneration()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        var service = CreateService(fx, worktrees);

        var staleRefresh = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None));
        await worktrees.FirstListStarted.WaitAsync(TestTimeout);

        // Invalidation bumps the local cache epoch while the first refresh is still collecting data.
        service.ExpireCachesForTesting();

        worktrees.OpenGate();
        var staleResult = await staleRefresh.WaitAsync(TestTimeout);
        Assert.Contains(staleResult.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        // The stale bundle must not have been cached, so the next non-forced read refreshes again.
        var next = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(next.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
        Assert.DoesNotContain(next.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        // The fresh generation is cached normally afterwards.
        var cached = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(cached.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");
    }

    [Fact]
    public async Task DashboardSnapshotService_BuildFreshness_ClassifiesUpToDateBehindAheadAndUnknownWithoutFetch()
    {
        using var fx = new TempDashboardFixture();
        var dotGit = Path.Combine(fx.AgentsFlowPath, ".git");
        Directory.CreateDirectory(dotGit);
        Directory.CreateDirectory(Path.Combine(dotGit, "objects"));
        Directory.CreateDirectory(Path.Combine(dotGit, "refs"));
        await File.WriteAllTextAsync(Path.Combine(dotGit, "HEAD"), "ref: refs/heads/main\n");

        const string mainSha = "1111111111111111111111111111111111111111";
        const string oldSha = "2222222222222222222222222222222222222222";
        const string aheadSha = "3333333333333333333333333333333333333333";

        const string divergedSha = "dddddddddddddddddddddddddddddddddddddddd";
        const string mergeTipSha = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        string? currentBuildSha = oldSha;
        var baseTimeUtc = DateTime.UtcNow.AddMinutes(-5);
        void ConfigureRepo(
            string? configContent,
            params (string RelRefPath, string? Content)[] refs)
        {
            var cfgPath = Path.Combine(dotGit, "config");
            if (configContent is null)
            {
                if (File.Exists(cfgPath)) File.Delete(cfgPath);
            }
            else
            {
                File.WriteAllText(cfgPath, configContent);
                File.SetLastWriteTimeUtc(cfgPath, baseTimeUtc);
            }

            var refsRoot = Path.Combine(dotGit, "refs");
            if (Directory.Exists(refsRoot))
            {
                Directory.Delete(refsRoot, recursive: true);
            }

            var logsRefsRoot = Path.Combine(dotGit, "logs", "refs");
            if (Directory.Exists(logsRefsRoot))
            {
                Directory.Delete(logsRefsRoot, recursive: true);
            }

            Directory.CreateDirectory(refsRoot);
            var refTimeUtc = baseTimeUtc.AddSeconds(5);
            var refUnix = new DateTimeOffset(refTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
            var fetchHeadFile = Path.Combine(dotGit, "FETCH_HEAD");
            if (File.Exists(fetchHeadFile)) File.Delete(fetchHeadFile);
            var fetchHeadLines = new List<string>();
            var hasRemoteMainUrl = configContent?.Contains("https://github.com/", StringComparison.OrdinalIgnoreCase) == true ||
                                   configContent?.Contains("git@github.com:", StringComparison.OrdinalIgnoreCase) == true;
            foreach (var (relRefPath, refContent) in refs)
            {
                if (refContent is null) continue;
                var full = Path.Combine(dotGit, relRefPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, refContent + "\n");
                File.SetLastWriteTimeUtc(full, refTimeUtc);

                if (relRefPath.StartsWith("refs/remotes/", StringComparison.Ordinal) &&
                    refContent.Length == 40 &&
                    !refContent.StartsWith("ref:", StringComparison.Ordinal))
                {
                    var remoteName = relRefPath.Split('/')[2];
                    var logPath = Path.Combine(dotGit, "logs", relRefPath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                    File.WriteAllText(
                        logPath,
                        $"0000000000000000000000000000000000000000 {refContent} Dev <d@example.com> {refUnix} +0000\tfetch {remoteName}: fast-forward\n");
                    File.SetLastWriteTimeUtc(logPath, refTimeUtc);

                    if (hasRemoteMainUrl && relRefPath.EndsWith("/main", StringComparison.Ordinal) &&
                        (remoteName != "origin" || !configContent!.Contains("contributor/", StringComparison.OrdinalIgnoreCase)))
                    {
                        var remoteUrl = configContent!.Contains("MOBAdev.git", StringComparison.OrdinalIgnoreCase)
                            ? "git@github.com:ahuelsmann/MOBAdev.git"
                            : "https://github.com/ahuelsmann/AGENTSflow.git";
                        fetchHeadLines.Add($"{refContent}\t\tbranch 'main' of {remoteUrl}");
                    }
                }
            }

            if (fetchHeadLines.Count > 0)
            {
                File.WriteAllText(fetchHeadFile, string.Join("\n", fetchHeadLines) + "\n");
                File.SetLastWriteTimeUtc(fetchHeadFile, refTimeUtc);
            }
        }

        const string defaultOriginConfig = "[remote \"origin\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n";
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));

        var gitCalls = new List<(IReadOnlyList<string> Args, IReadOnlyDictionary<string, string?>? Env)>();
        var gitRunner = new EnvCapturingCommandRunner((fileName, args, env) =>
        {
            if (fileName == "git")
            {
                gitCalls.Add((args, env));
                if (args.Contains("fetch") || args.Contains("for-each-ref") || args.Contains("config") || args.Contains("show-ref") || args.Contains("symbolic-ref"))
                {
                    throw new InvalidOperationException($"Unexpected non-ODB git call in BuildFreshness: {string.Join(' ', args)}");
                }

                var disambigArg = args.FirstOrDefault(a => a.StartsWith("--disambiguate=", StringComparison.Ordinal));
                if (disambigArg is not null)
                {
                    var abbrev = disambigArg["--disambiguate=".Length..];
                    return abbrev == mainSha[..7]
                        ? new CommandResult(0, $"{mainSha}\n", string.Empty)
                        : new CommandResult(0, string.Empty, string.Empty);
                }

                if (args.Contains("cat-file") && args.Contains("-t"))
                {
                    var obj = args[^1];
                    return obj == mainSha || obj == oldSha || obj == aheadSha || obj == divergedSha || obj == mergeTipSha
                        ? new CommandResult(0, "commit\n", string.Empty)
                        : new CommandResult(1, string.Empty, "fatal: Not a valid object name");
                }

                if (args.Contains("rev-list") && args.Contains("--count"))
                {
                    var range = args[^1];
                    if (range == $"{oldSha}..{mainSha}" || range == $"{mainSha}..{aheadSha}")
                    {
                        return new CommandResult(0, "3\n", string.Empty);
                    }

                    if (range == $"{mainSha}..{mergeTipSha}")
                    {
                        return new CommandResult(0, "2\n", string.Empty);
                    }

                    return new CommandResult(0, "0\n", string.Empty);
                }

                if (args.Contains("merge-base") && args.Contains("--is-ancestor"))
                {
                    var ancestor = args[^2];
                    var descendant = args[^1];
                    // Linear history in mock: oldSha -> mainSha -> aheadSha; divergedSha is on a separate branch;
                    // mergeTipSha merges both mainSha and divergedSha.
                    var isAnc = (ancestor == oldSha && (descendant == mainSha || descendant == aheadSha || descendant == mergeTipSha)) ||
                                (ancestor == mainSha && (descendant == aheadSha || descendant == mergeTipSha)) ||
                                (ancestor == divergedSha && descendant == mergeTipSha);
                    return isAnc
                        ? new CommandResult(0, string.Empty, string.Empty)
                        : new CommandResult(1, string.Empty, string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db")
        };

        var service = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(gitRunner),
            new WorktreeProvider(gitRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(gitRunner),
            commandRunner: gitRunner,
            buildCommitResolver: () => currentBuildSha);

        var upToDate = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", upToDate.Status);
        Assert.Equal("2222222", upToDate.BuildCommitShort);
        Assert.Equal(3, upToDate.CommitsBehind);

        currentBuildSha = mainSha;
        var matchingOrigin = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", matchingOrigin.Status);
        Assert.Equal("1111111", matchingOrigin.BuildCommitShort);
        Assert.Equal(0, matchingOrigin.CommitsBehind);

        currentBuildSha = aheadSha;
        var ahead = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("ahead", ahead.Status);
        Assert.Equal("3333333", ahead.BuildCommitShort);

        // Diverged worktree commits are never misreported as behind main.
        currentBuildSha = divergedSha;
        var diverged = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", diverged.Status);

        // When a cached remote origin/main has advanced past mainSha, compare against the newer descendant.
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", aheadSha));
        currentBuildSha = mainSha;
        var behindCachedRemote = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", behindCachedRemote.Status);
        Assert.Equal(3, behindCachedRemote.CommitsBehind);

        // If github/main exists as a dangling/broken symref while origin/main resolves, fail closed to unknown.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", mainSha),
            ("refs/remotes/github/main", "ref: refs/heads/main"));
        currentBuildSha = mainSha;
        var brokenGithubMain = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", brokenGithubMain.Status);

        // Rewound branch on canonical remote: when newly fetched github/main is strictly newer than stale origin/main,
        // pick github/main rather than letting older descending origin/main claim the stale tip.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", aheadSha),
            ("refs/remotes/github/main", mainSha));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "origin", "main"), baseTimeUtc);
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "github", "main"), baseTimeUtc.AddSeconds(60));
        currentBuildSha = mainSha;
        var rewoundLatestWins = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", rewoundLatestWins.Status);

        // When origin/main diverges from github/main (both canonical) and github/main descends from both, compare against github/main.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", divergedSha),
            ("refs/remotes/github/main", mergeTipSha));
        currentBuildSha = mainSha;
        var mergeTipDescendant = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", mergeTipDescendant.Status);
        Assert.Equal(2, mergeTipDescendant.CommitsBehind);

        // In a fork checkout (origin -> fork, upstream.agentsflow -> canonical ahuelsmann/AGENTSflow), ignore fork's
        // origin/main even when it descends from local main, and compare strictly against upstream.agentsflow/main.
        ConfigureRepo(
            "[remote \"origin\"]\n\turl = https://github.com/contributor/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n" +
            "[remote \"upstream.agentsflow\"]\n\turl = git@github.com:ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/upstream.agentsflow/*\n",
            ("refs/remotes/origin/main", aheadSha),
            ("refs/remotes/upstream.agentsflow/main", oldSha));
        currentBuildSha = oldSha;
        var forkWithDottedUpstream = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", forkWithDottedUpstream.Status);

        // Custom fetch refspec (even paired with standard wildcard refspec) that maps a non-main branch to origin/main
        // must fail closed to unknown.
        ConfigureRepo(
            defaultOriginConfig + "\tfetch = +refs/heads/release:refs/remotes/origin/main\n",
            ("refs/remotes/origin/main", mainSha));
        currentBuildSha = mainSha;
        var customRefspecRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", customRefspecRejected.Status);

        // Rollback fetch where upstream returns to an already-recorded origin/main OID (leaving ref & reflog mtime
        // older than stale github/main) must honor single-entry FETCH_HEAD mtime over stale tracking ref timestamps.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", mainSha),
            ("refs/remotes/github/main", aheadSha));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "origin", "main"), baseTimeUtc);
        var oldRefLogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "origin", "main");
        await File.WriteAllTextAsync(oldRefLogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {new DateTimeOffset(baseTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds()} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(oldRefLogPath, baseTimeUtc);
        var githubRollbackLogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "github", "main");
        await File.WriteAllTextAsync(
            githubRollbackLogPath,
            $"0000000000000000000000000000000000000000 {aheadSha} Dev <d@example.com> {new DateTimeOffset(baseTimeUtc.AddSeconds(30), TimeSpan.Zero).ToUnixTimeSeconds()} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        File.SetLastWriteTimeUtc(githubRollbackLogPath, baseTimeUtc.AddSeconds(30));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "github", "main"), baseTimeUtc.AddSeconds(30));
        await File.WriteAllTextAsync(Path.Combine(dotGit, "FETCH_HEAD"), $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "FETCH_HEAD"), baseTimeUtc.AddSeconds(60));
        currentBuildSha = aheadSha;
        Assert.Equal("ahead", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        File.Delete(Path.Combine(dotGit, "FETCH_HEAD"));

        // Older FETCH_HEAD on origin/main must not mask a newer canonical github/main updated via canonical URL reflog without overwriting FETCH_HEAD.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", aheadSha),
            ("refs/remotes/github/main", mainSha));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "origin", "main"), baseTimeUtc);
        await File.WriteAllTextAsync(
            Path.Combine(dotGit, "FETCH_HEAD"),
            $"{aheadSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "FETCH_HEAD"), baseTimeUtc);
        var githubNewerUnix = new DateTimeOffset(baseTimeUtc.AddSeconds(60), TimeSpan.Zero).ToUnixTimeSeconds();
        var githubNewerLogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "github", "main");
        await File.WriteAllTextAsync(
            githubNewerLogPath,
            $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {githubNewerUnix} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        File.SetLastWriteTimeUtc(githubNewerLogPath, baseTimeUtc.AddSeconds(60));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "refs", "remotes", "github", "main"), baseTimeUtc.AddSeconds(60));
        currentBuildSha = mainSha;
        var newerNonFetchHeadRefWins = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", newerNonFetchHeadRefWins.Status);
        File.Delete(Path.Combine(dotGit, "FETCH_HEAD"));

        // Two canonical remotes with `--append` FETCH_HEAD entries: latest record wins over older descending tip.
        ConfigureRepo(
            defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n",
            ("refs/remotes/origin/main", aheadSha),
            ("refs/remotes/github/main", mainSha));
        await File.WriteAllTextAsync(
            Path.Combine(dotGit, "FETCH_HEAD"),
            $"{aheadSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n" +
            $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        var appendOrderWins = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", appendOrderWins.Status);
        File.Delete(Path.Combine(dotGit, "FETCH_HEAD"));

        // Multi-URL remote where first fetch URL is a fork must fail closed even if a secondary URL is canonical.
        ConfigureRepo(
            "[remote \"origin\"]\n\turl = https://github.com/contributor/AGENTSflow.git\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n",
            ("refs/remotes/origin/main", mainSha));
        var multiUrlForkFirstRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", multiUrlForkFirstRejected.Status);

        // Negative fetch refspec glob covering refs/heads/main (e.g. ^refs/heads/ma*) must reject the tracking ref.
        ConfigureRepo(
            defaultOriginConfig + "\tfetch = ^refs/heads/ma*\n",
            ("refs/remotes/origin/main", mainSha));
        var negativeGlobRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", negativeGlobRejected.Status);

        // Retargeted remote (config modified after tracking ref without canonical FETCH_HEAD or tip URL reflog) fails closed.
        // Retargeted config AND named `fetch origin` after FETCH_HEAD replacement (possible `url.*.insteadOf`)
        // must both fail closed without canonical URL proof.
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));
        var fetchHeadPath = Path.Combine(dotGit, "FETCH_HEAD");
        if (File.Exists(fetchHeadPath)) File.Delete(fetchHeadPath);
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "config"), baseTimeUtc.AddSeconds(30));
        var retargetedConfigRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", retargetedConfigRejected.Status);

        // Locally updated loose tracking ref (`update-ref` without fetch reflog or FETCH_HEAD) must fail closed.
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));
        if (File.Exists(fetchHeadPath)) File.Delete(fetchHeadPath);
        var manualUpdateRefLog = Path.Combine(dotGit, "logs", "refs", "remotes", "origin", "main");
        await File.WriteAllTextAsync(manualUpdateRefLog, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> 1700000000 +0000\tupdate-ref\n");
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        File.Delete(manualUpdateRefLog);
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));
        if (File.Exists(fetchHeadPath)) File.Delete(fetchHeadPath);
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "config"), baseTimeUtc.AddSeconds(30));

        // Stale clone history (`clone: from` canonical) does NOT bypass config-timestamp check after remote edits
        // without tip provenance, whereas canonical tip reflog (`from <canonical-url>`) preserves up_to_date.
        var canonicalCloneLogPath = Path.Combine(dotGit, "logs", "HEAD");
        Directory.CreateDirectory(Path.GetDirectoryName(canonicalCloneLogPath)!);
        await File.WriteAllTextAsync(canonicalCloneLogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> 1700000000 +0000\tclone: from https://github.com/ahuelsmann/AGENTSflow.git\n");
        var cloneLogOnlyRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", cloneLogOnlyRejected.Status);
        File.Delete(canonicalCloneLogPath);

        var baseRefUnix = new DateTimeOffset(baseTimeUtc.AddSeconds(5), TimeSpan.Zero).ToUnixTimeSeconds();
        var tipReflogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(tipReflogPath)!);
        await File.WriteAllTextAsync(tipReflogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {baseRefUnix} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        var canonicalTipReflogPreserved = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", canonicalTipReflogPreserved.Status);
        File.Delete(tipReflogPath);

        // Fork URL in FETCH_HEAD for the tracking commit rejects stale pre-retarget tip; canonical FETCH_HEAD confirms it,
        // and overwriting FETCH_HEAD with an unrelated topic-branch fetch preserves the previously verified tip across polls.
        await File.WriteAllTextAsync(fetchHeadPath, $"{mainSha}\t\tbranch 'main' of https://github.com/contributor/AGENTSflow.git\n");
        var forkFetchHeadRejected = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", forkFetchHeadRejected.Status);
        await File.WriteAllTextAsync(
            tipReflogPath,
            $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {baseRefUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(tipReflogPath, baseTimeUtc.AddSeconds(5));
        await File.WriteAllTextAsync(fetchHeadPath, $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        var canonicalFetchHeadVerified = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", canonicalFetchHeadVerified.Status);
        await File.WriteAllTextAsync(fetchHeadPath, $"{aheadSha}\t\tbranch 'feat/unrelated' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        var preservedAfterTopicFetch = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", preservedAfterTopicFetch.Status);
        File.Delete(fetchHeadPath);
        File.Delete(tipReflogPath);

        // Legacy renamed slug remotes (ahuelsmann/MOBAdev, ahuelsmann/AISwarmX) resolve as canonical AGENTSflow remotes.
        ConfigureRepo(
            "[remote \"origin\"]\n\turl = git@github.com:ahuelsmann/MOBAdev.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n",
            ("refs/remotes/origin/main", mainSha));
        currentBuildSha = mainSha;
        var legacySlugRemote = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", legacySlugRemote.Status);

        // Even when origin points directly to canonical ahuelsmann/AGENTSflow, unpushed local `refs/heads/main` (mainSha)
        // ahead of canonical `origin/main` (oldSha) must not make build `oldSha` look behind.
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", oldSha), ("refs/heads/main", mainSha));
        currentBuildSha = oldSha;
        var unpushedLocalMainIgnored = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", unpushedLocalMainIgnored.Status);

        // Differently cased loose ref on disk (e.g. refs/remotes/origin/Main on Windows NTFS) must fail closed to unknown.
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/Main", mainSha));
        currentBuildSha = mainSha;
        var miscasedLooseRef = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", miscasedLooseRef.Status);

        // In packed-refs:
        // 1) fail closed when neither FETCH_HEAD, per-ref reflog, nor canonical clone origin corroborates it;
        // 2) verify fresh clone with canonical logs/HEAD even without FETCH_HEAD;
        // 3) verify per-ref reflog matching mainSha without FETCH_HEAD;
        // 4) verify stripped-user SSH URLs in FETCH_HEAD (github.com:ahuelsmann/AGENTSflow.git).
        ConfigureRepo(defaultOriginConfig);
        var packedRefsPath = Path.Combine(dotGit, "packed-refs");
        await File.WriteAllTextAsync(packedRefsPath, $"{divergedSha} refs/remotes/origin/Main\n{mainSha} refs/remotes/origin/main\n");
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(5));
        var packedUnverified = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", packedUnverified.Status);

        var cloneUnix = new DateTimeOffset(baseTimeUtc.AddSeconds(5), TimeSpan.Zero).ToUnixTimeSeconds();
        var headLogPath = Path.Combine(dotGit, "logs", "HEAD");
        Directory.CreateDirectory(Path.GetDirectoryName(headLogPath)!);
        await File.WriteAllTextAsync(
            headLogPath,
            $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {cloneUnix} +0000\tclone: from https://github.com/ahuelsmann/AGENTSflow.git\n" +
            $"{mainSha} {mainSha} Dev <d@example.com> {cloneUnix + 30} +0000\tcheckout: moving from main to feat/local-work\n");
        File.SetLastWriteTimeUtc(headLogPath, baseTimeUtc.AddSeconds(35));
        var packedCanonicalClone = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", packedCanonicalClone.Status);

        // If packed-refs was rewritten much later (e.g. git gc after fork activity) without FETCH_HEAD or reflog, fail closed.
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(90));
        var repackedWithoutEvidence = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", repackedWithoutEvidence.Status);
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(5));
        File.Delete(headLogPath);

        var originRefLogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(originRefLogPath)!);
        // Packed reflog with local update-ref OR uncorroborated named `fetch origin` (without FETCH_HEAD/URL) must fail closed.
        await File.WriteAllTextAsync(originRefLogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {cloneUnix} +0000\tupdate-ref\n");
        File.SetLastWriteTimeUtc(originRefLogPath, baseTimeUtc.AddSeconds(5));
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);

        await File.WriteAllTextAsync(packedRefsPath, $"{divergedSha} refs/remotes/origin/Main\n{aheadSha} refs/remotes/origin/main\n");
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(5));
        await File.WriteAllTextAsync(originRefLogPath, $"0000000000000000000000000000000000000000 {aheadSha} Dev <d@example.com> {cloneUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(originRefLogPath, baseTimeUtc.AddSeconds(5));
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        await File.WriteAllTextAsync(packedRefsPath, $"{divergedSha} refs/remotes/origin/Main\n{mainSha} refs/remotes/origin/main\n");
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(5));

        await File.WriteAllTextAsync(originRefLogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {cloneUnix} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        File.SetLastWriteTimeUtc(originRefLogPath, baseTimeUtc.AddSeconds(5));
        var packedReflogVerified = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", packedReflogVerified.Status);

        // Two packed canonical remotes: rewriting/touching the older remote's reflog file mtime must NOT outrank
        // the remote whose reflog entry Unix timestamp is actually newer.
        ConfigureRepo(defaultOriginConfig + "[remote \"github\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/main:refs/remotes/github/main\n");
        await File.WriteAllTextAsync(packedRefsPath, $"{aheadSha} refs/remotes/origin/main\n{mainSha} refs/remotes/github/main\n");
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(60));
        Directory.CreateDirectory(Path.GetDirectoryName(originRefLogPath)!);
        await File.WriteAllTextAsync(originRefLogPath, $"0000000000000000000000000000000000000000 {aheadSha} Dev <d@example.com> {cloneUnix} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        File.SetLastWriteTimeUtc(originRefLogPath, baseTimeUtc.AddSeconds(180));
        var githubRefLogPath = Path.Combine(dotGit, "logs", "refs", "remotes", "github", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(githubRefLogPath)!);
        await File.WriteAllTextAsync(githubRefLogPath, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {cloneUnix + 60} +0000\tfetch https://github.com/ahuelsmann/AGENTSflow.git: fast-forward\n");
        File.SetLastWriteTimeUtc(githubRefLogPath, baseTimeUtc.AddSeconds(60));
        Assert.Equal("up_to_date", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);
        ConfigureRepo(defaultOriginConfig);
        await File.WriteAllTextAsync(packedRefsPath, $"{mainSha} refs/remotes/origin/main\n");
        File.SetLastWriteTimeUtc(packedRefsPath, baseTimeUtc.AddSeconds(5));

        await File.WriteAllTextAsync(fetchHeadPath, $"{mainSha}\t\tbranch 'main' of github.com:ahuelsmann/AGENTSflow.git\n");
        var packedExactPreferred = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", packedExactPreferred.Status);

        // `git fetch --all` can record both canonical upstream and a synchronized fork pointing to the same commit SHA;
        // retain canonical tracking status whenever at least one FETCH_HEAD entry for that OID is canonical.
        await File.WriteAllTextAsync(
            fetchHeadPath,
            $"{mainSha}\t\tbranch 'main' of https://github.com/fork/AGENTSflow.git\n" +
            $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        var fetchAllCanonicalPlusFork = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", fetchAllCanonicalPlusFork.Status);
        await File.WriteAllTextAsync(fetchHeadPath, $"{mainSha}\t\tbranch 'main' of github.com:ahuelsmann/AGENTSflow.git\n");
        File.Delete(fetchHeadPath);
        File.Delete(packedRefsPath);

        // Primary checkout FETCH_HEAD inside verifiedCommonGitDir corroborates a linked worktree when config was edited later.
        var wtRoot = Path.Combine(fx.RootPath, "AGENTSflow-wt");
        var wtGitDir = Path.Combine(dotGit, "worktrees", "fresh");
        Directory.CreateDirectory(wtGitDir);
        Directory.CreateDirectory(wtRoot);
        await File.WriteAllTextAsync(Path.Combine(wtRoot, ".git"), $"gitdir: {wtGitDir.Replace('\\', '/')}\n");
        await File.WriteAllTextAsync(Path.Combine(wtGitDir, "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllTextAsync(Path.Combine(wtGitDir, "commondir"), "../..\n");
        await File.WriteAllTextAsync(Path.Combine(wtGitDir, "gitdir"), $"{Path.Combine(wtRoot, ".git").Replace('\\', '/')}\n");
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));
        File.SetLastWriteTimeUtc(Path.Combine(dotGit, "config"), baseTimeUtc.AddSeconds(30));
        await File.WriteAllTextAsync(fetchHeadPath, $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        currentBuildSha = mainSha;
        Assert.Equal("up_to_date", (await service.ComputeBuildFreshnessAsync(wtRoot, CancellationToken.None, [fx.AgentsFlowPath, wtRoot])).Status);
        File.Delete(fetchHeadPath);
        Directory.Delete(wtRoot, recursive: true);
        Directory.Delete(wtGitDir, recursive: true);

        // If remotes exist without any canonical ahuelsmann/AGENTSflow remote, or no remotes exist at all, fail closed to unknown.
        ConfigureRepo(
            "[remote \"origin\"]\n\turl = https://github.com/contributor/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n",
            ("refs/remotes/origin/main", mainSha));
        var forkWithoutUpstream = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", forkWithoutUpstream.Status);

        ConfigureRepo(
            defaultOriginConfig + "[url \"https://contributor.example/\"]\n\tinsteadOf = https://github.com/\n",
            ("refs/remotes/origin/main", mainSha));
        Assert.Equal("unknown", (await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None)).Status);

        ConfigureRepo("[core]\n\trepositoryformatversion = 0\n", ("refs/remotes/origin/main", mainSha));
        var noRemotesConfigured = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", noRemotesConfigured.Status);

        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));

        // Unknown / missing build commit or unverified .git metadata must never report up_to_date.
        currentBuildSha = null;
        var unknown = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", unknown.Status);
        Assert.DoesNotContain(gitCalls, c => c.Args.Contains("fetch"));
        Assert.DoesNotContain(gitCalls, c => c.Args.Contains("rev-parse") && c.Args.Any(a => a.Contains("refs/", StringComparison.Ordinal)));
        Assert.All(gitCalls, c =>
        {
            Assert.Contains("--git-dir", c.Args);
            Assert.DoesNotContain(dotGit, c.Args, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("--no-replace-objects", c.Args);
            Assert.DoesNotContain("-C", c.Args);
            Assert.NotNull(c.Env);
            Assert.StartsWith(Path.GetTempPath(), c.Env!["GIT_OBJECT_DIRECTORY"]!, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(Path.Combine(dotGit, "objects"), c.Env["GIT_OBJECT_DIRECTORY"]!);
            Assert.Equal(string.Empty, c.Env["GIT_ALTERNATE_OBJECT_DIRECTORIES"]);
            Assert.Equal("1", c.Env["GIT_NO_LAZY_FETCH"]);
            Assert.Equal("0", c.Env["GIT_TERMINAL_PROMPT"]);
            Assert.Equal("1", c.Env["GIT_NO_REPLACE_OBJECTS"]);
        });

        currentBuildSha = mainSha[..7];
        var abbrevUpToDate = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", abbrevUpToDate.Status);

        currentBuildSha = "9999999999999999999999999999999999999999";
        var missingObjectResult = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", missingObjectResult.Status);

        currentBuildSha = mainSha;
        File.Delete(Path.Combine(dotGit, "HEAD"));
        var callsBeforeUnverified = gitCalls.Count;
        var missingHead = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", missingHead.Status);
        Assert.Equal(callsBeforeUnverified, gitCalls.Count);

        // Linked worktree inside the approved primary repository succeeds only when commondir, back-pointer, objects & refs verify.
        var validWtPath = Path.Combine(fx.AgentsFlowPath, "artifacts", "worktrees", "slice-a");
        var validWtGitDir = Path.Combine(dotGit, "worktrees", "slice-a");
        Directory.CreateDirectory(validWtPath);
        Directory.CreateDirectory(validWtGitDir);
        Directory.CreateDirectory(Path.Combine(dotGit, "objects"));
        Directory.CreateDirectory(Path.Combine(dotGit, "refs"));
        await File.WriteAllTextAsync(Path.Combine(dotGit, "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllTextAsync(Path.Combine(validWtPath, ".git"), "gitdir: ../../../.git/worktrees/slice-a\n");
        await File.WriteAllTextAsync(Path.Combine(validWtGitDir, "HEAD"), "ref: refs/heads/feat/slice-a\n");
        await File.WriteAllTextAsync(Path.Combine(validWtGitDir, "commondir"), "../..\n");
        await File.WriteAllTextAsync(Path.Combine(validWtGitDir, "gitdir"), $"{Path.Combine(validWtPath, ".git").Replace('\\', '/')}\n");

        var linkedWithoutApproval = await service.ComputeBuildFreshnessAsync(validWtPath, CancellationToken.None);
        Assert.Equal("unknown", linkedWithoutApproval.Status);

        // Even when only the worktree root itself is approved (standard artifacts/worktrees layout), derive primary securely.
        var linkedStandardLayoutApproved = await service.ComputeBuildFreshnessAsync(validWtPath, CancellationToken.None, [validWtPath]);
        Assert.Equal("up_to_date", linkedStandardLayoutApproved.Status);

        var linkedValid = await service.ComputeBuildFreshnessAsync(validWtPath, CancellationToken.None, [fx.AgentsFlowPath]);
        Assert.Equal("up_to_date", linkedValid.Status);

        // A .git pointer targeting an unapproved external repository must fail closed without invoking git.
        var rogueRepo = Path.Combine(fx.RootPath, "RogueRepo");
        var rogueDotGit = Path.Combine(rogueRepo, ".git");
        var rogueWtGitDir = Path.Combine(rogueDotGit, "worktrees", "evil");
        var rogueCheckout = Path.Combine(fx.RootPath, "UntrustedCheckout");
        Directory.CreateDirectory(rogueWtGitDir);
        Directory.CreateDirectory(Path.Combine(rogueDotGit, "objects"));
        Directory.CreateDirectory(Path.Combine(rogueDotGit, "refs"));
        Directory.CreateDirectory(rogueCheckout);
        await File.WriteAllTextAsync(Path.Combine(rogueDotGit, "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllTextAsync(Path.Combine(rogueCheckout, ".git"), $"gitdir: {rogueWtGitDir.Replace('\\', '/')}\n");
        await File.WriteAllTextAsync(Path.Combine(rogueWtGitDir, "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllTextAsync(Path.Combine(rogueWtGitDir, "commondir"), "../..\n");
        await File.WriteAllTextAsync(Path.Combine(rogueWtGitDir, "gitdir"), $"{Path.Combine(rogueCheckout, ".git").Replace('\\', '/')}\n");

        var callsBeforeRogue = gitCalls.Count;
        var rogueResult = await service.ComputeBuildFreshnessAsync(rogueCheckout, CancellationToken.None);
        Assert.Equal("unknown", rogueResult.Status);
        Assert.Equal(callsBeforeRogue, gitCalls.Count);

        // git clone --shared alternates must fail closed to unknown without trusting external object stores.
        var objectsInfoDir = Path.Combine(dotGit, "objects", "info");
        Directory.CreateDirectory(objectsInfoDir);
        await File.WriteAllTextAsync(Path.Combine(objectsInfoDir, "alternates"), $"{rogueDotGit}/objects\n");
        var callsBeforeAlternates = gitCalls.Count;
        var sharedAlternatesResult = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", sharedAlternatesResult.Status);
        Assert.Equal(callsBeforeAlternates, gitCalls.Count);
        File.Delete(Path.Combine(objectsInfoDir, "alternates"));

        // Shallow clones and partial clones must also fail closed to unknown so incomplete graphs never misreport behind/offline fetch.
        await File.WriteAllTextAsync(Path.Combine(dotGit, "shallow"), $"{mainSha}\n");
        var callsBeforeShallow = gitCalls.Count;
        var shallowResult = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", shallowResult.Status);
        Assert.Equal(callsBeforeShallow, gitCalls.Count);
        File.Delete(Path.Combine(dotGit, "shallow"));

        // Primary .git directories with unexpected commondir redirection or [include] config directives must fail closed.
        await File.WriteAllTextAsync(Path.Combine(dotGit, "commondir"), $"{rogueDotGit}\n");
        var callsBeforeCommonDir = gitCalls.Count;
        var unexpectedCommonDir = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", unexpectedCommonDir.Status);
        Assert.Equal(callsBeforeCommonDir, gitCalls.Count);
        File.Delete(Path.Combine(dotGit, "commondir"));

        await File.WriteAllTextAsync(Path.Combine(dotGit, "config"), "[include]\n\tpath = C:/external/secret.gitconfig\n");
        var callsBeforeInclude = gitCalls.Count;
        var includeResult = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", includeResult.Status);
        Assert.Equal(callsBeforeInclude, gitCalls.Count);
        ConfigureRepo(defaultOriginConfig, ("refs/remotes/origin/main", mainSha));

        // Unrelated loose branches containing words like "token" must not block build freshness.
        var unrelatedBranchDir = Path.Combine(dotGit, "refs", "heads", "fix");
        Directory.CreateDirectory(unrelatedBranchDir);
        await File.WriteAllTextAsync(Path.Combine(unrelatedBranchDir, "token-refresh"), $"{aheadSha}\n");
        var withTokenBranch = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", withTokenBranch.Status);

        // Symbolic ref pointing outside refs/ must fail closed without invoking git.
        var originMainPath = Path.Combine(dotGit, "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(originMainPath)!);
        await File.WriteAllTextAsync(originMainPath, "ref: ../heads/main\n");
        var callsBeforeSymRef = gitCalls.Count;
        var badSymRefResult = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", badSymRefResult.Status);
        Assert.Equal(callsBeforeSymRef, gitCalls.Count);
        File.Delete(originMainPath);
    }

    [Fact]
    public async Task DashboardSnapshotService_BuildFreshness_RunsOffRequestPathWithoutBlockingSlowGit()
    {
        using var fx = new TempDashboardFixture();
        var dotGit = Path.Combine(fx.AgentsFlowPath, ".git");
        Directory.CreateDirectory(dotGit);
        Directory.CreateDirectory(Path.Combine(dotGit, "objects"));
        Directory.CreateDirectory(Path.Combine(dotGit, "refs"));
        await File.WriteAllTextAsync(Path.Combine(dotGit, "HEAD"), "ref: refs/heads/main\n");

        const string mainSha = "4444444444444444444444444444444444444444";
        var baseUtc = DateTime.UtcNow.AddMinutes(-2);
        var cfgPath = Path.Combine(dotGit, "config");
        await File.WriteAllTextAsync(cfgPath, "[remote \"origin\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n");
        File.SetLastWriteTimeUtc(cfgPath, baseUtc);
        var originRefPath = Path.Combine(dotGit, "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(originRefPath)!);
        await File.WriteAllTextAsync(originRefPath, $"{mainSha}\n");
        File.SetLastWriteTimeUtc(originRefPath, baseUtc.AddSeconds(5));
        var baseUnix2 = new DateTimeOffset(baseUtc.AddSeconds(5), TimeSpan.Zero).ToUnixTimeSeconds();
        var originRefLogPath2 = Path.Combine(dotGit, "logs", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(originRefLogPath2)!);
        await File.WriteAllTextAsync(originRefLogPath2, $"0000000000000000000000000000000000000000 {mainSha} Dev <d@example.com> {baseUnix2} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(originRefLogPath2, baseUtc.AddSeconds(5));
        await File.WriteAllTextAsync(Path.Combine(dotGit, "FETCH_HEAD"), $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var gitGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shouldThrowOnCatFile = false;
        var blockingGitRunner = new AsyncGatedCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "git" && args.Contains("cat-file") && args.Contains("-t"))
            {
                gitStarted.TrySetResult();
                await gitGate.Task.WaitAsync(ct);
                if (Volatile.Read(ref shouldThrowOnCatFile))
                {
                    throw new InvalidOperationException("simulated odb failure");
                }

                return args[^1] == mainSha
                    ? new CommandResult(0, "commit\n", string.Empty)
                    : new CommandResult(1, string.Empty, "missing object");
            }

            if (fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run")))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            return new CommandResult(1, string.Empty, "offline");
        });

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db"),
            LocalCacheTtlSeconds = 600
        };

        var service = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(blockingGitRunner),
            new WorktreeProvider(new GatedWorktreeRunner(fx.MobaFlowPath)),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(blockingGitRunner),
            commandRunner: blockingGitRunner,
            buildCommitResolver: () => mainSha);

        // Even while the background git for-each-ref probe is blocked, GetSnapshotAsync returns immediately with unknown.
        var initial = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.NotNull(initial.BuildFreshness);
        Assert.Equal("unknown", initial.BuildFreshness!.Status);
        await gitStarted.Task.WaitAsync(TestTimeout);

        // Once the background probe finishes, the cached snapshot exposes up_to_date cleanly.
        gitGate.TrySetResult();
        var pendingRefresh = service.GetInflightBuildFreshnessTaskForTesting();
        Assert.NotNull(pendingRefresh);
        await pendingRefresh!.WaitAsync(TestTimeout);

        var updated = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.NotNull(updated.BuildFreshness);
        Assert.Equal("up_to_date", updated.BuildFreshness!.Status);
        Assert.NotNull(updated.BuildFreshness.CheckedAtUtc);

        // If a subsequent background recheck fails, reset cached freshness to unknown rather than retaining stale up_to_date.
        Volatile.Write(ref shouldThrowOnCatFile, true);
        await service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None).WaitAsync(TestTimeout);
        var failedRefresh = service.GetInflightBuildFreshnessTaskForTesting();
        Assert.NotNull(failedRefresh);
        await failedRefresh!.WaitAsync(TestTimeout);

        var clearedAfterFailure = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.NotNull(clearedAfterFailure.BuildFreshness);
        Assert.Equal("unknown", clearedAfterFailure.BuildFreshness!.Status);
    }

    [Fact]
    public async Task DashboardSnapshotService_BuildFreshness_ExportsRealLooseAndPackedGitObjectsEndToEnd()
    {
        using var fx = new TempDashboardFixture();
        var realRunner = new OfflineGitHubRunner();
        var isolatedGitEnv = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
        };
        async Task<string> GitAsync(params string[] args)
        {
            var fullArgs = new[] { "-c", "commit.gpgSign=false", "-c", "tag.gpgSign=false" }.Concat(args).ToArray();
            var res = await realRunner.RunAsync("git", fullArgs, fx.AgentsFlowPath, TestTimeout, isolatedGitEnv, CancellationToken.None);
            Assert.True(res.Succeeded, $"git {string.Join(' ', args)} failed: {res.StdErr}");
            return res.StdOut.Trim();
        }

        await GitAsync("init");
        await GitAsync("config", "user.name", "Test");
        await GitAsync("config", "user.email", "t@example.com");
        await GitAsync("remote", "add", "origin", "https://github.com/ahuelsmann/AGENTSflow.git");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "README.md"), "v1\n");
        await GitAsync("add", "README.md");
        await GitAsync("commit", "-m", "c1");
        var sha1 = await GitAsync("rev-parse", "HEAD");

        var originMainRef = Path.Combine(fx.AgentsFlowPath, ".git", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(originMainRef)!);
        var afterConfigUtc = DateTime.UtcNow.AddSeconds(5);
        await File.WriteAllTextAsync(originMainRef, $"{sha1}\n");
        File.SetLastWriteTimeUtc(originMainRef, afterConfigUtc);
        var afterConfigUnix = new DateTimeOffset(afterConfigUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        var realOriginRefLog = Path.Combine(fx.AgentsFlowPath, ".git", "logs", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(realOriginRefLog)!);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {sha1} Test <t@example.com> {afterConfigUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, afterConfigUtc);
        var realFetchHead = Path.Combine(fx.AgentsFlowPath, ".git", "FETCH_HEAD");
        await File.WriteAllTextAsync(realFetchHead, $"{sha1}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        string? buildSha = sha1[..7];
        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db")
        };
        using var service = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(realRunner),
            new WorktreeProvider(realRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(realRunner),
            commandRunner: realRunner,
            buildCommitResolver: () => buildSha);

        var looseUpToDate = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("up_to_date", looseUpToDate.Status);
        Assert.Equal(sha1[..7], looseUpToDate.BuildCommitShort);

        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "README.md"), "v2\n");
        await GitAsync("commit", "-am", "c2");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "README.md"), "v3\n");
        await GitAsync("commit", "-am", "c3");
        var sha3 = await GitAsync("rev-parse", "HEAD");
        await GitAsync("repack", "-a", "-d");

        await File.WriteAllTextAsync(originMainRef, $"{sha3}\n");
        var packedTimeUtc = DateTime.UtcNow.AddSeconds(10);
        var packedTimeUnix = new DateTimeOffset(packedTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, packedTimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {sha3} Test <t@example.com> {packedTimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, packedTimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{sha3}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var packedBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", packedBehind.Status);
        Assert.Equal(2, packedBehind.CommitsBehind);
        Assert.Equal(sha3[..7], packedBehind.MainCommitShort);

        // Merge commit combining running build (after 3 commits above root sha1) with 1 side-branch commit forked from sha1:
        // shallow boundary must preserve build's path to sha1 so behind is 2 (merge + side commit), never 3.
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "README.md"), "v4\n");
        await GitAsync("commit", "-am", "c4");
        var sha4 = await GitAsync("rev-parse", "HEAD");
        await GitAsync("checkout", "-b", "side", sha1);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "SIDE.md"), "side\n");
        await GitAsync("add", "SIDE.md");
        await GitAsync("commit", "-m", "s1");
        await GitAsync("checkout", "-B", "main", sha4);
        await GitAsync("merge", "--no-ff", "side", "-m", "merge side");
        var mergeSha = await GitAsync("rev-parse", "HEAD");
        buildSha = sha4;
        await File.WriteAllTextAsync(originMainRef, $"{mergeSha}\n");
        var mergeTimeUtc = DateTime.UtcNow.AddSeconds(15);
        var mergeTimeUnix = new DateTimeOffset(mergeTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, mergeTimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {mergeSha} Test <t@example.com> {mergeTimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, mergeTimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{mergeSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var mergeBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", mergeBehind.Status);
        Assert.Equal(2, mergeBehind.CommitsBehind);
        Assert.Equal(mergeSha[..7], mergeBehind.MainCommitShort);

        // Diamond shortcut case: build already merges an older shortcut branch from root sha1 while also carrying
        // a commit chain from fork point c2 -> merge(build2, side2), with 20 x 900 KB commits (>16 MiB) exercising bounded object cache eviction.
        await GitAsync("checkout", "-B", "shortcut", sha1);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "SHORT.md"), "short\n");
        await GitAsync("add", "SHORT.md");
        await GitAsync("commit", "-m", "shortcut commit");
        var shortcutSha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("checkout", "-B", "main", sha4);
        var bulkMsgPath = Path.Combine(fx.RootPath, "bulk-msg.txt");
        await File.WriteAllTextAsync(bulkMsgPath, "bulk\n\n" + new string('A', 900 * 1024));
        for (var i = 0; i < 20; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "README.md"), $"v5-{i}\n");
            await GitAsync("commit", "-a", "-F", bulkMsgPath);
        }

        await GitAsync("merge", "--no-ff", shortcutSha, "-m", "merge shortcut");
        var build2Sha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("checkout", "-b", "side2", sha3);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "SIDE2.md"), "side2\n");
        await GitAsync("add", "SIDE2.md");
        await GitAsync("commit", "-m", "s2");
        await GitAsync("checkout", "-B", "main", build2Sha);
        await GitAsync("merge", "--no-ff", "side2", "-m", "merge side2");
        var merge2Sha = await GitAsync("rev-parse", "HEAD");
        buildSha = build2Sha;
        await File.WriteAllTextAsync(originMainRef, $"{merge2Sha}\n");
        var merge2TimeUtc = DateTime.UtcNow.AddSeconds(20);
        var merge2TimeUnix = new DateTimeOffset(merge2TimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, merge2TimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {merge2Sha} Test <t@example.com> {merge2TimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, merge2TimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{merge2Sha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var diamondBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", diamondBehind.Status);
        Assert.Equal(2, diamondBehind.CommitsBehind);
        Assert.Equal(merge2Sha[..7], diamondBehind.MainCommitShort);

        // Reverse arrival symmetry: side branch reaches deeper fork point FIRST before shortcut merge branch reaches it.
        await GitAsync("checkout", "-B", "deep-shortcut", sha1);
        for (var i = 0; i < 4; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "DEEP.md"), $"d{i}\n");
            await GitAsync("add", "DEEP.md");
            await GitAsync("commit", "-m", $"deep-{i}");
        }

        var deepShortcutSha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("checkout", "-B", "main", build2Sha);
        await GitAsync("merge", "--no-ff", deepShortcutSha, "-m", "merge deep shortcut");
        var build3Sha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("checkout", "-B", "main", build3Sha);
        await GitAsync("merge", "--no-ff", "side2", "-m", "merge side2 after deep");
        var merge3Sha = await GitAsync("rev-parse", "HEAD");
        buildSha = build3Sha;
        await File.WriteAllTextAsync(originMainRef, $"{merge3Sha}\n");
        var merge3TimeUtc = DateTime.UtcNow.AddSeconds(25);
        var merge3TimeUnix = new DateTimeOffset(merge3TimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, merge3TimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {merge3Sha} Test <t@example.com> {merge3TimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, merge3TimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{merge3Sha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var reverseOrderBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", reverseOrderBehind.Status);
        Assert.Equal(2, reverseOrderBehind.CommitsBehind);
        Assert.Equal(merge3Sha[..7], reverseOrderBehind.MainCommitShort);

        // Two-branch merge: main merges one side branch forked late from build's history and another forked at root sha1;
        // shared root must stay reachable from build (4 behind: m1 + lateSide + rootSide + m2, never 5).
        await GitAsync("checkout", "-B", "late-side", sha4);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "LATE.md"), "late\n");
        await GitAsync("add", "LATE.md");
        await GitAsync("commit", "-m", "late");
        await GitAsync("checkout", "-B", "main", build3Sha);
        await GitAsync("merge", "--no-ff", "late-side", "-m", "merge late");
        await GitAsync("merge", "--no-ff", "side", "-m", "merge root side");
        var twoMergeSha = await GitAsync("rev-parse", "HEAD");
        await File.WriteAllTextAsync(originMainRef, $"{twoMergeSha}\n");
        var twoMergeTimeUtc = DateTime.UtcNow.AddSeconds(30);
        var twoMergeTimeUnix = new DateTimeOffset(twoMergeTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, twoMergeTimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {twoMergeSha} Test <t@example.com> {twoMergeTimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, twoMergeTimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{twoMergeSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var twoBranchBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", twoBranchBehind.Status);
        Assert.Equal(4, twoBranchBehind.CommitsBehind);
        Assert.Equal(twoMergeSha[..7], twoBranchBehind.MainCommitShort);

        // Clock-skewed build branch: 3 backdated committer timestamps (1990) along a branch (< Git's 5-commit SLOP limit)
        // must still complete ancestry export without cutting short (`CommitsBehind == 2`).
        await GitAsync("checkout", "-B", "skewed", sha3);
        var backdatedEnv = new Dictionary<string, string?>
        {
            ["GIT_COMMITTER_DATE"] = "1990-01-01T00:00:00Z",
            ["GIT_AUTHOR_DATE"] = "1990-01-01T00:00:00Z"
        };
        for (var i = 0; i < 3; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "SKEW.md"), $"k{i}\n");
            await GitAsync("add", "SKEW.md");
            var res = await realRunner.RunAsync(
                "git",
                ["-c", "commit.gpgSign=false", "commit", "-m", $"skew-{i}"],
                fx.AgentsFlowPath,
                TimeSpan.FromSeconds(10),
                backdatedEnv,
                CancellationToken.None);
            Assert.Equal(0, res.ExitCode);
        }

        var skewTipSha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("merge", "--no-ff", shortcutSha, "-m", "merge shortcut on skew");
        var buildSkewSha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("merge", "--no-ff", "side2", "-m", "merge side2 on skew");
        var mergeSkewSha = await GitAsync("rev-parse", "HEAD");
        Assert.NotEqual(skewTipSha, mergeSkewSha);
        buildSha = buildSkewSha;
        await File.WriteAllTextAsync(originMainRef, $"{mergeSkewSha}\n");
        var skewTimeUtc = DateTime.UtcNow.AddSeconds(35);
        var skewTimeUnix = new DateTimeOffset(skewTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        File.SetLastWriteTimeUtc(originMainRef, skewTimeUtc);
        await File.WriteAllTextAsync(realOriginRefLog, $"0000000000000000000000000000000000000000 {mergeSkewSha} Test <t@example.com> {skewTimeUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(realOriginRefLog, skewTimeUtc);
        await File.WriteAllTextAsync(realFetchHead, $"{mergeSkewSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var skewBehind = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", skewBehind.Status);
        Assert.Equal(2, skewBehind.CommitsBehind);
        Assert.Equal(mergeSkewSha[..7], skewBehind.MainCommitShort);
    }

    [Fact]
    public async Task DashboardSnapshotService_BuildFreshness_StopsAtMergeBaseWithFiveThousandSharedAncestors()
    {
        using var fx = new TempDashboardFixture();
        var realRunner = new OfflineGitHubRunner();

        async Task<string> GitAsync(params string[] args)
        {
            var res = await realRunner.RunAsync("git", args, fx.AgentsFlowPath, TimeSpan.FromSeconds(15), CancellationToken.None);
            Assert.True(res.ExitCode == 0, $"git {string.Join(' ', args)} failed: {res.StdErr}");
            return res.StdOut.Trim();
        }

        await GitAsync("init", "-b", "main");
        await GitAsync("config", "user.email", "test@example.com");
        await GitAsync("config", "user.name", "Test User");

        // Build 5,000 linear shared commits quickly via git fast-import so any runaway past the merge base hits extraSteps >= 4096.
        var streamBuilder = new System.Text.StringBuilder(512 * 1024);
        var baseTime = 1700000000L;
        for (var i = 1; i <= 5000; i++)
        {
            streamBuilder.Append("commit refs/heads/main\n");
            streamBuilder.Append("mark :").Append(i).Append('\n');
            streamBuilder.Append("committer Test <test@example.com> ").Append(baseTime + i).Append(" +0000\n");
            var msg = $"c{i}\n";
            streamBuilder.Append("data ").Append(msg.Length).Append('\n').Append(msg);
            if (i > 1)
            {
                streamBuilder.Append("from :").Append(i - 1).Append('\n');
            }

            if (i == 4900)
            {
                streamBuilder.Append("reset refs/heads/deep-base\nfrom :4900\n");
            }
        }

        var importStart = new System.Diagnostics.ProcessStartInfo("git", "fast-import --quiet")
        {
            WorkingDirectory = fx.AgentsFlowPath,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var gitEnv in new[]
                 {
                     "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE",
                     "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES",
                     "GIT_GRAFT_FILE", "GIT_SHALLOW_FILE", "GIT_NAMESPACE",
                     "GIT_CEILING_DIRECTORIES", "GIT_DISCOVERY_ACROSS_FILESYSTEM",
                     "GIT_QUARANTINE_PATH", "GIT_REPLACE_REF_BASE", "GIT_NO_REPLACE_OBJECTS",
                     "GIT_CONFIG_PARAMETERS", "GIT_CONFIG_COUNT", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM"
                 })
        {
            importStart.Environment.Remove(gitEnv);
        }
        using (var proc = System.Diagnostics.Process.Start(importStart)!)
        {
            await proc.StandardInput.WriteAsync(streamBuilder.ToString());
            proc.StandardInput.Close();
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
        }

        var fSha = await GitAsync("rev-parse", "main");
        var deepBaseSha = await GitAsync("rev-parse", "deep-base");
        await GitAsync("checkout", "-f", "main");
        await GitAsync("checkout", "-b", "deep-side", deepBaseSha);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "DEEP_SIDE.md"), "ds\n");
        await GitAsync("add", "DEEP_SIDE.md");
        await GitAsync("commit", "-m", "deep side");
        var deepSideSha = await GitAsync("rev-parse", "HEAD");

        var buildSha = fSha;
        await GitAsync("checkout", "-b", "late-side", fSha);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "LATE.md"), "late\n");
        await GitAsync("add", "LATE.md");
        await GitAsync("commit", "-m", "late");
        await GitAsync("checkout", "-B", "main", buildSha);
        await GitAsync("merge", "--no-ff", "late-side", "-m", "merge late");
        await GitAsync("merge", "--no-ff", deepSideSha, "-m", "merge deep side on main");
        var mainSha = await GitAsync("rev-parse", "HEAD");
        await GitAsync("remote", "add", "origin", "https://github.com/ahuelsmann/AGENTSflow.git");

        var realOriginRef = Path.Combine(fx.AgentsFlowPath, ".git", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(realOriginRef)!);
        var nowUtc = DateTime.UtcNow;
        var nowUnix = new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        await File.WriteAllTextAsync(realOriginRef, $"{mainSha}\n");
        File.SetLastWriteTimeUtc(realOriginRef, nowUtc);
        var refLog = Path.Combine(fx.AgentsFlowPath, ".git", "logs", "refs", "remotes", "origin", "main");
        Directory.CreateDirectory(Path.GetDirectoryName(refLog)!);
        await File.WriteAllTextAsync(refLog, $"0000000000000000000000000000000000000000 {mainSha} Test <t@example.com> {nowUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(refLog, nowUtc);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, ".git", "FETCH_HEAD"), $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db")
        };
        using var service = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(realRunner),
            new WorktreeProvider(realRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(realRunner),
            commandRunner: realRunner,
            buildCommitResolver: () => buildSha);

        var result = await service.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("behind", result.Status);
        Assert.Equal(4, result.CommitsBehind);
        Assert.Equal(mainSha[..7], result.MainCommitShort);

        // Verified tracking main tip persists across dashboard restarts even after FETCH_HEAD is overwritten by another branch fetch,
        // while modifying .git/config afterwards invalidates the persisted proof.
        var persistedTipsPath = Path.Combine(fx.RootPath, "verified-main-tips.json");
        using (var firstInstance = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(realRunner),
            new WorktreeProvider(realRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(realRunner),
            commandRunner: realRunner,
            buildCommitResolver: () => buildSha,
            verifiedMainTipsPath: persistedTipsPath))
        {
            var initial = await firstInstance.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
            Assert.Equal("behind", initial.Status);
            Assert.Equal(4, initial.CommitsBehind);
        }

        await File.WriteAllTextAsync(refLog, $"0000000000000000000000000000000000000000 {mainSha} Test <t@example.com> {nowUnix} +0000\tfetch origin: fast-forward\n");
        File.SetLastWriteTimeUtc(refLog, nowUtc);
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, ".git", "FETCH_HEAD"), "1111111111111111111111111111111111111111\t\tbranch 'pull/99' of https://github.com/fork/AGENTSflow.git\n");

        using (var restartedInstance = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(realRunner),
            new WorktreeProvider(realRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(realRunner),
            commandRunner: realRunner,
            buildCommitResolver: () => buildSha,
            verifiedMainTipsPath: persistedTipsPath))
        {
            var afterRestart = await restartedInstance.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
            Assert.Equal("behind", afterRestart.Status);
            Assert.Equal(4, afterRestart.CommitsBehind);

            var cfgPath = Path.Combine(fx.AgentsFlowPath, ".git", "config");
            File.SetLastWriteTimeUtc(cfgPath, DateTime.UtcNow.AddSeconds(30));
            var afterConfigTouch = await restartedInstance.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
            Assert.Equal("unknown", afterConfigTouch.Status);
        }

        // Restore canonical FETCH_HEAD and reset config timestamp so provenance passes, then corrupt loose object SHA-1
        // to prove isolated ODB rejects mismatched payloads.
        var cfgResetPath = Path.Combine(fx.AgentsFlowPath, ".git", "config");
        if (File.Exists(cfgResetPath)) File.SetLastWriteTimeUtc(cfgResetPath, nowUtc.AddSeconds(-5));
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, ".git", "FETCH_HEAD"), $"{mainSha}\t\tbranch 'main' of https://github.com/ahuelsmann/AGENTSflow.git\n");
        var badObjDir = Path.Combine(fx.AgentsFlowPath, ".git", "objects", mainSha[..2]);
        Directory.CreateDirectory(badObjDir);
        var badObjPath = Path.Combine(badObjDir, mainSha[2..]);
        if (File.Exists(badObjPath)) File.SetAttributes(badObjPath, FileAttributes.Normal);
        var spoofedPayload = System.Text.Encoding.ASCII.GetBytes("tree 4b825dc642cb6eb9a060e54bf8d69288fbee4904\nauthor S <s@e.com> 1 +0000\ncommitter S <s@e.com> 1 +0000\n\nspoof\n");
        var spoofedHeader = System.Text.Encoding.ASCII.GetBytes($"commit {spoofedPayload.Length}\0");
        await using (var fs = new FileStream(badObjPath, FileMode.Create, FileAccess.Write))
        await using (var zlib = new System.IO.Compression.ZLibStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        {
            await zlib.WriteAsync(spoofedHeader);
            await zlib.WriteAsync(spoofedPayload);
        }

        using var freshReaderService = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(),
            new CodexMonitorProvider(),
            new AntigravityMonitorProvider(),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(realRunner),
            new WorktreeProvider(realRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(realRunner),
            commandRunner: realRunner,
            buildCommitResolver: () => buildSha,
            verifiedMainTipsPath: persistedTipsPath);
        var spoofedObjResult = await freshReaderService.ComputeBuildFreshnessAsync(fx.AgentsFlowPath, CancellationToken.None);
        Assert.Equal("unknown", spoofedObjResult.Status);
    }

    [Fact]
    public async Task DashboardSnapshotService_LocalRefreshDoesNotOverwriteNewerSwarmBusUpdate()
    {
        using var fx = new TempDashboardFixture();
        var fixedNow = DateTimeOffset.UtcNow;
        var initMsgUtc = fixedNow.AddMinutes(-5).ToString("O");
        var newerMsgUtc = fixedNow.AddMinutes(-2).ToString("O");
        var sessionRegUtc = fixedNow.AddMinutes(-5).ToString("O");
        var sessionUpdUtc = fixedNow.AddSeconds(-20).ToString("O");
        var sessionExpUtc = fixedNow.AddMinutes(10).ToString("O");
        var dbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                created_at_utc TEXT NOT NULL,
                sender TEXT NOT NULL,
                recipient TEXT NOT NULL,
                topic TEXT NOT NULL,
                body TEXT NOT NULL,
                pr_number INTEGER,
                issue_number INTEGER,
                priority TEXT NOT NULL DEFAULT 'normal',
                reply_to_id INTEGER,
                status TEXT NOT NULL DEFAULT 'unread',
                acked_by TEXT,
                acked_at_utc TEXT
            );
            CREATE TABLE locks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                agent TEXT NOT NULL,
                path_pattern TEXT NOT NULL UNIQUE,
                pr_number INTEGER,
                claimed_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL
            );
            CREATE TABLE agent_sessions (
                workspace_id TEXT NOT NULL,
                agent TEXT NOT NULL COLLATE NOCASE,
                session_id TEXT,
                tool TEXT,
                model TEXT,
                state TEXT NOT NULL DEFAULT 'idle',
                activity TEXT,
                issue_number INTEGER,
                branch TEXT,
                registered_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                activity_expires_utc TEXT,
                PRIMARY KEY (workspace_id, agent)
            );
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{initMsgUtc}', 'codex', 'coo', 'init', 'Initial bus message', 'unread');
            """);

        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        worktrees.CloseGate();
        var service = CreateService(fx, worktrees, dbPath, timeProvider: new FixedTimeProvider(fixedNow));

        var refreshTask = Task.Run(() => service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None));
        await worktrees.FirstListStarted.WaitAsync(TestTimeout);

        // While LocalRefresh is blocked in WorktreeProvider, insert a newer message + live Claude heartbeat and refresh SwarmBus directly.
        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{newerMsgUtc}', 'codex', 'coo', 'newer', 'Newer bus message', 'unread');
            INSERT INTO agent_sessions (workspace_id, agent, session_id, tool, model, state, activity, issue_number, branch, registered_at_utc, updated_at_utc, activity_expires_utc)
            VALUES ('mobaflow', 'claude-opus', 'sess-claude-1', 'Claude Code', 'Claude Opus 5.5', 'building', 'Fixing issue #98', 98, 'fix/issue-98', '{sessionRegUtc}', '{sessionUpdUtc}', '{sessionExpUtc}');
            """);
        var refreshedBus = await service.TryRefreshActiveSwarmBusAsync(CancellationToken.None);
        Assert.NotNull(refreshedBus);
        Assert.Equal(2, refreshedBus!.UnreadCount);

        worktrees.OpenGate();
        var snapshot = await refreshTask.WaitAsync(TestTimeout);
        Assert.NotNull(snapshot.SwarmBus);
        Assert.Equal(2, snapshot.SwarmBus!.UnreadCount);
        var claudeMonitor = Assert.Single(snapshot.Monitors.Monitors, m => m.Id == "claude-monitor");
        Assert.Equal("busy", claudeMonitor.State);
        Assert.Equal(1, claudeMonitor.ActiveSessionCount);
        var claudeHygiene = Assert.Single(snapshot.Hygiene.Sessions, s => s.Tool == "Claude Code");
        Assert.Equal(1, claudeHygiene.ActualCount);
        Assert.Equal("ok", claudeHygiene.Status);

        // Subsequent live telemetry refresh after the realigned local refresh preserves aligned busy state.
        var afterLive = await service.GetLiveTelemetrySnapshotAsync(null, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.NotNull(afterLive);
        Assert.Equal("busy", Assert.Single(afterLive!.Monitors.Monitors, m => m.Id == "claude-monitor").State);
    }

    [Fact]
    public async Task DashboardSnapshotService_OptionsReloadChangingLocalCacheKey_AdoptsNewWorkspaceKeyAndHitsCache()
    {
        using var fx = new TempDashboardFixture();
        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        var optionsMonitor = new MutableOptionsMonitor(new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db"),
            BusyIdleAfterMinutes = 5,
            LocalCacheTtlSeconds = 600
        });
        var service = CreateService(fx, worktrees, optionsMonitor: optionsMonitor);

        var first = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(1, worktrees.ListCallCount);
        Assert.Contains(first.Hygiene.Worktrees, w => w.Branch == "feat/generation-1");

        // Simulate runtime config reload changing BuildLocalCacheKey while the cache is warm.
        optionsMonitor.Set(new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = Path.Combine(fx.RootPath, "swarm-bus.db"),
            BusyIdleAfterMinutes = 12,
            LocalCacheTtlSeconds = 600
        });

        var reloaded = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(reloaded.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");

        // The new key must now be adopted so subsequent warm snapshot & live telemetry calls hit cache without re-running git.
        var cachedAfterReload = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, worktrees.ListCallCount);
        Assert.Contains(cachedAfterReload.Hygiene.Worktrees, w => w.Branch == "feat/generation-2");

        var liveAfterReload = await service.GetLiveTelemetrySnapshotAsync(null, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.NotNull(liveAfterReload);
        Assert.Equal(2, worktrees.ListCallCount);
    }

    [Fact]
    public async Task DashboardSnapshotService_LiveTelemetryRealignment_PreservesNewerLocalRefreshGitData()
    {
        using var fx = new TempDashboardFixture();
        var fixedNow = DateTimeOffset.UtcNow;
        var initMsgUtc = fixedNow.AddMinutes(-5).ToString("O");
        var newerMsgUtc = fixedNow.AddMinutes(-1).ToString("O");
        var dbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                created_at_utc TEXT NOT NULL,
                sender TEXT NOT NULL,
                recipient TEXT NOT NULL,
                topic TEXT NOT NULL,
                body TEXT NOT NULL,
                pr_number INTEGER,
                issue_number INTEGER,
                priority TEXT NOT NULL DEFAULT 'normal',
                reply_to_id INTEGER,
                status TEXT NOT NULL DEFAULT 'unread',
                acked_by TEXT,
                acked_at_utc TEXT
            );
            CREATE TABLE locks (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                agent TEXT NOT NULL,
                path_pattern TEXT NOT NULL UNIQUE,
                pr_number INTEGER,
                claimed_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NOT NULL
            );
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{initMsgUtc}', 'codex', 'coo', 'init', 'Initial bus message', 'unread');
            """);

        var worktrees = new GatedWorktreeRunner(fx.MobaFlowPath);
        var gatedBus = new GatedSecondCallSwarmBusProvider();
        var offlineRunner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
            fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(1, string.Empty, "offline"));
        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = dbPath,
            LocalCacheTtlSeconds = 600
        };
        var multiWsRunner = new VersionedGitWorktreeAndBranchRunner(fx.MobaFlowPath);
        var service = new DashboardSnapshotService(
            new StaticOptionsMonitor(options),
            new ClaudeMonitorProvider(new FixedTimeProvider(fixedNow)),
            new CodexMonitorProvider(new FixedTimeProvider(fixedNow)),
            new AntigravityMonitorProvider(new FixedTimeProvider(fixedNow)),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(offlineRunner),
            worktreeProvider: new WorktreeProvider(worktrees),
            swarmBusProvider: gatedBus,
            multiWorkspaceProvider: new MultiWorkspaceProvider(multiWsRunner),
            timeProvider: new FixedTimeProvider(fixedNow),
            commandRunner: offlineRunner,
            reviewFindingsProvider: new ReviewFindingsProvider(offlineRunner, new FixedTimeProvider(fixedNow)));

        // Seed initial cache with MultiWorkspace generation 1.
        var initial = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Contains(initial.MultiWorkspace!.Projects, w => w.ActiveWorktrees.Any(wt => wt.Branch == "feat/mw-gen-1"));

        // Park LiveTelemetry (SwarmBus call #2) before realignment, then advance LocalRefresh to Git gen 2 and bus to unread=2.
        var liveTask = Task.Run(() => service.GetLiveTelemetrySnapshotAsync(null, CancellationToken.None));
        await gatedBus.SecondCallStarted.WaitAsync(TestTimeout);

        multiWsRunner.AdvanceGeneration();
        var forced = await service.GetSnapshotAsync(forceRefresh: true, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Contains(forced.MultiWorkspace!.Projects, w => w.ActiveWorktrees.Any(wt => wt.Branch == "feat/mw-gen-2"));

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{newerMsgUtc}', 'codex', 'coo', 'newer', 'Newer bus message', 'unread');
            """);
        var refreshedBus = await service.TryRefreshActiveSwarmBusAsync(CancellationToken.None);
        Assert.NotNull(refreshedBus);
        Assert.Equal(2, refreshedBus!.UnreadCount);

        gatedBus.OpenSecondCallGate();
        var liveResult = await liveTask.WaitAsync(TestTimeout);
        Assert.NotNull(liveResult);
        Assert.Equal(2, liveResult!.SwarmBus!.UnreadCount);
        Assert.Contains(liveResult.MultiWorkspace!.Projects, w => w.ActiveWorktrees.Any(wt => wt.Branch == "feat/mw-gen-2"));
        Assert.DoesNotContain(liveResult.MultiWorkspace.Projects, w => w.ActiveWorktrees.Any(wt => wt.Branch == "feat/mw-gen-1"));

        // Warm snapshot after live realignment must preserve both the gen-2 Git scan and unread=2 bus state.
        var warmAfter = await service.GetSnapshotAsync(forceRefresh: false, CancellationToken.None).WaitAsync(TestTimeout);
        Assert.Equal(2, warmAfter.SwarmBus!.UnreadCount);
        Assert.Contains(warmAfter.MultiWorkspace!.Projects, w => w.ActiveWorktrees.Any(wt => wt.Branch == "feat/mw-gen-2"));
    }

    private sealed class EnvCapturingCommandRunner(
        Func<string, IReadOnlyList<string>, IReadOnlyDictionary<string, string?>?, CommandResult> handler) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(fileName, arguments, null));

        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            IReadOnlyDictionary<string, string?>? environmentOverrides,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(fileName, arguments, environmentOverrides));
    }

    private static DashboardSnapshotService CreateService(
        TempDashboardFixture fx,
        GatedWorktreeRunner worktreeRunner,
        string? swarmBusDbPath = null,
        TimeProvider? timeProvider = null,
        IOptionsMonitor<DashboardOptions>? optionsMonitor = null,
        ICommandRunner? pipelineRunner = null)
    {
        var effectiveMonitor = optionsMonitor ?? new StaticOptionsMonitor(new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath,
            SwarmBusDbPath = swarmBusDbPath ?? Path.Combine(fx.RootPath, "swarm-bus.db"),
            // Keep the cache warm for the whole test so only explicit invalidation or forcing triggers a refresh.
            LocalCacheTtlSeconds = 600
        });

        var offlineRunner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
            fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(1, string.Empty, "offline"));

        var effectiveTimeProvider = timeProvider ?? TimeProvider.System;
        return new DashboardSnapshotService(
            effectiveMonitor,
            new ClaudeMonitorProvider(effectiveTimeProvider),
            new CodexMonitorProvider(effectiveTimeProvider),
            new AntigravityMonitorProvider(effectiveTimeProvider),
            new GovernanceProvider(),
            new ConfigDocsProvider(),
            new PipelineProvider(pipelineRunner ?? offlineRunner),
            new WorktreeProvider(worktreeRunner),
            new SwarmBusProvider(),
            new MultiWorkspaceProvider(offlineRunner),
            timeProvider: effectiveTimeProvider,
            commandRunner: offlineRunner,
            reviewFindingsProvider: new ReviewFindingsProvider(offlineRunner, effectiveTimeProvider));
    }

    /// <summary>
    /// Serves <c>git worktree list</c> for the WorktreeProvider only, numbering each call as a data generation and
    /// optionally parking calls behind a gate so tests can interleave requests deterministically.
    /// </summary>
    /// <summary>Runs real Git commands but keeps the tests independent of the network and of the real GitHub state.</summary>
    private sealed class OfflineGitHubRunner : ICommandRunner
    {
        private readonly ProcessCommandRunner _inner = new();

        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            RunAsync(fileName, arguments, workingDirectory, timeout, environmentOverrides: null, cancellationToken);

        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            IReadOnlyDictionary<string, string?>? environmentOverrides,
            CancellationToken cancellationToken) =>
            fileName == "gh"
                ? Task.FromResult(new CommandResult(1, string.Empty, "offline"))
                : _inner.RunAsync(fileName, arguments, workingDirectory, timeout, environmentOverrides, cancellationToken);
    }

    private sealed class OffsetTimeProvider : TimeProvider
    {
        public TimeSpan Offset { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }

    private sealed class GatedGitHubRunner : ICommandRunner
    {
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _closed;

        public Task BlockedCallStarted => _blocked.Task;

        public void Close() => _closed = true;

        public void Open()
        {
            _closed = false;
            _gate.TrySetResult();
        }

        public async Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (_closed)
            {
                _blocked.TrySetResult();
                await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return fileName == "gh" && (arguments.Contains("pr") || arguments.Contains("issue") || arguments.Contains("run"))
                ? new CommandResult(0, "[]", string.Empty)
                : new CommandResult(1, string.Empty, "offline");
        }
    }

    private sealed class GatedWorktreeRunner(string repoPath) : ICommandRunner
    {
        private readonly object _sync = new();
        private readonly Dictionary<int, TaskCompletionSource> _listStarted = [];
        private TaskCompletionSource _gate = CreateOpenGate();
        private int _listCallCount;

        public int ListCallCount => Volatile.Read(ref _listCallCount);

        public Task FirstListStarted => NextListStarted(expectedCallNumber: 1);

        public Task NextListStarted(int expectedCallNumber)
        {
            lock (_sync)
            {
                return GetStartedSignal(expectedCallNumber).Task;
            }
        }

        public void CloseGate()
        {
            lock (_sync)
            {
                _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void OpenGate()
        {
            lock (_sync)
            {
                _gate.TrySetResult();
            }
        }

        public async Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (fileName != "git" || !arguments.Contains("worktree") || !arguments.Contains("list"))
            {
                // Merge-state and branch lookups: no local branches besides main, so the merge check trivially succeeds.
                return new CommandResult(0, string.Empty, string.Empty);
            }

            Task gate;
            int generation;
            lock (_sync)
            {
                generation = ++_listCallCount;
                gate = _gate.Task;
                GetStartedSignal(generation).TrySetResult();
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            var root = repoPath.Replace('\\', '/');
            var porcelain = $"""
                worktree {root}
                HEAD 72a78bd01ae219358776e665444550a1353ea2b2
                branch refs/heads/main

                worktree {root}/artifacts/worktrees/generation-{generation}
                HEAD a12e606311111111111111111111111111111111
                branch refs/heads/feat/generation-{generation}
                """;
            return new CommandResult(0, porcelain, string.Empty);
        }

        private TaskCompletionSource GetStartedSignal(int callNumber)
        {
            if (!_listStarted.TryGetValue(callNumber, out var signal))
            {
                signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _listStarted[callNumber] = signal;
            }

            return signal;
        }

        private static TaskCompletionSource CreateOpenGate()
        {
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            open.TrySetResult();
            return open;
        }
    }

    private sealed class StaticOptionsMonitor(DashboardOptions value) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => value;
        public DashboardOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }

    private sealed class MutableOptionsMonitor(DashboardOptions value) : IOptionsMonitor<DashboardOptions>
    {
        private DashboardOptions _value = value;
        public DashboardOptions CurrentValue => Volatile.Read(ref _value);
        public DashboardOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
        public void Set(DashboardOptions updated) => Volatile.Write(ref _value, updated);
    }

    private sealed class GatedSecondCallSwarmBusProvider : SwarmBusProvider
    {
        private readonly TaskCompletionSource _secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public Task SecondCallStarted => _secondStarted.Task;

        public void OpenSecondCallGate() => _secondGate.TrySetResult();

        public override async Task<SwarmBusResponse> GetSwarmBusAsync(
            ResolvedDashboardPaths paths,
            CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _callCount);
            if (call == 2)
            {
                _secondStarted.TrySetResult();
                await _secondGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return await base.GetSwarmBusAsync(paths, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class VersionedGitWorktreeAndBranchRunner(string repoPath) : ICommandRunner
    {
        private int _generation = 1;

        public void AdvanceGeneration() => Interlocked.Increment(ref _generation);

        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (fileName == "git" && arguments.Contains("worktree") && arguments.Contains("list"))
            {
                var gen = Volatile.Read(ref _generation);
                var root = repoPath.Replace('\\', '/');
                var porcelain = $"""
                    worktree {root}
                    HEAD 72a78bd01ae219358776e665444550a1353ea2b2
                    branch refs/heads/main

                    worktree {root}/artifacts/worktrees/mw-gen-{gen}
                    HEAD a12e60631111111111111111111111111111111{gen}
                    branch refs/heads/feat/mw-gen-{gen}
                    """;
                return Task.FromResult(new CommandResult(0, porcelain, string.Empty));
            }

            return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
        }
    }

    private sealed class AsyncGatedCommandRunner(
        Func<string, IReadOnlyList<string>, CancellationToken, Task<CommandResult>> handler) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            handler(fileName, arguments, cancellationToken);

        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            IReadOnlyDictionary<string, string?>? environmentOverrides,
            CancellationToken cancellationToken) =>
            handler(fileName, arguments, cancellationToken);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
