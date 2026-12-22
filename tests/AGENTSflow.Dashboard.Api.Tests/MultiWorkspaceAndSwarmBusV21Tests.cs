using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class MultiWorkspaceAndSwarmBusV21Tests
{
    [Fact]
    public async Task SwarmBusProvider_FallsBackCleanlyOnLegacyDbWithoutV21Tables()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus.db");
        var now = DateTimeOffset.UtcNow;

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            INSERT INTO messages (created_at_utc, sender, recipient, topic, body, status)
            VALUES ('{now:O}', 'codex', 'claude-opus', 'status', 'Legacy bus message', 'unread');
            """);

        var paths = CreatePaths(fx, dbPath);
        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.Single(result.RecentMessages);
        Assert.NotNull(result.Sessions);
        Assert.Empty(result.Sessions);
        Assert.NotNull(result.Projects);
        Assert.Empty(result.Projects);
        Assert.NotNull(result.QueuedIdeas);
        Assert.Empty(result.QueuedIdeas);
    }

    [Fact]
    public async Task SwarmBusProvider_ReadsV21SessionsProjectStateAndQueuedIdeas()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-v2.db");
        var now = DateTimeOffset.UtcNow;
        var futureIso = now.AddMinutes(20).ToString("O");
        var pastIso = now.AddMinutes(-5).ToString("O");
        var createdIso = now.AddMinutes(-2).ToString("O");

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            CREATE TABLE agent_sessions (
              workspace_id TEXT NOT NULL,
              agent TEXT NOT NULL COLLATE NOCASE,
              session_id TEXT,
              tool TEXT,
              model TEXT,
              state TEXT NOT NULL DEFAULT 'idle',
              activity TEXT,
              issue_number INTEGER,
              branch TEXT,
              registered_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL,
              activity_expires_utc TEXT,
              PRIMARY KEY (workspace_id, agent)
            );
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              current_slice TEXT,
              lead_agent TEXT,
              lead_lease_expires_utc TEXT,
              decisions_json TEXT NOT NULL DEFAULT '[]',
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL
            );
            CREATE TABLE project_ideas (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              title TEXT NOT NULL,
              details TEXT,
              priority INTEGER NOT NULL DEFAULT 2,
              status TEXT NOT NULL DEFAULT 'queued',
              issue_number INTEGER,
              created_by TEXT NOT NULL,
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL
            );

            INSERT INTO agent_sessions (
              workspace_id, agent, session_id, tool, model, state, activity, issue_number, branch, registered_at_utc, updated_at_utc, activity_expires_utc)
            VALUES
              ('mobaflow', 'codex', 'thread-1', 'ChatGPT Codex', 'GPT-6.2 Sol', 'building', 'Editing TrackPlan', 601, 'codex/trackplan', '{createdIso}', '{createdIso}', '{futureIso}'),
              ('moneyflow', 'claude-opus', 'session-2', 'Claude Code', 'Claude Opus 5.6', 'planning', 'Stale activity', 42, 'claude/stale', '{pastIso}', '{pastIso}', '{pastIso}');

            INSERT INTO project_state (
              workspace_id, active_goal, current_slice, lead_agent, lead_lease_expires_utc, decisions_json, updated_at_utc, updated_by)
            VALUES
              ('mobaflow', 'Ship RF-18', 'Slice 2 UI', 'codex', '{futureIso}', '["Use WinUI 3","Zero PR bottleneck"]', '{createdIso}', 'codex'),
              ('moneyflow', 'Old goal', 'Old slice', 'claude-opus', '{pastIso}', 'not-valid-json', '{pastIso}', 'claude-opus');

            INSERT INTO project_ideas (
              workspace_id, title, details, priority, status, issue_number, created_by, created_at_utc, updated_at_utc)
            VALUES
              ('mobaflow', 'Second priority idea', 'Details 2', 3, 'queued', NULL, 'codex', '{createdIso}', '{createdIso}'),
              ('mobaflow', 'Top priority idea', 'Details 1', 1, 'queued', 602, 'antigravity-gemini', '{createdIso}', '{createdIso}'),
              ('mobaflow', 'Already done idea', 'Ignored', 0, 'done', NULL, 'codex', '{createdIso}', '{createdIso}');
            """);

        var paths = CreatePaths(fx, dbPath);
        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("ok", result.Source.Status);
        Assert.NotNull(result.Sessions);
        Assert.Equal(2, result.Sessions.Count);

        var codexSession = Assert.Single(result.Sessions, s => s.WorkspaceId == "mobaflow");
        Assert.Equal("building", codexSession.State);
        Assert.Equal("building", codexSession.EffectiveState);
        Assert.Equal("Editing TrackPlan", codexSession.Activity);
        Assert.Equal(601, codexSession.IssueNumber);

        var expiredSession = Assert.Single(result.Sessions, s => s.WorkspaceId == "moneyflow");
        Assert.Equal("planning", expiredSession.State);
        Assert.Equal("idle", expiredSession.EffectiveState);

        Assert.NotNull(result.Projects);
        Assert.Equal(2, result.Projects.Count);

        var mobaflowProject = Assert.Single(result.Projects, p => p.WorkspaceId == "mobaflow");
        Assert.True(mobaflowProject.IsLeadActive);
        Assert.Equal("codex", mobaflowProject.LeadAgent);
        Assert.Equal(["Use WinUI 3", "Zero PR bottleneck"], mobaflowProject.Decisions);

        var moneyflowProject = Assert.Single(result.Projects, p => p.WorkspaceId == "moneyflow");
        Assert.False(moneyflowProject.IsLeadActive);
        Assert.Empty(moneyflowProject.Decisions);

        Assert.NotNull(result.QueuedIdeas);
        Assert.Equal(2, result.QueuedIdeas.Count);
        Assert.Equal("Top priority idea", result.QueuedIdeas[0].Title);
        Assert.Equal(1, result.QueuedIdeas[0].Priority);
        Assert.Equal("Second priority idea", result.QueuedIdeas[1].Title);
    }

    [Fact]
    public async Task MultiWorkspaceProvider_FusesThreePodsAliasesLocksRecentMessagesWorktreesAndCommits()
    {
        using var fx = new TempDashboardFixture();
        var moneyflowPath = Path.Combine(fx.RootPath, "MONEYflow");
        Directory.CreateDirectory(moneyflowPath);

        // Copy real preset config structure into temp AGENTSflow/presets/mobaflow.swarm.json
        var presetDir = Path.Combine(fx.AgentsFlowPath, "presets");
        Directory.CreateDirectory(presetDir);
        var presetPath = Path.Combine(presetDir, "mobaflow.swarm.json");
        File.WriteAllText(presetPath, """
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
                  "id": "mobadev",
                  "displayName": "AGENTSflow",
                  "repoPath": "${SWARM_REPOS_ROOT}/AGENTSflow",
                  "githubRepository": "ahuelsmann/MOBAdev",
                  "githubProjectOwner": "ahuelsmann",
                  "githubProjectNumber": 1
                },
                {
                  "id": "moneyflow",
                  "displayName": "MONEYflow",
                  "repoPath": "${SWARM_REPOS_ROOT}/MONEYflow",
                  "githubRepository": "ahuelsmann/MONEYflow",
                  "githubProjectOwner": "ahuelsmann",
                  "githubProjectNumber": 1
                }
              ],
              "capabilityProfiles": {
                "P1": { "description": "P1", "allowedModels": ["Opus 5.6"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P2": { "description": "P2", "allowedModels": ["GPT-6.2 Sol"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P3": { "description": "P3", "allowedModels": ["Gemini 4 Carbon"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] },
                "P4": { "description": "P4", "allowedModels": ["Sonnet 5.6"], "prohibitedModels": ["Claude Fable 5.2", "claude-fable-5-2"] }
              },
              "standingAgents": [
                { "id": "codex", "displayName": "Codex", "family": "openai", "profile": "P2", "role": "TD", "wakeAdapter": { "kind": "none" } }
              ],
              "bus": { "dbPath": "swarm-bus-v2.db", "lockTtlMinutes": 30 },
              "dashboard": { "bindUrl": "http://127.0.0.1:5179", "staticWebRootPath": "", "localCacheTtlSeconds": 8, "githubCacheTtlSeconds": 45 }
            }
            """);

        var now = DateTimeOffset.UtcNow;
        var commitMobaFlowIso = now.AddMinutes(-15).ToString("O");
        var commitAGENTSflowIso = now.AddMinutes(-5).ToString("O");
        var commitMoneyflowOldIso = now.AddDays(-3).ToString("O");

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName != "git")
            {
                return new CommandResult(1, string.Empty, "unexpected");
            }

            var repoArgIdx = args.ToList().IndexOf("-C");
            var repoPath = repoArgIdx >= 0 && repoArgIdx + 1 < args.Count ? args[repoArgIdx + 1] : string.Empty;
            var isWorktree = args.Contains("worktree");
            var isLog = args.Contains("log");
            var isSince24h = args.Any(a => a.StartsWith("--since=", StringComparison.Ordinal));

            if (isWorktree)
            {
                if (string.Equals(repoPath, fx.AgentsFlowPath, StringComparison.OrdinalIgnoreCase))
                {
                    var wtPath = Path.Combine(fx.AgentsFlowPath, "artifacts", "worktrees", "issue-68-slice3-4");
                    return new CommandResult(0,
                        $"worktree {fx.AgentsFlowPath}\nHEAD aaaaaaa1111\nbranch refs/heads/main\n\nworktree {wtPath}\nHEAD bbbbbbb2222\nbranch refs/heads/feat/68-slice3-4-live-dashboard\n\n",
                        string.Empty);
                }

                return new CommandResult(0, $"worktree {repoPath}\nHEAD ccccccc3333\nbranch refs/heads/main\n\n", string.Empty);
            }

            if (isLog)
            {
                if (string.Equals(repoPath, fx.MobaFlowPath, StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0,
                        $"1111111111111111111111111111111111111111\t1111111\t{commitMobaFlowIso}\tfeat(ui): update track plan\n",
                        string.Empty);
                }

                if (string.Equals(repoPath, fx.AgentsFlowPath, StringComparison.OrdinalIgnoreCase))
                {
                    return new CommandResult(0,
                        $"2222222222222222222222222222222222222222\t2222222\t{commitAGENTSflowIso}\tfeat(dashboard): add 3x3 master board\n",
                        string.Empty);
                }

                if (string.Equals(repoPath, moneyflowPath, StringComparison.OrdinalIgnoreCase))
                {
                    // Empty 24h log -> triggers fallback `git log -n 1` for HEAD display!
                    return isSince24h
                        ? new CommandResult(0, string.Empty, string.Empty)
                        : new CommandResult(0,
                            $"3333333333333333333333333333333333333333\t3333333\t{commitMoneyflowOldIso}\tchore(moneyflow): baseline commit\n",
                            string.Empty);
                }
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var swarmBus = new SwarmBusResponse(
            GeneratedAtUtc: now,
            UnreadCount: 1,
            ActiveLockCount: 1,
            RecentMessages:
            [
                new SwarmBusMessageInfo(
                    Id: 10,
                    CreatedAtUtc: now.AddMinutes(-3),
                    Sender: "antigravity-gemini",
                    Recipient: "codex",
                    Topic: "cross-project-sync",
                    Body: "Align dashboard v4 with MONEYflow telemetry",
                    PrNumber: null,
                    IssueNumber: 68,
                    Priority: "high",
                    ReplyToId: null,
                    Status: "unread",
                    AckedBy: null,
                    WorkspaceId: "aiswarmx")
            ],
            ActiveLocks:
            [
                new SwarmBusLockInfo(
                    Id: 5,
                    Agent: "claude-opus",
                    PathPattern: "src/**",
                    PrNumber: null,
                    ClaimedAtUtc: now.AddMinutes(-4),
                    ExpiresAtUtc: now.AddMinutes(26),
                    WorkspaceId: "aiswarmx")
            ],
            Source: new SourceHealth("ok", now),
            Sessions:
            [
                new SwarmBusSessionInfo(
                    WorkspaceId: "aiswarmx",
                    Agent: "codex",
                    SessionId: "t-1",
                    Tool: "ChatGPT Codex",
                    Model: "GPT-6.2 Sol",
                    State: "testing",
                    EffectiveState: "testing",
                    Activity: "Running xUnit suite",
                    IssueNumber: 68,
                    Branch: "feat/68-slice3-4-live-dashboard",
                    RegisteredAtUtc: now.AddMinutes(-10),
                    UpdatedAtUtc: now.AddMinutes(-1),
                    ActivityExpiresUtc: now.AddMinutes(14))
            ],
            Projects:
            [
                new SwarmBusProjectStateInfo(
                    WorkspaceId: "aiswarmx",
                    ActiveGoal: "Ship Dashboard v4.0",
                    CurrentSlice: "Slices 3 & 4",
                    LeadAgent: "antigravity-gemini",
                    LeadLeaseExpiresUtc: now.AddMinutes(25),
                    IsLeadActive: true,
                    Decisions: ["Use Fluent 2 3x3 grid"],
                    UpdatedAtUtc: now.AddMinutes(-2),
                    UpdatedBy: "antigravity-gemini")
            ],
            QueuedIdeas:
            [
                new SwarmBusIdeaInfo(
                    Id: 7,
                    WorkspaceId: "aiswarmx",
                    Title: "Add keyboard shortcuts",
                    Details: "Allow switching pods via 1/2/3",
                    Priority: 1,
                    Status: "queued",
                    IssueNumber: 69,
                    CreatedBy: "antigravity-gemini",
                    CreatedAtUtc: now.AddMinutes(-8),
                    UpdatedAtUtc: now.AddMinutes(-8))
            ]);

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath
        };
        var paths = CreatePaths(fx, Path.Combine(fx.AgentsFlowPath, "swarm-bus-v2.db"));
        var provider = new MultiWorkspaceProvider(runner);

        var summary = await provider.GetMultiWorkspaceAsync(options, paths, swarmBus, CancellationToken.None);

        Assert.Equal("ok", summary.Source.Status);
        Assert.Equal(3, summary.Projects.Count);

        // Canonical order: MOBAflow -> MONEYflow -> AGENTSflow
        Assert.Equal(["MOBAflow", "MONEYflow", "AGENTSflow"], summary.Projects.Select(p => p.DisplayName).ToArray());

        // MONEYflow fallback HEAD populated without counting into 24h shipped
        var moneyflowPod = summary.Projects[1];
        Assert.True(moneyflowPod.RepoAvailable);
        Assert.Equal("3333333", moneyflowPod.HeadShort);
        Assert.Equal("chore(moneyflow): baseline commit", moneyflowPod.HeadSubject);

        // Legacy AGENTSflow alias matching (config `mobadev` <-> records `aiswarmx`) + legacy githubRepository mapping (ahuelsmann/MOBAdev -> ahuelsmann/AGENTSflow)
        var agentsFlowPod = summary.Projects[2];
        Assert.Equal("ahuelsmann/AGENTSflow", agentsFlowPod.GitHubRepository);
        Assert.Equal("2222222", agentsFlowPod.HeadShort);
        Assert.Equal("Ship Dashboard v4.0", agentsFlowPod.ActiveGoal);
        Assert.Equal("Slices 3 & 4", agentsFlowPod.CurrentSlice);
        Assert.True(agentsFlowPod.IsLeadActive);
        Assert.Single(agentsFlowPod.ActiveWorktrees);
        Assert.Equal("feat/68-slice3-4-live-dashboard", agentsFlowPod.ActiveWorktrees[0].Branch);
        Assert.Equal(1, agentsFlowPod.ActiveLockCount);
        Assert.Equal(1, agentsFlowPod.QueuedIdeaCount);

        // 3 seats in Systems -> Architect -> Creative order
        Assert.Equal(["Systems", "Architect", "Creative"], agentsFlowPod.Seats.Select(s => s.Profile).ToArray());

        // Seat 1 (codex): active testing session
        var codexSeat = agentsFlowPod.Seats[0];
        Assert.Equal("testing", codexSeat.EffectiveState);
        Assert.Equal("Running xUnit suite", codexSeat.Activity);
        Assert.False(codexSeat.IsLead);

        // Seat 2 (claude-opus): no session -> promoted to "building" because of active lock
        var claudeSeat = agentsFlowPod.Seats[1];
        Assert.Equal("building", claudeSeat.EffectiveState);
        Assert.Equal("Holding 1 path lock(s)", claudeSeat.Activity);
        Assert.Equal(1, claudeSeat.ActiveLockCount);

        // Seat 3 (antigravity-gemini): lead baton active + recent message within 10m
        var geminiSeat = agentsFlowPod.Seats[2];
        Assert.True(geminiSeat.IsLead);
        Assert.Equal("idle", geminiSeat.EffectiveState);
        Assert.Equal("[cross-project-sync] -> codex", geminiSeat.Activity);

        // 24h shipped commits sorted newest first & mapped URLs
        Assert.Equal(2, summary.TotalCommits24h);
        Assert.Equal(2, summary.ActiveWorkspaces24h);
        Assert.Equal(2, summary.RecentShipped24h.Count);
        Assert.Equal("AGENTSflow", summary.RecentShipped24h[0].ProjectName);
        Assert.Equal(
            "https://github.com/ahuelsmann/AGENTSflow/commit/2222222222222222222222222222222222222222",
            summary.RecentShipped24h[0].CommitUrl);

        // Cross-project bridge filter
        var bridgeMsg = Assert.Single(summary.CrossProjectMessages);
        Assert.Equal("cross-project-sync", bridgeMsg.Topic);
    }

    [Fact]
    public async Task MultiWorkspaceProvider_SynthesizesSingleWorkspaceWhenNoSwarmConfigExists()
    {
        using var fx = new TempDashboardFixture();
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(0, $"worktree {fx.MobaFlowPath}\nHEAD aaa111\nbranch refs/heads/main\n\n", string.Empty);
            }

            if (fileName == "git" && args.Contains("log"))
            {
                return new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(1, string.Empty, "unexpected");
        });

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            GitHubRepository = "ahuelsmann/MOBAflow"
        };
        var paths = CreatePaths(fx, Path.Combine(fx.RootPath, "missing.db"));

        var provider = new MultiWorkspaceProvider(runner);
        var summary = await provider.GetMultiWorkspaceAsync(options, paths, swarmBus: null, CancellationToken.None);

        var pod = Assert.Single(summary.Projects);
        Assert.Equal("mobaflow", pod.WorkspaceId);
        Assert.Equal("MOBAflow", pod.DisplayName);
        Assert.Equal(3, pod.Seats.Count);
        Assert.Equal(["Systems", "Architect", "Creative"], pod.Seats.Select(s => s.Profile).ToArray());
    }

    [Fact]
    public async Task SwarmBusProvider_IsolatesSchemaDriftPerV21TableWithoutWipingMessagesOrLocks()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-v2.db");
        var now = DateTimeOffset.UtcNow;
        var futureIso = now.AddMinutes(20).ToString("O");
        var createdIso = now.AddMinutes(-1).ToString("O");

        TempDashboardFixture.CreateSqliteDb(dbPath, $"""
            CREATE TABLE messages (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              created_at_utc TEXT NOT NULL,
              sender TEXT NOT NULL,
              recipient TEXT NOT NULL,
              topic TEXT NOT NULL,
              body TEXT NOT NULL,
              pr_number INTEGER,
              issue_number INTEGER,
              priority TEXT NOT NULL DEFAULT 'normal',
              reply_to_id INTEGER,
              status TEXT NOT NULL DEFAULT 'unread',
              acked_by TEXT,
              acked_at_utc TEXT
            );
            CREATE TABLE locks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              agent TEXT NOT NULL,
              path_pattern TEXT NOT NULL,
              pr_number INTEGER,
              claimed_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL
            );
            -- Missing required 'registered_at_utc' column -> isolated schema drift
            CREATE TABLE agent_sessions (
              workspace_id TEXT NOT NULL,
              agent TEXT NOT NULL,
              state TEXT NOT NULL DEFAULT 'idle',
              updated_at_utc TEXT NOT NULL
            );
            CREATE TABLE project_state (
              workspace_id TEXT PRIMARY KEY,
              active_goal TEXT,
              updated_at_utc TEXT NOT NULL,
              updated_by TEXT NOT NULL
            );
            INSERT INTO messages (workspace_id, created_at_utc, sender, recipient, topic, body, status)
            VALUES ('mobaflow', '{createdIso}', 'codex', 'claude-opus', 'handoff', 'Preserved message', 'unread');
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES ('mobaflow', 'codex', 'src', 68, '{createdIso}', '{futureIso}');
            INSERT INTO project_state (workspace_id, active_goal, updated_at_utc, updated_by)
            VALUES ('mobaflow', 'Goal intact despite partial schema', '{createdIso}', 'codex');
            """);

        var paths = CreatePaths(fx, dbPath);
        var provider = new SwarmBusProvider();
        var result = await provider.GetSwarmBusAsync(paths, CancellationToken.None);

        Assert.Equal("degraded", result.Source.Status);
        Assert.Contains("agent_sessions", result.Source.Notice, StringComparison.OrdinalIgnoreCase);
        Assert.Single(result.RecentMessages);
        Assert.Single(result.ActiveLocks);
        Assert.Empty(result.Sessions!);
        var project = Assert.Single(result.Projects!);
        Assert.Equal("Goal intact despite partial schema", project.ActiveGoal);
    }

    [Fact]
    public async Task MultiWorkspaceProvider_PassesSafeGitFlagsUsesRevListCountAndReportsGitFailure()
    {
        using var fx = new TempDashboardFixture();
        var seenGitArgs = new List<IReadOnlyList<string>>();
        var now = DateTimeOffset.UtcNow;
        var commitIso = now.AddMinutes(-5).ToString("O");

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "git")
            {
                seenGitArgs.Add(args);
            }

            if (args.Contains("worktree"))
            {
                return new CommandResult(1, string.Empty, "worktree index corrupt");
            }

            if (args.Contains("rev-list"))
            {
                return new CommandResult(0, "18\n", string.Empty);
            }

            if (args.Contains("log"))
            {
                return new CommandResult(0,
                    $"4444444444444444444444444444444444444444\t4444444\t{commitIso}\tfeat: accurate rev-list count\n",
                    string.Empty);
            }

            return new CommandResult(0, string.Empty, string.Empty);
        });

        var options = new DashboardOptions
        {
            AgentsFlowRepoPath = fx.AgentsFlowPath,
            MobaFlowRepoPath = fx.MobaFlowPath,
            GitHubRepository = "ahuelsmann/MOBAflow"
        };
        var paths = CreatePaths(fx, Path.Combine(fx.RootPath, "missing.db"));
        var provider = new MultiWorkspaceProvider(runner);

        var summary = await provider.GetMultiWorkspaceAsync(options, paths, swarmBus: null, CancellationToken.None);

        Assert.Equal("degraded", summary.Source.Status);
        Assert.Contains("worktree index corrupt", summary.Source.Notice, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(18, summary.TotalCommits24h);
        Assert.Equal(1, summary.ActiveWorkspaces24h);
        var pod = Assert.Single(summary.Projects);
        Assert.Equal(18, pod.Commits24hCount);
        Assert.Contains("worktree index corrupt", pod.StatusNotice, StringComparison.OrdinalIgnoreCase);

        Assert.NotEmpty(seenGitArgs);
        Assert.All(seenGitArgs, args =>
        {
            Assert.True(args.Count >= 7);
            Assert.Equal("--no-optional-locks", args[0]);
            Assert.Equal("-c", args[1]);
            Assert.Equal("core.fsmonitor=false", args[2]);
            Assert.Equal("-c", args[3]);
            Assert.Equal("core.hooksPath=", args[4]);
            Assert.Equal("-C", args[5]);
        });
    }

    [Fact]
    public void PathWhitelistGuard_ValidatesAllowedDirectoryPathsAndBlocksTraversalOrOutsideRoots()
    {
        using var fx = new TempDashboardFixture();
        Assert.True(PathWhitelistGuard.IsAllowedDirectoryPath(fx.MobaFlowPath, [fx.RootPath]));
        Assert.False(PathWhitelistGuard.IsAllowedDirectoryPath(Path.Combine(fx.RootPath, "..", "outside"), [fx.RootPath]));
        Assert.False(PathWhitelistGuard.IsAllowedDirectoryPath("${SWARM_REPOS_ROOT}/MOBAflow", [fx.RootPath]));
        Assert.False(PathWhitelistGuard.IsAllowedDirectoryPath(fx.MobaFlowPath, [fx.AgentsFlowPath]));
    }

    [Fact]
    public void SwarmLiveBroadcastService_MultiWorkspaceFingerprintReflectsSeatAndPodStateChanges()
    {
        var now = DateTimeOffset.UtcNow;
        var basePod = new WorkspaceProjectPodInfo(
            WorkspaceId: "mobaflow",
            DisplayName: "MOBAflow",
            GitHubRepository: "ahuelsmann/MOBAflow",
            RepoAvailable: true,
            HeadShort: "aaa1111",
            HeadSubject: "init",
            HeadCommittedAtUtc: now,
            ActiveGoal: "Goal A",
            CurrentSlice: "Slice 1",
            LeadAgent: "codex",
            IsLeadActive: true,
            Decisions: ["D1"],
            Seats:
            [
                new VirtualMasterSeatInfo("codex", "ChatGPT Codex", "P2", "ChatGPT Codex", "GPT-6.2 Sol", "idle", true, null, null, null, 0, now)
            ],
            ActiveWorktrees: [],
            ActiveLockCount: 0,
            QueuedIdeaCount: 0,
            QueuedIdeas: [],
            Commits24hCount: 1);

        var summaryA = new MultiWorkspaceSummary(now, [basePod], [], 1, 1, [], new SourceHealth("ok", now));
        var summaryB = new MultiWorkspaceSummary(
            now,
            [basePod with
            {
                Seats =
                [
                    basePod.Seats[0] with { EffectiveState = "building", Activity = "Editing X" }
                ]
            }],
            [],
            1,
            1,
            [],
            new SourceHealth("ok", now));

        var keyA = SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint(summaryA);
        var keyB = SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint(summaryB);

        Assert.NotEqual(keyA, keyB);
    }

    [Fact]
    public void FamilyCoverageAndFingerprintReflectSubTasks()
    {
        var now = DateTimeOffset.UtcNow;
        ProjectSubTaskInfo Task(long id, string family, string risk, string status = "pending") =>
            new(id, "agentsflow", null, $"T{id}", "parallel", status, family, null, null, null, risk, now);

        var none = MultiWorkspaceProvider.BuildFamilyCoverage([], []);
        Assert.False(none.OpenAi || none.Claude || none.Gemini);
        Assert.Equal("M", none.RiskClass);

        var all = MultiWorkspaceProvider.BuildFamilyCoverage(
            [Task(1, "openai", "M"), Task(2, "claude", "H"), Task(3, "gemini", "L")], []);
        Assert.True(all.OpenAi && all.Claude && all.Gemini);
        Assert.Equal("H", all.RiskClass);

        var lowOnly = MultiWorkspaceProvider.BuildFamilyCoverage([Task(1, "claude", "L")], []);
        Assert.Equal("L", lowOnly.RiskClass);
        Assert.False(lowOnly.OpenAi);

        var pod = new WorkspaceProjectPodInfo(
            "agentsflow", "AGENTSflow", "ahuelsmann/AGENTSflow", true, "abc", null, now, null, null, null, false,
            [], [], [], 0, 0, []);
        var summaryA = new MultiWorkspaceSummary(now, [pod], [], 0, 0, [], new SourceHealth("ok", now));
        var summaryB = new MultiWorkspaceSummary(
            now, [pod with { ActiveSubTasks = [Task(1, "openai", "M")], FamilyCoverage = all }], [], 0, 0, [], new SourceHealth("ok", now));
        Assert.NotEqual(
            SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint(summaryA),
            SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint(summaryB));
    }

    [Fact]
    public void FingerprintReflectsTriFamilyRoundState()
    {
        var now = DateTimeOffset.UtcNow;
        var pod = new WorkspaceProjectPodInfo(
            "agentsflow", "AGENTSflow", "ahuelsmann/AGENTSflow", true, "abc", null, now, null, null, null, false,
            [], [], [], 0, 0, []);
        MultiWorkspaceSummary Summary(WorkspaceProjectPodInfo p) =>
            new(now, [p], [], 0, 0, [], new SourceHealth("ok", now));

        var plan = Summary(pod with { RoundState = new TriFamilyRoundInfo("plan", 1, "pending", "pending", "pending") });
        var review = Summary(pod with { RoundState = new TriFamilyRoundInfo("review", 1, "pass", "active", "pending") });
        var round2 = Summary(pod with { RoundState = new TriFamilyRoundInfo("review", 2, "pass", "active", "pending") });

        var keys = new[] { plan, review, round2 }
            .Select(SwarmLiveBroadcastService.BuildMultiWorkspaceFingerprint)
            .ToHashSet();
        Assert.Equal(3, keys.Count);
    }

    [Theory]
    [InlineData("AGENTSflow Monitor", true)]
    [InlineData("AiSwarmX Monitor", true)]
    [InlineData("AiSmarmX Monitor", true)]
    [InlineData("  monitor ", true)]
    [InlineData("AGENTSflow Core Council", false)]
    [InlineData("GPT-6.2 Sol", false)]
    [InlineData(null, false)]
    public void HumanMonitorSessionNamesAreRecognized(string? name, bool expected)
    {
        Assert.Equal(expected, HumanMonitorSessions.IsHumanMonitorName(name));
    }

    private static ResolvedDashboardPaths CreatePaths(TempDashboardFixture fx, string swarmBusDbPath) =>
        new(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty,
            swarmBusDbPath);
}
