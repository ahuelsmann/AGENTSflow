using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class DailyAuditRunnerTests
{
    [Fact]
    public async Task RunAsync_HealthyWorkspaceAndConsistentSwarmBus_ReturnsHealthyReport()
    {
        using var fx = new TempSchedulerFixture();
        var store = new SwarmBusStore(fx.DbPath);
        store.EnsureInitialized();

        var repoPath = "/workspaces/sample-repo";
        var fs = new FakeWorkspaceFileSystem()
            .AddDirectory(repoPath)
            .AddDirectory(Path.Combine(repoPath, "docs"))
            .AddFile(Path.Combine(repoPath, "README.md"), "# Sample", "See [guide](docs/guide.md) and [site](https://example.org).")
            .AddFile(Path.Combine(repoPath, "docs", "guide.md"), "# Guide")
            .AddFile(Path.Combine(repoPath, "CHANGELOG.md"), "# Changelog", "## [4.7.0] - 2026-12-08")
            .AddFile(Path.Combine(repoPath, "Directory.Build.props"), "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");

        var processRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repoPath}\nHEAD abcdef12\nbranch refs/heads/main\n\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var runner = new DailyAuditRunner(processRunner, fs);
        var report = await runner.RunAsync([repoPath], fx.DbPath, dryRun: true);

        Assert.Equal("healthy", report.OverallStatus);
        Assert.True(report.DryRun);
        Assert.False(report.HasWarningsOrErrors);
        Assert.True(report.SwarmBus.DatabaseExists);
        Assert.True(report.SwarmBus.SchemaConsistent);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, report.SwarmBus.UserVersion);
        Assert.Equal(0, report.SwarmBus.ActiveLockCount);
        Assert.Equal(0, report.SwarmBus.UnreadInboxCount);
        Assert.Equal(0, report.SwarmBus.StaleUnreadCount);

        var ws = Assert.Single(report.Workspaces);
        Assert.Equal("healthy", ws.Status);
        Assert.Equal("4.7.0", ws.ChangelogVersion);
        Assert.Equal("4.7.0", ws.PropsVersion);
        Assert.True(ws.ReadmeExists);
        Assert.True(ws.DocsDirectoryExists);
        Assert.Equal(0, ws.BrokenDocLinkCount);
        Assert.False(ws.DocsStale);

        var table = SchedulerReportFormatter.FormatDailyAuditTable(report);
        Assert.Contains("HEALTHY", table, StringComparison.Ordinal);
        var json = SchedulerReportFormatter.ToJson(report);
        Assert.Contains("\"overallStatus\": \"healthy\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_VersionMismatchDirtyGitAndPrunableWorktrees_EmitsWarningsAndActions()
    {
        using var fx = new TempSchedulerFixture();
        var repoPath = "/workspaces/app-a";
        var staleWt = "/workspaces/app-a-wt/stale";
        var activeWt = "/workspaces/app-a-wt/active";
        var fs = new FakeWorkspaceFileSystem()
            .AddDirectory(repoPath)
            .AddDirectory(activeWt)
            .AddDirectory(Path.Combine(repoPath, "docs"))
            .AddFile(Path.Combine(repoPath, "README.md"), "# App A")
            .AddFile(Path.Combine(repoPath, "CHANGELOG.md"), "## [4.7.0] - 2026-12-08")
            .AddFile(Path.Combine(repoPath, "Directory.Build.props"), "<Project><PropertyGroup><Version>4.6.0</Version></PropertyGroup></Project>");

        var seenGitArgs = new List<IReadOnlyList<string>>();
        var statusCallCount = 0;
        var processRunner = new FakeProcessRunner((_, args) =>
        {
            seenGitArgs.Add(args);
            if (args.Contains("status"))
            {
                statusCallCount++;
                return new ProcessRunResult(0, " M src/Program.cs\n?? notes.txt\n", string.Empty);
            }

            if (args.Contains("worktree"))
            {
                var wtOut = $"worktree {repoPath}\nHEAD 11111111\nbranch refs/heads/main\n\n" +
                            $"worktree {activeWt}\nHEAD 33333333\nbranch refs/heads/feat-active\n\n" +
                            $"worktree {staleWt}\nHEAD 22222222\nbranch refs/heads/feat-old\nprunable gitdir missing\n\n";
                return new ProcessRunResult(0, wtOut, string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var runner = new DailyAuditRunner(processRunner, fs);
        var report = await runner.RunAsync([repoPath], fx.DbPath, dryRun: true);

        Assert.Equal("warnings", report.OverallStatus);
        Assert.True(report.HasWarningsOrErrors);
        Assert.False(File.Exists(fx.DbPath));

        var ws = Assert.Single(report.Workspaces);
        Assert.True(ws.IsDirty);
        Assert.Equal(2, ws.DirtyFileCount);
        Assert.Equal(2, ws.ExtraWorktreeCount);
        Assert.Equal(1, ws.PrunableWorktreeCount);
        Assert.Equal(1, ws.DirtyWorktreeCount);
        Assert.Equal(2, statusCallCount);
        Assert.Contains(ws.Findings, static f => f.Code == "version_mismatch");
        Assert.Contains(ws.Findings, static f => f.Code == "git_dirty_state");
        Assert.Contains(ws.Findings, static f => f.Code == "git_prunable_worktrees");
        Assert.NotEmpty(report.RecommendedActions);
        Assert.NotEmpty(seenGitArgs);
        Assert.All(seenGitArgs, static args =>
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
    public async Task RunAsync_DocumentationDriftAndBrokenLinks_DetectsMissingDocsBrokenLinksAndStaleSrcCommits()
    {
        using var fx = new TempSchedulerFixture();
        var repoPath = "/workspaces/doc-drift";
        var fs = new FakeWorkspaceFileSystem()
            .AddDirectory(repoPath)
            .AddFile(
                Path.Combine(repoPath, "README.md"),
                "# Repo",
                "Broken: [missing](docs/nonexistent.md)",
                "Escaping: [escape](../secret.md)",
                "Ignored code: `[inline](docs/fake.md)`",
                "```markdown",
                "[fenced](docs/fenced-fake.md)",
                "```")
            .AddFile(Path.Combine(repoPath, "CHANGELOG.md"), "## [1.0.0] - 2026-12-08");

        var processRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repoPath}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty);
            }

            if (args.Contains("log") && args.Contains("README.md"))
            {
                return new ProcessRunResult(0, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n", string.Empty);
            }

            if (args.Contains("rev-list") && args.Contains("src"))
            {
                return new ProcessRunResult(0, "14\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var runner = new DailyAuditRunner(processRunner, fs);
        var report = await runner.RunAsync([repoPath], fx.DbPath, dryRun: true);

        Assert.Equal("warnings", report.OverallStatus);
        var ws = Assert.Single(report.Workspaces);
        Assert.True(ws.ReadmeExists);
        Assert.False(ws.DocsDirectoryExists);
        Assert.Equal(2, ws.BrokenDocLinkCount);
        Assert.Contains("README.md -> docs/nonexistent.md", ws.BrokenDocLinks!);
        Assert.Contains("README.md -> ../secret.md", ws.BrokenDocLinks!);
        Assert.Equal(14, ws.CommitsSinceLastDocUpdate);
        Assert.True(ws.DocsStale);

        Assert.Contains(ws.Findings, static f => f.Code == "docs_directory_missing");
        Assert.Contains(ws.Findings, static f => f.Code == "docs_broken_links");
        Assert.Contains(ws.Findings, static f => f.Code == "docs_drift_stale");
    }

    [Fact]
    public async Task RunAsync_SwarmBusCommunicationStauAndAuditCadence_DetectsStaleUnreadAcrossWorkspaces()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });

        const string auditedSha = "1234567890abcdef1234567890abcdef12345678";
        const string mainTipSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            Agent: "system-auditor",
            WorkspaceId: "agentsflow",
            LifecyclePhase: "auditing"));
        await store.UpdateProjectStateAsync(new ProjectStateUpdateRequest(
            Agent: "system-auditor",
            WorkspaceId: "agentsflow",
            LifecyclePhase: "done",
            SolStatus: "pass",
            OpusStatus: "pass",
            GeminiStatus: "pass",
            SolModel: "gpt-6.2-sol",
            OpusModel: "claude-opus-5-5",
            GeminiModel: "gemini-4-carbon-medium",
            LastAuditSha: auditedSha,
            LastAuditAtUtc: clock.GetUtcNow()));

        // Two stale messages (> 24h old) across workspaces, plus one fresh message and an active lock.
        await store.SendMessageAsync(new SwarmSendRequest("codex-p2", "claude-coo", "legacy-handoff", "Old handoff", WorkspaceId: "agentsflow"));
        await store.SendMessageAsync(new SwarmSendRequest("codex-p2", "all", "closed-slice", "Old broadcast", WorkspaceId: "mobaflow"));
        clock.Advance(TimeSpan.FromHours(30));
        await store.SendMessageAsync(new SwarmSendRequest("codex-p2", "coordinator", "active", "Fresh message", WorkspaceId: "agentsflow"));
        await store.ClaimLocksAsync(new LockClaimRequest(
            Agent: "codex-p2",
            Paths: ["src/AGENTSflow.Scheduler.Core/**"],
            WorkspaceId: "agentsflow"));

        var repoPath = "/workspaces/agentsflow";
        var fs = new FakeWorkspaceFileSystem()
            .AddDirectory(repoPath)
            .AddDirectory(Path.Combine(repoPath, "docs"))
            .AddFile(Path.Combine(repoPath, "README.md"), "# AGENTSflow")
            .AddFile(Path.Combine(repoPath, "AGENTSflow.slnx"), "<Solution />")
            .AddFile(Path.Combine(repoPath, "CHANGELOG.md"), "## [4.7.0] - 2026-12-08");

        var processRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repoPath}\nHEAD {mainTipSha}\nbranch refs/heads/main\n\n", string.Empty);
            }

            if (args.Contains("rev-parse") && args.Contains("main"))
            {
                return new ProcessRunResult(0, $"{mainTipSha}\n", string.Empty);
            }

            if (args.Contains("merge-base") && args.Contains("--is-ancestor"))
            {
                return new ProcessRunResult(0, string.Empty, string.Empty);
            }

            if (args.Contains("rev-list") && args.Contains($"{auditedSha}..{mainTipSha}"))
            {
                return new ProcessRunResult(0, "9\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var runner = new DailyAuditRunner(processRunner, fs, timeProvider: clock);
        var report = await runner.RunAsync([repoPath], fx.DbPath, dryRun: true, staleUnreadThresholdHours: 24);

        Assert.Equal("warnings", report.OverallStatus);
        Assert.Equal(1, report.SwarmBus.ActiveLockCount);
        Assert.Equal(3, report.SwarmBus.UnreadInboxCount);
        Assert.Equal(2, report.SwarmBus.StaleUnreadCount);
        Assert.Equal(24, report.SwarmBus.StaleUnreadThresholdHours);
        Assert.Equal(2, report.SwarmBus.StaleUnreadBreakdown!.Count);
        Assert.Contains(report.SwarmBus.StaleUnreadBreakdown, static g => g.Recipient == "claude-coo" && g.WorkspaceId == "agentsflow" && g.Count == 1);
        Assert.Contains(report.SwarmBus.StaleUnreadBreakdown, static g => g.Recipient == "all" && g.WorkspaceId == "mobaflow" && g.Count == 1);

        var ws = Assert.Single(report.Workspaces);
        Assert.Equal("agentsflow", ws.WorkspaceId);
        Assert.Equal(9, ws.CommitsSinceLastAudit);
        Assert.True(ws.AuditDue);
        Assert.Contains(ws.Findings, static f => f.Code == "audit_cadence_due");
        Assert.Contains(report.Findings, static f => f.Code == "swarmbus_active_locks");
        Assert.Contains(report.Findings, static f => f.Code == "swarmbus_unread_inbox");
        Assert.Contains(report.Findings, static f => f.Code == "swarmbus_communication_stau");
        Assert.Contains(report.RecommendedActions, static r => r.Contains("--ack-stale-hours 24", StringComparison.Ordinal));

        var table = SchedulerReportFormatter.FormatDailyAuditTable(report);
        Assert.Contains("Communication-Stau Breakdown", table, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_MissingWorkspaceAndCorruptSchemaVersion_ReturnsErrorStatus()
    {
        using var fx = new TempSchedulerFixture();
        var store = new SwarmBusStore(fx.DbPath);
        store.EnsureInitialized();

        // Force schema_migrations mismatch against PRAGMA user_version without auto-migrating in dry-run.
        using (var conn = new SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 1;";
            cmd.ExecuteNonQuery();
        }

        var runner = new DailyAuditRunner(
            new FakeProcessRunner((_, _) => new ProcessRunResult(0, string.Empty, string.Empty)),
            new FakeWorkspaceFileSystem());

        var report = await runner.RunAsync(["/does/not/exist"], fx.DbPath, dryRun: true);

        Assert.Equal("error", report.OverallStatus);
        Assert.False(report.SwarmBus.SchemaConsistent);
        Assert.Contains(report.Findings, static f => f.Code == "swarmbus_schema_inconsistent" && f.Severity == AuditSeverity.Error);
        Assert.Contains(report.Findings, static f => f.Code == "workspace_missing" && f.Severity == AuditSeverity.Error);
    }

    [Fact]
    public async Task RunAsync_Exact24hBoundaryAndJunctionReparsePoint_EnforcesStrictCutoffAndContainment()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.SendMessageAsync(new SwarmSendRequest("codex", "all", "boundary-exact", "At exact 24h"));
        clock.Advance(TimeSpan.FromHours(24));

        var repoDir = fx.CreateWorkspaceDir(
            "physical-ws",
            changelogContent: "## [4.7.0] - 2026-12-08\n",
            propsContent: "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");
        var outsideDir = fx.CreateWorkspaceDir("outside-secret");
        File.WriteAllText(Path.Combine(outsideDir, "secret.md"), "# Secret [leak](https://evil.example)");

        // Create an unprivileged directory junction on Windows (or symlink on Unix) pointing outside the workspace.
        var docsLinkPath = Path.Combine(repoDir, "docs", "linked-outside");
        var linkedCreated = TryCreateDirectoryLinkOrJunction(docsLinkPath, outsideDir);

        File.WriteAllText(
            Path.Combine(repoDir, "README.md"),
            "# Physical\n[outside](docs/linked-outside/secret.md)\n");

        var processRunner = new FakeProcessRunner((_, args) =>
            args.Contains("worktree")
                ? new ProcessRunResult(0, $"worktree {repoDir}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty)
                : new ProcessRunResult(0, string.Empty, string.Empty));

        var runner = new DailyAuditRunner(processRunner, PhysicalWorkspaceFileSystem.Shared, timeProvider: clock);
        var report = await runner.RunAsync([repoDir], fx.DbPath, dryRun: true, staleUnreadThresholdHours: 24);

        // Exact 24h message must NOT be flagged as > 24h backlog.
        Assert.Equal(0, report.SwarmBus.StaleUnreadCount);

        if (linkedCreated)
        {
            var ws = Assert.Single(report.Workspaces);
            Assert.True(ws.BrokenDocLinkCount >= 1);
            Assert.Contains("README.md -> docs/linked-outside/secret.md", ws.BrokenDocLinks!);
        }
    }

    private static bool TryCreateDirectoryLinkOrJunction(string linkPath, string targetPath)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                proc?.WaitForExit(5000);
                return proc?.ExitCode == 0;
            }

            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
