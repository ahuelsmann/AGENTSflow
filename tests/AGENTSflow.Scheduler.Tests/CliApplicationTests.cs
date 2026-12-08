using System.Text.Json;
using AGENTSflow.Cli;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class CliApplicationTests
{
    [Fact]
    public async Task HelpAndVersion_ReturnZero()
    {
        var app = new CliApplication();

        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        var helpExit = await app.RunAsync(["--help"], helpOut, helpErr, CancellationToken.None);

        Assert.Equal(0, helpExit);
        Assert.Contains("agentsflow audit --daily", helpOut.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, helpErr.ToString());

        using var verOut = new StringWriter();
        using var verErr = new StringWriter();
        var verExit = await app.RunAsync(["--version"], verOut, verErr, CancellationToken.None);

        Assert.Equal(0, verExit);
        Assert.StartsWith("agentsflow ", verOut.ToString().Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidCommandsAndFlags_ReturnExitCodeOne()
    {
        var app = new CliApplication();

        foreach (var badArgs in new[]
        {
            ["unknown-cmd"],
            ["audit", "--bogus"],
            ["audit", "--workspace"],
            ["audit", "--stale-hours", "0"],
            ["maintenance", "--bogus"],
            ["maintenance", "--ack-stale-hours", "-5"],
            ["daemon", "--interval-minutes", "0"],
            ["daemon", "--workspace", "--dry-run"],
            new[] { "bus", "invalid" },
        })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await app.RunAsync(badArgs, stdout, stderr, CancellationToken.None);
            Assert.Equal(1, exit);
            Assert.Contains("error:", stderr.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task BusStatus_IsStrictlyReadOnly_AndCorruptDbReturnsExitCodeOne()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { TimeProvider = clock });
        await store.ClaimLocksAsync(new LockClaimRequest("codex", ["src/**"], TtlMinutes: 5));
        clock.Advance(TimeSpan.FromHours(1));

        // Downgrade PRAGMA user_version to confirm bus status neither migrates nor prunes expired locks.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 2;";
            cmd.ExecuteNonQuery();
        }

        var app = new CliApplication(timeProvider: clock);
        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        var exit1 = await app.RunAsync(["bus", "status", "--json", "--db", fx.DbPath], out1, err1, CancellationToken.None);

        Assert.Equal(0, exit1);
        using (var doc = JsonDocument.Parse(out1.ToString()))
        {
            Assert.Equal(2, doc.RootElement.GetProperty("diagnostics").GetProperty("userVersion").GetInt32());
            Assert.Equal(0, doc.RootElement.GetProperty("status").GetProperty("activeLocks").GetArrayLength());
        }

        // Confirm expired lock row and PRAGMA user_version=2 survived untouched on disk.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(2L, Convert.ToInt64(verCmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
            using var lockCmd = conn.CreateCommand();
            lockCmd.CommandText = "SELECT COUNT(*) FROM locks;";
            Assert.Equal(1L, Convert.ToInt64(lockCmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        }

        // Corrupt SQLite file returns exit code 1 cleanly without unhandled exception.
        var corruptPath = Path.Combine(fx.RootPath, "corrupt.db");
        File.WriteAllText(corruptPath, "not-a-sqlite-file");
        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        var exit2 = await app.RunAsync(["bus", "status", "--db", corruptPath], out2, err2, CancellationToken.None);
        Assert.Equal(1, exit2);
        Assert.Contains("error:", err2.ToString(), StringComparison.Ordinal);

        using var out3 = new StringWriter();
        using var err3 = new StringWriter();
        var exit3 = await app.RunAsync(["daemon", "--once", "--dry-run", "--db", corruptPath, "--workspace", fx.RootPath], out3, err3, CancellationToken.None);
        Assert.Equal(1, exit3);
    }

    [Fact]
    public async Task AuditDryRunJson_OutputsValidReport_AndFailOnFindingsReturnsTwo()
    {
        using var fx = new TempSchedulerFixture();
        var cleanRepo = fx.CreateWorkspaceDir(
            "clean-ws",
            changelogContent: "## [4.7.0] - 2026-12-08\n",
            propsContent: "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");

        var dirtyRepo = fx.CreateWorkspaceDir("dirty-ws");

        var processRunner = new FakeProcessRunner((_, args) =>
        {
            var cIdx = args.ToList().IndexOf("-C");
            var repo = cIdx >= 0 && cIdx + 1 < args.Count ? args[cIdx + 1] : string.Empty;

            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repo}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty);
            }

            if (args.Contains("status") && repo.EndsWith("dirty-ws", StringComparison.OrdinalIgnoreCase))
            {
                return new ProcessRunResult(0, " M README.md\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var engine = new RoutineSchedulerEngine(
            new DailyAuditRunner(processRunner),
            new SwarmBusMaintenanceRunner());
        var app = new CliApplication(engine);

        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        var exit1 = await app.RunAsync(
            ["audit", "--daily", "--dry-run", "--json", "--workspace", cleanRepo, "--db", fx.DbPath, "--stale-hours", "12", "--fail-on-findings"],
            out1,
            err1,
            CancellationToken.None);

        Assert.Equal(0, exit1);
        using var doc = JsonDocument.Parse(out1.ToString());
        Assert.Equal("healthy", doc.RootElement.GetProperty("overallStatus").GetString());
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.Equal(12, doc.RootElement.GetProperty("swarmBus").GetProperty("staleUnreadThresholdHours").GetInt32());

        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        var exit2 = await app.RunAsync(
            ["audit", "--daily", "--dry-run", "--json", "--workspace", dirtyRepo, "--db", fx.DbPath, "--fail-on-findings"],
            out2,
            err2,
            CancellationToken.None);

        Assert.Equal(2, exit2);
        using var doc2 = JsonDocument.Parse(out2.ToString());
        Assert.Equal("warnings", doc2.RootElement.GetProperty("overallStatus").GetString());
    }

    [Fact]
    public async Task MaintenanceDaemonOnceAndBusStatus_ReturnValidJsonAndExitZero()
    {
        using var fx = new TempSchedulerFixture();
        var repoDir = fx.CreateWorkspaceDir(
            "ws-cli",
            changelogContent: "## [4.7.0] - 2026-12-08\n",
            propsContent: "<Project><PropertyGroup><Version>4.7.0</Version></PropertyGroup></Project>");

        var store = new SwarmBusStore(fx.DbPath);
        await store.ClaimLocksAsync(new LockClaimRequest("claude-p1", ["docs/**"], WorkspaceId: "agentsflow"));
        await store.SendMessageAsync(new SwarmSendRequest("claude-p1", "codex-p2", "review", "Check CLI", WorkspaceId: "agentsflow"));

        var processRunner = new FakeProcessRunner((_, args) =>
        {
            if (args.Contains("worktree"))
            {
                return new ProcessRunResult(0, $"worktree {repoDir}\nHEAD 11111111\nbranch refs/heads/main\n\n", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });
        var engine = new RoutineSchedulerEngine(new DailyAuditRunner(processRunner), new SwarmBusMaintenanceRunner());
        var app = new CliApplication(engine);

        using var maintOut = new StringWriter();
        using var maintErr = new StringWriter();
        var maintExit = await app.RunAsync(
            ["maintenance", "--prune", "--ack-stale-hours", "24", "--dry-run", "--json", "--db", fx.DbPath],
            maintOut,
            maintErr,
            CancellationToken.None);
        Assert.Equal(0, maintExit);
        using (var maintDoc = JsonDocument.Parse(maintOut.ToString()))
        {
            Assert.True(maintDoc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.True(maintDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(24, maintDoc.RootElement.GetProperty("ackStaleHours").GetInt32());
        }

        using var daemonOut = new StringWriter();
        using var daemonErr = new StringWriter();
        var daemonExit = await app.RunAsync(
            ["daemon", "--once", "--dry-run", "--json", "--interval-minutes", "15", "--workspace", repoDir, "--db", fx.DbPath],
            daemonOut,
            daemonErr,
            CancellationToken.None);
        Assert.Equal(0, daemonExit);
        using (var daemonDoc = JsonDocument.Parse(daemonOut.ToString()))
        {
            Assert.True(daemonDoc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal("warnings", daemonDoc.RootElement.GetProperty("auditReport").GetProperty("overallStatus").GetString());
            Assert.Equal(1, daemonDoc.RootElement.GetProperty("auditReport").GetProperty("swarmBus").GetProperty("activeLockCount").GetInt32());
        }

        using var busOut = new StringWriter();
        using var busErr = new StringWriter();
        var busExit = await app.RunAsync(
            ["bus", "status", "--json", "--db", fx.DbPath],
            busOut,
            busErr,
            CancellationToken.None);
        Assert.Equal(0, busExit);
        using var busDoc = JsonDocument.Parse(busOut.ToString());
        Assert.True(busDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(busDoc.RootElement.GetProperty("databaseExists").GetBoolean());
        Assert.Equal(1, busDoc.RootElement.GetProperty("status").GetProperty("totalUnread").GetInt32());
        Assert.Equal(1, busDoc.RootElement.GetProperty("status").GetProperty("activeLocks").GetArrayLength());
    }
}
