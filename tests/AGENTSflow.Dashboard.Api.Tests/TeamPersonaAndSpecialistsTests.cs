using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class TeamPersonaAndSpecialistsTests
{
    [Fact]
    public void LoadTeamPersonas_WhenUnconfigured_ReturnsEmptyList()
    {
        var emptyConfig = new ConfigurationBuilder().Build();

        Assert.Empty(TeamPersonaAndSpecialistResolver.LoadTeamPersonas(null));
        Assert.Empty(TeamPersonaAndSpecialistResolver.LoadTeamPersonas(emptyConfig));
    }

    [Fact]
    public void LoadTeamPersonas_BindsMasterAndAdvisoryPersonas_AndEnforcesHttpsOnlyChannelUrls()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:Personas:0:SeatKey"] = "Codex",
                ["Dashboard:Personas:0:DisplayName"] = "Systems Lead",
                ["Dashboard:Personas:0:Subtitle"] = "Systems · Technical Director",
                ["Dashboard:Personas:0:Kind"] = "master",

                ["Dashboard:Personas:1:SeatKey"] = "advisory",
                ["Dashboard:Personas:1:DisplayName"] = "External Counsel",
                ["Dashboard:Personas:1:Subtitle"] = "Independent Advisor",
                ["Dashboard:Personas:1:Kind"] = "advisory",
                ["Dashboard:Personas:1:ChannelLabel"] = "Channel #42",
                ["Dashboard:Personas:1:ChannelUrl"] = "https://example.invalid/advisory/42",

                ["Dashboard:Personas:2:SeatKey"] = "claude",
                ["Dashboard:Personas:2:DisplayName"] = "Core Architect",
                ["Dashboard:Personas:2:Kind"] = "master",
                ["Dashboard:Personas:2:ChannelUrl"] = "javascript:alert(1)",

                ["Dashboard:Personas:3:SeatKey"] = "gemini",
                ["Dashboard:Personas:3:DisplayName"] = "Creative Lead",
                ["Dashboard:Personas:3:Kind"] = "master",
                ["Dashboard:Personas:3:ChannelUrl"] = "file:///C:/secrets/token.txt",

                ["Dashboard:Personas:4:SeatKey"] = "custom-http",
                ["Dashboard:Personas:4:DisplayName"] = "Insecure Link Seat",
                ["Dashboard:Personas:4:Kind"] = "advisory",
                ["Dashboard:Personas:4:ChannelUrl"] = "http://example.invalid/not-https",

                ["Dashboard:Personas:5:SeatKey"] = "custom-userinfo",
                ["Dashboard:Personas:5:DisplayName"] = "Credential Link Seat",
                ["Dashboard:Personas:5:Kind"] = "advisory",
                ["Dashboard:Personas:5:ChannelUrl"] = "https://user:secret@example.invalid/path",

                // Missing DisplayName should be ignored
                ["Dashboard:Personas:6:SeatKey"] = "empty-name",
                ["Dashboard:Personas:6:DisplayName"] = "   ",
            })
            .Build();

        var personas = TeamPersonaAndSpecialistResolver.LoadTeamPersonas(config);

        Assert.Equal(6, personas.Count);

        var codex = Assert.Single(personas, p => p.SeatKey == "codex");
        Assert.Equal("Systems Lead", codex.DisplayName);
        Assert.Equal("Systems · Technical Director", codex.Subtitle);
        Assert.Equal("master", codex.Kind);
        Assert.False(codex.ReadOnly);
        Assert.Null(codex.ChannelUrl);

        var advisory = Assert.Single(personas, p => p.SeatKey == "advisory");
        Assert.Equal("External Counsel", advisory.DisplayName);
        Assert.Equal("advisory", advisory.Kind);
        Assert.True(advisory.ReadOnly);
        Assert.Equal("Channel #42", advisory.ChannelLabel);
        Assert.Equal("https://example.invalid/advisory/42", advisory.ChannelUrl);

        Assert.Null(Assert.Single(personas, p => p.SeatKey == "claude").ChannelUrl);
        Assert.Null(Assert.Single(personas, p => p.SeatKey == "gemini").ChannelUrl);
        Assert.Null(Assert.Single(personas, p => p.SeatKey == "custom-http").ChannelUrl);
        Assert.Null(Assert.Single(personas, p => p.SeatKey == "custom-userinfo").ChannelUrl);
    }

    [Fact]
    public async Task BuildOnDemandSpecialists_FromRepoRoleMatrix_ReturnsAllSevenSpecialistsAndCorrelatesActiveSubAgents()
    {
        var repoRoot = FindRepoRoot();
        var provider = new GovernanceProvider();
        var paths = new ResolvedDashboardPaths(
            AgentsFlowRepoPath: repoRoot,
            MobaFlowRepoPath: string.Empty,
            ClaudeHomePath: string.Empty,
            CodexHomePath: string.Empty,
            AntigravityHomePath: string.Empty,
            GeminiConfigPath: string.Empty,
            StaticWebRootPath: string.Empty,
            SwarmBusDbPath: string.Empty);

        var governance = await provider.GetGovernanceAsync(paths, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;

        var monitors = new MonitorsResponse(
            GeneratedAtUtc: now,
            Monitors:
            [
                new MonitorInfo(
                    Id: "antigravity-monitor",
                    DisplayName: "Gemini 4 Neon",
                    Role: "Creative Lead",
                    Profile: "Creative",
                    Tool: "Antigravity",
                    State: "busy",
                    Model: "Gemini 4 Neon",
                    LastActivityUtc: now,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: 1,
                    AutomationStatus: null,
                    Source: new SourceHealth("ok", now),
                    ActiveSubAgentCount: 2,
                    ActiveSubAgents:
                    [
                        new ActiveSubAgentInfo(
                            ConversationId: "conv-art-1",
                            ShortId: "art1",
                            Model: "Gemini 4 Neon",
                            Profile: "Creative",
                            Role: "game-art-director",
                            Status: "Active"),
                        new ActiveSubAgentInfo(
                            ConversationId: "conv-perf-1",
                            ShortId: "perf1",
                            Model: "GPT-6.2 Sol",
                            Profile: "Systems",
                            Role: "Graphics Performance Engineer · LOD budget check",
                            Status: "Active"),
                        // Recent subagents must NOT be counted as active
                        new ActiveSubAgentInfo(
                            ConversationId: "conv-mech-recent",
                            ShortId: "mech1",
                            Model: "Claude Opus 5.6",
                            Profile: "Architect",
                            Role: "game-mechanics-designer",
                            Status: "Recent")
                    ])
            ],
            Source: new SourceHealth("ok", now));

        var specialists = TeamPersonaAndSpecialistResolver.BuildOnDemandSpecialists(governance, monitors);

        Assert.Equal(7, specialists.Count);

        var ids = specialists.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("security-auditor", ids);
        Assert.Contains("legal-and-licensing", ids);
        Assert.Contains("head-of-ui-ux", ids);
        Assert.Contains("technical-writer", ids);
        Assert.Contains("game-art-director", ids);
        Assert.Contains("game-mechanics-designer", ids);
        Assert.Contains("graphics-performance-engineer", ids);

        var artDirector = Assert.Single(specialists, s => s.Id == "game-art-director");
        Assert.Equal("Game Art Director", artDirector.DisplayName);
        Assert.Equal("Game Design", artDirector.Category);
        Assert.Equal(1, artDirector.ActiveCount);
        Assert.Equal("Active", artDirector.Status);

        var perfEngineer = Assert.Single(specialists, s => s.Id == "graphics-performance-engineer");
        Assert.Equal("Graphics Performance Engineer", perfEngineer.DisplayName);
        Assert.Equal("Engineering", perfEngineer.Category);
        Assert.Equal(1, perfEngineer.ActiveCount);
        Assert.Equal("Active", perfEngineer.Status);

        var mechanicsDesigner = Assert.Single(specialists, s => s.Id == "game-mechanics-designer");
        Assert.Equal("Game Mechanics Designer", mechanicsDesigner.DisplayName);
        Assert.Equal("Game Design", mechanicsDesigner.Category);
        Assert.Equal(0, mechanicsDesigner.ActiveCount);
        Assert.Equal("Standby", mechanicsDesigner.Status);

        var securityAuditor = Assert.Single(specialists, s => s.Id == "security-auditor");
        Assert.Equal("Governance", securityAuditor.Category);
        Assert.Equal(0, securityAuditor.ActiveCount);
        Assert.Equal("Standby", securityAuditor.Status);
    }

    [Fact]
    public void DashboardSnapshot_DefaultPersonaAndSpecialistCollections_AreNonNullAndEmpty()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new SourceHealth("ok", now);
        var snapshot = new DashboardSnapshot(
            GeneratedAtUtc: now,
            ReadOnly: true,
            BindAddress: "http://127.0.0.1:5179",
            OverallStatus: "healthy",
            WarningCount: 0,
            Monitors: new MonitorsResponse(now, [], source),
            Governance: new GovernanceResponse(now, [], [], [], [], [], 0, 0, 0, source),
            Pipeline: new PipelineResponse(now, "org/repo", [], [], [], false, null, null, source),
            Hygiene: new HygieneResponse(now, [], [], 0, source));

        Assert.NotNull(snapshot.TeamPersonas);
        Assert.Empty(snapshot.TeamPersonas);
        Assert.NotNull(snapshot.OnDemandSpecialists);
        Assert.Empty(snapshot.OnDemandSpecialists);
        Assert.NotNull(snapshot.PausedWorkspaces);
        Assert.Empty(snapshot.PausedWorkspaces);
    }

    [Fact]
    public void LoadPausedWorkspaces_DefaultsEmptyAndNormalizesArrayAndDelimitedConfig()
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        Assert.Empty(TeamPersonaAndSpecialistResolver.LoadPausedWorkspaces(emptyConfig));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:PausedWorkspaces:0"] = " Alpha-Repo ",
                ["Dashboard:PausedWorkspaces:1"] = "beta-repo, alpha-repo",
                ["Dashboard:PausedWorkspaces:2"] = "all",
                ["Dashboard:PausedWorkspaces:3"] = "   "
            })
            .Build();

        var paused = TeamPersonaAndSpecialistResolver.LoadPausedWorkspaces(config, ["gamma-repo"]);

        Assert.Equal(["alpha-repo", "beta-repo", "gamma-repo"], paused);
    }

    [Fact]
    public void ComputeOverallStatus_ExcludesPausedWorkspaceKanbanDriftInAllProjectsAndIncludesWhenSelected()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new SourceHealth("ok", now);
        var monitors = new MonitorsResponse(now, [], source);
        var governance = new GovernanceResponse(now, [], [], [], [], [], 0, 0, 0, source);
        var pipeline = new PipelineResponse(now, "all", [], [], [], true, null, null, source);
        var findings = new KanbanDriftFinding[]
        {
            new("alpha", 12, "feat/issue-12-paused", "feat-issue-12", "Ready", "Paused project drift", "https://github.com/users/example/projects/1", "Alpha"),
            new("beta", 34, "feat/issue-34-active", "feat-issue-34", null, "Active project drift", "https://github.com/users/example/projects/2", "Beta")
        };
        var hygiene = new HygieneResponse(now, [], [], 0, source, KanbanDrift: findings, KanbanDriftCount: findings.Length);

        var (allStatus, allWarnings) = DashboardSnapshotService.ComputeOverallStatus(
            monitors,
            governance,
            pipeline,
            hygiene,
            pausedWorkspaces: ["alpha"],
            excludePausedKanbanDrift: true);

        Assert.Equal("warnings", allStatus);
        Assert.Equal(1, allWarnings);

        var (selectedStatus, selectedWarnings) = DashboardSnapshotService.ComputeOverallStatus(
            monitors,
            governance,
            pipeline,
            hygiene,
            pausedWorkspaces: ["alpha"],
            excludePausedKanbanDrift: false);

        Assert.Equal("warnings", selectedStatus);
        Assert.Equal(2, selectedWarnings);

        var onlyPausedHygiene = new HygieneResponse(now, [], [], 0, source, KanbanDrift: [findings[0]], KanbanDriftCount: 1);
        var (onlyPausedAllStatus, onlyPausedAllWarnings) = DashboardSnapshotService.ComputeOverallStatus(
            monitors,
            governance,
            pipeline,
            onlyPausedHygiene,
            pausedWorkspaces: ["alpha"],
            excludePausedKanbanDrift: true);

        Assert.Equal("healthy", onlyPausedAllStatus);
        Assert.Equal(0, onlyPausedAllWarnings);
    }

    [Fact]
    public void LoadTeamPersonas_SupportsSpecialistKindAndSanitizesAccentColorAllowlist()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:Personas:0:SeatKey"] = "security-auditor",
                ["Dashboard:Personas:0:DisplayName"] = "Security Lead",
                ["Dashboard:Personas:0:Kind"] = "specialist",
                ["Dashboard:Personas:0:AccentColor"] = " Crimson ",

                ["Dashboard:Personas:1:SeatKey"] = "game-art-director",
                ["Dashboard:Personas:1:DisplayName"] = "Visual Director",
                ["Dashboard:Personas:1:Kind"] = "SPECIALIST",
                ["Dashboard:Personas:1:AccentColor"] = "violet",

                ["Dashboard:Personas:2:SeatKey"] = "legal-and-licensing",
                ["Dashboard:Personas:2:DisplayName"] = "Compliance Counsel",
                ["Dashboard:Personas:2:Kind"] = "specialist",
                ["Dashboard:Personas:2:AccentColor"] = "#ff00ff",

                ["Dashboard:Personas:3:SeatKey"] = "advisory-primary",
                ["Dashboard:Personas:3:DisplayName"] = "External Counsel",
                ["Dashboard:Personas:3:Kind"] = "advisory",
                ["Dashboard:Personas:3:AccentColor"] = "EMERALD",

                ["Dashboard:Personas:4:SeatKey"] = "advisory-invalid",
                ["Dashboard:Personas:4:DisplayName"] = "Second Advisor",
                ["Dashboard:Personas:4:Kind"] = "advisory",
                ["Dashboard:Personas:4:AccentColor"] = "magenta"
            })
            .Build();

        var personas = TeamPersonaAndSpecialistResolver.LoadTeamPersonas(config);

        Assert.Equal(5, personas.Count);

        var sec = Assert.Single(personas, p => p.SeatKey == "security-auditor");
        Assert.Equal("specialist", sec.Kind);
        Assert.False(sec.ReadOnly);
        Assert.Equal("crimson", sec.AccentColor);

        var art = Assert.Single(personas, p => p.SeatKey == "game-art-director");
        Assert.Equal("specialist", art.Kind);
        Assert.Equal("violet", art.AccentColor);

        var legal = Assert.Single(personas, p => p.SeatKey == "legal-and-licensing");
        Assert.Equal("specialist", legal.Kind);
        Assert.Null(legal.AccentColor);

        var advPrimary = Assert.Single(personas, p => p.SeatKey == "advisory-primary");
        Assert.Equal("advisory", advPrimary.Kind);
        Assert.True(advPrimary.ReadOnly);
        Assert.Equal("emerald", advPrimary.AccentColor);

        var advInvalid = Assert.Single(personas, p => p.SeatKey == "advisory-invalid");
        Assert.Null(advInvalid.AccentColor);
    }

    [Fact]
    public void BuildOnDemandSpecialists_MapsSpecialistPersonasCaseInsensitivelyAndLeavesUnconfiguredNull()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new SourceHealth("ok", now);
        var governance = new GovernanceResponse(
            GeneratedAtUtc: now,
            Profiles: [],
            Roles:
            [
                new RoleDefinitionInfo("Security & Supply Chain (security-auditor)", "Systems", "Security gate", Tier: "on-demand"),
                new RoleDefinitionInfo("Game Art Director (game-art-director)", "Creative", "Visual gate", Tier: "on-demand"),
                new RoleDefinitionInfo("Editorial & Technical Documentation (technical-writer)", "Creative", "Docs gate", Tier: "on-demand")
            ],
            RiskClasses: [],
            Agents: [],
            Skills: [],
            SyncedCount: 0,
            DriftCount: 0,
            MissingCount: 0,
            Source: source);

        var personas = new TeamPersonaConfig[]
        {
            new("SECURITY-AUDITOR", "Security Lead", Kind: "specialist", AccentColor: "crimson"),
            new("game-art-director", "Visual Director", Kind: "specialist", AccentColor: "amber"),
            // Master persona with same seatKey must NOT overlay a specialist card
            new("technical-writer", "Ignored Master", Kind: "master", AccentColor: "teal")
        };

        var specialists = TeamPersonaAndSpecialistResolver.BuildOnDemandSpecialists(governance, monitors: null, teamPersonas: personas);

        Assert.Equal(3, specialists.Count);

        var sec = Assert.Single(specialists, s => s.Id == "security-auditor");
        Assert.Equal("Security Lead", sec.PersonaName);
        Assert.Equal("crimson", sec.AccentColor);

        var art = Assert.Single(specialists, s => s.Id == "game-art-director");
        Assert.Equal("Visual Director", art.PersonaName);
        Assert.Equal("amber", art.AccentColor);

        var writer = Assert.Single(specialists, s => s.Id == "technical-writer");
        Assert.Null(writer.PersonaName);
        Assert.Null(writer.AccentColor);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "agents", "roles", "README.md")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing agents/roles/README.md.");
    }
}
