using System.Globalization;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

/// <summary>
/// AGENTSflow #69: legacy workspace ids (<c>mobadev</c>/<c>aiswarmx</c> -> <c>agentsflow</c>, <c>sentix</c> -> <c>moneyflow</c>)
/// must never split inbox messages or path locks across aliases.
/// </summary>
public sealed class WorkspaceAliasTests
{
    [Theory]
    [InlineData("mobadev", "agentsflow")]
    [InlineData(" AiSwarmX ", "agentsflow")]
    [InlineData("AGENTSflow", "agentsflow")]
    [InlineData("SentiX", "moneyflow")]
    [InlineData("mobaflow", "mobaflow")]
    [InlineData("custom", "custom")]
    [InlineData(null, "default")]
    [InlineData("  ", "default")]
    public void NormalizeWorkspaceId_CanonicalizesLegacyAliases(string? input, string expected)
    {
        Assert.Equal(expected, PathPatternMatcher.NormalizeWorkspaceId(input));
    }

    [Fact]
    public void GetAliasGroup_ReturnsCanonicalFirstThenLegacyAliases()
    {
        Assert.Equal(["agentsflow", "aiswarmx", "mobadev"], WorkspaceIdAliases.GetAliasGroup("mobadev"));
        Assert.Equal(["moneyflow", "sentix"], WorkspaceIdAliases.GetAliasGroup("moneyflow"));
        Assert.Equal(["mobaflow"], WorkspaceIdAliases.GetAliasGroup("mobaflow"));
    }

    [Theory]
    [InlineData("mobadev", "agentsflow", true)]
    [InlineData("aiswarmx", "mobadev", true)]
    [InlineData("sentix", "moneyflow", true)]
    [InlineData("sentix", "agentsflow", false)]
    [InlineData("mobaflow", "agentsflow", false)]
    public void LocksOverlap_TreatsAliasesAsSameWorkspace(string workspaceA, string workspaceB, bool expected)
    {
        Assert.Equal(expected, PathPatternMatcher.LocksOverlap(workspaceA, "src/Shared", workspaceB, "src/Shared/File.cs"));
    }

    [Fact]
    public void LockClaim_ConflictsAcrossMobaDevAndAgentsFlowAliases()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var legacyClaim = store.ClaimLocks(new LockClaimRequest(
            Agent: "codex",
            Paths: ["dashboard/src"],
            WorkspaceId: "mobadev"));
        Assert.True(legacyClaim.Ok);
        Assert.Equal("agentsflow", legacyClaim.WorkspaceId);

        var canonicalConflict = store.ClaimLocks(new LockClaimRequest(
            Agent: "claude-opus",
            Paths: ["dashboard/src/AGENTSflow.SwarmBus.Core"],
            WorkspaceId: "agentsflow"));
        Assert.False(canonicalConflict.Ok);
        Assert.Equal("codex", Assert.Single(canonicalConflict.Conflicts).ConflictingAgent);

