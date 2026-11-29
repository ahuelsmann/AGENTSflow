using AISwarmX.SwarmBus.Core.Contracts;
using Xunit;

namespace AISwarmX.SwarmBus.Tests;

public sealed class SubTaskTests
{
    [Fact]
    public void AddAppliesDefaultsAndListsBySubTask()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var add = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx", "Design schema", IssueNumber: 7));

        Assert.True(add.Ok);
        Assert.Equal("add", add.Action);
        Assert.Equal("parallel", add.SubTask!.ExecutionMode);
        Assert.Equal("pending", add.SubTask.Status);
        Assert.Equal("claude", add.SubTask.AssignedFamily);
        Assert.Equal("M", add.SubTask.RiskClass);
        Assert.Equal(7, add.SubTask.IssueNumber);

        var list = store.ListSubTasks("aiswarmx");
        Assert.Single(list.SubTasks);
        Assert.Empty(store.ListSubTasks("sentix").SubTasks);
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
            "ExecutionMode" => new ProjectSubTaskUpsertRequest("aiswarmx", "T", ExecutionMode: value),
            "AssignedFamily" => new ProjectSubTaskUpsertRequest("aiswarmx", "T", AssignedFamily: value),
            "RiskClass" => new ProjectSubTaskUpsertRequest("aiswarmx", "T", RiskClass: value),
            _ => new ProjectSubTaskUpsertRequest("aiswarmx", "T", Status: value)
        };

        Assert.Throws<ArgumentException>(() => store.UpsertOrAddSubTask(request));
    }

    [Fact]
    public void AddRequiresTitle()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Throws<ArgumentException>(() => store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx")));
    }

    [Fact]
    public void UpdateStatusEnforcesWorkspaceIsolationAndKeepsOtherFields()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var id = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest(
            "aiswarmx", "Impl", AssignedFamily: "openai", ExecutionMode: "sequential")).SubTask!.Id;

        var mismatch = store.UpdateSubTaskStatus(id, "in_progress", "sentix");
        Assert.False(mismatch.Ok);
        Assert.Equal("workspace_mismatch", mismatch.Reason);

        var ok = store.UpdateSubTaskStatus(id, "reviewing", "aiswarmx", "claude-opus");
        Assert.True(ok.Ok);
        Assert.Equal("reviewing", ok.SubTask!.Status);
        Assert.Equal("claude-opus", ok.SubTask.OwnerAgent);
        Assert.Equal("openai", ok.SubTask.AssignedFamily);
        Assert.Equal("sequential", ok.SubTask.ExecutionMode);

        Assert.Equal("not_found", store.UpdateSubTaskStatus(9999, "done").Reason);
        Assert.Single(store.ListSubTasks("aiswarmx", "reviewing").SubTasks);
        Assert.Empty(store.ListSubTasks("aiswarmx", "pending").SubTasks);
    }

    [Fact]
    public void ClearCompletedRemovesOnlyDoneInWorkspace()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        var done = store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx", "A", Status: "done"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("aiswarmx", "B"));
        store.UpsertOrAddSubTask(new ProjectSubTaskUpsertRequest("sentix", "C", Status: "done"));

        var cleared = store.ClearCompletedSubTasks("aiswarmx");

        Assert.Equal(1, cleared.Removed);
        Assert.Single(store.ListSubTasks("aiswarmx").SubTasks);
        Assert.Single(store.ListSubTasks("sentix").SubTasks);
        Assert.Equal(2, store.ListSubTasks("*").SubTasks.Count);
        Assert.DoesNotContain(store.ListSubTasks("aiswarmx").SubTasks, s => s.Id == done.SubTask!.Id);
    }
}
