using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.SwarmBus.Core.Contracts;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// AGENTSflow #69: legacy workspace ids, GitHub slugs, <c>MOBADEV_*</c> variables and the
/// <c>%LOCALAPPDATA%\MOBAdev</c> data folder keep resolving after the rename.
/// </summary>
public sealed class AgentsFlowRenameCompatibilityTests
{
    [Theory]
    [InlineData("agentsflow", "agentsflow")]
    [InlineData(" AGENTSflow ", "agentsflow")]
    [InlineData("mobadev", "agentsflow")]
    [InlineData("AiSwarmX", "agentsflow")]
    [InlineData("moneyflow", "moneyflow")]
    [InlineData("SentiX", "moneyflow")]
    [InlineData("MOBAflow", "mobaflow")]
    [InlineData("custom-project", "custom-project")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void WorkspaceIdAliases_Normalize_MapsLegacyIds(string? input, string expected)
    {
        Assert.Equal(expected, WorkspaceIdAliases.Normalize(input));
    }

    [Theory]
    [InlineData("ahuelsmann/MOBAdev", "ahuelsmann/AGENTSflow")]
    [InlineData("ahuelsmann/AISwarmX", "ahuelsmann/AGENTSflow")]
    [InlineData("AHUELSMANN/sentix", "ahuelsmann/MONEYflow")]
    [InlineData("ahuelsmann/AGENTSflow", "ahuelsmann/AGENTSflow")]
    [InlineData("ahuelsmann/MOBAflow", "ahuelsmann/MOBAflow")]
    public void WorkspaceIdAliases_MapGitHubRepository_MapsRenamedRepositories(string input, string expected)
    {
        Assert.Equal(expected, WorkspaceIdAliases.MapGitHubRepository(input));
    }

    [Fact]
    public void WorkspaceIdAliases_LegacyCheckoutFolders()
    {
        Assert.Equal(["MOBAdev", "AiSwarmX"], WorkspaceIdAliases.GetLegacyCheckoutFolderNames("AGENTSflow"));
        Assert.Equal(["SentiX"], WorkspaceIdAliases.GetLegacyCheckoutFolderNames("moneyflow"));
        Assert.Empty(WorkspaceIdAliases.GetLegacyCheckoutFolderNames("MOBAflow"));
    }

    [Fact]
    public void DashboardOptions_ResolveWithSwarmConfig_HonorsDeprecatedMobaDevVariables()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");
        var env = new Dictionary<string, string?>
        {
            ["MOBADEV_SWARM_CONFIG"] = presetPath,
            ["MOBADEV_SWARM_WORKSPACE"] = "agentsflow",
            ["SWARM_REPOS_ROOT"] = Path.Combine(Path.GetTempPath(), "synthetic-legacy-env-repos"),
            ["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "synthetic-legacy-env-appdata"),
        };

        var resolved = new DashboardOptions().ResolveWithSwarmConfig(env);
        Assert.Equal(presetPath, resolved.SwarmConfigPath);
        Assert.Equal("agentsflow", resolved.WorkspaceId);
        Assert.Equal("ahuelsmann/AGENTSflow", resolved.GitHubRepository);

        // The new variable wins over the deprecated one.
        env["AGENTSFLOW_SWARM_WORKSPACE"] = "moneyflow";
        Assert.Equal("moneyflow", new DashboardOptions().ResolveWithSwarmConfig(env).WorkspaceId);
    }

    [Fact]
    public void SwarmWorkspaceConfigLoader_ExpandsAgentsFlowPlaceholdersFromLegacyVariablesAndKeepsLegacyBusDb()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");
        var localAppData = Directory.CreateTempSubdirectory("agentsflow-legacy-appdata-").FullName;
        try
        {
            var legacyDb = Path.Combine(localAppData, "MOBAdev", "swarm-bus-v2.db");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyDb)!);
            File.WriteAllText(legacyDb, string.Empty);

            var env = new Dictionary<string, string?>
            {
                ["SWARM_REPOS_ROOT"] = Path.Combine(Path.GetTempPath(), "synthetic-legacy-repos"),
                ["LOCALAPPDATA"] = localAppData,
                ["MOBADEV_CODEX_THREAD_ID"] = "legacy-thread",
                ["MOBADEV_ANTIGRAVITY_ENDPOINT"] = "http://127.0.0.1:4243",
            };

            var config = SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, env);
            Assert.Equal("legacy-thread", config.StandingAgents.Single(a => a.Id == "codex").WakeAdapter.ThreadIdOrEnv);
            Assert.Equal(
                "http://127.0.0.1:4243",
                config.StandingAgents.Single(a => a.Id == "antigravity-gemini").WakeAdapter.EndpointOrEnv);

            // Only the legacy data folder holds the live bus DB -> keep using it.
            Assert.Equal(Path.GetFullPath(legacyDb), config.Bus.DbPath);

            // Once migrated, the AGENTSflow data folder wins.
            var currentDb = Path.Combine(localAppData, "AGENTSflow", "swarm-bus-v2.db");
            Directory.CreateDirectory(Path.GetDirectoryName(currentDb)!);
            File.WriteAllText(currentDb, string.Empty);
            Assert.Equal(Path.GetFullPath(currentDb), SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, env).Bus.DbPath);
        }
        finally
        {
            Directory.Delete(localAppData, recursive: true);
        }
    }

    [Theory]
    [InlineData("Kanban", true)]
    [InlineData("AGENTSflow Kanban", true)]
    [InlineData(" MONEYflow kanban ", true)]
    [InlineData("Kanban Archive", false)]
    [InlineData("Roadmap", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void PipelineProvider_RecognizesRenamedKanbanBoards(string? title, bool expected)
    {
        Assert.Equal(expected, AGENTSflow.Dashboard.Api.Providers.PipelineProvider.IsKanbanProjectTitle(title));
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "schemas", "swarm.config.schema.json")) &&
                File.Exists(Path.Combine(current.FullName, "presets", "mobaflow.swarm.json")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repo root.");
    }
}
