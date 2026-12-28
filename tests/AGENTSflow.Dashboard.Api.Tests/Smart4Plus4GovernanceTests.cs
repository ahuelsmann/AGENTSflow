using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class Smart4Plus4GovernanceTests
{
    [Fact]
    public async Task Smart4Plus4RoleMatrix_EnforcesDistinctModelFamilies_NoSingleModelFrontmatter_AndToolParity()
    {
        var repoRoot = FindWorktreeRoot();
        string[] expectedRoleFiles =
        [
            "cross-family-reviewer.md",
            "game-art-director.md",
            "game-mechanics-designer.md",
            "graphics-performance-engineer.md",
            "head-of-ui-ux.md",
            "legal-and-licensing.md",
            "orchestrator.md",
            "security-auditor.md",
            "slice-builder.md",
            "system-auditor.md",
            "technical-writer.md"
        ];

        var agyDir = Path.Combine(repoRoot, "agents", "antigravity", "agents");
        var claudeDir = Path.Combine(repoRoot, "agents", "claude", "agents");

        var agyFiles = Directory.EnumerateFiles(agyDir, "*.md")
            .Select(Path.GetFileName)
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var claudeFiles = Directory.EnumerateFiles(claudeDir, "*.md")
            .Select(Path.GetFileName)
            .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(expectedRoleFiles, agyFiles);
        Assert.Equal(expectedRoleFiles, claudeFiles);

        foreach (var file in Directory.EnumerateFiles(agyDir, "*.md").Concat(Directory.EnumerateFiles(claudeDir, "*.md")))
        {
            var raw = File.ReadAllText(file);
            Assert.DoesNotMatch(@"(?im)^model\s*:", raw);
        }

        using var fx = new TempDashboardFixture();
        var neutralRepoPath = Path.Combine(fx.RootPath, "MyProject");
        Directory.CreateDirectory(neutralRepoPath);
        var paths = new ResolvedDashboardPaths(
            repoRoot, neutralRepoPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await new GovernanceProvider().GetGovernanceAsync(paths, CancellationToken.None);

        // Even with matrix roles present, missing workspace governance docs must report degraded.
        Assert.Equal("degraded", result.Source.Status);
        Assert.Equal(11, result.Roles.Count);
        Assert.Equal(4, result.Roles.Count(r => r.Tier == "core"));
        Assert.Equal(7, result.Roles.Count(r => r.Tier == "on-demand"));

        foreach (var role in result.Roles)
        {
            Assert.NotNull(role.EligibleModels);
            var families = role.EligibleModels.Select(ResolveModelFamily).Distinct(StringComparer.Ordinal).ToList();
            Assert.True(
                families.Count >= 2,
                $"Role '{role.Role}' must span >= 2 distinct model families, found: {string.Join(", ", families)}");
        }

        var agentCards = result.Agents.Where(a => a.Kind == "agent").ToList();
        Assert.Equal(22, agentCards.Count);
        foreach (var card in agentCards)
        {
            Assert.True(card.Tier is "core" or "on-demand", $"Card '{card.FileName}' invalid tier '{card.Tier}'.");
            Assert.NotNull(card.EligibleModels);
            var families = card.EligibleModels.Select(ResolveModelFamily).Distinct(StringComparer.Ordinal).ToList();
            Assert.True(
                families.Count >= 2,
                $"Card '{card.Tool}/{card.FileName}' must span >= 2 distinct model families.");

            var roleId = Path.GetFileNameWithoutExtension(card.FileName);
            var matrixRow = Assert.Single(result.Roles, r =>
                r.Role.Contains($"({roleId})", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(matrixRow.Tier, card.Tier);
            Assert.Equal(
                matrixRow.EligibleModels!.OrderBy(static m => m, StringComparer.OrdinalIgnoreCase),
                card.EligibleModels.OrderBy(static m => m, StringComparer.OrdinalIgnoreCase));
        }

        var agyByFile = agentCards.Where(a => a.Tool == "Antigravity").ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);
        var claudeByFile = agentCards.Where(a => a.Tool == "Claude Code").ToDictionary(a => a.FileName, StringComparer.OrdinalIgnoreCase);
        foreach (var fileName in expectedRoleFiles)
        {
            Assert.Equal(agyByFile[fileName].Tier, claudeByFile[fileName].Tier);
            Assert.Equal(agyByFile[fileName].EligibleModels, claudeByFile[fileName].EligibleModels);
        }
    }

    [Fact]
    public async Task GovernanceProvider_FailClosesUnknownTiers_SanitizesEligibleModels_AndFallsBackWhenMatrixMissing()
    {
        using var fx = new TempDashboardFixture();
        var repoAgyDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "agents");
        var instDir = Path.Combine(fx.MobaFlowPath, ".github", "instructions");
        Directory.CreateDirectory(repoAgyDir);
        Directory.CreateDirectory(instDir);

        await File.WriteAllTextAsync(Path.Combine(instDir, "master-coordination.instructions.md"), """
            ## Capability profiles and roles

            | Role | Primary profile(s) | Responsibility |
            | --- | --- | --- |
            | Legacy Role | `P1` | Legacy fallback verification |
            """);

        await File.WriteAllTextAsync(
            Path.Combine(repoAgyDir, "custom.md"),
            "---\nname: custom\ntier: experimental\neligibleModels: [\"Claude Fable 5.2\", 'Claude Sonnet 5.6', GPT-6.3 Astra]\ndescription: Edge test\n---\n");
        await File.WriteAllTextAsync(
            Path.Combine(repoAgyDir, "empty-models.md"),
            "---\nname: empty-models\ntier: CORE\neligibleModels: []\n---\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await new GovernanceProvider().GetGovernanceAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        var fallbackRole = Assert.Single(result.Roles);
        Assert.Equal("Legacy Role", fallbackRole.Role);

        var customCard = Assert.Single(result.Agents, a => a.FileName == "custom.md");
        Assert.Equal("unknown", customCard.Tier);
        Assert.NotNull(customCard.EligibleModels);
        Assert.Equal(["Claude Sonnet 5.6", "GPT-6.3 Astra"], customCard.EligibleModels);

        var emptyModelsCard = Assert.Single(result.Agents, a => a.FileName == "empty-models.md");
        Assert.Equal("core", emptyModelsCard.Tier);
        Assert.Null(emptyModelsCard.EligibleModels);
    }

    private static string ResolveModelFamily(string modelName)
    {
        if (modelName.Contains("Gemini", StringComparison.OrdinalIgnoreCase)) return "Google";
        if (modelName.Contains("Claude", StringComparison.OrdinalIgnoreCase)) return "Anthropic";
        if (modelName.Contains("GPT", StringComparison.OrdinalIgnoreCase)) return "OpenAI";
        throw new InvalidOperationException($"Unrecognized model family for '{modelName}'.");
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")) &&
                Directory.Exists(Path.Combine(current.FullName, "agents")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
