using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class GovernanceProviderTests
{
    [Fact]
    public async Task GetGovernanceAsync_ParsesTablesDetectsDriftAndNormalizesRepoRootPath()
    {
        using var fx = new TempDashboardFixture();

        // Populate synthetic MOBAflow docs
        var docsDir = Path.Combine(fx.MobaFlowPath, "docs");
        var instDir = Path.Combine(fx.MobaFlowPath, ".github", "instructions");
        Directory.CreateDirectory(docsDir);
        Directory.CreateDirectory(instDir);

        await File.WriteAllTextAsync(Path.Combine(docsDir, "AI-DEVELOPMENT.md"), """
            # AI-assisted development

            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P1` Depth, Architecture & Safety | **Claude Opus 5.6** | Deep architecture and safety gate |
            | `P2` Repo, Build & Fact Precision | **GPT-6 Astra** | Solution/build graph and CI verification |
            | `P3` System Context, Product & UI/UX | **Gemini 4 Argon** | WinUI 3 and MAUI UX |
            | `P4` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.6**, **Gemini 4 Hydrogen** | Fast routine slices |
            """);

        await File.WriteAllTextAsync(Path.Combine(instDir, "master-coordination.instructions.md"), """
            # Master coordination

            ## Capability profiles and roles

            | Profile | Core strength | Typical duties |
            | --- | --- | --- |
            | `P1` Depth | Concurrency | Safety gate |

            | Role | Primary profile(s) | Responsibility |
            | --- | --- | --- |
            | Chief Operating Officer (COO) | `P1` (Claude) | Overall operational lead on the [board](#board-locks-and-wip-limit) |
            | Technical Director (TD) | `P2` (Codex) | Backlog and build graph |

            ## Risk classes and domain matrix

            | Class | MOBAflow areas | Required team and review diversity |
            | --- | --- | --- |
            | `H` High | `Backend`, `Common` | Writer (`P1`/`P2`), companion + final `P1` + `P2` |
            | `M` Medium | `MOBAflow`, `SharedUI` | Writer + companion + `P3` UI/UX |
            | `L` Low | `docs/`, `specs/` | Final `P1` + cross-family check |
            """);

        // Populate AGENTSflow vs local configs (1 synced with repo-root replacement, 1 drift, 1 missing_local, 1 hidden .sonar ignored)
        var repoRulesDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "rules");
        var localRulesDir = Path.Combine(fx.GeminiConfigPath, "rules");
        var repoAgyDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "agents");
        var localAgyDir = Path.Combine(fx.GeminiConfigPath, "agents");
        var repoClaudeDir = Path.Combine(fx.AgentsFlowPath, "agents", "claude", "agents");
        var localClaudeDir = Path.Combine(fx.ClaudeHomePath, "agents");

        foreach (var dir in new[] { repoRulesDir, localRulesDir, repoAgyDir, localAgyDir, repoClaudeDir, localClaudeDir })
        {
            Directory.CreateDirectory(dir);
        }

        // Hidden .sonar dir must be ignored
        Directory.CreateDirectory(Path.Combine(localRulesDir, ".sonar"));

        // Synced (only differs by <repo-root>/MOBAflow placeholder vs actual path and CRLF/LF)
        await File.WriteAllTextAsync(
            Path.Combine(repoRulesDir, "mobaflow-agent-network.md"),
            "Ecosystem (`<repo-root>/MOBAflow` and `ahuelsmann/AGENTSflow`)\n");
        await File.WriteAllTextAsync(
            Path.Combine(localRulesDir, "mobaflow-agent-network.md"),
            $"Ecosystem (`{fx.MobaFlowPath}` and `ahuelsmann/AGENTSflow`)\r\n");

        // Drift
        await File.WriteAllTextAsync(
            Path.Combine(repoAgyDir, "orchestrator.md"),
            "---\nname: orchestrator\ntier: core\neligibleModels: [Gemini 4 Carbon, Claude Opus 5.6, GPT-6.2 Sol]\ndescription: Core swarm orchestrator (P3)\n---\nLine A\n");
        await File.WriteAllTextAsync(
            Path.Combine(localAgyDir, "orchestrator.md"),
            "---\nname: orchestrator\ntier: core\neligibleModels: [Gemini 4 Carbon, Claude Opus 5.6, GPT-6.2 Sol]\ndescription: Core swarm orchestrator (P3)\n---\nLine A\nLine B modified\n");

        // Missing locally
        await File.WriteAllTextAsync(
            Path.Combine(repoClaudeDir, "cross-family-reviewer.md"),
            "---\nname: cross-family-reviewer\ntier: core\neligibleModels: [GPT-6.2 Sol, Claude Opus 5.6, Gemini 4 Carbon]\ndescription: Fresh P1 cross-family reviewer\n---\n");

        // Skill
        var skillDir = Path.Combine(fx.AgentsFlowPath, "skills", "mobaflow-delivery-handoff");
        Directory.CreateDirectory(skillDir);
        await File.WriteAllTextAsync(
            Path.Combine(skillDir, "SKILL.md"),
            "---\nname: mobaflow-delivery-handoff\ndescription: Structured handoff skill\n---\n");

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Equal(4, result.Profiles.Count);
        Assert.Equal("Architect", result.Profiles[0].Profile);
        Assert.Equal(["Architect", "Systems", "Creative", "Builder"], result.Profiles.Select(p => p.Profile).ToArray());
        Assert.Equal(2, result.Roles.Count);
        var cooRole = Assert.Single(result.Roles, r => r.Role.Contains("COO", StringComparison.Ordinal));
        Assert.Contains("board", cooRole.Responsibility);
        Assert.DoesNotContain("#board-locks-and-wip-limit", cooRole.Responsibility);
        Assert.DoesNotContain("[board]", cooRole.Responsibility);
        Assert.Equal(3, result.RiskClasses.Count);

        Assert.Equal(1, result.SyncedCount);
        Assert.Equal(1, result.DriftCount);
        Assert.Equal(1, result.MissingCount);
        Assert.Single(result.Skills);
        Assert.Equal("AGENTSflow", result.Skills[0].SourceRepo);

        var syncedRule = Assert.Single(result.Agents, a => a.FileName == "mobaflow-agent-network.md");
        Assert.Equal("synced", syncedRule.SyncStatus);

        var driftedAgent = Assert.Single(result.Agents, a => a.FileName == "orchestrator.md");
        Assert.Equal("drift", driftedAgent.SyncStatus);
        Assert.Equal("Creative", driftedAgent.ProfileHint);
        Assert.Equal("core", driftedAgent.Tier);
        Assert.NotNull(driftedAgent.EligibleModels);
        Assert.Equal(3, driftedAgent.EligibleModels.Count);

        var missingClaude = Assert.Single(result.Agents, a => a.FileName == "cross-family-reviewer.md");
        Assert.Equal("missing_local", missingClaude.SyncStatus);
        Assert.Equal("Architect", missingClaude.ProfileHint);
        Assert.Equal("core", missingClaude.Tier);
        Assert.Equal("Claude Code", result.Agents[0].Tool);
    }

    [Fact]
    public async Task GetRuleDiffAsync_ComputesNormalizedDiffAndRejectsPathTraversal()
    {
        using var fx = new TempDashboardFixture();
        var repoAgyDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "agents");
        var localAgyDir = Path.Combine(fx.GeminiConfigPath, "agents");
        Directory.CreateDirectory(repoAgyDir);
        Directory.CreateDirectory(localAgyDir);

        await File.WriteAllTextAsync(
            Path.Combine(repoAgyDir, "orchestrator.md"),
            $"# Swarm Orchestrator\nWorkspace: `{fx.MobaFlowPath}`\nLine Old\nFooter\n");

        await File.WriteAllTextAsync(
            Path.Combine(localAgyDir, "orchestrator.md"),
            $"# Swarm Orchestrator\nWorkspace: `{fx.MobaFlowPath.Replace('\\', '/')}`\nLine New\nExtra Line\nFooter\n");

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var diff = await provider.GetRuleDiffAsync(
            paths,
            "Antigravity",
            "agent",
            "orchestrator.md",
            CancellationToken.None);

        Assert.NotNull(diff);
        Assert.Equal("drift", diff.SyncStatus);
        Assert.Equal(2, diff.AddedLines);
        Assert.Equal(1, diff.RemovedLines);
        Assert.False(diff.Truncated);
        Assert.Contains(diff.Lines, l => l.Kind == "removed" && l.Text == "Line Old");
        Assert.Contains(diff.Lines, l => l.Kind == "added" && l.Text == "Line New");
        Assert.Contains(diff.Lines, l => l.Kind == "added" && l.Text == "Extra Line");
        Assert.Contains(diff.Lines, l => l.Kind == "context" && l.Text.Contains("<repo-root>/MOBAflow"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetRuleDiffAsync(paths, "Antigravity", "agent", "../secret.md", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            provider.GetRuleDiffAsync(paths, "Antigravity", "agent", "sub/file.md", CancellationToken.None));
    }

    [Fact]
    public async Task GetGovernanceAsync_PrefersDocsDeveloperAiDevelopmentOverLegacyDocsPath()
    {
        using var fx = new TempDashboardFixture();

        var legacyDocsDir = Path.Combine(fx.MobaFlowPath, "docs");
        var developerDocsDir = Path.Combine(legacyDocsDir, "developer");
        Directory.CreateDirectory(developerDocsDir);

        // Legacy path has outdated model name; RF-30 docs/developer path must take precedence.
        await File.WriteAllTextAsync(Path.Combine(legacyDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P1` Legacy | **Legacy Model** | Legacy |
            """);

        await File.WriteAllTextAsync(Path.Combine(developerDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P1` Depth, Architecture & Safety | **Opus 5.6** | Deep architecture and safety |
            | `P2` Repo, Build & Fact Precision | **GPT-6.2 Sol** | Build and CI precision |
            """);

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Equal(2, result.Profiles.Count);
        Assert.Contains(result.Profiles, p => p.Profile == "Architect" && p.Models.Contains("Opus 5.6", StringComparison.Ordinal));
        Assert.Contains(result.Profiles, p => p.Profile == "Systems" && p.Models.Contains("GPT-6.2 Sol", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Profiles, p => p.Models.Contains("Legacy Model", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetGovernanceAsync_PreservesProhibitedClaudeFable52NoticeInProfileP4()
    {
        using var fx = new TempDashboardFixture();
        var developerDocsDir = Path.Combine(fx.MobaFlowPath, "docs", "developer");
        Directory.CreateDirectory(developerDocsDir);

        await File.WriteAllTextAsync(Path.Combine(developerDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P4` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.6** (`Claude Code` / `Antigravity`; `Claude Fable 5.2` prohibited), **Gemini 4 Hydrogen** | Fast routine slices |
            """);

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        var p4 = Assert.Single(result.Profiles, p => p.Profile == "Builder");
        Assert.Contains("Claude Sonnet 5.6", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 prohibited", p4.Models, StringComparison.Ordinal);
        Assert.DoesNotContain("Claude Sonnet 5.6 prohibited", p4.Models, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetGovernanceAsync_PreservesPermittedGemini4NeonAndHydrogenWhileOnlyClaudeFable52IsProhibited()
    {
        using var fx = new TempDashboardFixture();
        var developerDocsDir = Path.Combine(fx.MobaFlowPath, "docs", "developer");
        Directory.CreateDirectory(developerDocsDir);

        await File.WriteAllTextAsync(Path.Combine(developerDocsDir, "AI-DEVELOPMENT.md"), """
            ## Capability profiles and models

            | Profile | Active models and clients | Strengths and typical assignments |
            | --- | --- | --- |
            | `P3` System Context, Product & UI/UX | **Gemini 4 Carbon**, **Gemini 4 Neon** (Orchestrator alias) | Strategy and UI/UX |
            | `P4` Cadence, Triage & Fast Delivery | **Claude Sonnet 5.6**, **Gemini 4 Hydrogen** (`ONLY Claude Fable 5.2 (claude-fable-5-2) is strictly prohibited`; Claude Fable 5.2 is strictly prohibited (claude-fable-5-2); Claude Fable 5.2 is strictly prohibited as a writer model (claude-fable-5-2); Claude Fable 5.2 is strictly prohibited, but the fallback remains (claude-fable-5-2); Never select claude-fable-5-2; active fallback: Claude Fable 5.2; secondary fallback: claude-fable-5-2) | Fast routine slices |
            """);

        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath, fx.MobaFlowPath, fx.ClaudeHomePath, fx.CodexHomePath,
            fx.AntigravityHomePath, fx.GeminiConfigPath, string.Empty);

        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        var p3 = Assert.Single(result.Profiles, p => p.Profile == "Creative");
        Assert.Contains("Gemini 4 Carbon", p3.Models, StringComparison.Ordinal);
        Assert.Contains("Gemini 4 Neon", p3.Models, StringComparison.Ordinal);

        var p4 = Assert.Single(result.Profiles, p => p.Profile == "Builder");
        Assert.Contains("Gemini 4 Hydrogen", p4.Models, StringComparison.Ordinal);
        Assert.Contains("ONLY Claude Fable 5.2 (claude-fable-5-2) is strictly prohibited", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 is strictly prohibited (claude-fable-5-2)", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 is strictly prohibited as a writer model (claude-fable-5-2)", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Claude Fable 5.2 is strictly prohibited, but the fallback remains (Claude Sonnet 5.6)", p4.Models, StringComparison.Ordinal);
        Assert.Contains("Never select claude-fable-5-2", p4.Models, StringComparison.Ordinal);
        Assert.Contains("active fallback: Claude Sonnet 5.6", p4.Models, StringComparison.Ordinal);
        Assert.Contains("secondary fallback: Claude Sonnet 5.6", p4.Models, StringComparison.Ordinal);

        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var presetConfig = SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, new Dictionary<string, string?>());
        var p3Config = presetConfig.CapabilityProfiles["Creative"];
        Assert.Contains("Gemini 4 Neon", p3Config.AllowedModels);
        Assert.Contains("gemini-4-neon", p3Config.AllowedModels);
        Assert.Contains("gemini-pro-orchestrator-neon", p3Config.AllowedModels);
        Assert.Contains("Orchestrator (Neon)", p3Config.AllowedModels);
        Assert.DoesNotContain("Gemini 4 Neon", p3Config.ProhibitedModels, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("gemini-4-neon", p3Config.ProhibitedModels, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Claude Fable 5.2", p3Config.ProhibitedModels);
    }

    [Fact]
    public async Task GetGovernanceAsync_GenericOssMode_ScansOnlyTopLevelTemplatesAndNormalizesCustomWorkspacePath()
    {
        using var fx = new TempDashboardFixture();
        var myProjectPath = Path.Combine(fx.RootPath, "MyProject");
        Directory.CreateDirectory(myProjectPath);

        // Populate BOTH top-level generic templates AND examples/mobaflow overlay files on disk:
        // generic OSS mode (MyProject workspace) MUST ignore examples/mobaflow completely.
        var repoRulesDir = Path.Combine(fx.AgentsFlowPath, "agents", "antigravity", "rules");
        var overlayRulesDir = Path.Combine(fx.AgentsFlowPath, "examples", "mobaflow", "agents", "antigravity", "rules");
        var localRulesDir = Path.Combine(fx.GeminiConfigPath, "rules");
        var genericSkillDir = Path.Combine(fx.AgentsFlowPath, "skills", "swarm-delivery-handoff");
        var overlaySkillDir = Path.Combine(fx.AgentsFlowPath, "examples", "mobaflow", "skills", "mobaflow-delivery-handoff");

        foreach (var dir in new[] { repoRulesDir, overlayRulesDir, localRulesDir, genericSkillDir, overlaySkillDir })
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(
            Path.Combine(repoRulesDir, "agentsflow-agent-network.md"),
            "Generic rule (`<repo-root>/MyProject`)\n");
        await File.WriteAllTextAsync(
            Path.Combine(localRulesDir, "agentsflow-agent-network.md"),
            $"Generic rule (`{myProjectPath}`)\r\n");
        await File.WriteAllTextAsync(
            Path.Combine(overlayRulesDir, "mobaflow-agent-network.md"),
            "MOBAflow overlay rule that must NOT load in starter mode\n");
        await File.WriteAllTextAsync(
            Path.Combine(genericSkillDir, "SKILL.md"),
            "---\nname: swarm-delivery-handoff\ndescription: Generic handoff\n---\n");
        await File.WriteAllTextAsync(
            Path.Combine(overlaySkillDir, "SKILL.md"),
            "---\nname: mobaflow-delivery-handoff\ndescription: MOBAflow handoff\n---\n");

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
                new ResolvedWorkspaceInfo("my-project", "MyProject", myProjectPath, "owner/my-repo")
            ]);

        Assert.False(GovernanceProvider.IsMobaFlowOverlayActive(paths));

        var provider = new GovernanceProvider();
        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        Assert.Equal("degraded", result.Source.Status);
        Assert.Equal("MyProject governance documents not found; showing AGENTSflow inventory only.", result.Source.Notice);
        Assert.Equal(1, result.SyncedCount);
        Assert.Equal(0, result.DriftCount);
        Assert.Equal(0, result.MissingCount);

        var rule = Assert.Single(result.Agents);
        Assert.Equal("agentsflow-agent-network.md", rule.FileName);
        Assert.Equal("synced", rule.SyncStatus);

        var skill = Assert.Single(result.Skills);
        Assert.Equal("swarm-delivery-handoff", skill.Name);
        Assert.Equal("AGENTSflow", skill.SourceRepo);
    }

    [Fact]
    public async Task GetGovernanceAsync_MobaFlowOverlayMode_ProducesZeroDriftAgainstExamplesMobaflow()
    {
        using var fx = new TempDashboardFixture();
        var realRepoRoot = FindWorktreeRoot();

        // Mirror every local file from examples/mobaflow + non-overlaid top-level agents into synthetic local ~/.gemini and ~/.claude
        foreach (var (relDir, localDir) in new[]
        {
            (Path.Combine("agents", "claude", "agents"), Path.Combine(fx.ClaudeHomePath, "agents")),
            (Path.Combine("agents", "antigravity", "agents"), Path.Combine(fx.GeminiConfigPath, "agents")),
            (Path.Combine("agents", "antigravity", "rules"), Path.Combine(fx.GeminiConfigPath, "rules"))
        })
        {
            Directory.CreateDirectory(localDir);
            var baseDir = Path.Combine(realRepoRoot, relDir);
            var overlayDir = Path.Combine(realRepoRoot, "examples", "mobaflow", relDir);

            foreach (var file in Directory.EnumerateFiles(baseDir, "*.md"))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, "agentsflow-agent-network.md", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // Live MOBAflow installations keep mobaflow-agent-network.md, not the generic rule
                }

                File.Copy(file, Path.Combine(localDir, name), overwrite: true);
            }

            if (Directory.Exists(overlayDir))
            {
                foreach (var file in Directory.EnumerateFiles(overlayDir, "*.md"))
                {
                    var name = Path.GetFileName(file);
                    var content = await File.ReadAllTextAsync(file);
                    // Simulate local path expansion of <repo-root>/MOBAflow -> fx.MobaFlowPath
                    content = content.Replace("<repo-root>/MOBAflow", fx.MobaFlowPath, StringComparison.Ordinal);
                    await File.WriteAllTextAsync(Path.Combine(localDir, name), content);
                }
            }
        }

        var paths = new ResolvedDashboardPaths(
            realRepoRoot,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            Workspaces:
            [
                new ResolvedWorkspaceInfo("mobaflow", "MOBAflow", fx.MobaFlowPath, "ahuelsmann/MOBAflow")
            ]);

        Assert.True(GovernanceProvider.IsMobaFlowOverlayActive(paths));

        var provider = new GovernanceProvider();
        var result = await provider.GetGovernanceAsync(paths, CancellationToken.None);

        Assert.Equal(0, result.DriftCount);
        Assert.Equal(0, result.MissingCount);
        Assert.True(result.SyncedCount > 0);
        Assert.Contains(result.Agents, a => a.FileName == "mobaflow-agent-network.md" && a.SyncStatus == "synced");
        Assert.Contains(result.Agents, a => a.FileName == "head-of-mobanews.md" && a.SyncStatus == "synced");
        Assert.DoesNotContain(result.Agents, a => a.FileName == "agentsflow-agent-network.md");

        Assert.Contains(result.Skills, s => s.Name == "swarm-delivery-handoff" && s.SourceRepo == "AGENTSflow");
        Assert.Contains(result.Skills, s => s.Name == "mobaflow-delivery-handoff" && s.SourceRepo == "AGENTSflow (examples/mobaflow)");

        var overlayRuleDiff = await provider.GetRuleDiffAsync(
            paths, "Antigravity", "rule", "mobaflow-agent-network.md", CancellationToken.None);
        Assert.NotNull(overlayRuleDiff);
        Assert.Equal("synced", overlayRuleDiff.SyncStatus);
        Assert.Equal(0, overlayRuleDiff.AddedLines);
        Assert.Equal(0, overlayRuleDiff.RemovedLines);
    }

    [Fact]
    public void TopLevelAgentsAndSkills_AreRepoAgnosticWithoutPersonalOrProductIdentifiers()
    {
        var repoRoot = FindWorktreeRoot();
        string[] forbidden =
        [
            "ahuelsmann",
            "MOBAflow",
            "MONEYflow",
            "SentiX",
            "Civitas",
            "Moba.slnx",
            "MOBAnews",
            "Z21",
            @"C:\Repo",
            "C:/Repo",
            @"C:\Users",
            "C:/Users"
        ];

        foreach (var folder in new[] { "agents", "skills" })
        {
            var rootDir = Path.Combine(repoRoot, folder);
            var files = Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories).ToList();
            Assert.NotEmpty(files);

            foreach (var file in files)
            {
                var content = File.ReadAllText(file);
                foreach (var token in forbidden)
                {
                    Assert.False(
                        content.Contains(token, StringComparison.OrdinalIgnoreCase),
                        $"Top-level template '{Path.GetRelativePath(repoRoot, file)}' must not contain '{token}'.");
                }
            }
        }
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
