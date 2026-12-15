using System.Net.Http.Json;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.KanbanSync;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class KanbanSyncSnapshotTests
{
    [Fact]
    public async Task SnapshotEndpoint_SurfacesLastKanbanSyncReadOnlyFromSwarmBusMeta()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "swarm-bus-v2.db");
        var store = new SwarmBusStore(dbPath);
        var syncTime = new DateTimeOffset(2026, 12, 15, 12, 30, 0, TimeSpan.Zero);
        var summary = new KanbanSyncLastSummary(
            LastSyncAtUtc: syncTime,
            Ok: true,
            DryRun: false,
            UpdatedCount: 2,
            AddedCount: 1,
            WarningCount: 1,
            Warnings:
            [
                new KanbanSyncWarning("agentsflow", "example/AGENTSflow", KanbanSyncConstants.WarningCodeWipLimitExceeded, "WIP > 3", 4, 3),
            ],
            Workspaces:
            [
                new KanbanWorkspaceSyncStatus("agentsflow", "AGENTSflow", "example/AGENTSflow", true, 2, 4),
            ]);
        await store.SyncMetaAsync(
            KanbanSyncConstants.MetaKeyLastKanbanSync,
            SchedulerReportFormatter.ToJson(summary, indented: false));

        var fakeRunner = new StubCommandRunner((file, args) =>
            file == "gh" && args.Contains("graphql")
                ? new CommandResult(1, string.Empty, "not configured")
                : new CommandResult(0, "[]", string.Empty));
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICommandRunner>();
                services.AddSingleton<ICommandRunner>(fakeRunner);
                services.PostConfigure<DashboardOptions>(opts =>
                {
                    opts.AgentsFlowRepoPath = fx.AgentsFlowPath;
                    opts.MobaFlowRepoPath = fx.MobaFlowPath;
                    opts.ClaudeHomePath = fx.ClaudeHomePath;
                    opts.CodexHomePath = fx.CodexHomePath;
                    opts.AntigravityHomePath = fx.AntigravityHomePath;
                    opts.GeminiConfigPath = fx.GeminiConfigPath;
                    opts.SwarmBusDbPath = dbPath;
                    opts.GitHubRepository = "example/AGENTSflow";
                });
            });
        });

        using var client = factory.CreateClient();
        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>("/api/snapshot");

        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot!.KanbanSync);
        Assert.Equal(syncTime, snapshot.KanbanSync!.LastSyncAtUtc);
        Assert.Equal(2, snapshot.KanbanSync.UpdatedCount);
        Assert.Equal(1, snapshot.KanbanSync.WarningCount);
        var warning = Assert.Single(snapshot.KanbanSync.Warnings);
        Assert.Equal(KanbanSyncConstants.WarningCodeWipLimitExceeded, warning.Code);
    }

    private sealed class StubCommandRunner(Func<string, IReadOnlyList<string>, CommandResult> handler) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(fileName, arguments));
    }
}
