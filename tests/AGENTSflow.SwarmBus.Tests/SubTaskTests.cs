using AGENTSflow.SwarmBus.Core.Contracts;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class SubTaskTests
{
    [Fact]
    public void AddAppliesDefaultsAndListsBySubTask()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var add = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow", "Design schema", IssueNumber: 7));

        Assert.True(add.Ok);
        Assert.Equal("add", add.Action);
        Assert.Equal("parallel", add.SubTask!.ExecutionMode);
        Assert.Equal("pending", add.SubTask.Status);
        Assert.Equal("claude", add.SubTask.AssignedFamily);
        Assert.Equal("M", add.SubTask.RiskClass);
        Assert.Equal(7, add.SubTask.IssueNumber);

        var list = store.ListSubTasks("agentsflow");
        Assert.Single(list.SubTasks);
        Assert.Empty(store.ListSubTasks("moneyflow").SubTasks);
    }

    [Theory]
    [InlineData("parallel", "openai", "H")]
    [InlineData("sequential", "claude", "M")]
    [InlineData("sequential", "gemini", "L")]
    public void AddAcceptsValidModeFamilyAndRisk(string mode, string family, string risk)
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var res = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest(
            "mobaflow", "Task", ExecutionMode: mode, AssignedFamily: family, RiskClass: risk,
            AssignedModel: "Some Model", Role: "Review", OwnerAgent: "codex"));

        Assert.Equal(mode, res.SubTask!.ExecutionMode);
        Assert.Equal(family, res.SubTask.AssignedFamily);
        Assert.Equal(risk, res.SubTask.RiskClass);
        Assert.Equal("Some Model", res.SubTask.AssignedModel);
        Assert.Equal("Review", res.SubTask.Role);
        Assert.Equal("codex", res.SubTask.OwnerAgent);
    }

    [Theory]
    [InlineData("ExecutionMode", "chaotic")]
    [InlineData("AssignedFamily", "fable")]
    [InlineData("RiskClass", "X")]
    [InlineData("Status", "blocked")]
    public void AddRejectsInvalidValues(string field, string value)
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var request = field switch
        {
            "ExecutionMode" => new ProjectSubTaskUpsertRequest("agentsflow", "T", ExecutionMode: value),
            "AssignedFamily" => new ProjectSubTaskUpsertRequest("agentsflow", "T", AssignedFamily: value),
            "RiskClass" => new ProjectSubTaskUpsertRequest("agentsflow", "T", RiskClass: value),
            _ => new ProjectSubTaskUpsertRequest("agentsflow", "T", Status: value)
        };

        Assert.Throws<ArgumentException>(() => store.UpsertOrAddSubTask(request));
    }

    [Fact]
    public void AddRequiresTitle()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Throws<ArgumentException>(() => store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow")));
    }

    [Fact]
    public void UpdateStatusEnforcesWorkspaceIsolationAndKeepsOtherFields()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var id = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest(
            "agentsflow", "Impl", AssignedFamily: "openai", ExecutionMode: "sequential")).SubTask!.Id;

        var mismatch = store.UpdateSubTaskStatus(id, "in_progress", "moneyflow");
        Assert.False(mismatch.Ok);
        Assert.Equal("workspace_mismatch", mismatch.Reason);

        var ok = store.UpdateSubTaskStatus(id, "reviewing", "agentsflow", "claude-opus");
        Assert.True(ok.Ok);
        Assert.Equal("reviewing", ok.SubTask!.Status);
        Assert.Equal("claude-opus", ok.SubTask.OwnerAgent);
        Assert.Equal("openai", ok.SubTask.AssignedFamily);
        Assert.Equal("sequential", ok.SubTask.ExecutionMode);

        Assert.Equal("not_found", store.UpdateSubTaskStatus(9999, "done").Reason);
        Assert.Single(store.ListSubTasks("agentsflow", "reviewing").SubTasks);
        Assert.Empty(store.ListSubTasks("agentsflow", "pending").SubTasks);
    }

    [Fact]
    public void ClearCompletedRemovesOnlyDoneInWorkspace()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var done = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow", "A", Status: "done"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("agentsflow", "B"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("moneyflow", "C", Status: "done"));

        var cleared = store.ClearCompletedSubTasks("agentsflow");

        Assert.Equal(1, cleared.Removed);
        Assert.Single(store.ListSubTasks("agentsflow").SubTasks);
        Assert.Single(store.ListSubTasks("moneyflow").SubTasks);
        Assert.Equal(2, store.ListSubTasks("*").SubTasks.Count);
        Assert.DoesNotContain(store.ListSubTasks("agentsflow").SubTasks, s => s.Id == done.SubTask!.Id);
    }
}
