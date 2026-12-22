using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Runs the endpoint tests on their own: several assert response times, which parallel test classes distort.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiEndpointTimingGroup
{
    public const string Name = "ApiEndpointTiming";
}

[Collection(ApiEndpointTimingGroup.Name)]
public sealed class ApiEndpointsIntegrationTests
{
    [Fact]
    public async Task AllGetEndpointsReturnOkAndPostIsRejectedAsReadOnly()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\nLine 1\n");
        await File.WriteAllTextAsync(
            Path.Combine(fx.AgentsFlowPath, "CHANGELOG.md"),
            "# Changelog\n\n## [3.5.5] - 2026-11-20 (PR #22)\n");

        var repoAgyDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "agents");
        var localAgyDir = Path.Combine(fx.GeminiConfigPath, "agents");
        Directory.CreateDirectory(repoAgyDir);
        Directory.CreateDirectory(localAgyDir);
        await File.WriteAllTextAsync(Path.Combine(repoAgyDir, "orchestrator.md"), "Line A\n");
        await File.WriteAllTextAsync(Path.Combine(localAgyDir, "orchestrator.md"), "Line A\nLine B\n");

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && args.Contains("pr"))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            if (fileName == "gh" && (args.Contains("project") || args.Contains("graphql")))
            {
                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty);
            }

            return new CommandResult(1, string.Empty, "unexpected");
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();

        var healthRes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        var health = await healthRes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(health);
        Assert.True(health.ReadOnly);
        Assert.Equal("http://127.0.0.1:5179", health.BindAddress);

        var snapshotRes = await client.GetAsync("/api/snapshot");
        Assert.Equal(HttpStatusCode.OK, snapshotRes.StatusCode);
        var snapshot = await snapshotRes.Content.ReadFromJsonAsync<DashboardSnapshot>();
        Assert.NotNull(snapshot);
        Assert.True(snapshot.ReadOnly);
        Assert.Equal("3.5.5", snapshot.ChangelogVersion);
        Assert.Equal(4, snapshot.Monitors.Monitors.Count);
        Assert.Equal(
            ["codex-monitor", "claude-monitor", "antigravity-monitor", "antigravity-opus-head"],
            snapshot.Monitors.Monitors.Select(m => m.Id));
        Assert.Equal(
            ["GPT-6.2 Sol", "Claude Opus 5.5", "Gemini 4 Neon", "Claude Opus 5.5 (Fallback)"],
            snapshot.Monitors.Monitors.Select(m => m.DisplayName));
        Assert.NotNull(snapshot.Monitors.Summary);
        Assert.Equal(4, snapshot.Monitors.Summary.StandingMonitorsTotal);
        Assert.Single(snapshot.Hygiene.Worktrees);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/monitors")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/governance")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pipeline")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/hygiene")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/bus")).StatusCode);

        var diffRes = await client.GetAsync("/api/governance/diff?tool=Antigravity&kind=agent&fileName=orchestrator.md");
        Assert.Equal(HttpStatusCode.OK, diffRes.StatusCode);
        var diffPayload = await diffRes.Content.ReadFromJsonAsync<RuleDiffResponse>();
        Assert.NotNull(diffPayload);
        Assert.Equal(1, diffPayload.AddedLines);

        var badDiffRes = await client.GetAsync("/api/governance/diff?tool=Antigravity&kind=agent&fileName=../secret.md");
        Assert.Equal(HttpStatusCode.BadRequest, badDiffRes.StatusCode);

        var docsRes = await client.GetAsync("/api/docs?scope=agentsflow");
        Assert.Equal(HttpStatusCode.OK, docsRes.StatusCode);
        var catalog = await docsRes.Content.ReadFromJsonAsync<ConfigDocsCatalogResponse>();
        Assert.NotNull(catalog);
        Assert.Equal("agentsflow", catalog.Scope);
        Assert.Equal("AGENTSflow", catalog.Repository);
        Assert.Contains(catalog.Files, f => f.RelativePath == "manifest.md");

        var legacyDocsRes = await client.GetAsync("/api/docs?scope=agentsflow");
        Assert.Equal(HttpStatusCode.OK, legacyDocsRes.StatusCode);
        var legacyCatalog = await legacyDocsRes.Content.ReadFromJsonAsync<ConfigDocsCatalogResponse>();
        Assert.NotNull(legacyCatalog);
        Assert.Equal("agentsflow", legacyCatalog.Scope);
        Assert.Equal("AGENTSflow", legacyCatalog.Repository);

        var docContentRes = await client.GetAsync("/api/docs/content?scope=agentsflow&path=manifest.md");
        Assert.Equal(HttpStatusCode.OK, docContentRes.StatusCode);
        var docContent = await docContentRes.Content.ReadFromJsonAsync<ConfigDocContentResponse>();
        Assert.NotNull(docContent);
        Assert.Contains("# AGENTSflow", docContent.Content);

        var badDocRes = await client.GetAsync("/api/docs/content?scope=agentsflow&path=../secret.md");
        Assert.Equal(HttpStatusCode.BadRequest, badDocRes.StatusCode);

        // Strictly read-only: POST must be rejected
        using var postRes = await client.PostAsJsonAsync("/api/snapshot", new { });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postRes.StatusCode);
    }

    [Fact]
    public async Task WebApplicationFactory_AppliesSwarmConfigWorkspaceAndPreservesExplicitOverrides()
    {
        using var fx = new TempDashboardFixture();
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && args.Contains("pr"))
            {
                return new CommandResult(1, string.Empty, "Pull requests are disabled for this repository.");
            }

            if (fileName == "gh" && args.Contains("graphql"))
            {
                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "gh" && args.Contains("issue"))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            return new CommandResult(1, string.Empty, "unexpected");
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:SwarmConfigPath"] = presetPath,
                        ["Dashboard:WorkspaceId"] = "agentsflow",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var pipelineRes = await client.GetAsync("/api/pipeline");
        Assert.Equal(HttpStatusCode.OK, pipelineRes.StatusCode);
        var pipeline = await pipelineRes.Content.ReadFromJsonAsync<PipelineResponse>();
        Assert.NotNull(pipeline);
        Assert.Equal("ahuelsmann/AGENTSflow", pipeline.Repository);
        Assert.Equal("ok", pipeline.Source.Status);
        Assert.Empty(pipeline.PullRequests);
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsImmediatelyFromCacheWhenTtlExpiredAndConcurrentGhCommandBlocks()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var blockGhCommands = false;
        var ghEnteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGhTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                if (Volatile.Read(ref blockGhCommands))
                {
                    ghEnteredTcs.TrySetResult();
                    await releaseGhTcs.Task.WaitAsync(ct);
                }

                if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                {
                    return new CommandResult(0, "[]", string.Empty);
                }

                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();

        // 1. Warm the snapshot cache
        var warmRes = await client.GetAsync("/api/snapshot");
        Assert.Equal(HttpStatusCode.OK, warmRes.StatusCode);

        // 2. Expire TTLs and block subsequent gh CLI invocations
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromSeconds(5);
        snapshotService.ExpireCachesForTesting();
        Volatile.Write(ref blockGhCommands, true);

        // Start a concurrent /api/pipeline request so _pipelineLock is held by a slow gh subprocess
        var blockedPipelineTask = client.GetAsync("/api/pipeline");
        await ghEnteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // 3. /api/health must return cached sources well before ColdHealthWaitBudget without waiting on _pipelineLock
            var sw = Stopwatch.StartNew();
            var healthRes = await client.GetAsync("/api/health");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            Assert.False(releaseGhTcs.Task.IsCompleted);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected /api/health < 2000ms while gh blocked, actual {sw.ElapsedMilliseconds}ms.");
            var health = await healthRes.Content.ReadFromJsonAsync<HealthResponse>();
            Assert.NotNull(health);
            Assert.NotEqual("starting", health.Status);
            Assert.Contains("pipeline", health.Sources.Keys);
            Assert.Contains("monitors", health.Sources.Keys);
        }
        finally
        {
            releaseGhTcs.TrySetResult();
            await blockedPipelineTask;
        }
    }

    [Fact]
    public async Task HealthEndpoint_NonCooperativeColdProvider_ReturnsStartingWithinColdWaitBudget()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var ghEnteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseColdGhTcs = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (fileName, _, _) =>
        {
            if (fileName == "gh")
            {
                ghEnteredTcs.TrySetResult();
                // Deliberately ignore CancellationToken to simulate a non-cooperative / hung cold provider
                return await releaseColdGhTcs.Task;
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromMilliseconds(120);

        try
        {
            var sw = Stopwatch.StartNew();
            var healthRes = await client.GetAsync("/api/health");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected cold /api/health < 2000ms, actual {sw.ElapsedMilliseconds}ms.");
            Assert.False(releaseColdGhTcs.Task.IsCompleted);
            await ghEnteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var health = await healthRes.Content.ReadFromJsonAsync<HealthResponse>();
            Assert.NotNull(health);
            Assert.Equal("starting", health.Status);
            Assert.Empty(health.Sources);
            Assert.Equal("http://127.0.0.1:5179", health.BindAddress);
        }
        finally
        {
            releaseColdGhTcs.TrySetResult(new CommandResult(0, "[]", string.Empty));
            await snapshotService.WaitForInflightHealthRefreshForTestingAsync();
        }
    }

    [Fact]
    public async Task HealthEndpoint_ExpiredWarmCacheWithNoLockHolder_ReturnsCachedImmediatelyAndRefreshesOffThread()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var blockGhCommands = false;
        var backgroundRefreshEnteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBackgroundGhTcs = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                if (Volatile.Read(ref blockGhCommands))
                {
                    backgroundRefreshEnteredTcs.TrySetResult();
                    // Non-cooperative wait while _pipelineLock & _localLock were completely free before /api/health arrived
                    return await releaseBackgroundGhTcs.Task;
                }

                if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                {
                    return new CommandResult(0, "[]", string.Empty);
                }

                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();

        var warmSnapshot = await (await client.GetAsync("/api/snapshot")).Content.ReadFromJsonAsync<DashboardSnapshot>();
        Assert.NotNull(warmSnapshot);

        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromSeconds(5);
        snapshotService.ExpireCachesForTesting();
        Volatile.Write(ref blockGhCommands, true);

        try
        {
            // Neither _pipelineLock nor _localLock is held when /api/health arrives
            var sw = Stopwatch.StartNew();
            var healthRes = await client.GetAsync("/api/health");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            Assert.False(releaseBackgroundGhTcs.Task.IsCompleted);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Expected warm expired /api/health < 2000ms, actual {sw.ElapsedMilliseconds}ms.");

            var health = await healthRes.Content.ReadFromJsonAsync<HealthResponse>();
            Assert.NotNull(health);
            Assert.Equal(warmSnapshot.OverallStatus, health.Status);
            Assert.Equal(warmSnapshot.GeneratedAtUtc, health.GeneratedAtUtc);
            Assert.Contains("pipeline", health.Sources.Keys);

            // Confirm coalesced Task.Run background refresh was kicked off asynchronously
            await backgroundRefreshEnteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseBackgroundGhTcs.TrySetResult(new CommandResult(0, "[]", string.Empty));
            await snapshotService.WaitForInflightHealthRefreshForTestingAsync();
        }
    }

    [Fact]
    public async Task HealthEndpoint_WorkspaceSwitchFromWarmAToColdB_DoesNotLeakWorkspaceASources()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        DashboardOptions CreateOptions(string repo, string bindUrl) => new()
        {
            BindUrl = bindUrl,
            GitHubRepository = repo,
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath
        };

        var mutableOptions = new MutableOptionsMonitor<DashboardOptions>(
            CreateOptions("ahuelsmann/MOBAflow", "http://127.0.0.1:5179"));

        var blockWorkspaceB = false;
        var moneyFlowEnteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMONEYflowTcs = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (fileName, args, _) =>
        {
            if (fileName == "gh")
            {
                if (Volatile.Read(ref blockWorkspaceB) &&
                    args.Any(a => a.Contains("ahuelsmann/MONEYflow", StringComparison.OrdinalIgnoreCase)))
                {
                    moneyFlowEnteredTcs.TrySetResult();
                    return await releaseMONEYflowTcs.Task;
                }

                if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                {
                    return new CommandResult(0, "[]", string.Empty);
                }

                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IOptionsMonitor<DashboardOptions>>();
                    services.AddSingleton<IOptionsMonitor<DashboardOptions>>(mutableOptions);
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();

        // 1. Warm Workspace A ("ahuelsmann/MOBAflow") deterministically, then verify /api/health
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/snapshot")).StatusCode);
        var warmARes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, warmARes.StatusCode);
        var warmA = await warmARes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(warmA);
        Assert.NotEqual("starting", warmA.Status);
        Assert.Contains("pipeline", warmA.Sources.Keys);

        // 2. Switch to cold Workspace B ("ahuelsmann/MONEYflow") whose gh call blocks
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromMilliseconds(120);
        Volatile.Write(ref blockWorkspaceB, true);
        mutableOptions.Update(CreateOptions("ahuelsmann/MONEYflow", "http://127.0.0.1:5180"));

        try
        {
            var coldBRes = await client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, coldBRes.StatusCode);
            var coldB = await coldBRes.Content.ReadFromJsonAsync<HealthResponse>();
            Assert.NotNull(coldB);
            Assert.Equal("starting", coldB.Status);
            Assert.Empty(coldB.Sources);
            Assert.Equal("http://127.0.0.1:5180", coldB.BindAddress);

            await moneyFlowEnteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseMONEYflowTcs.TrySetResult(new CommandResult(0, "[]", string.Empty));
            await snapshotService.WaitForInflightHealthRefreshForTestingAsync();
        }

        // 3. Once Workspace B unblocks, /api/health returns Workspace B's coherent health
        var warmBRes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, warmBRes.StatusCode);
        var warmB = await warmBRes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(warmB);
        Assert.NotEqual("starting", warmB.Status);
        Assert.Equal("http://127.0.0.1:5180", warmB.BindAddress);
        Assert.Contains("pipeline", warmB.Sources.Keys);
    }

    [Fact]
    public async Task HealthEndpoint_CooperativelyStalledBackgroundRefresh_TimesOutReleasesSlotAndRecovers()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var stallCooperatively = true;
        var stallEnteredTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stallCanceledTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (fileName, args, ct) =>
        {
            if (fileName == "gh")
            {
                if (Volatile.Read(ref stallCooperatively))
                {
                    stallEnteredTcs.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        stallCanceledTcs.TrySetResult();
                        throw;
                    }
                }

                if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                {
                    return new CommandResult(0, "[]", string.Empty);
                }

                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromMilliseconds(80);
        snapshotService.BackgroundHealthRefreshTimeout = TimeSpan.FromMilliseconds(200);

        // 1. First /api/health starts background refresh that stalls cooperatively on ct
        var startingRes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, startingRes.StatusCode);
        var startingHealth = await startingRes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(startingHealth);
        Assert.Equal("starting", startingHealth.Status);

        // 2. Service-owned BackgroundHealthRefreshTimeout cancels the stalled refresh and clears the slot
        await stallEnteredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stallCanceledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await snapshotService.WaitForInflightHealthRefreshForTestingAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // 3. Once provider recovers, next /api/health starts a fresh refresh and returns healthy
        Volatile.Write(ref stallCooperatively, false);
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromMilliseconds(1500);
        snapshotService.BackgroundHealthRefreshTimeout = TimeSpan.FromSeconds(10);

        var recoveredRes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, recoveredRes.StatusCode);
        var recoveredHealth = await recoveredRes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(recoveredHealth);
        Assert.NotEqual("starting", recoveredHealth.Status);
        Assert.Contains("pipeline", recoveredHealth.Sources.Keys);
        Assert.Contains("monitors", recoveredHealth.Sources.Keys);
    }

    [Fact]
    public async Task HealthEndpoint_ConcurrentSnapshotAndSwarmBusRefresh_SerializesHealthPublicationUnderLocalLock()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var busNotice = "swarmbus-initial-v1";
        var busProvider = new ControllableSwarmBusProvider(() =>
        {
            var currentNotice = Volatile.Read(ref busNotice);
            var now = DateTimeOffset.UtcNow;
            return new SwarmBusResponse(
                GeneratedAtUtc: now,
                UnreadCount: 0,
                ActiveLockCount: 0,
                RecentMessages: [],
                ActiveLocks: [],
                Source: new SourceHealth("ok", now, currentNotice));
        });

        var runner = new AsyncDelegateCommandRunner((fileName, args, _) =>
        {
            if (fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run")))
            {
                return Task.FromResult(new CommandResult(0, "[]", string.Empty));
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return Task.FromResult(new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty));
            }

            return Task.FromResult(new CommandResult(1, string.Empty, "missing scope"));
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:LocalCacheTtlSeconds"] = "60",
                        ["Dashboard:GitHubCacheTtlSeconds"] = "60",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                    services.RemoveAll<SwarmBusProvider>();
                    services.AddSingleton<SwarmBusProvider>(busProvider);
                });
            });

        using var client = factory.CreateClient();
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();

        // 1. Warm initial snapshot with "swarmbus-initial-v1"
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/snapshot")).StatusCode);
        var initialHealth = await (await client.GetAsync("/api/health")).Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(initialHealth);
        Assert.Equal("swarmbus-initial-v1", initialHealth.Sources["swarmBus"].Notice);

        // 2. Race concurrent GetSnapshotAsync(forceRefresh: false) calls against RefreshSwarmBusAsync("swarmbus-fresh-v2")
        // Use async TaskCompletionSource so zero ThreadPool worker threads block synchronously.
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref busNotice, "swarmbus-fresh-v2");

        var snapshotRacers = Enumerable.Range(0, 12)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task;
                await snapshotService.GetSnapshotAsync(forceRefresh: false, CancellationToken.None);
            }))
            .ToArray();

        var busRefreshTask = Task.Run(async () =>
        {
            await startGate.Task;
            return await snapshotService.RefreshSwarmBusAsync(CancellationToken.None);
        });

        startGate.TrySetResult();
        var refreshedBus = await busRefreshTask;
        Assert.Equal("swarmbus-fresh-v2", refreshedBus.Source.Notice);
        await Task.WhenAll(snapshotRacers);

        // 3. Because _cachedHealthEntry publication is serialized under _localLock, no racing snapshot can overwrite v2 back to v1
        var finalHealth = await (await client.GetAsync("/api/health")).Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(finalHealth);
        Assert.Equal("swarmbus-fresh-v2", finalHealth.Sources["swarmBus"].Notice);
    }

    [Fact]
    public async Task HealthLiveEndpoint_ReturnsLiveWithZeroIoEvenWhenPathsAndCommandsAreBlocked()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var initialOptions = new DashboardOptions
        {
            BindUrl = "http://127.0.0.1:5179",
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath
        };
        var stallablePaths = new StallableResolvedPathsProvider(initialOptions);
        var commandCount = 0;
        var neverCompletingTcs = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new AsyncDelegateCommandRunner(async (_, _, ct) =>
        {
            Interlocked.Increment(ref commandCount);
            return await neverCompletingTcs.Task.WaitAsync(ct);
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    // Isolate /api/health/live zero-I/O assertion from background hosted-service ticks on slower CI runners.
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<IResolvedPathsProvider>();
                    services.AddSingleton<IResolvedPathsProvider>(stallablePaths);
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        // Warm up the request pipeline so the limit below measures the endpoint, not first-request startup.
        using (var warmUp = await client.GetAsync("/api/health/live"))
        {
            Assert.Equal(HttpStatusCode.OK, warmUp.StatusCode);
        }

        stallablePaths.ArmStall();

        try
        {
            var sw = Stopwatch.StartNew();
            var liveRes = await client.GetAsync("/api/health/live");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, liveRes.StatusCode);
            Assert.True(sw.ElapsedMilliseconds < 250, $"Expected /api/health/live < 250ms, actual {sw.ElapsedMilliseconds}ms.");
            Assert.Equal(0, stallablePaths.CallsWhileArmed);
            Assert.Equal(0, Volatile.Read(ref commandCount));

            var payload = await liveRes.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal("live", payload.GetProperty("status").GetString());
            Assert.True(payload.GetProperty("readOnly").GetBoolean());
            Assert.Equal("http://127.0.0.1:5179", payload.GetProperty("bindAddress").GetString());

            using var badHostReq = new HttpRequestMessage(HttpMethod.Get, "/api/health/live");
            badHostReq.Headers.Host = "evil.example:5179";
            using var badHostRes = await client.SendAsync(badHostReq);
            Assert.Equal(HttpStatusCode.Forbidden, badHostRes.StatusCode);

            using var postRes = await client.PostAsJsonAsync("/api/health/live", new { });
            Assert.Equal(HttpStatusCode.MethodNotAllowed, postRes.StatusCode);
        }
        finally
        {
            stallablePaths.ReleaseStall();
            neverCompletingTcs.TrySetResult(new CommandResult(0, "[]", string.Empty));
        }
    }

    [Fact]
    public async Task HealthEndpoint_StalledColdPathResolution_ReturnsStartingWithinColdWaitBudgetAndRecovers()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var initialOptions = new DashboardOptions
        {
            BindUrl = "http://127.0.0.1:5179",
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath
        };
        var stallablePaths = new StallableResolvedPathsProvider(initialOptions);

        var runner = new AsyncDelegateCommandRunner((fileName, args, _) =>
        {
            if (fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run")))
            {
                return Task.FromResult(new CommandResult(0, "[]", string.Empty));
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return Task.FromResult(new CommandResult(
                    0,
                    $"worktree {fx.MobaFlowPath.Replace('\\', '/')}\nHEAD abcdef123456\nbranch refs/heads/main\n",
                    string.Empty));
            }

            return Task.FromResult(new CommandResult(1, string.Empty, "missing scope"));
        });

        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath
                    });
                });
                builder.ConfigureServices(services =>
                {
                    // Isolate /api/health/live zero-I/O assertion from background hosted-service ticks on slower CI runners.
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                    services.RemoveAll<IResolvedPathsProvider>();
                    services.AddSingleton<IResolvedPathsProvider>(stallablePaths);
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });

        using var client = factory.CreateClient();
        var snapshotService = factory.Services.GetRequiredService<DashboardSnapshotService>();
        snapshotService.ColdHealthWaitBudget = TimeSpan.FromMilliseconds(120);
        // Warm up the request pipeline so the limit below measures the endpoint, not first-request startup.
        using (var warmUp = await client.GetAsync("/api/health/live"))
        {
            Assert.Equal(HttpStatusCode.OK, warmUp.StatusCode);
        }

        stallablePaths.ArmStall();

        try
        {
            var sw = Stopwatch.StartNew();
            var coldRes = await client.GetAsync("/api/health");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, coldRes.StatusCode);
            Assert.True(sw.ElapsedMilliseconds < 800, $"Expected stalled cold-path /api/health < 800ms, actual {sw.ElapsedMilliseconds}ms.");
            await stallablePaths.EnteredStall.WaitAsync(TimeSpan.FromSeconds(5));

            var coldHealth = await coldRes.Content.ReadFromJsonAsync<HealthResponse>();
            Assert.NotNull(coldHealth);
            Assert.Equal("starting", coldHealth.Status);
            Assert.True(coldHealth.ReadOnly);
            Assert.Equal("http://127.0.0.1:5179", coldHealth.BindAddress);
            Assert.Empty(coldHealth.Sources);
        }
        finally
        {
            stallablePaths.ReleaseStall();
            await snapshotService.WaitForInflightHealthRefreshForTestingAsync();
        }

        var warmRes = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, warmRes.StatusCode);
        var warmHealth = await warmRes.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(warmHealth);
        Assert.NotEqual("starting", warmHealth.Status);
        Assert.Contains("pipeline", warmHealth.Sources.Keys);
        Assert.Contains("monitors", warmHealth.Sources.Keys);
    }

    [Fact]
    public async Task CachedResolvedPathsProvider_CachesWithinTtlAndInvalidatesOnConfigOptionsOrExplicitInvalidate()
    {
        using var fx = new TempDashboardFixture();
        var projectAPath = Path.Combine(fx.RootPath, "MyProject");
        var projectBPath = Path.Combine(fx.RootPath, "AnalyticsHub");
        Directory.CreateDirectory(projectAPath);
        Directory.CreateDirectory(projectBPath);

        var starterTemplate = await File.ReadAllTextAsync(Path.Combine(FindWorktreeRoot(), "presets", "starter.swarm.json"));
        var repoRootForJson = fx.RootPath.Replace('\\', '/');
        var singleWsJson = starterTemplate
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("${SWARM_REPOS_ROOT}", repoRootForJson, StringComparison.Ordinal);

        var configDir = Path.Combine(fx.RootPath, "cfg");
        Directory.CreateDirectory(configDir);
        var configPath = Path.Combine(configDir, "dynamic.swarm.json");
        await File.WriteAllTextAsync(configPath, singleWsJson);

        DashboardOptions CreateOpts(string repo) => new()
        {
            BindUrl = "http://127.0.0.1:5179",
            GitHubRepository = repo,
            SwarmConfigPath = configPath,
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            ClaudeHomePath = fx.ClaudeHomePath,
            CodexHomePath = fx.CodexHomePath,
            AntigravityHomePath = fx.AntigravityHomePath,
            GeminiConfigPath = fx.GeminiConfigPath
        };

        var monitor = new MutableOptionsMonitor<DashboardOptions>(CreateOpts("owner/my-repo"));
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));
        using var provider = new CachedResolvedPathsProvider(monitor, clock, TimeSpan.FromSeconds(5));

        var first = provider.GetResolvedPaths();
        clock.Advance(TimeSpan.FromSeconds(4));
        var second = provider.GetResolvedPaths();
        Assert.Same(first, second);
        Assert.Equal(["my-project"], first.Workspaces!.Select(w => w.WorkspaceId));

        // 1. Advancing past 5s TTL recomputes a fresh instance
        clock.Advance(TimeSpan.FromSeconds(2));
        var afterTtl = provider.GetResolvedPaths();
        Assert.NotSame(first, afterTtl);

        // 2. Modifying active swarm config file on disk within TTL invalidates cache immediately
        var twoWsJson = singleWsJson.Replace(
            "      \"lowRiskDocPrefixes\": [\n        \"docs/\",\n        \"CHANGELOG.md\"\n      ]\n    }\n  ],",
            $"      \"lowRiskDocPrefixes\": [\n        \"docs/\",\n        \"CHANGELOG.md\"\n      ]\n    }},\n    {{\n      \"id\": \"analytics-hub\",\n      \"displayName\": \"AnalyticsHub\",\n      \"repoPath\": \"{repoRootForJson}/AnalyticsHub\",\n      \"githubRepository\": \"owner/analytics-hub\",\n      \"githubProjectOwner\": \"owner\",\n      \"githubProjectNumber\": 2,\n      \"codeWipLimit\": 2,\n      \"lowRiskDocPrefixes\": [\n        \"docs/\"\n      ]\n    }}\n  ],",
            StringComparison.Ordinal);
        await File.WriteAllTextAsync(configPath, twoWsJson);
        File.SetLastWriteTimeUtc(configPath, File.GetLastWriteTimeUtc(configPath).AddSeconds(2));

        var afterConfigEdit = provider.GetResolvedPaths();
        Assert.NotSame(afterTtl, afterConfigEdit);
        Assert.Equal(["my-project", "analytics-hub"], afterConfigEdit.Workspaces!.Select(w => w.WorkspaceId));

        // 3. Updating DashboardOptions within TTL invalidates cache immediately
        monitor.Update(CreateOpts("owner/analytics-hub"));
        var afterOptionsChange = provider.GetResolvedPaths();
        Assert.NotSame(afterConfigEdit, afterOptionsChange);

        // 4. Explicit Invalidate() within TTL forces recomputation
        provider.Invalidate();
        var afterExplicitInvalidate = provider.GetResolvedPaths();
        Assert.NotSame(afterOptionsChange, afterExplicitInvalidate);
    }

    private sealed class ManualTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private long _utcTicks = initialUtcNow.UtcTicks;

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void Advance(TimeSpan delta) =>
            Interlocked.Add(ref _utcTicks, delta.Ticks);
    }

    private sealed class StallableResolvedPathsProvider(DashboardOptions options) : IResolvedPathsProvider
    {
        private readonly ResolvedDashboardPaths _baseline = options.ResolvePaths();
        private TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _armed;
        private int _callsWhileArmed;

        public Task EnteredStall => Volatile.Read(ref _entered).Task;

        public int CallsWhileArmed => Volatile.Read(ref _callsWhileArmed);

        public void ArmStall()
        {
            Volatile.Write(ref _callsWhileArmed, 0);
            Volatile.Write(ref _entered, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            Volatile.Write(ref _release, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            Volatile.Write(ref _armed, true);
        }

        public void ReleaseStall()
        {
            Volatile.Write(ref _armed, false);
            Volatile.Read(ref _release).TrySetResult();
        }

        public ResolvedDashboardPaths GetResolvedPaths()
        {
            if (Volatile.Read(ref _armed))
            {
                Interlocked.Increment(ref _callsWhileArmed);
                Volatile.Read(ref _entered).TrySetResult();
                Volatile.Read(ref _release).Task.GetAwaiter().GetResult();
            }

            return _baseline;
        }

        public void Invalidate()
        {
        }
    }

    private sealed class ControllableSwarmBusProvider(Func<SwarmBusResponse> factory) : SwarmBusProvider
    {
        public override Task<SwarmBusResponse> GetSwarmBusAsync(
            ResolvedDashboardPaths paths,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(factory());
        }
    }

    private sealed class MutableOptionsMonitor<T>(T initial) : IOptionsMonitor<T>
        where T : class
    {
        private T _current = initial;

        public T CurrentValue => Volatile.Read(ref _current);

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;

        public void Update(T next) => Volatile.Write(ref _current, next);
    }

    private sealed class AsyncDelegateCommandRunner(
        Func<string, IReadOnlyList<string>, CancellationToken, Task<CommandResult>> handler) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            handler(fileName, arguments, cancellationToken);
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "presets", "mobaflow.swarm.json")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate worktree root containing presets/mobaflow.swarm.json.");
    }
}
