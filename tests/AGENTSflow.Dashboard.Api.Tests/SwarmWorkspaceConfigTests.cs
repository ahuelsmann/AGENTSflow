using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using AGENTSflow.Dashboard.Api.Configuration;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed partial class SwarmWorkspaceConfigTests
{
    [Fact]
    public void LoadFromFile_LoadsPresetConfigWithMultiProjectWorkspacesProfilesAndAgents()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");

        var config = SwarmWorkspaceConfigLoader.LoadFromFile(
            presetPath,
            new Dictionary<string, string?>());

        Assert.Equal("1.0", config.SchemaVersion);
        Assert.False(string.IsNullOrWhiteSpace(config.SwarmName));
        Assert.Equal("mobaflow", config.DefaultWorkspaceId);
        Assert.Equal(repoRoot, config.BaseDirectory);

        Assert.Equal(5, config.Workspaces.Count);
        var nucleora = config.GetWorkspace("nucleora");
        Assert.Equal("Nucleora", nucleora.DisplayName);
        Assert.Equal("ahuelsmann/Nucleora", nucleora.GitHubRepository);
        Assert.Equal("ahuelsmann", nucleora.GitHubProjectOwner);
        Assert.Equal(0, nucleora.GitHubProjectNumber);
        Assert.Equal(3, nucleora.CodeWipLimit);
        Assert.Equal(["docs/", "CHANGELOG.md"], nucleora.LowRiskDocPrefixes);

        var civitas = config.GetWorkspace("civitas");
        Assert.Equal("Civitas", civitas.DisplayName);
        Assert.Equal("ahuelsmann/Civitas", civitas.GitHubRepository);
        Assert.Equal("ahuelsmann", civitas.GitHubProjectOwner);
        Assert.Equal(6, civitas.GitHubProjectNumber);
        Assert.Equal(3, civitas.CodeWipLimit);
        Assert.Equal(["docs/", "specs/", "plans/"], civitas.LowRiskDocPrefixes);
        var moneyFlow = config.GetWorkspace("moneyflow");
        Assert.Equal("ahuelsmann/MONEYflow", moneyFlow.GitHubRepository);
        Assert.Equal(4, moneyFlow.GitHubProjectNumber);

        var mobaFlow = config.GetWorkspace();
        Assert.Equal("mobaflow", mobaFlow.Id);
        Assert.Equal("ahuelsmann/MOBAflow", mobaFlow.GitHubRepository);
        Assert.Equal("ahuelsmann", mobaFlow.GitHubProjectOwner);
        Assert.Equal(1, mobaFlow.GitHubProjectNumber);
        Assert.Equal(3, mobaFlow.CodeWipLimit);
        Assert.Equal(["docs/", "specs/", "plans/"], mobaFlow.LowRiskDocPrefixes);
        Assert.Equal(Path.Combine(repoRoot, "scripts", "Invoke-RepoHygiene.ps1"), mobaFlow.Scripts?.Hygiene);
        Assert.Equal(Path.Combine(repoRoot, "scripts", "Invoke-SwarmWatchdog.ps1"), mobaFlow.Scripts?.Watchdog);
        Assert.True(File.Exists(mobaFlow.Scripts?.Hygiene));
        Assert.True(File.Exists(mobaFlow.Scripts?.Watchdog));

        var agentsFlow = config.GetWorkspace("agentsflow");
        Assert.Equal("agentsflow", agentsFlow.Id);
        Assert.Equal("ahuelsmann/AGENTSflow", agentsFlow.GitHubRepository);
        Assert.Equal("ahuelsmann", agentsFlow.GitHubProjectOwner);
        Assert.Equal(5, agentsFlow.GitHubProjectNumber);
        Assert.Equal(2, agentsFlow.CodeWipLimit);
        Assert.Equal(["docs/", "schemas/", "presets/", "CHANGELOG.md"], agentsFlow.LowRiskDocPrefixes);

        Assert.Equal(4, config.CapabilityProfiles.Count);
        foreach (var profileKey in new[] { "Architect", "Systems", "Creative", "Builder" })
        {
            Assert.True(config.CapabilityProfiles.TryGetValue(profileKey, out var profile));
            Assert.NotNull(profile);
            Assert.NotEmpty(profile.AllowedModels);
            Assert.Contains("Claude Fable 5.2", profile.ProhibitedModels);
            Assert.Contains("claude-fable-5-2", profile.ProhibitedModels);
        }

        Assert.Equal(4, config.StandingAgents.Count);
        Assert.Contains(config.StandingAgents, a => a.Id == "claude-opus" && a.Family == "claude" && a.Profile == "Architect" && a.WakeAdapter.Kind == "claude-ephemeral");
        Assert.Contains(config.StandingAgents, a => a.Id == "codex" && a.Family == "openai" && a.Profile == "Systems" && a.WakeAdapter.Kind == "codex-queue");
        Assert.Contains(config.StandingAgents, a => a.Id == "antigravity-gemini" && a.Family == "gemini" && a.Profile == "Creative" && a.WakeAdapter.Kind == "antigravity-http");
        Assert.Contains(config.StandingAgents, a => a.Id == "antigravity-opus" && a.Family == "claude" && a.Profile == "Architect" && a.WakeAdapter.Kind == "antigravity-http");

        Assert.True(config.Bus.LockTtlMinutes >= 5);
        Assert.Equal("http://127.0.0.1:5179", config.Dashboard.BindUrl);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Web", "dist")),
            config.Dashboard.StaticWebRootPath);
    }

    [Fact]
    public void LoadFromFile_LoadsGenericStarterPresetWithSingleWorkspaceAndPlaceholders()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "starter.swarm.json");
        var reposRoot = Path.Combine(Path.GetTempPath(), "swarm-starter-repos");

        var config = SwarmWorkspaceConfigLoader.LoadFromFile(
            presetPath,
            new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = reposRoot });

        Assert.Equal("1.0", config.SchemaVersion);
        Assert.Equal("my-project", config.DefaultWorkspaceId);
        Assert.Equal(repoRoot, config.BaseDirectory);

        var workspace = Assert.Single(config.Workspaces);
        Assert.Same(workspace, config.GetWorkspace());
        Assert.Equal("owner/my-repo", workspace.GitHubRepository);
        Assert.Equal("owner", workspace.GitHubProjectOwner);
        Assert.Equal(Path.GetFullPath(Path.Combine(reposRoot, "MyProject")), Path.GetFullPath(workspace.RepoPath));
        // The starter preset must never point at automation scripts tailored to another repository.
        Assert.Null(workspace.Scripts);

        Assert.Equal(4, config.CapabilityProfiles.Count);
        foreach (var profile in config.CapabilityProfiles.Values)
        {
            Assert.NotEmpty(profile.AllowedModels);
            Assert.Contains("Claude Fable 5.2", profile.ProhibitedModels);
            Assert.Contains("claude-fable-5-2", profile.ProhibitedModels);
        }

        Assert.NotEmpty(config.StandingAgents);
        Assert.Equal("http://127.0.0.1:5179", config.Dashboard.BindUrl);

        var options = config.ToDashboardOptions();
        Assert.Equal("owner/my-repo", options.GitHubRepository);
        Assert.Equal("owner", options.GitHubProjectOwner);
    }

    [Theory]
    [InlineData("presets/mobaflow.swarm.json")]
    [InlineData("presets/starter.swarm.json")]
    public void Schema_StructuralPropertiesMatchPresetConfig(string presetRelativePath)
    {
        var repoRoot = FindWorktreeRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "swarm.config.schema.json");
        var presetPath = Path.Combine(repoRoot, presetRelativePath.Replace('/', Path.DirectorySeparatorChar));

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        using var presetDoc = JsonDocument.Parse(File.ReadAllText(presetPath));

        var schemaRoot = schemaDoc.RootElement;
        var presetRoot = presetDoc.RootElement;

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schemaRoot.GetProperty("$schema").GetString());
        AssertObjectMatchesSchema(presetRoot, schemaRoot);

        // Workspaces array items
        var workspaceSchema = schemaRoot.GetProperty("properties").GetProperty("workspaces").GetProperty("items");
        var scriptsSchema = workspaceSchema.GetProperty("properties").GetProperty("scripts");
        foreach (var workspace in presetRoot.GetProperty("workspaces").EnumerateArray())
        {
            AssertObjectMatchesSchema(workspace, workspaceSchema);
            if (workspace.TryGetProperty("scripts", out var scripts))
            {
                AssertObjectMatchesSchema(scripts, scriptsSchema);
            }
        }

        // Capability profiles P1-P4
        var profilesSchema = schemaRoot.GetProperty("properties").GetProperty("capabilityProfiles");
        var profileDefSchema = schemaRoot.GetProperty("$defs").GetProperty("capabilityProfile");
        var presetProfiles = presetRoot.GetProperty("capabilityProfiles");
        AssertObjectMatchesSchema(presetProfiles, profilesSchema);
        foreach (var profileProp in presetProfiles.EnumerateObject())
        {
            AssertObjectMatchesSchema(profileProp.Value, profileDefSchema);
        }

        // Standing agents and wakeAdapter
        var agentSchema = schemaRoot.GetProperty("properties").GetProperty("standingAgents").GetProperty("items");
        var wakeAdapterSchema = agentSchema.GetProperty("properties").GetProperty("wakeAdapter");
        foreach (var agent in presetRoot.GetProperty("standingAgents").EnumerateArray())
        {
            AssertObjectMatchesSchema(agent, agentSchema);
            AssertObjectMatchesSchema(agent.GetProperty("wakeAdapter"), wakeAdapterSchema);
        }

        // Bus and dashboard sections
        AssertObjectMatchesSchema(presetRoot.GetProperty("bus"), schemaRoot.GetProperty("properties").GetProperty("bus"));
        AssertObjectMatchesSchema(presetRoot.GetProperty("dashboard"), schemaRoot.GetProperty("properties").GetProperty("dashboard"));
    }

    [Theory]
    [InlineData("presets/starter.swarm.json")]
    [InlineData("CONTRIBUTING.md")]
    [InlineData("SECURITY.md")]
    [InlineData("CODE_OF_CONDUCT.md")]
    [InlineData(".github/ISSUE_TEMPLATE/bug_report.yml")]
    [InlineData(".github/ISSUE_TEMPLATE/feature_request.yml")]
    [InlineData(".github/ISSUE_TEMPLATE/config.yml")]
    public void OpenSourceArtifacts_DoNotContainPersonalHandlesOrLocalPaths(string relativePath)
    {
        var repoRoot = FindWorktreeRoot();
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected open-source artifact '{relativePath}' to exist.");
        var content = File.ReadAllText(fullPath);
        Assert.False(string.IsNullOrWhiteSpace(content), $"Open-source artifact '{relativePath}' must not be empty.");

        string[] forbidden =
        [
            "ahuelsmann",
            "andre",
            @"C:\Repo",
            "C:/Repo",
            @"C:\Users\",
            // JSON-escaped Windows paths as they appear inside presets and templates.
            @"C:\\Repo",
            @"C:\\Users\\",
            "/Users/",
            "/home/",
            "152.53."
        ];

        foreach (var token in forbidden)
        {
            Assert.False(
                content.Contains(token, StringComparison.OrdinalIgnoreCase),
                $"Open-source artifact '{relativePath}' must not contain personal handle or local path '{token}'.");
        }

        Assert.DoesNotMatch(GuidPatternRegex(), content);
    }

    [Theory]
    [InlineData("presets/mobaflow.swarm.json")]
    [InlineData("presets/starter.swarm.json")]
    [InlineData("schemas/swarm.config.schema.json")]
    public void RepositoryArtifacts_DoNotContainPersonalPathsOrGuidLiterals(string relativePath)
    {
        var repoRoot = FindWorktreeRoot();
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var content = File.ReadAllText(fullPath);

        Assert.DoesNotContain(@"C:\Users\", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\\Users\\", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/Users/", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/home/", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(GuidPatternRegex(), content);
    }

    [Fact]
    public void LoadFromFile_ExpandsEnvironmentVariablesAndSwitchesWorkspacesToDashboardOptions()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");

        var rootFake = Path.Combine(Path.GetTempPath(), "synthetic-repos");
        var localAppFake = Path.Combine(Path.GetTempPath(), "synthetic-localappdata");
        var env = new Dictionary<string, string?>
        {
            ["SWARM_REPOS_ROOT"] = rootFake,
            ["LOCALAPPDATA"] = localAppFake,
            ["AGENTSFLOW_CODEX_THREAD_ID"] = "thread-test-123",
            ["AGENTSFLOW_CODEX_EXE"] = "codex.exe",
            ["AGENTSFLOW_CLAUDE_EXE"] = "claude.exe",
            ["AGENTSFLOW_ANTIGRAVITY_ENDPOINT"] = "http://127.0.0.1:4242"
        };

        var config = SwarmWorkspaceConfigLoader.LoadFromFile(presetPath, env);

        var mobaFlow = config.GetWorkspace("mobaflow");
        var agentsFlow = config.GetWorkspace("agentsflow");
        Assert.Equal(Path.GetFullPath($"{rootFake}/MOBAflow"), mobaFlow.RepoPath);
        Assert.Equal(Path.GetFullPath($"{rootFake}/AGENTSflow"), agentsFlow.RepoPath);
        Assert.Equal(Path.GetFullPath($"{localAppFake}/AGENTSflow/swarm-bus-v2.db"), config.Bus.DbPath);

        var codex = config.StandingAgents.Single(a => a.Id == "codex");
        Assert.Equal("thread-test-123", codex.WakeAdapter.ThreadIdOrEnv);
        Assert.Equal("codex.exe", codex.WakeAdapter.ExecutableOrEnv);
        Assert.Equal("http://127.0.0.1:4242", config.StandingAgents.Single(a => a.Id == "antigravity-gemini").WakeAdapter.EndpointOrEnv);

        var agentsFlowOptions = config.ToDashboardOptions("agentsflow");
        Assert.Equal("http://127.0.0.1:5179", agentsFlowOptions.BindUrl);
        Assert.Equal("ahuelsmann/AGENTSflow", agentsFlowOptions.GitHubRepository);
        Assert.Equal("ahuelsmann", agentsFlowOptions.GitHubProjectOwner);
        Assert.Equal(5, agentsFlowOptions.GitHubProjectNumber);
        Assert.Equal(repoRoot, agentsFlowOptions.AgentsFlowRepoPath);
        Assert.Equal(agentsFlow.RepoPath, agentsFlowOptions.MobaFlowRepoPath);
        Assert.Equal(config.Bus.DbPath, agentsFlowOptions.SwarmBusDbPath);
        Assert.Equal(8, agentsFlowOptions.LocalCacheTtlSeconds);
        Assert.Equal(45, agentsFlowOptions.GitHubCacheTtlSeconds);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Web", "dist")),
            agentsFlowOptions.StaticWebRootPath);

        var defaultOptions = config.ToDashboardOptions();
        Assert.Equal("ahuelsmann/MOBAflow", defaultOptions.GitHubRepository);
        Assert.Equal(mobaFlow.RepoPath, defaultOptions.MobaFlowRepoPath);
    }

    [Fact]
    public void ToDashboardOptions_ArbitraryThirdWorkspaceMapsSelectedRepoPath()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));
        var customJson = presetJson.Replace(
            "\"id\": \"agentsflow\"",
            "\"id\": \"third-app\"")
            .Replace(
            "\"repoPath\": \"${SWARM_REPOS_ROOT}/AGENTSflow\"",
            "\"repoPath\": \"${SWARM_REPOS_ROOT}/ThirdApp\"")
            .Replace(
            "\"githubRepository\": \"ahuelsmann/AGENTSflow\"",
            "\"githubRepository\": \"ahuelsmann/ThirdApp\"");

        var rootFake = Path.Combine(Path.GetTempPath(), "synthetic-repos-third");
        var env = new Dictionary<string, string?>
        {
            ["SWARM_REPOS_ROOT"] = rootFake,
            ["LOCALAPPDATA"] = Path.Combine(Path.GetTempPath(), "synthetic-localappdata-third")
        };

        var config = SwarmWorkspaceConfigLoader.Parse(customJson, repoRoot, env);
        var options = config.ToDashboardOptions("third-app");

        Assert.Equal("ahuelsmann/ThirdApp", options.GitHubRepository);
        Assert.Equal(Path.GetFullPath($"{rootFake}/ThirdApp"), options.MobaFlowRepoPath);
        Assert.Equal(repoRoot, options.AgentsFlowRepoPath);
    }

    [Fact]
    public void Parse_DoesNotExpandDisallowedMetadataFields()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));
        var modified = presetJson.Replace(
            "\"swarmName\": \"MOBAflow Agent Swarm\"",
            "\"swarmName\": \"${UNEXPANDED_SWARM_NAME}\"");

        var config = SwarmWorkspaceConfigLoader.Parse(
            modified,
            repoRoot,
            new Dictionary<string, string?> { ["UNEXPANDED_SWARM_NAME"] = "ShouldNotExpand" });

        Assert.Equal("${UNEXPANDED_SWARM_NAME}", config.SwarmName);
    }

    [Theory]
    [InlineData("\"defaultWorkspaceId\": \"mobaflow\"", "\"defaultWorkspaceId\": \"unknown-ws\"")]
    [InlineData("\"defaultWorkspaceId\": \"mobaflow\"", "\"defaultWorkspaceId\": \"\"")]
    [InlineData("\"id\": \"agentsflow\"", "\"id\": \"mobaflow\"")]
    [InlineData("\"githubRepository\": \"ahuelsmann/AGENTSflow\"", "\"githubRepository\": \"not-a-repo-slug\"")]
    [InlineData("\"bindUrl\": \"http://127.0.0.1:5179\"", "\"bindUrl\": \"http://0.0.0.0:5179\"")]
    [InlineData("\"bindUrl\": \"http://127.0.0.1:5179\"", "\"bindUrl\": \"${UNRESOLVED_BIND_URL}\"")]
    [InlineData("\"schemaVersion\": \"1.0\"", "\"schemaVersion\": \"2.0\"")]
    [InlineData("\"codeWipLimit\": 3", "\"codeWipLimit\": 0")]
    [InlineData("\"codeWipLimit\": 3", "\"codeWipLimit\": 11")]
    [InlineData("\"lockTtlMinutes\": 30", "\"lockTtlMinutes\": 4")]
    [InlineData("\"swarmName\": \"MOBAflow Agent Swarm\"", "\"SwarmName\": \"MOBAflow Agent Swarm\"")]
    [InlineData("\"swarmName\": \"MOBAflow Agent Swarm\"", "\"swarmName\": \"MOBAflow Agent Swarm\", \"unexpectedProp\": true")]
    [InlineData("\"Builder\": {", "\"Builder_removed\": {")]
    [InlineData("\"Opus 5.5\"", "\"Claude Fable 5.2\"")]
    [InlineData("\"claude-fable-5-2\"", "\"claude-other-model\"")]
    [InlineData("\"repoPath\": \"${SWARM_REPOS_ROOT}/AGENTSflow\"", "\"repoPath\": \"../escape/AGENTSflow\"")]
    [InlineData("\"dbPath\": \"${LOCALAPPDATA}/AGENTSflow/swarm-bus-v2.db\"", "\"dbPath\": \"sub/../../swarm-bus.db\"")]
    [InlineData("\"staticWebRootPath\": \"src/AGENTSflow.Dashboard.Web/dist\"", "\"staticWebRootPath\": \"../outside/dist\"")]
    [InlineData("\"hygiene\": \"scripts/Invoke-RepoHygiene.ps1\"", "\"hygiene\": \"../../evil.ps1\"")]
    [InlineData("\"threadIdOrEnv\": \"${AGENTSFLOW_CODEX_THREAD_ID}\"", "\"threadIdOrEnv\": \"\"")]
    [InlineData("\"endpointOrEnv\": \"${AGENTSFLOW_ANTIGRAVITY_ENDPOINT}\"", "\"endpointOrEnv\": \"http://192.168.1.50:4242\"")]
    public void Parse_ThrowsValidationExceptionOnInvalidReplacement(string target, string replacement)
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));
        var invalidJson = presetJson.Replace(target, replacement);

        Assert.NotEqual(presetJson, invalidJson);
        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(invalidJson, repoRoot, new Dictionary<string, string?>()));
    }

    [Fact]
    public void Parse_ThrowsValidationExceptionOnExpandedNonLoopbackBindUrlAndOverlappingModels()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));

        var envBindJson = presetJson.Replace("\"bindUrl\": \"http://127.0.0.1:5179\"", "\"bindUrl\": \"${TEST_BIND_URL}\"");
        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(
                envBindJson,
                repoRoot,
                new Dictionary<string, string?> { ["TEST_BIND_URL"] = "http://0.0.0.0:5179" }));

        var overlapJson = presetJson.Replace(
            "\"prohibitedModels\": [\n        \"Claude Fable 5.2\",",
            "\"prohibitedModels\": [\n        \"Opus 5.5\",\n        \"Claude Fable 5.2\",")
            .Replace(
            "\"prohibitedModels\": [\r\n        \"Claude Fable 5.2\",",
            "\"prohibitedModels\": [\r\n        \"Opus 5.5\",\r\n        \"Claude Fable 5.2\",");

        Assert.NotEqual(presetJson, overlapJson);
        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(overlapJson, repoRoot, new Dictionary<string, string?>()));
    }

    [Fact]
    public void DashboardOptions_ResolveWithSwarmConfig_SupportsExplicitPathEnvSwitchingAndOverrides()
    {
        var repoRoot = FindWorktreeRoot();
        var presetPath = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json");
        var syntheticRepos = Path.Combine(Path.GetTempPath(), "synthetic-slice2-repos");
        var syntheticAppData = Path.Combine(Path.GetTempPath(), "synthetic-slice2-appdata");

        var env = new Dictionary<string, string?>
        {
            ["AGENTSFLOW_SWARM_CONFIG"] = presetPath,
            ["AGENTSFLOW_SWARM_WORKSPACE"] = "agentsflow",
            ["SWARM_REPOS_ROOT"] = syntheticRepos,
            ["LOCALAPPDATA"] = syntheticAppData
        };

        var resolvedFromEnv = new DashboardOptions().ResolveWithSwarmConfig(env);
        Assert.Equal(presetPath, resolvedFromEnv.SwarmConfigPath);
        Assert.Equal("agentsflow", resolvedFromEnv.WorkspaceId);
        Assert.Equal("ahuelsmann/AGENTSflow", resolvedFromEnv.GitHubRepository);
        Assert.Equal(Path.GetFullPath($"{syntheticRepos}/AGENTSflow"), resolvedFromEnv.MobaFlowRepoPath);
        Assert.Equal(repoRoot, resolvedFromEnv.AgentsFlowRepoPath);
        Assert.Equal(Path.GetFullPath($"{syntheticAppData}/AGENTSflow/swarm-bus-v2.db"), resolvedFromEnv.SwarmBusDbPath);

        // Explicit caller overrides must be preserved even when SwarmConfigPath is active
        var withOverrides = new DashboardOptions
        {
            SwarmConfigPath = presetPath,
            WorkspaceId = "agentsflow",
            BindUrl = "http://localhost:5199",
            MobaFlowRepoPath = Path.Combine(syntheticRepos, "CustomOverride"),
            GitHubRepository = "custom-org/custom-repo",
            GitHubProjectNumber = 42,
            LocalCacheTtlSeconds = 15
        }.ResolveWithSwarmConfig(env);

        Assert.Equal("http://localhost:5199", withOverrides.BindUrl);
        Assert.Equal(Path.Combine(syntheticRepos, "CustomOverride"), withOverrides.MobaFlowRepoPath);
        Assert.Equal("custom-org/custom-repo", withOverrides.GitHubRepository);
        Assert.Equal(42, withOverrides.GitHubProjectNumber);
        Assert.Equal(15, withOverrides.LocalCacheTtlSeconds);
    }

    [Fact]
    public void DashboardOptions_ResolveWithSwarmConfig_AutoDiscoversLocalSwarmConfigAndPresetFallback()
    {
        using var fx = new TempDashboardFixture();
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));

        // Preserves explicit MobaFlowRepoPath when only presets/mobaflow.swarm.json fallback exists
        var explicitOnly = new DashboardOptions
        {
            AgentsFlowRepoPath = repoRoot,
            MobaFlowRepoPath = fx.MobaFlowPath
        }.ResolveWithSwarmConfig(new Dictionary<string, string?>());

        Assert.Equal(fx.MobaFlowPath, explicitOnly.MobaFlowRepoPath);
        Assert.Equal(string.Empty, explicitOnly.GitHubRepository);

        // Auto-discovers swarm.config.json in AgentsFlowRepoPath
        File.WriteAllText(Path.Combine(fx.AgentsFlowPath, "swarm.config.json"), presetJson);
        var autoDiscovered = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            WorkspaceId = "agentsflow"
        }.ResolveWithSwarmConfig(new Dictionary<string, string?>());

        Assert.Equal("ahuelsmann/AGENTSflow", autoDiscovered.GitHubRepository);
        Assert.Equal(fx.AgentsFlowPath, autoDiscovered.AgentsFlowRepoPath);
    }

    [Fact]
    public void DashboardOptions_CaptureExplicitOverrideKeys_PreservesValuesEqualToDefaults()
    {
        using var fx = new TempDashboardFixture();
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "mobaflow.swarm.json"));
        var customJson = presetJson
            .Replace("\"githubProjectNumber\": 1", "\"githubProjectNumber\": 42")
            .Replace("\"bindUrl\": \"http://127.0.0.1:5179\"", "\"bindUrl\": \"http://localhost:5199\"");

        var configPath = Path.Combine(fx.RootPath, "custom.swarm.json");
        File.WriteAllText(configPath, customJson);

        // Baseline appsettings.json defines defaults (GitHubProjectNumber=1, BindUrl=127.0.0.1:5179);
        // an explicit in-memory override equal to those defaults MUST still take precedence over SwarmConfig.
        var baselineAppSettings = Path.Combine(fx.RootPath, "appsettings.json");
        File.WriteAllText(baselineAppSettings, """
            {
              "Dashboard": {
                "BindUrl": "http://127.0.0.1:5179",
                "GitHubRepository": "ahuelsmann/MOBAflow",
                "GitHubProjectNumber": 1,
                "GitHubProjectOwner": "ahuelsmann"
              }
            }
            """);

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(baselineAppSettings, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:SwarmConfigPath"] = configPath,
                ["Dashboard:GitHubProjectNumber"] = "1",
                ["Dashboard:BindUrl"] = "http://127.0.0.1:5179"
            })
            .Build();

        var explicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(configuration);
        var options = configuration.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), explicitKeys);

        Assert.Equal(1, options.GitHubProjectNumber);
        Assert.Equal("http://127.0.0.1:5179", options.BindUrl);

        // Without explicit override in higher-precedence provider, appsettings.json baseline yields to SwarmConfig (42 / 5199).
        var baselineOnlyConfig = new ConfigurationBuilder()
            .AddJsonFile(baselineAppSettings, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:SwarmConfigPath"] = configPath
            })
            .Build();

        var baselineExplicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(baselineOnlyConfig);
        var fromSwarm = baselineOnlyConfig.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), baselineExplicitKeys);

        Assert.Equal(42, fromSwarm.GitHubProjectNumber);
        Assert.Equal("http://localhost:5199", fromSwarm.BindUrl);
    }

    [Fact]
    public void DashboardOptions_Defaults_AreNeutralWithoutPersonalOrRepositorySpecificValues()
    {
        var defaults = new DashboardOptions();

        Assert.Equal(string.Empty, defaults.GitHubRepository);
        Assert.Equal(string.Empty, defaults.GitHubProjectOwner);
        Assert.Equal(0, defaults.GitHubProjectNumber);
        Assert.Empty(defaults.MonitoredRepositories);
        Assert.Empty(defaults.ResolveMonitoredRepositories());
        Assert.Equal(["owner/my-repo"], new DashboardOptions { GitHubRepository = " owner/my-repo " }.ResolveMonitoredRepositories());
    }

    [Fact]
    public void DashboardOptions_ResolvePaths_DerivesWorkspaceSiblingFromGitHubRepositoryOrFailsClosed()
    {
        using var fx = new TempDashboardFixture();
        var parent = Directory.GetParent(fx.AgentsFlowPath)!.FullName;

        var unconfigured = new DashboardOptions { AgentsFlowRepoPath = fx.AgentsFlowPath }.ResolvePaths();
        Assert.Equal(string.Empty, unconfigured.MobaFlowRepoPath);

        var derived = new DashboardOptions { AgentsFlowRepoPath = fx.AgentsFlowPath, GitHubRepository = "owner/MyProject" }.ResolvePaths();
        Assert.Equal(Path.Combine(parent, "MyProject"), derived.MobaFlowRepoPath);

        foreach (var unsafeRepository in new[] { "owner/..", "owner/.", "no-slash", "a/b/c", "owner/bad:name" })
        {
            var rejected = new DashboardOptions { AgentsFlowRepoPath = fx.AgentsFlowPath, GitHubRepository = unsafeRepository }.ResolvePaths();
            Assert.Equal(string.Empty, rejected.MobaFlowRepoPath);
        }
    }

    [Theory]
    [InlineData("owner//MyRepo")]
    [InlineData("/owner/MyRepo")]
    [InlineData("owner/MyRepo/")]
    [InlineData("/MyRepo")]
    [InlineData("owner/")]
    [InlineData("owner/ MyRepo")]
    [InlineData("owner/...")]
    [InlineData("owner/....")]
    [InlineData("../MyRepo")]
    [InlineData("owner/MyRepo.")]
    [InlineData("owner/NUL")]
    [InlineData("owner/NUL.txt")]
    [InlineData("owner/nul.tar.gz")]
    [InlineData("owner/Con")]
    [InlineData("owner/PRN")]
    [InlineData("owner/aux.md")]
    [InlineData("owner/COM1")]
    [InlineData("owner/com9.log")]
    [InlineData("owner/LPT1")]
    [InlineData("owner/lpt9")]
    [InlineData("owner/COM¹")]
    [InlineData("owner/LPT².log")]
    [InlineData("owner/MyРepo")]
    [InlineData("owner/My Repo")]
    [InlineData("NUL/MyRepo")]
    public void DashboardOptions_ResolvePaths_RejectsMalformedOrReservedRepositorySegments(string unsafeRepository)
    {
        using var fx = new TempDashboardFixture();

        var rejected = new DashboardOptions { AgentsFlowRepoPath = fx.AgentsFlowPath, GitHubRepository = unsafeRepository }.ResolvePaths();

        Assert.Equal(string.Empty, rejected.MobaFlowRepoPath);
    }

    [Theory]
    [InlineData("owner/my.repo", "my.repo")]
    [InlineData("owner/.github", ".github")]
    [InlineData("owner/CONSOLE", "CONSOLE")]
    [InlineData("owner/COM10", "COM10")]
    [InlineData("owner/LPT0", "LPT0")]
    [InlineData("owner/NULL", "NULL")]
    [InlineData(" owner/MyRepo ", "MyRepo")]
    public void DashboardOptions_ResolvePaths_AcceptsLegitimateRepositorySegments(string repository, string expectedFolder)
    {
        using var fx = new TempDashboardFixture();
        var parent = Directory.GetParent(fx.AgentsFlowPath)!.FullName;

        var derived = new DashboardOptions { AgentsFlowRepoPath = fx.AgentsFlowPath, GitHubRepository = repository }.ResolvePaths();

        Assert.Equal(Path.Combine(parent, expectedFolder), derived.MobaFlowRepoPath);
    }

    [Fact]
    public void DashboardOptions_NonExplicitAppSettingsValues_DoNotSuppressPresetAutoDiscovery()
    {
        using var fx = new TempDashboardFixture();
        var repoRoot = FindWorktreeRoot();

        // A customized baseline appsettings.json (non-explicit provider) sets core workspace keys.
        var baselineAppSettings = Path.Combine(fx.RootPath, "appsettings.json");
        File.WriteAllText(baselineAppSettings, $$"""
            {
              "Dashboard": {
                "GitHubRepository": "someone/Other",
                "MobaFlowRepoPath": {{JsonSerializer.Serialize(fx.MobaFlowPath)}}
              }
            }
            """);

        var baselineOnly = new ConfigurationBuilder()
            .AddJsonFile(baselineAppSettings, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:AgentsFlowRepoPath"] = repoRoot
            })
            .Build();

        var baselineKeys = DashboardOptions.CaptureExplicitOverrideKeys(baselineOnly);
        Assert.DoesNotContain(nameof(DashboardOptions.GitHubRepository), baselineKeys);
        Assert.DoesNotContain(nameof(DashboardOptions.MobaFlowRepoPath), baselineKeys);

        var autoDiscovered = baselineOnly.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), baselineKeys);

        Assert.Equal("ahuelsmann/MOBAflow", autoDiscovered.GitHubRepository);
        Assert.Equal(1, autoDiscovered.GitHubProjectNumber);

        // The stale baseline checkout path must not be paired with the preset's repository: it yields to the
        // preset's (here unresolved, hence empty) workspace path so ResolvePaths derives it from the preset repository.
        Assert.NotEqual(fx.MobaFlowPath, autoDiscovered.MobaFlowRepoPath);
        Assert.Equal(string.Empty, autoDiscovered.MobaFlowRepoPath);

        var reposRoot = Path.Combine(fx.RootPath, "repos");
        var withReposRoot = baselineOnly.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = reposRoot }, baselineKeys);

        Assert.Equal("ahuelsmann/MOBAflow", withReposRoot.GitHubRepository);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(reposRoot, "MOBAflow")),
            Path.GetFullPath(withReposRoot.MobaFlowRepoPath));

        // An explicit higher-precedence override of a core workspace key still suppresses the fallback preset.
        var explicitOverride = new ConfigurationBuilder()
            .AddJsonFile(baselineAppSettings, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:AgentsFlowRepoPath"] = repoRoot,
                ["Dashboard:GitHubRepository"] = "explicit/Override"
            })
            .Build();

        var explicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(explicitOverride);
        var preserved = explicitOverride.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), explicitKeys);

        Assert.Equal("explicit/Override", preserved.GitHubRepository);
        Assert.Equal(0, preserved.GitHubProjectNumber);
    }

    [Fact]
    public void ShippedDashboardDefaults_ContainNoPersonalOrRepositorySpecificIdentifiers()
    {
        var repoRoot = FindWorktreeRoot();
        var apiRoot = Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Api");

        var optionsSource = File.ReadAllText(Path.Combine(apiRoot, "Configuration", "DashboardOptions.cs"));
        Assert.DoesNotContain("ahuelsmann", optionsSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"MOBAflow\"", optionsSource, StringComparison.Ordinal);
        Assert.DoesNotContain("MONEYflow", optionsSource, StringComparison.OrdinalIgnoreCase);

        var appSettingsPath = Path.Combine(apiRoot, "appsettings.json");
        Assert.DoesNotContain("ahuelsmann", File.ReadAllText(appSettingsPath), StringComparison.OrdinalIgnoreCase);

        var configuration = new ConfigurationBuilder().AddJsonFile(appSettingsPath, optional: false).Build();
        var bound = configuration.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!;
        var defaults = new DashboardOptions();
        Assert.Equal(defaults.GitHubRepository, bound.GitHubRepository);
        Assert.Equal(defaults.GitHubProjectOwner, bound.GitHubProjectOwner);
        Assert.Equal(defaults.GitHubProjectNumber, bound.GitHubProjectNumber);
    }

    [Fact]
    public void SwarmConfigSchema_DeclaresAbsolutePublicIdWithoutLocalOrReferencePresetIdentifiers()
    {
        var repoRoot = FindWorktreeRoot();
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "schemas", "swarm.config.schema.json")));

        var id = schema.RootElement.GetProperty("$id").GetString();
        Assert.Equal("https://github.com/ahuelsmann/AGENTSflow/schemas/swarm.config.schema.json", id);
        Assert.True(Uri.TryCreate(id, UriKind.Absolute, out var idUri));
        Assert.Equal(Uri.UriSchemeHttps, idUri!.Scheme);
        Assert.DoesNotContain("MOBAflow", id, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MOBAdev", id, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AiSwarmX", id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DashboardOptions_NeutralAppSettingsBaseline_StillAppliesMobaflowPresetSeamlessly()
    {
        var repoRoot = FindWorktreeRoot();
        var appSettingsPath = Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Api", "appsettings.json");

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(appSettingsPath, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:AgentsFlowRepoPath"] = repoRoot
            })
            .Build();

        var explicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(configuration);
        var options = configuration.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), explicitKeys);

        Assert.Equal("ahuelsmann/MOBAflow", options.GitHubRepository);
        Assert.Equal("ahuelsmann", options.GitHubProjectOwner);
        Assert.Equal(1, options.GitHubProjectNumber);
        Assert.Equal("http://127.0.0.1:5179", options.BindUrl);
        Assert.Equal(["ahuelsmann/MOBAflow"], options.ResolveMonitoredRepositories());

        var moneyflowSelected = new DashboardOptions { AgentsFlowRepoPath = repoRoot, WorkspaceId = "moneyflow" }
            .ResolveWithSwarmConfig(new Dictionary<string, string?>
            {
                ["AGENTSFLOW_SWARM_CONFIG"] = Path.Combine(repoRoot, "presets", "mobaflow.swarm.json")
            });
        Assert.Equal("ahuelsmann/MONEYflow", moneyflowSelected.GitHubRepository);
        Assert.Equal(4, moneyflowSelected.GitHubProjectNumber);
        Assert.Equal(["ahuelsmann/MONEYflow"], moneyflowSelected.ResolveMonitoredRepositories());
    }

    [Theory]
    [InlineData("AGENTSflow.Dashboard.Web")]
    [InlineData("AISwarmX.Dashboard.Web")]
    public void DashboardOptions_ResolvePaths_PrefersPromotedSrcWebDistWhenRetiredDashboardDistAlsoExistsOnDisk(string retiredWebFolder)
    {
        using var fx = new TempDashboardFixture();
        var retiredDist = Path.Combine(fx.AgentsFlowPath, "dashboard", "src", retiredWebFolder, "dist");
        var promotedDist = Path.Combine(fx.AgentsFlowPath, "src", "AGENTSflow.Dashboard.Web", "dist");
        var customDist = Path.Combine(fx.AgentsFlowPath, "custom-web", "dist");
        Directory.CreateDirectory(retiredDist);
        File.WriteAllText(Path.Combine(retiredDist, "index.html"), "<!-- stale -->");

        // Before promoted src/.../dist is built, retired dist remains usable as fallback.
        var beforePromotedBuild = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            StaticWebRootPath = retiredDist,
        }.ResolvePaths();
        Assert.Equal(Path.GetFullPath(retiredDist), beforePromotedBuild.StaticWebRootPath);

        // Once promoted src/AGENTSflow.Dashboard.Web/dist exists on disk alongside the stale retired dist folder,
        // ResolvePaths prefers the promoted dist so stale assets are never served from an un-migrated local swarm.config.json.
        Directory.CreateDirectory(promotedDist);
        File.WriteAllText(Path.Combine(promotedDist, "index.html"), "<!-- fresh -->");
        var afterPromotedBuild = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            StaticWebRootPath = retiredDist,
        }.ResolvePaths();
        Assert.Equal(Path.GetFullPath(promotedDist), afterPromotedBuild.StaticWebRootPath);

        // Explicit custom non-retired StaticWebRootPath continues to win unmodified.
        Directory.CreateDirectory(customDist);
        var customResolved = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            StaticWebRootPath = customDist,
        }.ResolvePaths();
        Assert.Equal(Path.GetFullPath(customDist), customResolved.StaticWebRootPath);
    }

    private static void AssertObjectMatchesSchema(JsonElement instanceObj, JsonElement schemaObj)
    {
        Assert.False(schemaObj.GetProperty("additionalProperties").GetBoolean());

        var schemaProps = GetPropertyNames(schemaObj.GetProperty("properties"));
        var schemaRequired = schemaObj.TryGetProperty("required", out var reqEl)
            ? GetStringArray(reqEl)
            : [];

        foreach (var prop in instanceObj.EnumerateObject())
        {
            Assert.Contains(prop.Name, schemaProps);
        }

        foreach (var requiredProp in schemaRequired)
        {
            Assert.True(instanceObj.TryGetProperty(requiredProp, out _), $"Object missing required property '{requiredProp}'.");
        }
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

        throw new DirectoryNotFoundException("Could not locate worktree root containing schemas/ and presets/.");
    }

    private static HashSet<string> GetPropertyNames(JsonElement propertiesObject)
    {
        return propertiesObject.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static List<string> GetStringArray(JsonElement arrayElement)
    {
        return arrayElement.EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidPatternRegex();
}
