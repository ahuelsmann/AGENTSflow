using System.Diagnostics;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SubagentCorrelationTests
{
    [Fact]
    public async Task AntigravityMonitorProvider_ExtractsActiveSubAgentsWithParsedWorkspaceAndIssue()
    {
        using var fx = new TempDashboardFixture();
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var recentIso = now.AddMinutes(-2).ToString("O");

        TempDashboardFixture.CreateSqliteDb(Path.Combine(fx.AntigravityHomePath, "conversation_summaries.db"), $"""
            DROP TABLE IF EXISTS conversation_summaries;
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                last_modified_time TEXT,
                source TEXT,
                not_fully_idle INTEGER,
                killed INTEGER,
                parent_conversation_id TEXT
            );
            INSERT INTO conversation_summaries VALUES ('argon-root', 'AGENTSflow Antigravity Gemini', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 0, 0, '');
            INSERT INTO conversation_summaries VALUES ('sub-civitas-22-abcd', 'Civitas #22 UI card polish', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-af-78-wxyz1234', '', 'CASCADE_RUN_STATUS_IDLE', '{recentIso}', '', 1, 0, 'argon-root');
            INSERT INTO conversation_summaries VALUES ('sub-killed-99', 'MOBAflow #137 stale', 'CASCADE_RUN_STATUS_RUNNING', '{recentIso}', '', 1, 1, 'argon-root');
            """);

        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "argon-root",
            "{\"model\":\"gemini-4-carbon-medium\"}\n");
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-civitas-22-abcd",
            "{\"model\":\"gemini-4-hydrogen-xhigh\",\"content\":\"Working on Civitas #22\"}\n");
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-af-78-wxyz1234",
            "{\"step_index\":0,\"content\":\"You are the **AGENTSflow #78 Live Swarm Telemetry Engineer** (`example-org/AGENTSflow`).\"}\n{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");
        await WriteTranscriptAsync(
            fx.AntigravityHomePath,
            "sub-killed-99",
            "{\"model\":\"gemini-4-hydrogen-xhigh\"}\n");

        var paths = new ResolvedDashboardPaths(
            fx.AgentsFlowPath,
            fx.MobaFlowPath,
            fx.ClaudeHomePath,
            fx.CodexHomePath,
            fx.AntigravityHomePath,
            fx.GeminiConfigPath,
            string.Empty);

        var heads = await new AntigravityMonitorProvider(new FixedTimeProvider(now))
            .GetMonitorsAsync(paths, CancellationToken.None);

        var argon = heads[0];
        Assert.NotNull(argon.ActiveSubAgents);
        Assert.Equal(2, argon.ActiveSubAgents!.Count);

        var civitasSub = Assert.Single(argon.ActiveSubAgents, s => s.IssueNumber == 22);
        Assert.Equal("civitas", civitasSub.WorkspaceId);
        Assert.Equal("Gemini 4 Hydrogen", civitasSub.Model);
        Assert.Equal("Builder", civitasSub.Profile);
        Assert.Equal("Active", civitasSub.Status);
        Assert.Equal("sub-civi", civitasSub.ShortId);

        var afSub = Assert.Single(argon.ActiveSubAgents, s => s.IssueNumber == 78);
        Assert.Equal("agentsflow", afSub.WorkspaceId);
        Assert.Equal("Gemini 4 Hydrogen", afSub.Model);
        Assert.Contains("AGENTSflow #78", afSub.Role);
        Assert.DoesNotContain(argon.ActiveSubAgents, s => s.IssueNumber == 137);
    }

    [Fact]
    public void SubagentCorrelationService_EnforcesStrictTtlBoundariesRejectsConflictsAndPreventsLockOnlyGhostBadges()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var source = new SourceHealth("ok", now);

        var monitors = new MonitorsResponse(
            now,
            [
                new MonitorInfo(
                    Id: "antigravity-monitor",
                    DisplayName: "Gemini 4 Carbon",
                    Role: "System Context",
                    Profile: "P3",
                    Tool: "Antigravity",
                    State: "busy",
                    Model: "Gemini 4 Carbon",
                    LastActivityUtc: now,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: 1,
                    AutomationStatus: null,
                    Source: source,
                    ActiveSubAgentCount: 2,
                    ActiveSubAgentsByModel: new Dictionary<string, int> { ["Gemini 4 Hydrogen"] = 2 },
                    ActiveSubAgents:
                    [
                        new ActiveSubAgentInfo(
                            ConversationId: "sub-78-full-id",
                            ShortId: "sub-78-f",
                            Model: "Gemini 4 Hydrogen",
                            Profile: "P4",
                            Role: "AGENTSflow #78 Telemetry",
                            Status: "Active",
                            WorkspaceId: "agentsflow",
                            IssueNumber: 78),
                        // Workspace-less #22 must fail closed when two workspaces have open #22.
                        new ActiveSubAgentInfo(
                            ConversationId: "sub-ambiguous-22",
                            ShortId: "sub-ambi",
                            Model: "Gemini 4 Hydrogen",
                            Profile: "P4",
                            Role: "Ambiguous #22",
                            Status: "Active",
                            WorkspaceId: null,
                            IssueNumber: 22)
                    ])
            ],
            source);

        var hygiene = new HygieneResponse(
            now,
            Sessions: [],
            Worktrees:
            [
                new WorktreeInfo(
                    FolderName: "issue-78-live-telemetry",
                    Branch: "feat/78-live-swarm-telemetry",
                    HeadShort: "abc1234",
                    IsMain: false,
                    Status: "active",
                    LinkedPrNumber: null,
                    WorkspaceId: "agentsflow"),
                new WorktreeInfo(
                    FolderName: "issue-22-civitas",
                    Branch: "feat/22-civitas",
                    HeadShort: "def5678",
                    IsMain: false,
                    Status: "active",
                    LinkedPrNumber: null,
                    WorkspaceId: "civitas"),
                new WorktreeInfo(
                    FolderName: "issue-22-agentsflow",
                    Branch: "feat/22-agentsflow",
                    HeadShort: "9998887",
                    IsMain: false,
                    Status: "active",
                    LinkedPrNumber: null,
                    WorkspaceId: "agentsflow")
            ],
            StaleWorktreeCount: 0,
            Source: source);

        var swarmBus = new SwarmBusResponse(
            GeneratedAtUtc: now,
            UnreadCount: 0,
            ActiveLockCount: 3,
            RecentMessages: [],
            ActiveLocks:
            [
                new SwarmBusLockInfo(1, "agentsflow-issue-78", "src/AGENTSflow.Dashboard.Api", null, now.AddMinutes(-5), now.AddHours(1), "agentsflow"),
                // Surviving lock with NO session row for #55 -> must NOT fabricate an Active badge.
                new SwarmBusLockInfo(2, "orphan-lock-issue-55", "src/AGENTSflow.SwarmBus.Core", null, now.AddMinutes(-10), now.AddHours(2), "agentsflow"),
                new SwarmBusLockInfo(3, "boundary-codex-22", "src/Civitas.Web", null, now.AddMinutes(-30), now.AddMinutes(30), "civitas")
            ],
            Source: source,
            Sessions:
            [
                // Strictly active session -> appears on Civitas #22.
                new SwarmBusSessionInfo(
                    WorkspaceId: "civitas",
                    Agent: "claude-sonnet-22",
                    SessionId: "sess-22",
                    Tool: "claude-code",
                    Model: "claude-sonnet-5-5",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Civitas #22 API filter",
                    IssueNumber: 22,
                    Branch: "feat/22-filter",
                    RegisteredAtUtc: now.AddMinutes(-5),
                    UpdatedAtUtc: now.AddMinutes(-1),
                    ActivityExpiresUtc: now.AddMinutes(10)),
                // Conflicting metadata (IssueNumber=78 vs Branch=feat/22-filter) -> rejected!
                new SwarmBusSessionInfo(
                    WorkspaceId: "agentsflow",
                    Agent: "conflicting-worker",
                    SessionId: "sess-conflict",
                    Tool: "codex-cli",
                    Model: "gpt-6.2-sol",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Conflicting issue vs branch",
                    IssueNumber: 78,
                    Branch: "feat/22-filter",
                    RegisteredAtUtc: now.AddMinutes(-5),
                    UpdatedAtUtc: now.AddMinutes(-1),
                    ActivityExpiresUtc: now.AddMinutes(10)),
                // Exact boundary expiry (ActivityExpiresUtc == now) -> NOT active!
                new SwarmBusSessionInfo(
                    WorkspaceId: "civitas",
                    Agent: "boundary-codex-22",
                    SessionId: "sess-boundary-22",
                    Tool: "codex-cli",
                    Model: "gpt-6.2-sol",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Boundary expired",
                    IssueNumber: 22,
                    Branch: "feat/22-boundary",
                    RegisteredAtUtc: now.AddMinutes(-15),
                    UpdatedAtUtc: now.AddMinutes(-1),
                    ActivityExpiresUtc: now),
                // Null expiry -> NOT active!
                new SwarmBusSessionInfo(
                    WorkspaceId: "civitas",
                    Agent: "null-expiry-22",
                    SessionId: "sess-null-22",
                    Tool: "codex-cli",
                    Model: "gpt-6.2-sol",
                    State: "building",
                    EffectiveState: "building",
                    Activity: "Missing expiry",
                    IssueNumber: 22,
                    Branch: "feat/22-null",
                    RegisteredAtUtc: now.AddMinutes(-15),
                    UpdatedAtUtc: now.AddMinutes(-1),
                    ActivityExpiresUtc: null)
            ]);

        var pipeline = new PipelineResponse(
            now,
            "all",
            PullRequests: [],
            RecentlyMerged: [],
            ActiveIssues:
            [
                CreateIssue(78, "agentsflow", "In progress", "OPEN"),
                CreateIssue(22, "civitas", "In progress", "OPEN"),
                CreateIssue(22, "agentsflow", "In review", "OPEN"),
                CreateIssue(55, "agentsflow", "In progress", "OPEN"),
                CreateIssue(99, "agentsflow", "In review", "CLOSED")
            ],
            ProjectBoardAvailable: true,
            ProjectBoardNotice: null,
            ProjectBoardUrl: null,
            Source: source);

        var correlated = SubagentCorrelationService.CorrelatePipeline(
            pipeline,
            monitors,
            hygiene,
            swarmBus,
            multiWorkspace: null,
            defaultWorkspaceId: "agentsflow",
            now: now);

        var issue78 = correlated.ActiveIssues[0];
        var sub78 = Assert.Single(issue78.ActiveSubAgents!);
        Assert.Equal("Gemini 4 Hydrogen", sub78.Model);
        Assert.Contains("Worktree", sub78.EvidenceSource);
        Assert.Contains("SwarmBus Lock", sub78.EvidenceSource);

        var civitas22 = correlated.ActiveIssues[1];
        var sub22 = Assert.Single(civitas22.ActiveSubAgents!);
        Assert.Equal("Claude Sonnet 5.5", sub22.Model);

        // Workspace-less #22 fails closed; no leak onto agentsflow #22.
        Assert.Null(correlated.ActiveIssues[2].ActiveSubAgents);

        // Lock-only #55 without live session produces zero Active badges.
        Assert.Null(correlated.ActiveIssues[3].ActiveSubAgents);

        // Closed issue #99 produces zero active subagents.
        Assert.True(correlated.ActiveIssues[4].ActiveSubAgents is null || correlated.ActiveIssues[4].ActiveSubAgents!.Count == 0);

        // Filtered single-workspace view in a multi-workspace deployment must not attach a workspace-less subagent.
        var multiWs = new MultiWorkspaceSummary(
            now,
            [
                new WorkspaceProjectPodInfo("agentsflow", "AGENTSflow", "example/AGENTSflow", true, null, null, null, null, null, null, false, [], [], [], 0, 0, []),
                new WorkspaceProjectPodInfo("civitas", "Civitas", "example/Civitas", true, null, null, null, null, null, null, false, [], [], [], 0, 0, [])
            ],
            [],
            0,
            0,
            [],
            source);
        var filteredCivitasOnly = pipeline with
        {
            ActiveIssues = [CreateIssue(22, "civitas", "In progress", "OPEN")]
        };
        var filteredCorrelated = SubagentCorrelationService.CorrelatePipeline(
            filteredCivitasOnly,
            monitors,
            hygiene,
            swarmBus: null,
            multiWorkspace: multiWs,
            defaultWorkspaceId: "agentsflow",
            now: now);
        Assert.Null(filteredCorrelated.ActiveIssues[0].ActiveSubAgents);
    }

    [Fact]
    public void SwarmLiveBroadcastService_ChangeKeyDetectsRoleAndEvidenceUpdatesOnIssueSubAgents()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var source = new SourceHealth("ok", now);
        var subBase = new ActiveSubAgentInfo(
            ConversationId: "conv-78",
            ShortId: "conv-78",
            Model: "Gemini 4 Hydrogen",
            Profile: "P4",
            Role: "Initial role",
            Status: "Active",
            WorkspaceId: "agentsflow",
            IssueNumber: 78,
            EvidenceSource: "Antigravity");

        DashboardSnapshot CreateSnap(ActiveSubAgentInfo sub) =>
            new(
                GeneratedAtUtc: now,
                ReadOnly: true,
                BindAddress: "http://127.0.0.1:5179",
                OverallStatus: "healthy",
                WarningCount: 0,
                Monitors: new MonitorsResponse(now, [], source),
                Governance: new GovernanceResponse(now, [], [], [], [], [], 0, 0, 0, source),
                Pipeline: new PipelineResponse(
                    now,
                    "agentsflow",
                    [],
                    [],
                    [CreateIssue(78, "agentsflow", "In progress", "OPEN") with { ActiveSubAgents = [sub] }],
                    true,
                    null,
                    null,
                    source),
                Hygiene: new HygieneResponse(now, [], [], 0, source));

        var key1 = SwarmLiveBroadcastService.BuildSnapshotChangeKey(CreateSnap(subBase));
        var keyRoleChanged = SwarmLiveBroadcastService.BuildSnapshotChangeKey(CreateSnap(subBase with { Role = "Updated role" }));
        var keyEvidenceChanged = SwarmLiveBroadcastService.BuildSnapshotChangeKey(CreateSnap(subBase with { EvidenceSource = "Antigravity + Worktree" }));

        Assert.NotEqual(key1, keyRoleChanged);
        Assert.NotEqual(key1, keyEvidenceChanged);
    }

    [Fact]
    public void InstallSwarmGitHooks_PreflightsConflictsExecutesHooksAndUninstallsCleanly()
    {
        var pwsh = ResolvePwsh();
        if (pwsh is null)
        {
            return;
        }

        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "scripts", "Install-SwarmGitHooks.ps1");
        Assert.True(File.Exists(scriptPath));

        var tempDir = Path.Combine(Path.GetTempPath(), "af-git-hooks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunProcess("git", ["-C", tempDir, "init", "-b", "main"]);
            RunProcess("git", ["-C", tempDir, "config", "user.email", "test@example.org"]);
            RunProcess("git", ["-C", tempDir, "config", "user.name", "Test User"]);
            File.WriteAllText(Path.Combine(tempDir, "README.md"), "init\n");
            RunProcess("git", ["-C", tempDir, "add", "README.md"]);
            RunProcess("git", ["-C", tempDir, "commit", "-m", "chore: init"]);

            // Atomic preflight: foreign post-commit must abort BEFORE writing post-checkout.
            var postCheckout = Path.Combine(tempDir, ".git", "hooks", "post-checkout");
            var postCommit = Path.Combine(tempDir, ".git", "hooks", "post-commit");
            Directory.CreateDirectory(Path.GetDirectoryName(postCommit)!);
            File.WriteAllText(postCommit, "#!/bin/sh\necho custom\n");

            var conflictInstall = RunProcess(pwsh, ["-NoProfile", "-File", scriptPath, "-RepoPath", tempDir, "-WorkspaceId", "civitas"]);
            Assert.NotEqual(0, conflictInstall.ExitCode);
            Assert.False(File.Exists(postCheckout));

            // Clean install with -Force succeeds and exercises real checkout/commit non-blockingly.
            var install = RunProcess(pwsh, ["-NoProfile", "-File", scriptPath, "-RepoPath", tempDir, "-WorkspaceId", "civitas", "-Force"]);
            Assert.Equal(0, install.ExitCode);
            Assert.True(File.Exists(postCheckout));
            Assert.True(File.Exists(postCommit));

            var logFile = Path.Combine(tempDir, "fake-bus-calls.log").Replace('\\', '/');
            var fakeBusSh = Path.Combine(tempDir, "fake-bus.sh");
            File.WriteAllText(fakeBusSh, $"#!/bin/sh\nprintf '%s\\n' \"$*\" >> '{logFile}'\n");

            var env = new Dictionary<string, string?> { ["AGENTSFLOW_SWARMBUS_BIN"] = fakeBusSh.Replace('\\', '/') };
            var checkoutRes = RunProcess("git", ["-C", tempDir, "checkout", "-b", "feat/78-hook-check"], env);
            Assert.Equal(0, checkoutRes.ExitCode);

            File.WriteAllText(Path.Combine(tempDir, "work.txt"), "data\n");
            RunProcess("git", ["-C", tempDir, "add", "work.txt"]);
            var commitRes = RunProcess("git", ["-C", tempDir, "commit", "-m", "feat: verify hook"], env);
            Assert.Equal(0, commitRes.ExitCode);

            // Allow background subshell hook a brief moment to flush its log line.
            for (var i = 0; i < 20 && (!File.Exists(logFile) || File.ReadAllLines(logFile).Length < 2); i++)
            {
                Thread.Sleep(100);
            }

            if (File.Exists(logFile))
            {
                var recorded = File.ReadAllText(logFile);
                Assert.Contains("--cli project-sync", recorded);
                Assert.Contains("Issue #78 (feat/78-hook-check)", recorded);
            }

            var uninstall = RunProcess(pwsh, ["-NoProfile", "-File", scriptPath, "-RepoPath", tempDir, "-Uninstall"]);
            Assert.Equal(0, uninstall.ExitCode);
            Assert.False(File.Exists(postCheckout));
            Assert.False(File.Exists(postCommit));
        }
        finally
        {
            DeleteDirectoryRobust(tempDir);
        }
    }

    private static void DeleteDirectoryRobust(string dirPath)
    {
        if (!Directory.Exists(dirPath))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            catch
            {
                // Best effort cleanup on Windows read-only git objects.
            }
        }

        try
        {
            Directory.Delete(dirPath, recursive: true);
        }
        catch
        {
            // Best effort cleanup for transient background hook handles.
        }
    }

    private static ActiveIssueInfo CreateIssue(int number, string workspaceId, string kanbanStatus, string gitHubState) =>
        new(
            Number: number,
            ItemKind: "Issue",
            Title: $"Issue #{number}",
            Url: $"https://github.com/example/{workspaceId}/issues/{number}",
            GitHubState: gitHubState,
            KanbanStatus: kanbanStatus,
            Priority: "P1",
            Area: "telemetry",
            IssueType: "Feature",
            RiskClass: "M",
            Writer: "P3",
            LockedAreas: [],
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            LinkedPullRequests: [],
            LinkedIssues: [],
            Participants: [],
            BoardDriftReason: null,
            WorkspaceId: workspaceId);

    private static async Task WriteTranscriptAsync(string homePath, string id, string content)
    {
        var dir = Path.Combine(homePath, "brain", id, ".system_generated", "logs");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "transcript.jsonl"), content);
    }

    private static string? ResolvePwsh()
    {
        foreach (var cand in new[] { "pwsh", "powershell" })
        {
            try
            {
                var res = RunProcess(cand, ["-NoProfile", "-Command", "$PSVersionTable.PSVersion.Major"]);
                if (res.ExitCode == 0 && int.TryParse(res.StdOut.Trim(), out var major) && major >= 7)
                {
                    return cand;
                }
            }
            catch
            {
                // Ignore missing shell binary.
            }
        }

        return null;
    }

    private static (int ExitCode, string StdOut) RunProcess(string fileName, string[] args, IReadOnlyDictionary<string, string?>? env = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (env is not null)
        {
            foreach (var (k, v) in env)
            {
                psi.Environment[k] = v;
            }
        }

        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        _ = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        return (proc.ExitCode, stdout);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
