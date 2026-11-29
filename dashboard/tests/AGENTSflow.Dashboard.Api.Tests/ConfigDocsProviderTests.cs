using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class ConfigDocsProviderTests
{
    [Fact]
    public async Task GetCatalogAndContent_ListsAllowListedDocsAndRejectsTraversal()
    {
        using var fx = new TempDashboardFixture();

        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow Manifest\n\nSetup rules.\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "CHANGELOG.md"), "# Changelog\n");
        var agyRulesDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "rules");
        Directory.CreateDirectory(agyRulesDir);
        await File.WriteAllTextAsync(Path.Combine(agyRulesDir, "mobaflow-agent-network.md"), "# Network Rule\n");

        // Arbitrary non-allowlisted secret/markdown files must never appear in catalog or be readable
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, ".env"), "SECRET=123\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "unlisted-notes.md"), "Private\n");

        var provider = new ConfigDocsProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var agentsflowCatalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);
        Assert.Equal("ok", agentsflowCatalog.Source.Status);
        Assert.Equal("agentsflow", agentsflowCatalog.Scope);
        Assert.Equal("ahuelsmann/AGENTSflow", agentsflowCatalog.Repository);
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "manifest.md");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "CHANGELOG.md");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "agents/antigravity/rules/mobaflow-agent-network.md");
        Assert.DoesNotContain(agentsflowCatalog.Files, f => f.FileName == "unlisted-notes.md");
        Assert.DoesNotContain(agentsflowCatalog.Files, f => f.FileName == ".env");

        var legacyAliasCatalog = await provider.GetCatalogAsync(paths, "mobadev", CancellationToken.None);
        Assert.Equal("ok", legacyAliasCatalog.Source.Status);
        Assert.Equal("agentsflow", legacyAliasCatalog.Scope);
        Assert.Equal("ahuelsmann/AGENTSflow", legacyAliasCatalog.Repository);
        Assert.Contains(legacyAliasCatalog.Files, f => f.RelativePath == "manifest.md");

        var doc = await provider.GetDocumentContentAsync(paths, "agentsflow", "manifest.md", CancellationToken.None);
        Assert.NotNull(doc);
        Assert.Equal("agentsflow", doc.Scope);
        Assert.Equal("ahuelsmann/AGENTSflow", doc.Repository);
        Assert.Contains("# AGENTSflow Manifest", doc.Content);
        Assert.False(doc.Truncated);

        var legacyDoc = await provider.GetDocumentContentAsync(paths, "aiswarmx", "manifest.md", CancellationToken.None);
        Assert.NotNull(legacyDoc);
        Assert.Equal("agentsflow", legacyDoc.Scope);
        Assert.Equal("ahuelsmann/AGENTSflow", legacyDoc.Repository);

        var unlisted = await provider.GetDocumentContentAsync(paths, "agentsflow", "unlisted-notes.md", CancellationToken.None);
        Assert.Null(unlisted);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetDocumentContentAsync(paths, "agentsflow", "../secret.md", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetCatalogAsync(paths, "mobaflow", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetCatalogAsync(paths, "other", CancellationToken.None));
    }
}
