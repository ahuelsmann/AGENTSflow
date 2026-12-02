using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// AGENTSflow #69 Round 2: legacy workspace ids against the preset, symmetric <c>${MOBADEV_*}</c> placeholder
/// expansion, deterministic Kanban status selection and <c>AGENTSFLOW_DASHBOARD__*</c> environment binding.
/// </summary>
public sealed class AgentsFlowRenameRound2Tests
{
    [Theory]
    [InlineData("mobadev", "agentsflow", "ahuelsmann/AGENTSflow")]
    [InlineData("aiswarmx", "agentsflow", "ahuelsmann/AGENTSflow")]
    [InlineData("sentix", "moneyflow", "ahuelsmann/MONEYflow")]
    public void DashboardOptions_ResolveWithSwarmConfig_MapsLegacyWorkspaceIdsToPresetWorkspaces(
        string legacyWorkspaceId,
        string expectedPresetWorkspaceId,
        string expectedRepository)
    {
        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var env = new Dictionary<string, string?>
        {
            ["MOBADEV_SWARM_CONFIG"] = presetPath,
            ["MOBADEV_SWARM_WORKSPACE"] = legacyWorkspaceId,
            ["SWARM_REPOS_ROOT"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-repos"),
            ["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-appdata"),
        };

        var resolved = new DashboardOptions().ResolveWithSwarmConfig(env);

        Assert.Equal(expectedRepository, resolved.GitHubRepository);
        var config = SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, env);
        Assert.Equal(expectedPresetWorkspaceId, config.GetWorkspace(legacyWorkspaceId).Id);
    }

    [Fact]
    public void SwarmConfig_GetWorkspace_PrefersExactIdOverAlias()
    {
        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var env = new Dictionary<string, string?>
        {
            ["SWARM_REPOS_ROOT"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-repos"),
            ["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-appdata"),
        };
        var config = SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, env);

        Assert.Equal("agentsflow", config.GetWorkspace("AGENTSflow").Id);
        Assert.Equal("mobaflow", config.GetWorkspace("mobaflow").Id);
        Assert.Throws<SwarmConfigValidationException>(() => config.GetWorkspace("unknown-project"));
    }

