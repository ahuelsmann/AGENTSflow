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
}
