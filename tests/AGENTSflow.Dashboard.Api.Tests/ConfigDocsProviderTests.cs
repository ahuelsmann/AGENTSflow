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

        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "AGENTS.md"), "# AGENTSflow Instructions\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "CONTRIBUTING.md"), "# Contributing\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow Manifest\n\nSetup rules.\n");
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "CHANGELOG.md"), "# Changelog\n");

        var instDir = Path.Combine(fx.AgentsFlowPath, ".github", "instructions");
        Directory.CreateDirectory(instDir);
        await File.WriteAllTextAsync(Path.Combine(instDir, "architecture.instructions.md"), "# Architecture Rules\n");

        var adrDir = Path.Combine(fx.AgentsFlowPath, "docs", "adr");
        Directory.CreateDirectory(adrDir);
        await File.WriteAllTextAsync(Path.Combine(adrDir, "0001-sessionless-tri-family.md"), "# ADR 0001\n");

        var agyRulesDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "rules");
        Directory.CreateDirectory(agyRulesDir);
        await File.WriteAllTextAsync(Path.Combine(agyRulesDir, "agentsflow-agent-network.md"), "# Network Rule\n");

        await File.WriteAllTextAsync(Path.Combine(fx.MobaFlowPath, "AGENTS.md"), "# MOBAflow Agent Guide\n");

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
        Assert.Equal("AGENTSflow", agentsflowCatalog.Repository);
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "AGENTS.md" && f.Group == "Core");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "CONTRIBUTING.md" && f.Group == "Core");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "manifest.md" && f.Group == "Core");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "CHANGELOG.md" && f.Group == "Core");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == ".github/instructions/architecture.instructions.md" && f.Group == "Instructions");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "docs/adr/0001-sessionless-tri-family.md" && f.Group == "ADRs");
        Assert.Contains(agentsflowCatalog.Files, f => f.RelativePath == "agents/antigravity/rules/agentsflow-agent-network.md" && f.Group == "Antigravity Rules");
        Assert.DoesNotContain(agentsflowCatalog.Files, f => f.FileName == "unlisted-notes.md");
        Assert.DoesNotContain(agentsflowCatalog.Files, f => f.FileName == ".env");

        var legacyAliasCatalog = await provider.GetCatalogAsync(paths, "mobadev", CancellationToken.None);
        Assert.Equal("ok", legacyAliasCatalog.Source.Status);
        Assert.Equal("agentsflow", legacyAliasCatalog.Scope);
        Assert.Equal("AGENTSflow", legacyAliasCatalog.Repository);
        Assert.Contains(legacyAliasCatalog.Files, f => f.RelativePath == "AGENTS.md");

        var mobaflowFallbackCatalog = await provider.GetCatalogAsync(paths, "mobaflow", CancellationToken.None);
        Assert.Equal("ok", mobaflowFallbackCatalog.Source.Status);
        Assert.Equal("mobaflow", mobaflowFallbackCatalog.Scope);
        Assert.Equal("MOBAflow", mobaflowFallbackCatalog.Repository);
        Assert.Contains(mobaflowFallbackCatalog.Files, f => f.RelativePath == "AGENTS.md");

        var adrDoc = await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/adr/0001-sessionless-tri-family.md", CancellationToken.None);
        Assert.NotNull(adrDoc);
        Assert.Equal("ADRs", adrDoc.Group);
        Assert.Contains("# ADR 0001", adrDoc.Content, StringComparison.Ordinal);

        var instDoc = await provider.GetDocumentContentAsync(paths, "agentsflow", ".github/instructions/architecture.instructions.md", CancellationToken.None);
        Assert.NotNull(instDoc);
        Assert.Equal("Instructions", instDoc.Group);
        Assert.Contains("# Architecture Rules", instDoc.Content, StringComparison.Ordinal);

        var legacyDoc = await provider.GetDocumentContentAsync(paths, "aiswarmx", "manifest.md", CancellationToken.None);
        Assert.NotNull(legacyDoc);
        Assert.Equal("agentsflow", legacyDoc.Scope);
        Assert.Equal("AGENTSflow", legacyDoc.Repository);

        var unlisted = await provider.GetDocumentContentAsync(paths, "agentsflow", "unlisted-notes.md", CancellationToken.None);
        Assert.Null(unlisted);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetDocumentContentAsync(paths, "agentsflow", "../secret.md", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetCatalogAsync(paths, "other", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetCatalogAsync(paths, "../agentsflow", CancellationToken.None));
    }

    [Fact]
    public async Task GetCatalogAndContent_ResolvesConfiguredNWorkspacesAndAliasesWhileRejectingUnknownScopes()
    {
        using var fx = new TempDashboardFixture();
        var civitasPath = Path.Combine(fx.RootPath, "Civitas");
        var moneyflowPath = Path.Combine(fx.RootPath, "MONEYflow");
        var customPath = Path.Combine(fx.RootPath, "MyProject");
        Directory.CreateDirectory(civitasPath);
        Directory.CreateDirectory(moneyflowPath);
        Directory.CreateDirectory(customPath);

        await File.WriteAllTextAsync(Path.Combine(civitasPath, "AGENTS.md"), "# Civitas Agents\n");
        var civitasAdrDir = Path.Combine(civitasPath, "docs", "adr");
        Directory.CreateDirectory(civitasAdrDir);
        await File.WriteAllTextAsync(Path.Combine(civitasAdrDir, "0001-civitas-domain.md"), "# Civitas ADR\n");

        await File.WriteAllTextAsync(Path.Combine(moneyflowPath, "README.md"), "# MONEYflow\n");
        await File.WriteAllTextAsync(Path.Combine(customPath, "AGENTS.md"), "# Custom Workspace\n");
        var customInstDir = Path.Combine(customPath, ".github", "instructions");
        Directory.CreateDirectory(customInstDir);
        await File.WriteAllTextAsync(Path.Combine(customInstDir, "custom.instructions.md"), "# Custom Instructions\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            Workspaces:
            [
                new ResolvedWorkspaceInfo("mobaflow", "MOBAflow", fx.MobaFlowPath, "ahuelsmann/MOBAflow"),
                new ResolvedWorkspaceInfo("moneyflow", "MONEYflow", moneyflowPath, "ahuelsmann/MONEYflow"),
                new ResolvedWorkspaceInfo("agentsflow", "AGENTSflow", fx.AgentsFlowPath, "ahuelsmann/AGENTSflow"),
                new ResolvedWorkspaceInfo("civitas", "Civitas", civitasPath, "ahuelsmann/Civitas"),
                new ResolvedWorkspaceInfo("my-project", "MyProject", customPath, "owner/my-repo")
            ]);

        var provider = new ConfigDocsProvider();

        var civitasCatalog = await provider.GetCatalogAsync(paths, "Civitas", CancellationToken.None);
        Assert.Equal("ok", civitasCatalog.Source.Status);
        Assert.Equal("civitas", civitasCatalog.Scope);
        Assert.Equal("ahuelsmann/Civitas", civitasCatalog.Repository);
        Assert.NotNull(civitasCatalog.AvailableScopes);
        Assert.Equal(["mobaflow", "moneyflow", "agentsflow", "civitas", "my-project"], civitasCatalog.AvailableScopes);
        Assert.Contains(civitasCatalog.Files, f => f.RelativePath == "AGENTS.md" && f.Group == "Core");
        Assert.Contains(civitasCatalog.Files, f => f.RelativePath == "docs/adr/0001-civitas-domain.md" && f.Group == "ADRs");

        var sentixAliasCatalog = await provider.GetCatalogAsync(paths, "sentix", CancellationToken.None);
        Assert.Equal("moneyflow", sentixAliasCatalog.Scope);
        Assert.Equal("ahuelsmann/MONEYflow", sentixAliasCatalog.Repository);
        Assert.Contains(sentixAliasCatalog.Files, f => f.RelativePath == "README.md");

        var customDoc = await provider.GetDocumentContentAsync(
            paths,
            "my-project",
            ".github/instructions/custom.instructions.md",
            CancellationToken.None);
        Assert.NotNull(customDoc);
        Assert.Equal("my-project", customDoc.Scope);
        Assert.Equal("owner/my-repo", customDoc.Repository);
        Assert.Equal("Instructions", customDoc.Group);
        Assert.Contains("# Custom Instructions", customDoc.Content, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetCatalogAsync(paths, "unconfigured-repo", CancellationToken.None));
    }

    [Fact]
    public async Task GetCatalogAndContent_SkipsJunctionedAdrAndInstructionsDirectoriesBeforeEnumeration()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "AGENTS.md"), "# Safe Root\n");

        var outsideAdr = Path.Combine(fx.RootPath, "outside-adr");
        var outsideInst = Path.Combine(fx.RootPath, "outside-inst");
        Directory.CreateDirectory(outsideAdr);
        Directory.CreateDirectory(outsideInst);
        await File.WriteAllTextAsync(Path.Combine(outsideAdr, "0099-leak.md"), "# Leak ADR\n");
        await File.WriteAllTextAsync(Path.Combine(outsideInst, "leak.instructions.md"), "# Leak Instruction\n");

        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, "docs"));
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, ".github"));
        var adrLinked = LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(
            Path.Combine(fx.AgentsFlowPath, "docs", "adr"), outsideAdr);
        var instLinked = LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(
            Path.Combine(fx.AgentsFlowPath, ".github", "instructions"), outsideInst);
        if (!adrLinked && !instLinked)
        {
            return;
        }

        var provider = new ConfigDocsProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var catalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);
        Assert.Contains(catalog.Files, f => f.RelativePath == "AGENTS.md");
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath.StartsWith("docs/adr/", StringComparison.Ordinal));
        Assert.DoesNotContain(catalog.Files, f => f.RelativePath.StartsWith(".github/instructions/", StringComparison.Ordinal));
        Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", "docs/adr/0099-leak.md", CancellationToken.None));
        Assert.Null(await provider.GetDocumentContentAsync(paths, "agentsflow", ".github/instructions/leak.instructions.md", CancellationToken.None));
    }

    [Fact]
    public async Task GetCatalogAndContent_DerivesNeutralRepositoryLabelsWhenGitHubRepositoryIsEmpty()
    {
        using var fx = new TempDashboardFixture();
        var myProjectPath = Path.Combine(fx.RootPath, "MyProject");
        Directory.CreateDirectory(myProjectPath);
        await File.WriteAllTextAsync(Path.Combine(myProjectPath, "README.md"), "# MyProject\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            myProjectPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            Workspaces:
            [
                new ResolvedWorkspaceInfo("my-project", "MyProject", myProjectPath, string.Empty)
            ]);

        var provider = new ConfigDocsProvider();
        var customCatalog = await provider.GetCatalogAsync(paths, "my-project", CancellationToken.None);
        Assert.Equal("MyProject", customCatalog.Repository);
        Assert.DoesNotContain("ahuelsmann", customCatalog.Repository, StringComparison.OrdinalIgnoreCase);

        var agentsCatalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);
        Assert.Equal("AGENTSflow", agentsCatalog.Repository);
        Assert.DoesNotContain("ahuelsmann", agentsCatalog.Repository, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetCatalogAndContent_DisambiguatesSkillsWithFolderPrefix()
    {
        using var fx = new TempDashboardFixture();
        var skillOneDir = Path.Combine(fx.AgentsFlowPath, "skills", "alpha-skill");
        var skillTwoDir = Path.Combine(fx.AgentsFlowPath, "skills", "beta-skill");
        Directory.CreateDirectory(skillOneDir);
        Directory.CreateDirectory(skillTwoDir);
        await File.WriteAllTextAsync(Path.Combine(skillOneDir, "SKILL.md"), "# Alpha Skill\n");
        await File.WriteAllTextAsync(Path.Combine(skillTwoDir, "SKILL.md"), "# Beta Skill\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var provider = new ConfigDocsProvider();
        var catalog = await provider.GetCatalogAsync(paths, "agentsflow", CancellationToken.None);

        var skills = catalog.Files.Where(f => f.Group == "Skills").ToList();
        Assert.Equal(2, skills.Count);
        Assert.Equal(["alpha-skill/SKILL.md", "beta-skill/SKILL.md"], skills.Select(s => s.FileName).ToArray());

        var content = await provider.GetDocumentContentAsync(paths, "agentsflow", "skills/beta-skill/SKILL.md", CancellationToken.None);
        Assert.NotNull(content);
        Assert.Equal("beta-skill/SKILL.md", content.FileName);
    }
}
