using System.Text.Json.Nodes;
using ChatGptMcpGateway.Domain;
using ChatGptMcpGateway.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatGptMcpGateway.Tests;

public sealed class CommitBeforeAckAndPersistenceTests
{
    [Fact]
    public async Task PersistenceAcrossFreshHostRestarts_PreservesMessagesIdempotencyAndAckState()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-restart", Guid.NewGuid().ToString("N"));
        try
        {
            string messageId;
            using (var host1 = new GatewayWebApplicationFactory(storageDir))
            using (var mikoClient = await host1.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken))
            {
                var send = await GatewayWebApplicationFactory.CallToolAsync(
                    mikoClient,
                    1,
                    "nexus_send_advisory",
                    new
                    {
                        recipient = "atlas",
                        subject = "Restart durability",
                        body = "Must survive host restart",
                        idempotencyKey = "restart-key-1",
                    });
                messageId = send["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();
            }

            string busCommitId;
            using (var host2 = new GatewayWebApplicationFactory(storageDir))
            using (var mikoClient = await host2.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken))
            using (var atlasClient = await host2.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken))
            {
                // Idempotent retry after restart returns the exact same stable ID.
                var retrySend = await GatewayWebApplicationFactory.CallToolAsync(
                    mikoClient,
                    2,
                    "nexus_send_advisory",
                    new
                    {
                        recipient = "atlas",
                        subject = "Restart durability",
                        body = "Must survive host restart",
                        idempotencyKey = "restart-key-1",
                    });
                Assert.Equal(messageId, retrySend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>());
                Assert.True(retrySend["result"]!["structuredContent"]!["deduplicated"]!.GetValue<bool>());

                var listed = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    3,
                    "nexus_list_messages",
                    new { });
                var msg = Assert.Single(listed["result"]!["structuredContent"]!["messages"]!.AsArray())!;
                Assert.Equal(messageId, msg["messageId"]!.GetValue<string>());
                Assert.False(msg["isAcked"]!.GetValue<bool>());

                var ack = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    4,
                    "nexus_ack_message",
                    new { messageId });
                busCommitId = ack["result"]!["structuredContent"]!["busCommitId"]!.GetValue<string>();
            }

            using (var host3 = new GatewayWebApplicationFactory(storageDir))
            using (var atlasClient = await host3.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken))
            {
                var listed = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    5,
                    "nexus_list_messages",
                    new { includeAcked = true });
                var msg = Assert.Single(listed["result"]!["structuredContent"]!["messages"]!.AsArray())!;
                Assert.True(msg["isAcked"]!.GetValue<bool>());
                Assert.Equal(busCommitId, msg["busCommitId"]!.GetValue<string>());
            }

            // Verify simulated SwarmBus commit log persisted independently on disk.
            using var busReader = new FileSimulatedSwarmBus(Options.Create(
                new Configuration.GatewayOptions { StorageDirectory = storageDir }));
            var commits = await busReader.GetCommittedAcksAsync(CancellationToken.None);
            var commit = Assert.Single(commits);
            Assert.Equal(messageId, commit.MessageId);
            Assert.Equal(busCommitId, commit.CommitId);
            Assert.Equal("atlas", commit.Recipient);
        }
        finally
        {
            var commitFile = Path.Combine(storageDir, "simulated-swarmbus-commits.json");
            if (File.Exists(commitFile))
            {
                File.SetAttributes(commitFile, FileAttributes.Normal);
            }

            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CommitBeforeAck_SimulatedBusFailure_LeavesMessageUnAcked_UntilRecovery()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-2pc", Guid.NewGuid().ToString("N"));
        FaultInjectableSimulatedSwarmBus? faultBus = null;

        try
        {
            using (var factory = new GatewayWebApplicationFactory(
                storageDir,
                busFactory: opts =>
                {
                    faultBus = new FaultInjectableSimulatedSwarmBus(opts);
                    return faultBus;
                }))
            {
                using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
                using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

                var send = await GatewayWebApplicationFactory.CallToolAsync(
                    mikoClient,
                    1,
                    "nexus_send_advisory",
                    new
                    {
                        recipient = "atlas",
                        subject = "2PC guarantee",
                        body = "Commit must precede ACK",
                        idempotencyKey = "2pc-key-1",
                    });
                var messageId = send["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();

                // Failure mode 1: simulated bus synchronously rejects commit (Committed=false)
                faultBus!.FailNextCommitWithResult = true;
                var failedAck1 = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    2,
                    "nexus_ack_message",
                    new { messageId });
                Assert.True(failedAck1["result"]!["isError"]!.GetValue<bool>());
                Assert.Equal("SIMULATED_BUS_COMMIT_REJECTED", failedAck1["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

                // Failure mode 2: simulated bus throws transient outage exception -> outcome_unknown
                faultBus.ThrowOnNextCommit = true;
                var failedAck2 = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    3,
                    "nexus_ack_message",
                    new { messageId });
                Assert.True(failedAck2["result"]!["isError"]!.GetValue<bool>());
                var unknownContent = failedAck2["result"]!["structuredContent"]!;
                Assert.Equal("ACK_OUTCOME_UNKNOWN", unknownContent["errorCode"]!.GetValue<string>());
                Assert.Equal("outcome_unknown", unknownContent["outcomeState"]!.GetValue<string>());
                Assert.DoesNotContain("transport outage", unknownContent["error"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);

                // Message must still be un-acked in mailbox
                var listWhileFailed = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    4,
                    "nexus_list_messages",
                    new { includeAcked = true });
                var unacked = Assert.Single(listWhileFailed["result"]!["structuredContent"]!["messages"]!.AsArray())!;
                Assert.False(unacked["isAcked"]!.GetValue<bool>());
                Assert.Null(unacked["busCommitId"]);

                // Simulated bus recovers -> retry succeeds and commits
                var recoveredAck = await GatewayWebApplicationFactory.CallToolAsync(
                    atlasClient,
                    5,
                    "nexus_ack_message",
                    new { messageId });
                Assert.False(recoveredAck["result"]!["isError"]!.GetValue<bool>());
                Assert.True(recoveredAck["result"]!["structuredContent"]!["acked"]!.GetValue<bool>());
                var commitId = recoveredAck["result"]!["structuredContent"]!["busCommitId"]!.GetValue<string>();
                Assert.StartsWith("simbus_", commitId, StringComparison.Ordinal);
            }

            // Confirm persisted state after restart matches committed ACK
            using var restartedFactory = new GatewayWebApplicationFactory(storageDir);
            using var restartedAtlas = await restartedFactory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);
            var listAfterRestart = await GatewayWebApplicationFactory.CallToolAsync(
                restartedAtlas,
                6,
                "nexus_list_messages",
                new { includeAcked = true });
            var persisted = Assert.Single(listAfterRestart["result"]!["structuredContent"]!["messages"]!.AsArray())!;
            Assert.True(persisted["isAcked"]!.GetValue<bool>());
            Assert.NotNull(persisted["busCommitId"]);
        }
        finally
        {
            var commitFile = Path.Combine(storageDir, "simulated-swarmbus-commits.json");
            if (File.Exists(commitFile))
            {
                File.SetAttributes(commitFile, FileAttributes.Normal);
            }

            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DiskWriteFailure_DoesNotPoisonInMemoryCache_And_RetentionAndLimitBoundMailbox()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-writefail", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageDir);
        try
        {
            var opts = Options.Create(new Configuration.GatewayOptions
            {
                StorageDirectory = storageDir,
                MaxStoredMessages = 2,
                MaxStoredCommits = 1,
                MaxListLimit = 2,
            });
            var shouldFailPersist = true;
            using var bus = new FileSimulatedSwarmBus(
                opts,
                TimeProvider.System,
                () =>
                {
                    if (shouldFailPersist)
                    {
                        shouldFailPersist = false;
                        throw new IOException("Injected cross-platform persistence failure before File.Move.");
                    }
                });

            await Assert.ThrowsAsync<IOException>(() => bus.CommitAckAsync(
                new SimulatedBusAckRequest("adv_1", "atlas", "miko", DateTimeOffset.UtcNow),
                CancellationToken.None));
            Assert.Empty(await bus.GetCommittedAcksAsync(CancellationToken.None));

            var recoveredCommit = await bus.CommitAckAsync(
                new SimulatedBusAckRequest("adv_1", "atlas", "miko", DateTimeOffset.UtcNow),
                CancellationToken.None);
            Assert.True(recoveredCommit.Committed);
            Assert.Single(await bus.GetCommittedAcksAsync(CancellationToken.None));

            // Evict adv_1 commit via MaxStoredCommits=1, then verify re-committing adv_1 yields identical deterministic CommitId.
            var secondCommit = await bus.CommitAckAsync(
                new SimulatedBusAckRequest("adv_2", "atlas", "miko", DateTimeOffset.UtcNow),
                CancellationToken.None);
            Assert.True(secondCommit.Committed);
            var recommitAdv1 = await bus.CommitAckAsync(
                new SimulatedBusAckRequest("adv_1", "atlas", "miko", DateTimeOffset.UtcNow),
                CancellationToken.None);
            Assert.Equal(recoveredCommit.CommitId, recommitAdv1.CommitId);

            // Open-message preservation at capacity (MaxStoredMessages = 2, MaxStoredCommits = 10):
            var capOpts = Options.Create(new Configuration.GatewayOptions
            {
                StorageDirectory = storageDir,
                MaxStoredMessages = 2,
                MaxStoredCommits = 10,
                MaxListLimit = 2,
            });
            using var capBus = new FileSimulatedSwarmBus(capOpts);
            using var capStore1 = new JsonMailboxStore(capOpts, capBus);
            using var capStore2 = new JsonMailboxStore(capOpts, capBus);

            // 1. Two open messages fill capacity cleanly.
            var s1 = await capStore1.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "Subj 1", "Body 1", "mh-1"),
                CancellationToken.None);
            var s2 = await capStore2.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "Subj 2", "Body 2", "mh-2"),
                CancellationToken.None);
            Assert.Equal(SendAdvisoryStatus.Created, s1.Status);
            Assert.Equal(SendAdvisoryStatus.Created, s2.Status);

            // 2. Sending a 3rd message while both are open MUST be rejected BEFORE any bus delivery.
            var rejected3 = await capStore1.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "Subj 3", "Body 3", "mh-3"),
                CancellationToken.None);
            Assert.Equal(SendAdvisoryStatus.CapacityExceeded, rejected3.Status);
            Assert.Equal("MAILBOX_CAPACITY_EXCEEDED", rejected3.ErrorCode);
            Assert.Equal(2, (await capBus.GetDeliveriesAsync(CancellationToken.None)).Count);

            // 3. Restart fresh store against same storageDir: both open messages are preserved.
            using (var busRestart = new FileSimulatedSwarmBus(capOpts))
            using (var storeRestart = new JsonMailboxStore(capOpts, busRestart))
            {
                var afterRestart = await storeRestart.ListMessagesAsync(
                    new ListMessagesRequest("atlas", null, IncludeAcked: true, Limit: 10, Offset: 0),
                    CancellationToken.None);
                Assert.Equal(["Subj 1", "Subj 2"], afterRestart.Messages.Select(static m => m.Subject).ToList());

                // 4. ACK Subj 1 frees capacity, allowing Subj 3 to succeed cleanly.
                var ack1 = await storeRestart.AckMessageAsync(
                    new AckMessageRequest("atlas", s1.Message!.MessageId),
                    CancellationToken.None);
                Assert.Equal(AckMessageStatus.Acked, ack1.Status);
            }

            var send3AfterAck = await capStore1.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "Subj 3", "Body 3", "mh-3"),
                CancellationToken.None);
            Assert.Equal(SendAdvisoryStatus.Created, send3AfterAck.Status);

            var page1 = await capStore2.ListMessagesAsync(
                new ListMessagesRequest("atlas", null, IncludeAcked: true, Limit: 1, Offset: 0),
                CancellationToken.None);
            Assert.Single(page1.Messages);
            Assert.Equal("Subj 2", page1.Messages[0].Subject);
            Assert.Equal(2, page1.TotalCount);
            Assert.True(page1.HasMore);

            var page2 = await capStore2.ListMessagesAsync(
                new ListMessagesRequest("atlas", null, IncludeAcked: true, Limit: 1, Offset: 1),
                CancellationToken.None);
            Assert.Single(page2.Messages);
            Assert.Equal("Subj 3", page2.Messages[0].Subject);
            Assert.False(page2.HasMore);
        }
        finally
        {
            var commitFile = Path.Combine(storageDir, "simulated-swarmbus-commits.json");
            if (File.Exists(commitFile))
            {
                File.SetAttributes(commitFile, FileAttributes.Normal);
            }

            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }
}