        Assert.Single(store.ListLocks("mobadev"));
        Assert.Single(store.ListLocks("agentsflow"));
        Assert.Empty(store.ListLocks("moneyflow"));
    }

    [Fact]
    public void LockClaim_ConflictsWithRawLegacyRowWrittenByPreRenameBinary()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.ListLocks("agentsflow"));

        var now = DateTimeOffset.UtcNow;
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('mobadev', 'codex', 'scripts', NULL,
                    '{now.ToString("O", CultureInfo.InvariantCulture)}',
                    '{now.AddHours(1).ToString("O", CultureInfo.InvariantCulture)}');
            """);

        var conflict = store.ClaimLocks(new LockClaimRequest(
            Agent: "claude-opus",
            Paths: ["scripts/Start-ProjectMasters.ps1"],
            WorkspaceId: "agentsflow"));

        Assert.False(conflict.Ok);
        Assert.Equal("codex", Assert.Single(conflict.Conflicts).ConflictingAgent);

        var released = store.ReleaseLocks(new LockReleaseRequest(Agent: "codex", WorkspaceId: "agentsflow"));
        Assert.True(released.Ok);
        Assert.Empty(store.ListLocks("mobadev"));
    }

    [Fact]
    public void Inbox_IsVisibleAcrossMobaDevAndAgentsFlowAliases()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var sent = store.SendMessage(new SwarmSendRequest(
            From: "codex",
            To: "claude-opus",
            Topic: "review",
            Body: "sent via legacy alias",
            WorkspaceId: "mobadev"));
        Assert.True(sent.Ok);
        Assert.Equal("agentsflow", sent.WorkspaceId);

        var canonicalInbox = store.GetInbox("claude-opus", workspaceId: "agentsflow");
        var message = Assert.Single(canonicalInbox.Messages);
        Assert.Equal("sent via legacy alias", message.Body);

        var legacyInbox = store.GetInbox("claude-opus", workspaceId: "mobadev");
        Assert.Single(legacyInbox.Messages);

        Assert.Empty(store.GetInbox("claude-opus", workspaceId: "moneyflow").Messages);
    }

    [Fact]
    public void Inbox_ShowsRawLegacyRowsWrittenByPreRenameBinary()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.GetInbox("claude-opus", workspaceId: "agentsflow").Messages);

        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body)
            VALUES ('mobadev', '{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}',
                    'codex', 'claude-opus', 'legacy', 'raw legacy row');
            """);
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body)
            VALUES ('sentix', '{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}',
                    'codex', 'claude-opus', 'legacy', 'other project');
            """);

        var inbox = store.GetInbox("claude-opus", workspaceId: "agentsflow");
        Assert.Equal("raw legacy row", Assert.Single(inbox.Messages).Body);
        Assert.Equal("other project", Assert.Single(store.GetInbox("claude-opus", workspaceId: "moneyflow").Messages).Body);
    }

    [Fact]
    public void LockRenewal_AcrossMobaDevAndAgentsFlow_DoesNotCreateSecondLease()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.ListLocks("agentsflow"));
        InsertRawLegacyLock(fx.DbPath, "mobadev", "codex", "scripts", prNumber: 69);

        var renewed = store.ClaimLocks(new LockClaimRequest(
            Agent: "codex",
            Paths: ["scripts"],
            PrNumber: 69,
            WorkspaceId: "agentsflow"));

        Assert.True(renewed.Ok);
        var lease = Assert.Single(renewed.Locks);
        Assert.Equal("agentsflow", lease.WorkspaceId);
        Assert.Equal("scripts", lease.PathPattern);
        Assert.Single(store.ListLocks("mobadev"));
        Assert.Single(store.ListLocks("agentsflow"));

        var released = store.ReleaseLocks(new LockReleaseRequest(Agent: "codex", PrNumber: 69, WorkspaceId: "mobadev"));
        Assert.True(released.Ok);
        Assert.Equal(1, released.RemovedCount);
        Assert.Empty(store.ListLocks("agentsflow"));
        Assert.Empty(store.ListLocks("mobadev"));
    }

    [Fact]
    public void QueueUpsert_AcrossMobaDevAndAgentsFlow_UpdatesLegacyRowInPlace()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.QueueList(workspaceId: "agentsflow").Items);
        InsertRawLegacyQueueRow(fx.DbPath, "mobadev", issueNumber: 69, status: "queued");

        var upserted = store.QueueUpsert(new WorkQueueUpsertRequest(
            IssueNumber: 69,
            Title: "Rename to AGENTSflow",
            RiskClass: "M",
            WorkspaceId: "agentsflow"));

        Assert.True(upserted.Ok);
        Assert.Equal("agentsflow", upserted.Item!.WorkspaceId);
        Assert.Equal("Rename to AGENTSflow", upserted.Item.Title);

        var items = store.QueueList(workspaceId: "agentsflow").Items;
        var item = Assert.Single(items);
        Assert.Equal("agentsflow", item.WorkspaceId);
        Assert.Single(store.QueueList(workspaceId: "mobadev").Items);
    }

    [Fact]
    public void QueueUpsert_WithCanonicalAndLegacyDuplicate_CollapsesToSingleRow()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.QueueList(workspaceId: "agentsflow").Items);
        InsertRawLegacyQueueRow(fx.DbPath, "aiswarmx", issueNumber: 70, status: "queued");
        InsertRawLegacyQueueRow(fx.DbPath, "agentsflow", issueNumber: 70, status: "queued");
        Assert.Equal(2, store.QueueList(workspaceId: "agentsflow").Items.Count);

        store.QueueUpsert(new WorkQueueUpsertRequest(IssueNumber: 70, Title: "dedupe", WorkspaceId: "mobadev"));

        var item = Assert.Single(store.QueueList(workspaceId: "agentsflow").Items);
        Assert.Equal("agentsflow", item.WorkspaceId);
        Assert.Equal("dedupe", item.Title);
    }

    [Fact]
    public void QueueClaim_OnLegacyRow_CanonicalizesAndLaterUpsertKeepsSingleClaimedRow()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();
        Assert.Empty(store.QueueList(workspaceId: "agentsflow").Items);
        InsertRawLegacyQueueRow(fx.DbPath, "mobadev", issueNumber: 71, status: "queued");

        var next = store.QueueNext("codex", workspaceId: "agentsflow");
        Assert.True(next.Ok);
        Assert.Equal(71, next.Item!.IssueNumber);
        Assert.Equal("agentsflow", next.Item.WorkspaceId);
        Assert.Equal("claimed", next.Item.Status);

        store.QueueUpsert(new WorkQueueUpsertRequest(IssueNumber: 71, Title: "refresh", WorkspaceId: "mobadev"));

        var item = Assert.Single(store.QueueList(workspaceId: "agentsflow").Items);
        Assert.Equal("claimed", item.Status);
        Assert.Equal("codex", item.ClaimedBy);
        Assert.Equal("refresh", item.Title);
    }

    private static void InsertRawLegacyLock(string dbPath, string workspaceId, string agent, string pathPattern, int prNumber)
    {
        var now = DateTimeOffset.UtcNow;
        TempBusFixture.ExecuteRawSql(dbPath, $"""
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('{workspaceId}', '{agent}', '{pathPattern}', {prNumber.ToString(CultureInfo.InvariantCulture)},
                    '{now.ToString("O", CultureInfo.InvariantCulture)}',
                    '{now.AddHours(1).ToString("O", CultureInfo.InvariantCulture)}');
            """);
    }

    private static void InsertRawLegacyQueueRow(string dbPath, string workspaceId, int issueNumber, string status)
    {
        TempBusFixture.ExecuteRawSql(dbPath, $"""
            INSERT INTO work_queue (workspace_id, issue_number, title, priority, risk_class, status, updated_at_utc)
            VALUES ('{workspaceId}', {issueNumber.ToString(CultureInfo.InvariantCulture)}, 'legacy title', 2, 'M', '{status}',
                    '{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)}');
            """);
    }
}
