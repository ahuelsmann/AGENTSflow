using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using ChatGptMcpGateway.Infrastructure;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatGptMcpGateway.Tests;

public sealed class ConcurrencyAndFaultToleranceTests
{
    [Fact]
    public async Task UnredactedHmacIdempotency_DetectsConflictAcrossChangedSecrets_AndScopesBySender()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var novaClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.NovaToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        // A3: Same idempotencyKey with different unredacted secrets that redact identically MUST conflict.
        var firstSecretSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Secret rotation",
                body = "password=alpha_secret_one",
                idempotencyKey = "hmac-secret-key-1",
            });
        Assert.False(firstSecretSend["result"]!["isError"]!.GetValue<bool>());
        var firstId = firstSecretSend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();

        var changedSecretSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            2,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Secret rotation",
                body = "password=beta_secret_two",
                idempotencyKey = "hmac-secret-key-1",
            });
        Assert.True(changedSecretSend["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("IDEMPOTENCY_CONFLICT", changedSecretSend["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        // Atlas #1: Same sender + same idempotencyKey + DIFFERENT recipient must return IDEMPOTENCY_CONFLICT.
        var differentRecipientSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            20,
            "nexus_send_advisory",
            new
            {
                recipient = "nova",
                subject = "Secret rotation",
                body = "password=alpha_secret_one",
                idempotencyKey = "hmac-secret-key-1",
            });
        Assert.True(differentRecipientSend["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("IDEMPOTENCY_CONFLICT", differentRecipientSend["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        // A6 #3: Same idempotencyKey from two different senders (miko vs nova) to atlas must NOT collide.
        var mikoSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            3,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "From miko",
                body = "Same key different sender",
                idempotencyKey = "shared-cross-sender-key",
            });
        var novaSend = await GatewayWebApplicationFactory.CallToolAsync(
            novaClient,
            4,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "From nova",
                body = "Same key different sender",
                idempotencyKey = "shared-cross-sender-key",
            });

        var mikoId = mikoSend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();
        var novaId = novaSend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();
        Assert.NotEqual(mikoId, novaId);
        Assert.False(novaSend["result"]!["structuredContent"]!["deduplicated"]!.GetValue<bool>());

        var atlasList = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            5,
            "nexus_list_messages",
            new { });
        var messages = atlasList["result"]!["structuredContent"]!["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        Assert.Contains(messages, m => m!["messageId"]!.GetValue<string>() == firstId);
        Assert.Contains(messages, m => m!["messageId"]!.GetValue<string>() == mikoId);
        Assert.Contains(messages, m => m!["messageId"]!.GetValue<string>() == novaId);
    }

    [Fact]
    public async Task FaultAfterBusCommit_ThenFullRestart_ReturnsOutcomeUnknown_AndRetryConfirmsAck()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-postcommit-fault", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageDir);
        try
        {
            var opts = Options.Create(new GatewayOptions { StorageDirectory = storageDir });
            string messageId;
            string expectedBusCommitId;

            using (var bus1 = new FileSimulatedSwarmBus(opts))
            {
                var failNextSave = false;
                using var store1 = new JsonMailboxStore(
                    opts,
                    bus1,
                    TimeProvider.System,
                    beforeStateMoveHook: () =>
                    {
                        if (failNextSave)
                        {
                            failNextSave = false;
                            throw new IOException($"Injected failure touching {storageDir}");
                        }
                    });

                var sendRes = await store1.SendAdvisoryAsync(
                    new SendAdvisoryRequest("miko", "atlas", null, "Post-commit fault", "Verify recovery", "pcf-1"),
                    CancellationToken.None);
                Assert.Equal(SendAdvisoryStatus.Created, sendRes.Status);
                messageId = sendRes.Message!.MessageId;

                // Bus commit will succeed, then mailbox SaveAsync fails right before File.Move!
                failNextSave = true;
                var ackRes = await store1.AckMessageAsync(
                    new AckMessageRequest("atlas", messageId),
                    CancellationToken.None);

                Assert.Equal(AckMessageStatus.OutcomeUnknown, ackRes.Status);
                Assert.Equal("ACK_OUTCOME_UNKNOWN", ackRes.ErrorCode);
                Assert.Equal("outcome_unknown", ackRes.OutcomeState);
                // B1: never leak local file paths in error message
                Assert.DoesNotContain(storageDir, ackRes.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                // Bus already committed the ACK durably!
                var busCommits = await bus1.GetCommittedAcksAsync(CancellationToken.None);
                var busCommit = Assert.Single(busCommits);
                expectedBusCommitId = busCommit.CommitId;
            }

            // Full restart with fresh bus + fresh store instances against the same storage directory
            using var bus2 = new FileSimulatedSwarmBus(opts);
            using var store2 = new JsonMailboxStore(opts, bus2);

            var listedBeforeRetry = await store2.ListMessagesAsync(
                new ListMessagesRequest("atlas", null, IncludeAcked: true),
                CancellationToken.None);
            var unackedMsg = Assert.Single(listedBeforeRetry.Messages);
            Assert.False(unackedMsg.IsAcked);

            var retryAck = await store2.AckMessageAsync(
                new AckMessageRequest("atlas", messageId),
                CancellationToken.None);
            Assert.Equal(AckMessageStatus.Acked, retryAck.Status);
            Assert.Equal(expectedBusCommitId, retryAck.BusCommitId);

            // Bus still has exactly 1 ACK commit record
            Assert.Single(await bus2.GetCommittedAcksAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TrueConcurrent_DuplicateSendsAndAcks_AcrossTwoStores_ShareExactSingleRecord()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-concurrent", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageDir);
        try
        {
            var opts = Options.Create(new GatewayOptions { StorageDirectory = storageDir });
            using var bus1 = new FileSimulatedSwarmBus(opts);
            using var bus2 = new FileSimulatedSwarmBus(opts);
            using var store1 = new JsonMailboxStore(opts, bus1);
            using var store2 = new JsonMailboxStore(opts, bus2);

            var sendTasks = Enumerable.Range(0, 10)
                .Select(i => (i % 2 == 0 ? store1 : store2).SendAdvisoryAsync(
                    new SendAdvisoryRequest("miko", "atlas", null, "Concurrent", "Same payload", "conc-send-1"),
                    CancellationToken.None))
                .ToArray();

            var sendResults = await Task.WhenAll(sendTasks);
            var distinctIds = sendResults
                .Select(static r => r.Message!.MessageId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var stableId = Assert.Single(distinctIds);
            Assert.Equal(1, sendResults.Count(static r => r.Status == SendAdvisoryStatus.Created));
            Assert.Equal(9, sendResults.Count(static r => r.Status == SendAdvisoryStatus.Deduplicated));

            var ackTasks = Enumerable.Range(0, 10)
                .Select(i => (i % 2 == 0 ? store1 : store2).AckMessageAsync(
                    new AckMessageRequest("atlas", stableId),
                    CancellationToken.None))
                .ToArray();

            var ackResults = await Task.WhenAll(ackTasks);
            Assert.All(ackResults, static r =>
                Assert.True(r.Status is AckMessageStatus.Acked or AckMessageStatus.AlreadyAcked));
            var commitIds = ackResults
                .Select(static r => r.BusCommitId!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            Assert.Single(commitIds);
            Assert.Single(await bus1.GetCommittedAcksAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoneSurrogates_And_CorruptOrEmptySchemaMailboxJson_FailCleanly()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        // B2: Lone UTF-16 surrogate in messageId and body rejected cleanly without 500
        using (var directBus = new FileSimulatedSwarmBus(Options.Create(new GatewayOptions { StorageDirectory = factory.StorageDirectory })))
        using (var directStore = new JsonMailboxStore(Options.Create(new GatewayOptions { StorageDirectory = factory.StorageDirectory }), directBus))
        {
            var directSurrogateAck = await directStore.AckMessageAsync(
                new AckMessageRequest("atlas", "adv_\uD800bad"),
                CancellationToken.None);
            Assert.Equal(AckMessageStatus.ValidationFailed, directSurrogateAck.Status);
            Assert.Equal("INVALID_MESSAGE_ID", directSurrogateAck.ErrorCode);

            var directSurrogateSend = await directStore.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "Surrogate", "Bad \uD800 surrogate", "surr-1"),
                CancellationToken.None);
            Assert.Equal(SendAdvisoryStatus.ValidationFailed, directSurrogateSend.Status);
            Assert.Equal("INVALID_BODY", directSurrogateSend.ErrorCode);
        }

        // Raw HTTP JSON with escaped lone surrogate (\uD800) fails cleanly with JSON-RPC error (no 500)
        using var rawSurrogateReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"nexus_ack_message\",\"arguments\":{\"messageId\":\"adv_\\uD800bad\"}}}",
                System.Text.Encoding.UTF8,
                "application/json"),
        };
        using var rawSurrogateResp = await atlasClient.SendAsync(rawSurrogateReq);
        var rawSurrogateJson = JsonNode.Parse(await rawSurrogateResp.Content.ReadAsStringAsync())!;
        Assert.True(rawSurrogateJson["error"] is not null || rawSurrogateJson["result"]?["isError"]?.GetValue<bool>() == true);

        // B3: Empty {} mailbox file is rejected (schemaVersion and root properties required)
        Directory.CreateDirectory(factory.StorageDirectory);
        var mailboxFile = Path.Combine(factory.StorageDirectory, "mailbox-state.json");
        await File.WriteAllTextAsync(mailboxFile, "{}");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            JsonMailboxStatePersistence.LoadAsync(factory.StorageDirectory, CancellationToken.None));

        await File.WriteAllTextAsync(mailboxFile, """{"schemaVersion":1,"messages":[],"idempotencyIndex":{}}""");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            JsonMailboxStatePersistence.LoadAsync(factory.StorageDirectory, CancellationToken.None));

        // B2: Corrupt/truncated JSON and null elements in messages return JSON-RPC -32603 cleanly without unhandled 500
        await File.WriteAllTextAsync(mailboxFile, "{ \"schemaVersion\": 2, \"messages\": [");
        using var corruptResp = await GatewayWebApplicationFactory.PostMcpAsync(
            atlasClient,
            new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new { name = "nexus_list_messages", arguments = new { } },
            });
        var corruptJson = JsonNode.Parse(await corruptResp.Content.ReadAsStringAsync())!;
        Assert.Equal(-32603, corruptJson["error"]!["code"]!.GetValue<int>());
        Assert.DoesNotContain(factory.StorageDirectory, corruptJson["error"]!["message"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);

        // F4 / L4: Null element in messages array with non-empty idempotencyIndex must exercise null guard -> -32603
        await File.WriteAllTextAsync(mailboxFile, "{ \"schemaVersion\": 2, \"messages\": [null], \"idempotencyIndex\": { \"dummy\": \"adv_1\" } }");
        using var nullElemResp = await GatewayWebApplicationFactory.PostMcpAsync(
            atlasClient,
            new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new { name = "nexus_list_messages", arguments = new { } },
            });
        var nullElemJson = JsonNode.Parse(await nullElemResp.Content.ReadAsStringAsync())!;
        Assert.Equal(-32603, nullElemJson["error"]!["code"]!.GetValue<int>());

        // F3: Lone UTF-16 surrogate in JSON property name returns HTTP 400 / JSON-RPC -32600 (no 500)
        using var surrogatePropReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"ping\",\"params\":{\"\\uD800\":\"x\"}}",
                System.Text.Encoding.UTF8,
                "application/json"),
        };
        using var surrogatePropResp = await atlasClient.SendAsync(surrogatePropReq);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, surrogatePropResp.StatusCode);
        var surrogatePropJson = JsonNode.Parse(await surrogatePropResp.Content.ReadAsStringAsync())!;
        Assert.Equal(-32600, surrogatePropJson["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Send_PostBusFault_ThenRestart_ProducesSingleBusDelivery_And_MissingHmacKeyFailsClosed()
    {
        var storageDir = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-f1f2f5", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storageDir);
        try
        {
            var opts = Options.Create(new GatewayOptions { StorageDirectory = storageDir });
            using (var bus1 = new FileSimulatedSwarmBus(opts))
            {
                var failNextSave = true;
                using var store1 = new JsonMailboxStore(
                    opts,
                    bus1,
                    TimeProvider.System,
                    beforeStateMoveHook: () =>
                    {
                        if (failNextSave)
                        {
                            failNextSave = false;
                            throw new IOException("Simulated post-bus mailbox write failure on Send.");
                        }
                    });

                // F2: Post-bus SaveAsync failure on Send returns OutcomeUnknown (not unhandled 500)
                var failedSend = await store1.SendAdvisoryAsync(
                    new SendAdvisoryRequest("miko", "atlas", null, "F2 test", "Body", "f2-key-1"),
                    CancellationToken.None);
                Assert.Equal(SendAdvisoryStatus.OutcomeUnknown, failedSend.Status);
                Assert.Equal("SEND_OUTCOME_UNKNOWN", failedSend.ErrorCode);
                Assert.Equal("outcome_unknown", failedSend.DeliveryState);
            }

            // Restart fresh bus & store and retry with same idempotencyKey -> creates message, total bus deliveries == 1!
            using (var bus2 = new FileSimulatedSwarmBus(opts))
            using (var store2 = new JsonMailboxStore(opts, bus2))
            {
                var retrySend = await store2.SendAdvisoryAsync(
                    new SendAdvisoryRequest("miko", "atlas", null, "F2 test", "Body", "f2-key-1"),
                    CancellationToken.None);
                Assert.Equal(SendAdvisoryStatus.Created, retrySend.Status);
                var msgId = retrySend.Message!.MessageId;

                var deliveries = await bus2.GetDeliveriesAsync(CancellationToken.None);
                var singleDelivery = Assert.Single(deliveries);
                Assert.Equal(msgId, singleDelivery.MessageId);

                // F1: UnauthorizedAccessException from bus CommitAckAsync maps cleanly to OutcomeUnknown
                var throwingBus = new UnauthorizedBusDecorator();
                using var storeWithThrowingBus = new JsonMailboxStore(opts, throwingBus);
                var unauthAck = await storeWithThrowingBus.AckMessageAsync(
                    new AckMessageRequest("atlas", msgId),
                    CancellationToken.None);
                Assert.Equal(AckMessageStatus.OutcomeUnknown, unauthAck.Status);
                Assert.Equal("ACK_OUTCOME_UNKNOWN", unauthAck.ErrorCode);
            }

            // F5 / L5: Mismatched idempotency-hmac.key or missing hmacKeyId or deleted key file all fail closed.
            var keyFile = Path.Combine(storageDir, "idempotency-hmac.key");
            Assert.True(File.Exists(keyFile));
            var originalKey = await File.ReadAllBytesAsync(keyFile);
            await File.WriteAllBytesAsync(keyFile, Enumerable.Repeat((byte)0x5A, 32).ToArray());

            using var busMismatch = new FileSimulatedSwarmBus(opts);
            using var storeMismatch = new JsonMailboxStore(opts, busMismatch);
            await Assert.ThrowsAsync<InvalidDataException>(() => storeMismatch.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "F2 test", "Body", "f2-key-1"),
                CancellationToken.None));

            await File.WriteAllBytesAsync(keyFile, originalKey);
            var mailboxFile = Path.Combine(storageDir, "mailbox-state.json");
            var rawMailbox = await File.ReadAllTextAsync(mailboxFile);
            var parsedMailbox = JsonNode.Parse(rawMailbox)!.AsObject();
            parsedMailbox.Remove("hmacKeyId");
            await File.WriteAllTextAsync(mailboxFile, parsedMailbox.ToJsonString());

            await Assert.ThrowsAsync<InvalidDataException>(() => storeMismatch.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "F2 test", "Body", "f2-key-1"),
                CancellationToken.None));

            File.Delete(keyFile);
            using var bus3 = new FileSimulatedSwarmBus(opts);
            using var store3 = new JsonMailboxStore(opts, bus3);
            await Assert.ThrowsAsync<InvalidDataException>(() => store3.SendAdvisoryAsync(
                new SendAdvisoryRequest("miko", "atlas", null, "F2 test", "Body", "f2-key-1"),
                CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(storageDir))
            {
                Directory.Delete(storageDir, recursive: true);
            }
        }
    }

    private sealed class UnauthorizedBusDecorator : ISimulatedSwarmBus
    {
        public Task<SimulatedBusDeliveryResult> RecordAdvisoryAcceptedAsync(
            SimulatedBusSendRequest request,
            CancellationToken cancellationToken) =>
            throw new UnauthorizedAccessException("Read-only ledger");

        public Task<SimulatedBusCommitResult> CommitAckAsync(
            SimulatedBusAckRequest request,
            CancellationToken cancellationToken) =>
            throw new UnauthorizedAccessException("Read-only ledger");

        public Task<IReadOnlyList<SimulatedBusCommitRecord>> GetCommittedAcksAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SimulatedBusCommitRecord>>([]);
    }
}