    [Fact]
    public void SwarmWorkspaceConfigLoader_ExpandsLegacyMobaDevPlaceholdersFromCurrentVariables()
    {
        var presetPath = Path.Combine(FindWorktreeRoot(), "presets", "mobaflow.swarm.json");
        var tempDir = Directory.CreateTempSubdirectory("agentsflow-legacy-placeholder-").FullName;
        try
        {
            var legacyPresetPath = Path.Combine(tempDir, "legacy.swarm.json");
            File.WriteAllText(
                legacyPresetPath,
                File.ReadAllText(presetPath).Replace("${AGENTSFLOW_CODEX_THREAD_ID}", "${MOBADEV_CODEX_THREAD_ID}", StringComparison.Ordinal));

            var env = new Dictionary<string, string?>
            {
                ["SWARM_REPOS_ROOT"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-repos"),
                ["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "synthetic-round2-appdata"),
                ["AGENTSFLOW_CODEX_THREAD_ID"] = "current-thread",
            };

            // ${MOBADEV_*} falls back to the current AGENTSFLOW_* variable ...
            var config = SwarmWorkspaceConfigLoader.LoadFromFile(legacyPresetPath, env);
            Assert.Equal("current-thread", CodexThread(config));

            // ... while a set MOBADEV_* variable still wins for its own placeholder.
            env["MOBADEV_CODEX_THREAD_ID"] = "legacy-thread";
            Assert.Equal("legacy-thread", CodexThread(SwarmWorkspaceConfigLoader.LoadFromFile(legacyPresetPath, env)));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        static string? CodexThread(SwarmConfig config) =>
            config.StandingAgents.Single(a => a.Id == "codex").WakeAdapter.ThreadIdOrEnv;
    }

    [Theory]
    [InlineData("ahuelsmann/AGENTSflow", "In review")]
    [InlineData("ahuelsmann/MOBAdev", "In review")]
    [InlineData("ahuelsmann/MONEYflow", "In progress")]
    public void ExtractInlineProjectStatus_PrefersExactProductKanbanIndependentOfBoardOrder(string repository, string expected)
    {
        var boards = new[]
        {
            """{ "title": "Roadmap", "status": { "name": "Backlog" } }""",
            """{ "title": "MONEYflow Kanban", "status": { "name": "In progress" } }""",
            """{ "title": "Kanban", "status": { "name": "Ready" } }""",
            """{ "title": "AGENTSflow Kanban", "status": { "name": "In review" } }""",
        };

        Assert.Equal(expected, ExtractStatus(boards, repository));
        Assert.Equal(expected, ExtractStatus(boards.Reverse(), repository));
    }

    [Fact]
    public void ExtractInlineProjectStatus_RanksGenericKanbanDeterministically()
    {
        var boards = new[]
        {
            """{ "title": "Roadmap", "status": { "name": "Backlog" } }""",
            """{ "title": "Zeta Kanban", "status": { "name": "Done" } }""",
            """{ "title": "Alpha Kanban", "status": { "name": "In progress" } }""",
        };

        Assert.Equal("In progress", ExtractStatus(boards, "ahuelsmann/MOBAflow"));
        Assert.Equal("In progress", ExtractStatus(boards.Reverse(), "ahuelsmann/MOBAflow"));

        var withPlainKanban = boards.Append("""{ "title": "Kanban", "status": { "name": "Ready" } }""").ToArray();
        Assert.Equal("Ready", ExtractStatus(withPlainKanban, "ahuelsmann/MOBAflow"));
        Assert.Equal("Ready", ExtractStatus(withPlainKanban.Reverse(), "ahuelsmann/MOBAflow"));

        Assert.Equal("Backlog", ExtractStatus(["""{ "title": "Roadmap", "status": { "name": "Backlog" } }"""], "ahuelsmann/MOBAflow"));
        Assert.Null(ExtractStatus([], "ahuelsmann/MOBAflow"));
    }

    [Fact]
    public async Task Program_BindsAgentsFlowDashboardEnvironmentVariables()
    {
        const string currentKey = "AGENTSFLOW_DASHBOARD__Round2BindingProbe";
        const string legacyKey = "MOBADEV_DASHBOARD__Round2LegacyBindingProbe";
        const string bothCurrentKey = "AGENTSFLOW_DASHBOARD__Round2PrecedenceProbe";
        const string bothLegacyKey = "MOBADEV_DASHBOARD__Round2PrecedenceProbe";
        Environment.SetEnvironmentVariable(currentKey, "current");
        Environment.SetEnvironmentVariable(legacyKey, "legacy");
        Environment.SetEnvironmentVariable(bothCurrentKey, "current-wins");
        Environment.SetEnvironmentVariable(bothLegacyKey, "legacy-loses");
        try
        {
            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));

            var configuration = factory.Services.GetRequiredService<IConfiguration>();
            Assert.Equal("current", configuration["Dashboard:Round2BindingProbe"]);
            Assert.Equal("legacy", configuration["Dashboard:Round2LegacyBindingProbe"]);
            Assert.Equal("current-wins", configuration["Dashboard:Round2PrecedenceProbe"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(currentKey, null);
            Environment.SetEnvironmentVariable(legacyKey, null);
            Environment.SetEnvironmentVariable(bothCurrentKey, null);
            Environment.SetEnvironmentVariable(bothLegacyKey, null);
        }
    }

    private static string? ExtractStatus(IEnumerable<string> boards, string repository)
    {
        using var doc = JsonDocument.Parse($$"""{ "projectItems": [{{string.Join(",", boards)}}] }""");
        return PipelineProvider.ExtractInlineProjectStatus(doc.RootElement, repository);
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
