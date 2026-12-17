using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class MultiProjectWorkspaceQueryTests
{
    private static readonly string[] RepoFolders = ["MOBAflow", "MONEYflow", "AGENTSflow", "Civitas", "Nucleora"];

    private sealed class Harness : IAsyncDisposable
    {
        public required TempDashboardFixture Fixture { get; init; }
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required ConcurrentBag<string> GhRepos { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            Fixture.Dispose();
        }
    }

    private static Harness CreateHarness()
    {
        var fx = new TempDashboardFixture();
        foreach (var folder in RepoFolders)
        {
            Directory.CreateDirectory(Path.Combine(fx.RootPath, folder));
        }

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var json = File.ReadAllText(presetPath)
            .Replace("${SWARM_REPOS_ROOT}", fx.RootPath.Replace('\\', '/'), StringComparison.Ordinal);
        var configDir = Path.Combine(fx.RootPath, "cfg");
        Directory.CreateDirectory(configDir);
        var configPath = Path.Combine(configDir, "multi.swarm.json");
        File.WriteAllText(configPath, json);

        var ghRepos = new ConcurrentBag<string>();
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh")
            {
                var repoIndex = args.ToList().IndexOf("--repo");
                var repo = repoIndex >= 0 ? args[repoIndex + 1] : string.Empty;
                if (repo.Length > 0)
                {
                    ghRepos.Add(repo);
                }

                var number = repo switch
                {
                    "ahuelsmann/MOBAflow" => 11,
                    "ahuelsmann/MONEYflow" => 22,
                    "ahuelsmann/AGENTSflow" => 33,
                    "ahuelsmann/Civitas" => 44,
                    "ahuelsmann/Nucleora" => 55,
                    _ => 99
                };

                if (args.Contains("pr") && args.Contains("open"))
                {
                    var branch = repo.Split('/')[1].ToLowerInvariant();
                    return new CommandResult(0,
                        $$"""[{"number":{{number}},"title":"PR {{repo}}","url":"https://github.com/{{repo}}/pull/{{number}}","headRefName":"feat/{{branch}}","isDraft":false,"mergeStateStatus":"CLEAN","updatedAt":"2026-11-29T01:00:00Z"}]""",
                        string.Empty);
                }

                if (args.Contains("pr") || args.Contains("issue") || args.Contains("run"))
                {
                    return new CommandResult(0, "[]", string.Empty);
                }

                return new CommandResult(1, string.Empty, "missing scope");
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                var dashC = args.ToList().IndexOf("-C");
                var repoPath = dashC >= 0 ? args[dashC + 1].Replace('\\', '/') : string.Empty;
                var name = Path.GetFileName(repoPath.TrimEnd('/')).ToLowerInvariant();
                return new CommandResult(0,
                    $"worktree {repoPath}\nHEAD aaaaaaaaaaaa\nbranch refs/heads/main\n\n" +
                    $"worktree {repoPath}/artifacts/worktrees/{name}-wt\nHEAD bbbbbbbbbbbb\nbranch refs/heads/feat/{name}\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dashboard:SwarmConfigPath"] = configPath,
                    ["Dashboard:AgentsFlowRepoPath"] = Path.Combine(fx.RootPath, "AGENTSflow"),
                    ["Dashboard:MobaFlowRepoPath"] = Path.Combine(fx.RootPath, "MOBAflow"),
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
            });
        });

        return new Harness { Fixture = fx, Factory = factory, GhRepos = ghRepos };
    }

    [Fact]
    public async Task Snapshot_WithoutWorkspace_KeepsLegacyDefaultsAndOmitsWorkspaceList()
    {
        await using var h = CreateHarness();
        using var client = h.Factory.CreateClient();

        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot");

        Assert.NotNull(snapshot);
        Assert.Equal("mobaflow", snapshot.SelectedWorkspaceId);
        Assert.Null(snapshot.AvailableWorkspaces);
        Assert.All(snapshot.Pipeline.PullRequests, pr => Assert.Null(pr.WorkspaceId));
    }

    [Fact]
    public async Task Snapshot_WorkspaceAll_MergesPipelineAndHygieneAcrossFiveProjects()
    {
        await using var h = CreateHarness();
        using var client = h.Factory.CreateClient();

        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=all");

        Assert.NotNull(snapshot);
        Assert.Equal("all", snapshot.SelectedWorkspaceId);
        Assert.NotNull(snapshot.AvailableWorkspaces);
        Assert.Equal(["mobaflow", "moneyflow", "agentsflow", "civitas", "nucleora"], snapshot.AvailableWorkspaces.Select(w => w.Id));

        var prs = snapshot.Pipeline.PullRequests;
        Assert.Equal(5, prs.Count);
        Assert.Equal(
            ["AGENTSflow", "Civitas", "MOBAflow", "MONEYflow", "Nucleora"],
            prs.Select(p => p.ProjectDisplayName!).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(5, prs.Select(p => $"{p.WorkspaceId}-{p.Number}").Distinct().Count());

        Assert.NotNull(snapshot.Pipeline.ProjectBoards);
        Assert.Equal(4, snapshot.Pipeline.ProjectBoards.Count);
        Assert.Contains(snapshot.Pipeline.ProjectBoards, b => b.DisplayName == "Civitas" && b.Url.EndsWith("/projects/6", StringComparison.Ordinal));
        Assert.Contains(snapshot.Pipeline.ProjectBoards, b => b.DisplayName == "AGENTSflow" && b.Url.EndsWith("/projects/5", StringComparison.Ordinal));
        Assert.Contains(snapshot.Pipeline.ProjectBoards, b => b.DisplayName == "MONEYflow" && b.Url.EndsWith("/projects/4", StringComparison.Ordinal));
        Assert.Contains(snapshot.Pipeline.ProjectBoards, b => b.DisplayName == "MOBAflow" && b.Url.EndsWith("/projects/1", StringComparison.Ordinal));

        var worktrees = snapshot.Hygiene.Worktrees;
        Assert.Equal(10, worktrees.Count); // main + one linked worktree per repo
        Assert.Equal(5, worktrees.Count(w => !w.IsMain));
        Assert.All(worktrees, w =>
        {
            Assert.False(string.IsNullOrEmpty(w.WorkspaceId));
            Assert.False(string.IsNullOrEmpty(w.ProjectDisplayName));
        });
        Assert.Equal(5, worktrees.Select(w => w.WorkspaceId).Distinct().Count());

        Assert.Contains("ahuelsmann/AGENTSflow", h.GhRepos);
        Assert.Contains("ahuelsmann/Civitas", h.GhRepos);
        Assert.DoesNotContain("ahuelsmann/MOBAdev", h.GhRepos);
        Assert.DoesNotContain("ahuelsmann/AISwarmX", h.GhRepos);
        Assert.DoesNotContain("ahuelsmann/SentiX", h.GhRepos);

        // B-10: Default workspace (ahuelsmann/MOBAflow) must not be fetched twice during ?workspace=all,
        // and subsequent single-workspace queries hit warm seeded caches with zero additional gh calls.
        var mobaGhCalls = h.GhRepos.Count(r => string.Equals(r, "ahuelsmann/MOBAflow", StringComparison.OrdinalIgnoreCase));
        var moneyGhCalls = h.GhRepos.Count(r => string.Equals(r, "ahuelsmann/MONEYflow", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(moneyGhCalls, mobaGhCalls);

        var totalGhCallsBeforeSwitch = h.GhRepos.Count;
        var moneySnap = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=moneyflow");
        Assert.NotNull(moneySnap);
        Assert.Equal("moneyflow", moneySnap.SelectedWorkspaceId);
        Assert.Equal(totalGhCallsBeforeSwitch, h.GhRepos.Count);

        // Concurrent forced MONEYflow refresh + All Projects snapshot must keep the forced refresh result.
        var forcedMoneyTask = client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?refresh=true&workspace=moneyflow");
        var concurrentAllTask = client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=all");
        await Task.WhenAll(forcedMoneyTask, concurrentAllTask);
        var forcedMoney = await forcedMoneyTask;
        var concurrentAll = await concurrentAllTask;
        Assert.NotNull(forcedMoney);
        Assert.NotNull(concurrentAll);
        var readBackMoney = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=moneyflow");
        Assert.NotNull(readBackMoney);
        Assert.True(readBackMoney.Pipeline.GeneratedAtUtc >= forcedMoney.Pipeline.GeneratedAtUtc);

        // Force-refreshing MONEYflow invalidates All Projects aggregate cache so All Projects reflects fresh data too.
        var freshMoney2 = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?refresh=true&workspace=moneyflow");
        Assert.NotNull(freshMoney2);
        var refreshedAll = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=all");
        Assert.NotNull(refreshedAll);
        Assert.True(refreshedAll.Pipeline.GeneratedAtUtc >= freshMoney2.Pipeline.GeneratedAtUtc);

        // B-05: Sessionless idle/standby/rate_limited monitors must not raise false inactive/warning session alarms.
        Assert.All(snapshot.Hygiene.Sessions, s => Assert.Equal("ok", s.Status));
    }

    [Theory]
    [InlineData("moneyflow", "MONEYflow", "ahuelsmann/MONEYflow", 22)]
    [InlineData("mobaflow", "MOBAflow", "ahuelsmann/MOBAflow", 11)]
    [InlineData("agentsflow", "AGENTSflow", "ahuelsmann/AGENTSflow", 33)]
    [InlineData("aiswarmx", "AGENTSflow", "ahuelsmann/AGENTSflow", 33)]
    [InlineData("mobadev", "AGENTSflow", "ahuelsmann/AGENTSflow", 33)]
    [InlineData("sentix", "MONEYflow", "ahuelsmann/MONEYflow", 22)]
    public async Task Pipeline_SingleWorkspace_ScopesAndTagsItems(
        string workspace,
        string displayName,
        string repository,
        int prNumber)
    {
        await using var h = CreateHarness();
        using var client = h.Factory.CreateClient();

        var pipeline = await client.GetFromJsonAsync<PipelineResponse>($"/api/pipeline?workspace={workspace}");

        Assert.NotNull(pipeline);
        Assert.Equal(repository, pipeline.Repository);
        var pr = Assert.Single(pipeline.PullRequests);
        Assert.Equal(prNumber, pr.Number);
        Assert.Equal(displayName, pr.ProjectDisplayName);
        Assert.NotNull(pipeline.ProjectBoards);
        Assert.Single(pipeline.ProjectBoards);
    }

    [Fact]
    public async Task Hygiene_WorkspaceMoneyflow_ReturnsOnlyMoneyflowWorktrees()
    {
        await using var h = CreateHarness();
        using var client = h.Factory.CreateClient();

        var hygiene = await client.GetFromJsonAsync<HygieneResponse>("/api/hygiene?workspace=moneyflow");

        Assert.NotNull(hygiene);
        Assert.Equal(2, hygiene.Worktrees.Count);
        Assert.All(hygiene.Worktrees, wt =>
        {
            Assert.Equal("moneyflow", wt.WorkspaceId);
            Assert.Equal("MONEYflow", wt.ProjectDisplayName);
        });
    }

    [Theory]
    [InlineData("/api/snapshot?workspace=unknown")]
    [InlineData("/api/pipeline?workspace=nope")]
    [InlineData("/api/hygiene?workspace=..%2Fetc")]
    public async Task UnknownWorkspace_Returns400(string url)
    {
        await using var h = CreateHarness();
        using var client = h.Factory.CreateClient();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StarterConfigAndCustomWorkspaces_SurfaceDynamicallyInSnapshotAndDocsEndpoints()
    {
        using var fx = new TempDashboardFixture();
        var myProjectPath = Path.Combine(fx.RootPath, "MyProject");
        var analyticsPath = Path.Combine(fx.RootPath, "AnalyticsHub");
        Directory.CreateDirectory(myProjectPath);
        Directory.CreateDirectory(analyticsPath);

        await File.WriteAllTextAsync(Path.Combine(myProjectPath, "AGENTS.md"), "# MyProject Agents\n");
        var adrDir = Path.Combine(myProjectPath, "docs", "adr");
        Directory.CreateDirectory(adrDir);
        await File.WriteAllTextAsync(Path.Combine(adrDir, "0001-starter.md"), "# Starter ADR\n");

        var starterPath = Path.Combine(FindWorktreeRoot(), "presets", "starter.swarm.json");
        var repoRootForJson = fx.RootPath.Replace('\\', '/');
        var starterJson = File.ReadAllText(starterPath)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("${SWARM_REPOS_ROOT}", repoRootForJson, StringComparison.Ordinal)
            .Replace(
                "      \"lowRiskDocPrefixes\": [\n        \"docs/\",\n        \"CHANGELOG.md\"\n      ]\n    }\n  ],",
                $"      \"lowRiskDocPrefixes\": [\n        \"docs/\",\n        \"CHANGELOG.md\"\n      ]\n    }},\n    {{\n      \"id\": \"analytics-hub\",\n      \"displayName\": \"AnalyticsHub\",\n      \"repoPath\": \"{repoRootForJson}/AnalyticsHub\",\n      \"githubRepository\": \"owner/analytics-hub\",\n      \"githubProjectOwner\": \"owner\",\n      \"githubProjectNumber\": 2,\n      \"codeWipLimit\": 2,\n      \"lowRiskDocPrefixes\": [\n        \"docs/\"\n      ]\n    }}\n  ],",
                StringComparison.Ordinal);

        var configDir = Path.Combine(fx.RootPath, "cfg");
        Directory.CreateDirectory(configDir);
        var configPath = Path.Combine(configDir, "custom.swarm.json");
        await File.WriteAllTextAsync(configPath, starterJson);

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && (args.Contains("pr") || args.Contains("issue") || args.Contains("run")))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                var dashC = args.ToList().IndexOf("-C");
                var repoPath = dashC >= 0 ? args[dashC + 1].Replace('\\', '/') : string.Empty;
                return new CommandResult(0, $"worktree {repoPath}\nHEAD aaaaaaaaaaaa\nbranch refs/heads/main\n", string.Empty);
            }

            return new CommandResult(1, string.Empty, "missing scope");
        });

        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dashboard:SwarmConfigPath"] = configPath,
                    ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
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
            });
        });

        using var client = factory.CreateClient();

        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot?workspace=all");
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.AvailableWorkspaces);
        Assert.Equal(["my-project", "analytics-hub"], snapshot.AvailableWorkspaces.Select(w => w.Id));

        var catalog = await client.GetFromJsonAsync<ConfigDocsCatalogResponse>("/api/docs?scope=my-project");
        Assert.NotNull(catalog);
        Assert.Equal("my-project", catalog.Scope);
        Assert.Equal("owner/my-repo", catalog.Repository);
        Assert.Contains(catalog.Files, f => f.RelativePath == "AGENTS.md" && f.Group == "Core");
        Assert.Contains(catalog.Files, f => f.RelativePath == "docs/adr/0001-starter.md" && f.Group == "ADRs");

        var content = await client.GetFromJsonAsync<ConfigDocContentResponse>("/api/docs/content?scope=my-project&path=AGENTS.md");
        Assert.NotNull(content);
        Assert.Contains("# MyProject Agents", content.Content, StringComparison.Ordinal);

        // Unconfigured 'mobaflow' must not be synthesized when starter.swarm.json defines custom workspaces only.
        var unconfiguredRes = await client.GetAsync("/api/docs?scope=mobaflow");
        Assert.Equal(HttpStatusCode.BadRequest, unconfiguredRes.StatusCode);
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

        throw new DirectoryNotFoundException("Could not locate repo root containing presets/mobaflow.swarm.json.");
    }
}
