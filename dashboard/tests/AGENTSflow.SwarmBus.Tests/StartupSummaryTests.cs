using AGENTSflow.SwarmBus.Core.Contracts;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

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

        store.ClaimProjectTurn(new ProjectTurnClaimRequest(WorkspaceId: "agentsflow", Agent: "claude-opus"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow", "Open task"));
        var done = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow", "Finished task"));
        store.UpdateSubTaskStatus(done.SubTask!.Id, "done", "agentsflow");

        var summary = store.GetStartupSummary();

        Assert.Equal(1, summary.Projects);
        Assert.Equal(1, summary.ActiveSubTasks);
    }
}
