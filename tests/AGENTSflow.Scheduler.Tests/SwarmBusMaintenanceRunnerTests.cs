using AGENTSflow.Scheduler.Core.Formatting;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.Scheduler.Tests;

public sealed class SwarmBusMaintenanceRunnerTests
{
    [Fact]
    public async Task RunAsync_DryRunWithMissingDatabase_DoesNotCreateFileAndReportsSkipped()
    {
        using var fx = new TempSchedulerFixture();
        var runner = new SwarmBusMaintenanceRunner();

        var report = await runner.RunAsync(fx.DbPath, dryRun: true);

        Assert.True(report.Ok);
        Assert.True(report.DryRun);
        Assert.False(report.DatabaseExists);
        Assert.False(File.Exists(fx.DbPath));
        Assert.Equal("skipped_dry_run_no_db", report.VacuumStatus);
        Assert.Equal(0, report.PrunedMessages);
    }

    [Fact]
    public async Task RunAsync_DryRunOnExistingDatabase_PreservesAllRows()
    {
        using var fx = new TempSchedulerFixture();
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions { MessagesMaxBytes = 10 });
        var sent = await store.SendMessageAsync(new SwarmSendRequest("codex", "claude", "topic", new string('a', 120)));
        await store.AckMessageAsync(sent.Id, "claude");

        var runner = new SwarmBusMaintenanceRunner(storeFactory: path => new SwarmBusStore(
            path,
            new SwarmBusStoreOptions { MessagesMaxBytes = 10 }));

        var report = await runner.RunAsync(fx.DbPath, dryRun: true);

        Assert.True(report.Ok);
        Assert.True(report.DryRun);
        Assert.True(report.DatabaseExists);
        Assert.Equal(0, report.PrunedMessages);
        Assert.Equal("skipped_dry_run", report.VacuumStatus);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, report.SchemaVersion);

        var inbox = await store.GetInboxAsync("claude", unreadOnly: false);
        Assert.Single(inbox.Messages);
    }

    [Fact]
    public async Task RunAsync_LivePruneAndAckStaleHours_AcksOnlyStaleUnreadAndPrunesToBudget()
    {
        using var fx = new TempSchedulerFixture();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(fx.DbPath, new SwarmBusStoreOptions
        {
            TimeProvider = clock,
            MessagesMaxBytes = 150,
        });

        await store.SendMessageAsync(new SwarmSendRequest("codex", "claude-coo", "stale-1", new string('x', 100)));
        await store.SendMessageAsync(new SwarmSendRequest("codex", "all", "stale-2", new string('y', 100)));
        await store.SendMessageAsync(new SwarmSendRequest("codex", "claude", "stale-high", new string('h', 40), Priority: "high"));
        clock.Advance(TimeSpan.FromHours(30));
        await store.SendMessageAsync(new SwarmSendRequest("codex", "claude", "fresh-unread", new string('z', 50)));

        var runner = new SwarmBusMaintenanceRunner(
            timeProvider: clock,
            storeFactory: path => new SwarmBusStore(
                path,
                new SwarmBusStoreOptions { TimeProvider = clock, MessagesMaxBytes = 150 }));

        var dryReport = await runner.RunAsync(fx.DbPath, dryRun: true, ackStaleHours: 24);
        Assert.True(dryReport.Ok);
        Assert.Equal(2, dryReport.StaleMessagesCandidateCount);
        Assert.Equal(0, dryReport.StaleMessagesAcked);

        var liveReport = await runner.RunAsync(fx.DbPath, dryRun: false, ackStaleHours: 24);

        Assert.True(liveReport.Ok);
        Assert.False(liveReport.DryRun);
        Assert.True(liveReport.DatabaseExists);
        Assert.Equal(24, liveReport.AckStaleHours);
        Assert.Equal(2, liveReport.StaleMessagesCandidateCount);
        Assert.Equal(2, liveReport.StaleMessagesAcked);
        Assert.True(liveReport.PrunedMessages >= 2);
        Assert.True(liveReport.SchemaConsistent);
        Assert.Equal(SwarmBusConstants.CurrentSchemaVersion, liveReport.SchemaVersion);

        // Both the fresh message and the high-priority handoff remain unread unless includeHighPriority is set.
        var unread = await store.GetInboxAsync("claude", unreadOnly: true);
        Assert.Equal(2, unread.Messages.Count);
        Assert.Contains(unread.Messages, static m => m.Topic == "fresh-unread");
        Assert.Contains(unread.Messages, static m => m.Topic == "stale-high");

        var table = SchedulerReportFormatter.FormatMaintenanceTable(liveReport);
        Assert.Contains("Stale Unread", table, StringComparison.Ordinal);
        Assert.Contains("Pruned", table, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_DryRun_NeverModifiesOlderSchemaVersion()
    {
        using var fx = new TempSchedulerFixture();
        var store = new SwarmBusStore(fx.DbPath);
        store.EnsureInitialized();

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 2;";
            cmd.ExecuteNonQuery();
        }

        var runner = new SwarmBusMaintenanceRunner();
        var report = await runner.RunAsync(fx.DbPath, dryRun: true);

        Assert.Equal(2, report.SchemaVersion);
        Assert.False(report.SchemaConsistent);
        Assert.False(report.Ok);

        // Verify user_version remained untouched on disk.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(2L, Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
