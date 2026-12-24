using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class WorkflowRunMergeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 20, 0, 0, TimeSpan.Zero);
    private static readonly SourceHealth Healthy = new("ok", Now);

    [Fact]
    public void MergePipelines_KeepsTheOldestFailureOfAQuietProject()
    {
        var parts = Enumerable.Range(0, 5)
            .Select(p => Part($"project{p}", Healthy, Enumerable.Range(0, 5)
                .Select(r => Run(p * 10 + r, Now.AddDays(-p).AddMinutes(-r)))
                .ToArray()))
            .ToList();

        var merged = DashboardSnapshotService.MergePipelines(parts, "all", Now);

        Assert.Equal(25, merged.WorkflowRuns!.Count);
        Assert.Contains(merged.WorkflowRuns, run => run.DatabaseId == 44);
        Assert.Equal("ok", merged.WorkflowRunsSource?.Status);
    }

    [Fact]
    public void MergePipelines_ReportsAProjectWhoseRunsCouldNotBeLoaded()
    {
        var merged = DashboardSnapshotService.MergePipelines(
            [Part("loaded", Healthy, Run(1, Now)), Part("failed", null)], "all", Now);

        Assert.Equal("degraded", merged.WorkflowRunsSource?.Status);
        Assert.Single(merged.WorkflowRuns!);
    }

    [Fact]
    public void MergePipelines_ReportsUnavailableWhenNoProjectCouldBeLoaded()
    {
        var merged = DashboardSnapshotService.MergePipelines([Part("a", null), Part("b", null)], "all", Now);

        Assert.Equal("unavailable", merged.WorkflowRunsSource?.Status);
    }

    [Fact]
    public void MergePipelines_IgnoresProjectsWithoutAGitHubRepository()
    {
        var merged = DashboardSnapshotService.MergePipelines(
            [Part("loaded", Healthy), Part("local", null, repository: "")], "all", Now);

        Assert.Equal("ok", merged.WorkflowRunsSource?.Status);
    }

    private static (MultiWorkspaceProvider.ResolvedWorkspace Workspace, PipelineResponse Response) Part(
        string id,
        SourceHealth? runsSource,
        params WorkflowRunInfo[] runs) => Part(id, runsSource, $"example/{id}", runs);

    private static (MultiWorkspaceProvider.ResolvedWorkspace Workspace, PipelineResponse Response) Part(
        string id,
        SourceHealth? runsSource,
        string repository,
        params WorkflowRunInfo[] runs) => (
            new MultiWorkspaceProvider.ResolvedWorkspace(id, id, string.Empty, repository, IsDefault: false),
            new PipelineResponse(
                Now, repository, [], [], [], false, null, null, Healthy,
                WorkflowRuns: runs,
                WorkflowRunsSource: runsSource));

    private static WorkflowRunInfo Run(long id, DateTimeOffset createdAt) => new(
        id, "example/repo", "Quality", "title", "main", "completed", "failure",
        $"https://github.com/example/repo/actions/runs/{id}", createdAt, createdAt, WorkflowId: 1);
}
