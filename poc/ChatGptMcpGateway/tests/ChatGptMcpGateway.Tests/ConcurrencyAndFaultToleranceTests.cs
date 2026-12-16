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

        // B2: Corrupt/truncated JSON returns JSON-RPC -32603 cleanly without unhandled 500 exception
        await File.WriteAllTextAsync(mailboxFile, "{ \"schemaVersion\": 1, \"messages\": [");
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
    }
}
