using AiSwarmX.SwarmBus.Core.Contracts;
using Xunit;

namespace AiSwarmX.SwarmBus.Tests;

public sealed class StartupSummaryTests
{
    [Fact]
    public void EmptyStoreReportsZeroCountsWithoutThrowing()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var summary = store.GetStartupSummary();

        Assert.Equal(store.DatabasePath, summary.DbPath);
        Assert.Equal(0, summary.Projects);
        Assert.Equal(0, summary.ActiveSubTasks);
        Assert.Equal(0, summary.ActiveLocks);
        Assert.Equal(0, summary.UnreadMessages);
    }

    [Fact]
    public void SummaryCountsProjectsActiveSubTasksAndUnreadMessages()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        store.ClaimProjectTurn(new ProjectTurnClaimRequest(WorkspaceId: "aiswarmx", Agent: "claude-opus"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx", "Open task"));
        var done = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx", "Finished task"));
        store.UpdateSubTaskStatus(done.SubTask!.Id, "done", "aiswarmx");

        var summary = store.GetStartupSummary();

        Assert.Equal(1, summary.Projects);
        Assert.Equal(1, summary.ActiveSubTasks);
    }
}
