using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class RoutineSchedulerEngineAndHostedServiceTests
{
    [Fact]
    public async Task Engine_RecordsMetaOnlyWhenNotDryRun()
    {
        using var fx = new TempSchedulerFixture();
        var repoDir = fx.CreateWorkspaceDir(
            "repo-one",
            changelogContent: "## [4.7.0] - 2026-12-08\n",
            propsContent: "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");

        var store = new SwarmBusStore(fx.DbPath);
        store.EnsureInitialized();

        var fs = PhysicalWorkspaceFileSystem.Shared;
        var gitRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repoDir}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var engine = new RoutineSchedulerEngine(
            new DailyAuditRunner(gitRunner, fs),
            new SwarmBusMaintenanceRunner());

        var dryOptions = new RoutineSchedulerOptions
        {
            DryRun = true,
            SwarmBusDbPath = fx.DbPath,
            WorkspacePaths = [repoDir],
        };
        await engine.RunCycleAsync(dryOptions);
        var queueBefore = await store.QueueListAsync();
        Assert.DoesNotContain(RoutineSchedulerEngine.MetaKeyLastDailyAudit, queueBefore.Meta.Keys);
        Assert.DoesNotContain(RoutineSchedulerEngine.MetaKeyLastMaintenance, queueBefore.Meta.Keys);

        var liveOptions = new RoutineSchedulerOptions
        {
            DryRun = false,
            SwarmBusDbPath = fx.DbPath,
            WorkspacePaths = [repoDir],
        };
        var cycle = await engine.RunCycleAsync(liveOptions);
        Assert.Empty(cycle.NonFatalErrors);
        Assert.NotNull(cycle.AuditReport);
        Assert.NotNull(cycle.MaintenanceReport);

        var queueAfter = await store.QueueListAsync();
        Assert.True(queueAfter.Meta.ContainsKey(RoutineSchedulerEngine.MetaKeyLastDailyAudit));
        Assert.True(queueAfter.Meta.ContainsKey(RoutineSchedulerEngine.MetaKeyLastMaintenance));
    }

    [Fact]
    public async Task HostedService_DisabledInTestingEnvironment_AndNonBlockingOnStartStop()
    {
        using var fx = new TempSchedulerFixture();
        var cmdRunner = new FakeCommandRunner((_, _) => new CommandResult(0, string.Empty, string.Empty));
        var resolvedPaths = new ResolvedDashboardPaths(
            fx.RootPath, fx.RootPath, "", "", "", "", "", fx.DbPath);

        var testingService = new RoutineSchedulerHostedService(
            new SimpleOptionsMonitor<RoutineSchedulerOptions>(new RoutineSchedulerOptions { Enabled = true, RunOnStartup = true }),
            new FakeResolvedPathsProvider(resolvedPaths),
            cmdRunner,
            new NullLogger<RoutineSchedulerHostedService>(),
            new FakeHostEnvironment("Testing"));

        Assert.True(testingService.IsDisabledByEnvironment);
        await testingService.StartAsync(CancellationToken.None);
        var tickResult = await testingService.ExecuteTickAsync(CancellationToken.None);
        await testingService.StopAsync(CancellationToken.None);

        Assert.Null(tickResult);
        Assert.Empty(cmdRunner.Calls);
    }

    [Fact]
    public async Task HostedService_RunNowAsync_ResolvesWorkspacesFromPathsProvider()
    {
        using var fx = new TempSchedulerFixture();
        var repoDir = fx.CreateWorkspaceDir(
            "agentsflow",
            changelogContent: "## [4.7.0] - 2026-12-08\n",
            propsContent: "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");

        var cmdRunner = new FakeCommandRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new CommandResult(0, $"worktree {repoDir}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var resolvedPaths = new ResolvedDashboardPaths(
            repoDir,
            repoDir,
            "",
            "",
            "",
            "",
            "",
            fx.DbPath,
            [new ResolvedWorkspaceInfo("agentsflow", "AGENTSflow", repoDir, "ahuelsmann/AGENTSflow")]);

        var service = new RoutineSchedulerHostedService(
            new SimpleOptionsMonitor<RoutineSchedulerOptions>(new RoutineSchedulerOptions
            {
                Enabled = true,
                DryRun = true,
                WorkspacePaths = [],
                SwarmBusDbPath = null,
            }),
            new FakeResolvedPathsProvider(resolvedPaths),
            cmdRunner,
            new NullLogger<RoutineSchedulerHostedService>(),
            new FakeHostEnvironment("Production"));

        var cycle = await service.RunNowAsync(runAudit: true, runMaintenance: true, CancellationToken.None);

        Assert.NotNull(cycle.AuditReport);
        Assert.NotNull(cycle.MaintenanceReport);
        Assert.Single(cycle.AuditReport.Workspaces);
        Assert.Equal("healthy", cycle.AuditReport.OverallStatus);
        Assert.True(cycle.MaintenanceReport.DryRun);
        Assert.NotEmpty(cmdRunner.Calls);
    }

    [Fact]
    public async Task HostedService_RunNowAsync_FallsBackToResolvedWorkspacesWithPositiveProjectNumberForKanbanSync()
    {
        using var fx = new TempSchedulerFixture();
        var repoDir = fx.CreateWorkspaceDir(
            "agentsflow",
            changelogContent: "## [4.13.0] - 2026-12-17\n",
            propsContent: "<Project><PropertyGroup><Version>4.13.0</Version></PropertyGroup></Project>");
        var agentsGitDir = Path.Combine(repoDir, ".git");
        Directory.CreateDirectory(agentsGitDir);
        await File.WriteAllTextAsync(Path.Combine(agentsGitDir, "config"), "[remote \"origin\"]\n\turl = https://github.com/ahuelsmann/AGENTSflow.git\n");

        var forkDir = fx.CreateWorkspaceDir("forked-moneyflow");
        var forkGitDir = Path.Combine(forkDir, ".git");
        Directory.CreateDirectory(forkGitDir);
        await File.WriteAllTextAsync(Path.Combine(forkGitDir, "config"), "[remote \"origin\"]\n\turl = https://github.com/stranger/unrelated-fork.git\n[remote \"upstream\"]\n\turl = https://github.com/ahuelsmann/MONEYflow.git\n");

        var cmdRunner = new FakeCommandRunner((_, _) => new CommandResult(1, string.Empty, "gh unavailable"));
        var resolvedPaths = new ResolvedDashboardPaths(
            repoDir,
            repoDir,
            "",
            "",
            "",
            "",
            "",
            fx.DbPath,
            [
                new ResolvedWorkspaceInfo("agentsflow", "AGENTSflow", repoDir, "ahuelsmann/AGENTSflow", "ahuelsmann", 5, 2),
                new ResolvedWorkspaceInfo("moneyflow", "MONEYflow", forkDir, "ahuelsmann/MONEYflow", "ahuelsmann", 4, 2),
                new ResolvedWorkspaceInfo("mobaflow", "MOBAflow", Path.Combine(fx.RootPath, "does-not-exist"), "ahuelsmann/MOBAflow", "ahuelsmann", 1, 3),
                new ResolvedWorkspaceInfo("nucleora", "Nucleora", repoDir, "ahuelsmann/Nucleora", "ahuelsmann", 0, 3),
            ]);

        var service = new RoutineSchedulerHostedService(
            new SimpleOptionsMonitor<RoutineSchedulerOptions>(new RoutineSchedulerOptions
            {
                Enabled = true,
                KanbanSyncEnabled = true,
                DryRun = true,
                WorkspacePaths = [],
                SwarmBusDbPath = fx.DbPath,
            }),
            new FakeResolvedPathsProvider(resolvedPaths),
            cmdRunner,
            new NullLogger<RoutineSchedulerHostedService>(),
            new FakeHostEnvironment("Production"));

        var cycle = await service.RunNowAsync(runAudit: false, runMaintenance: false, runKanbanSync: true, CancellationToken.None);

        Assert.NotNull(cycle.KanbanSyncReport);
        var wsReport = Assert.Single(cycle.KanbanSyncReport.Workspaces);
        Assert.Equal("agentsflow", wsReport.WorkspaceId);
        Assert.Equal(5, wsReport.GitHubProjectNumber);
    }
}
