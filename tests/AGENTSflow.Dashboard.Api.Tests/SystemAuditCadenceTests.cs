using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SystemAuditCadenceTests
{
    [Fact]
    public void SwarmLiveBroadcastService_FingerprintReflectsAuditingPhaseLastAuditTimestampAndCadence()
    {
        var now = DateTimeOffset.UtcNow;
        var pod = new WorkspaceProjectPodInfo(
            "agentsflow", "AGENTSflow", "ahuelsmann/AGENTSflow", true, "abc", null, now, null, null, null, false,
            [], [], [], 0, 0, []);
        MultiWorkspaceSummary Summary(WorkspaceProjectPodInfo p) =>
            new(now, [p], [], 0, 0, [], new SourceHealth("ok", now));

        var plan = Summary(pod with { RoundState = new TriFamilyRoundInfo("plan", 1, "pending", "pending", "pending") });
        var auditing = Summary(pod with { RoundState = new TriFamilyRoundInfo("auditing", 1, "active", "pass", "active") });
        var stampedT1 = Summary(pod with
        {
            LastAuditSha = "591760b",
            LastAuditAtUtc = now.AddHours(-2),
            CommitsSinceLastAudit = 3,
            AuditDue = false
        });
        var stampedT2 = Summary(pod with
        {
            LastAuditSha = "591760b",
            LastAuditAtUtc = now.AddHours(-1),
            CommitsSinceLastAudit = 3,
            AuditDue = false
        });
        var auditDue = Summary(pod with
        {
            LastAuditSha = "591760b",
            LastAuditAtUtc = now.AddHours(-1),
            CommitsSinceLastAudit = 8,
            AuditDue = true
        });

        var keys = new[] { plan, auditing, stampedT1, stampedT2, auditDue }
            .Select(SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint)
            .ToHashSet();
        Assert.Equal(5, keys.Count);
    }

    [Fact]
    public async Task MultiWorkspaceProvider_ComputesCommitsSinceLastAudit_AndFailsClosedForNonAncestorSha()
    {
        using var fx = new TempDashboardFixture();
        var now = DateTimeOffset.UtcNow;
        var shaMoba = "1111111";
        var shaAgents = "2222222";
        var shaDivergent = "3333333";
        var mainTipMoba = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var mainTipAgents = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var mainTipMoney = "cccccccccccccccccccccccccccccccccccccccc";

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName != "git")
            {
                return new CommandResult(1, string.Empty, "unexpected");
            }

            var repoArgIdx = args.ToList().IndexOf("-C");
            var repoPath = repoArgIdx >= 0 && repoArgIdx + 1 < args.Count ? args[repoArgIdx + 1] : string.Empty;
            var mainTip = repoPath.EndsWith("MOBAflow", StringComparison.OrdinalIgnoreCase) ? mainTipMoba
                : repoPath.EndsWith("AGENTSflow", StringComparison.OrdinalIgnoreCase) ? mainTipAgents
                : mainTipMoney;

            if (args.Contains("worktree"))
            {
                return new CommandResult(0, string.Empty, string.Empty);
            }

            if (args.Contains("rev-parse") && args.Contains("main"))
            {
                return new CommandResult(0, $"{mainTip}\n", string.Empty);
            }

            if (args.Contains("merge-base") && args.Contains("--is-ancestor"))
            {
                if (args.Contains(shaDivergent) || !args.Contains(mainTip))
                {
                    return new CommandResult(1, string.Empty, string.Empty);
                }

                return new CommandResult(0, string.Empty, string.Empty);
            }

            if (args.Contains("rev-list") && args.Contains($"{shaMoba}..{mainTipMoba}"))
            {
                return new CommandResult(0, "8\n", string.Empty);
            }

            if (args.Contains("rev-list") && args.Contains($"{shaAgents}..{mainTipAgents}"))
            {
                return new CommandResult(0, "3\n", string.Empty);
            }

            if (args.Contains("rev-list") && args.Any(a => a.StartsWith("--since=24.hours", StringComparison.Ordinal)))
            {
                return new CommandResult(0, "2\n", string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var moneyflowPath = Path.Combine(fx.RootPath, "MONEYflow");
        Directory.CreateDirectory(moneyflowPath);

        var presetDir = Path.Combine(fx.AgentsFlowPath, "presets");
        Directory.CreateDirectory(presetDir);
        File.WriteAllText(Path.Combine(presetDir, "mobaflow.swarm.json"), """
            {
              "schemaVersion": "1.0",
              "swarmName": "Test Swarm",
              "defaultWorkspaceId": "mobaflow",
              "workspaces": [
                {
                  "id": "mobaflow",
                  "displayName": "MOBAflow",
                  "repoPath": "${SWARM_REPOS_ROOT}/MOBAflow",
                  "githubRepository": "ahuelsmann/MOBAflow",
                  "githubProjectOwner": "ahuelsmann",
                  "githubProjectNumber": 1
                },
                {
                  "id": "agentsflow",
                  "displayName": "AGENTSflow",
                  "repoPath": "${SWARM_REPOS_ROOT}/AGENTSflow",
                  "githubRepository": "ahuelsmann/AGENTSflow",
                  "githubProjectOwner": "ahuelsmann",
                  "githubProjectNumber": 5
                },
                {
                  "id": "moneyflow",
                  "displayName": "MONEYflow",
                  "repoPath": "${SWARM_REPOS_ROOT}/MONEYflow",
                  "githubRepository": "ahuelsmann/MONEYflow",
                  "githubProjectOwner": "ahuelsmann",
                  "githubProjectNumber": 4
                }
              ],
              "capabilityProfiles": {
                "P1": { "description": "P1", "allowedModels": ["Opus 5.5"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P2": { "description": "P2", "allowedModels": ["GPT-6.2 Sol"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P3": { "description": "P3", "allowedModels": ["Gemini 4 Carbon"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P4": { "description": "P4", "allowedModels": ["Sonnet 5.5"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] }
              },
              "standingAgents": [
                { "id": "codex", "displayName": "Codex", "family": "openai", "profile": "P2", "role": "TD", "wakeAdapter": { "kind": "none" } }
              ],
              "bus": { "dbPath": "swarm-bus-v2.db", "lockTtlMinutes": 30 },
              "dashboard": { "bindUrl": "http://127.0.0.1:5179", "staticWebRootPath": "", "localCacheTtlSeconds": 8, "githubCacheTtlSeconds": 45 }
            }
            """);

        var swarmBus = new SwarmBusResponse(
            GeneratedAtUtc: now,
            UnreadCount: 0,
            ActiveLockCount: 0,
            RecentMessages: [],
            ActiveLocks: [],
            Source: new SourceHealth("ok", now),
            Projects:
            [
                new SwarmBusProjectStateInfo(
                    WorkspaceId: "mobaflow",
                    ActiveGoal: "Audit due test",
                    CurrentSlice: "Slice 8",
                    LeadAgent: null,
                    LeadLeaseExpiresUtc: null,
                    IsLeadActive: false,
                    Decisions: [],
                    UpdatedAtUtc: now,
                    UpdatedBy: "antigravity-gemini",
                    RoundState: new TriFamilyRoundInfo("auditing", 1, "active", "pass", "active"),
                    LastAuditSha: shaMoba,
                    LastAuditAtUtc: now.AddHours(-6)),
                new SwarmBusProjectStateInfo(
                    WorkspaceId: "agentsflow",
                    ActiveGoal: "Audit ok test",
                    CurrentSlice: "Slice 3",
                    LeadAgent: null,
                    LeadLeaseExpiresUtc: null,
                    IsLeadActive: false,
                    Decisions: [],
                    UpdatedAtUtc: now,
                    UpdatedBy: "antigravity-gemini",
                    RoundState: new TriFamilyRoundInfo("done", 1, "pass", "pass", "pass"),
                    LastAuditSha: shaAgents,
                    LastAuditAtUtc: now.AddHours(-2)),
                new SwarmBusProjectStateInfo(
                    WorkspaceId: "moneyflow",
                    ActiveGoal: "Divergent SHA test",
                    CurrentSlice: "Slice 1",
                    LeadAgent: null,
                    LeadLeaseExpiresUtc: null,
                    IsLeadActive: false,
                    Decisions: [],
                    UpdatedAtUtc: now,
                    UpdatedBy: "antigravity-gemini",
                    RoundState: new TriFamilyRoundInfo("review", 1, "pass", "active", "pass"),
                    LastAuditSha: shaDivergent,
                    LastAuditAtUtc: now.AddHours(-1))
            ]);

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath
        };
        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            Path.Combine(fx.AgentsFlowPath, "swarm-bus-v2.db"));

        var summary = await new MultiWorkspaceProvider(runner).GetMultiWorkspaceAsync(options, paths, swarmBus, CancellationToken.None);

        var mobaPod = Assert.Single(summary.Projects, p => p.WorkspaceId == "mobaflow");
        Assert.Equal(shaMoba, mobaPod.LastAuditSha);
        Assert.Equal(8, mobaPod.CommitsSinceLastAudit);
        Assert.True(mobaPod.AuditDue);
        Assert.Equal("auditing", mobaPod.RoundState?.LifecyclePhase);

        var agentsPod = Assert.Single(summary.Projects, p => p.WorkspaceId == "agentsflow");
        Assert.Equal(shaAgents, agentsPod.LastAuditSha);
        Assert.Equal(3, agentsPod.CommitsSinceLastAudit);
        Assert.False(agentsPod.AuditDue);

        // Non-ancestor SHA must fail closed (null CommitsSinceLastAudit, never fake 0/1)
        var moneyPod = Assert.Single(summary.Projects, p => p.WorkspaceId == "moneyflow");
        Assert.Equal(shaDivergent, moneyPod.LastAuditSha);
        Assert.Null(moneyPod.CommitsSinceLastAudit);
        Assert.False(moneyPod.AuditDue);
    }
}
