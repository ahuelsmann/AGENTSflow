using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace ChatGptMcpGateway.Tests;

public sealed class McpProtocolRoundtripTests
{
    [Fact]
    public async Task Initialize_And_ToolsList_ExposeOnlyThreeAdvisoryTools()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(GatewayWebApplicationFactory.MikoToken);

        // Missing Mcp-Session-Id on tools/list returns 400
        using var missingSessionResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 1, method = "tools/list", @params = new { } });
        Assert.Equal(HttpStatusCode.BadRequest, missingSessionResp.StatusCode);

        using var initResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { },
                    clientInfo = new { name = "test", version = "1.0" },
                },
            });

        Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
        var sessionId = initResp.Headers.GetValues("Mcp-Session-Id").Single();
        Assert.False(string.IsNullOrWhiteSpace(sessionId));
        client.DefaultRequestHeaders.Add("Mcp-Session-Id", sessionId);

        // Calling tools/list before notifications/initialized is rejected
        using var preInitResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 2, method = "tools/list", @params = new { } });
        Assert.Equal(HttpStatusCode.OK, preInitResp.StatusCode);
        var preInitJson = JsonNode.Parse(await preInitResp.Content.ReadAsStringAsync())!;
        Assert.Equal(-32600, preInitJson["error"]!["code"]!.GetValue<int>());

        using var notifyResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", method = "notifications/initialized" });
        Assert.Equal(HttpStatusCode.Accepted, notifyResp.StatusCode);

        using var listToolsResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 3, method = "tools/list", @params = new { } });
        Assert.Equal(HttpStatusCode.OK, listToolsResp.StatusCode);

        var toolsRoot = JsonNode.Parse(await listToolsResp.Content.ReadAsStringAsync())!;
        var tools = toolsRoot["result"]!["tools"]!.AsArray();
        var names = tools.Select(static t => t!["name"]!.GetValue<string>()).ToList();

        Assert.Equal(3, names.Count);
        Assert.Equal(["nexus_send_advisory", "nexus_list_messages", "nexus_ack_message"], names);
    }

    [Fact]
    public async Task Send_List_Ack_FullMcpRoundtrip_Succeeds_WithAdvisoryOnlyInvariants()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        var sendNode = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            10,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "PoC review request",
                body = "Please review local MCP gateway design.",
                idempotencyKey = "roundtrip-001",
            });

        var sendResult = sendNode["result"]!;
        Assert.False(sendResult["isError"]!.GetValue<bool>());
        var sendContent = sendResult["structuredContent"]!;
        Assert.True(sendContent["ok"]!.GetValue<bool>());
        Assert.Equal("miko", sendContent["sender"]!.GetValue<string>());
        Assert.Equal("atlas", sendContent["recipient"]!.GetValue<string>());
        Assert.True(sendContent["advisoryOnly"]!.GetValue<bool>());
        Assert.False(sendContent["triggersAction"]!.GetValue<bool>());
        Assert.False(sendContent["triggersWake"]!.GetValue<bool>());
        Assert.Equal("accepted", sendContent["deliveryState"]!.GetValue<string>());
        Assert.True(sendContent["storedInMailbox"]!.GetValue<bool>());
        Assert.True(sendContent["busCommitted"]!.GetValue<bool>());
        Assert.False(sendContent["recipientAcked"]!.GetValue<bool>());
        Assert.True(sendContent["simulatedRelayOnly"]!.GetValue<bool>());
        Assert.StartsWith("simsend_", sendContent["busDeliveryId"]!.GetValue<string>(), StringComparison.Ordinal);

        var messageId = sendContent["messageId"]!.GetValue<string>();
        Assert.StartsWith("adv_", messageId, StringComparison.Ordinal);

        var listBeforeAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            11,
            "nexus_list_messages",
            new { includeAcked = false });

        var beforeMessages = listBeforeAck["result"]!["structuredContent"]!["messages"]!.AsArray();
        var item = Assert.Single(beforeMessages)!;
        Assert.Equal(messageId, item["messageId"]!.GetValue<string>());
        Assert.False(item["isAcked"]!.GetValue<bool>());
        Assert.True(item["advisoryOnly"]!.GetValue<bool>());
        Assert.False(item["triggersAction"]!.GetValue<bool>());
        Assert.False(item["triggersWake"]!.GetValue<bool>());
        Assert.Equal("accepted", item["deliveryState"]!.GetValue<string>());
        Assert.True(item["storedInMailbox"]!.GetValue<bool>());
        Assert.False(item["recipientAcked"]!.GetValue<bool>());

        var ackNode = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            12,
            "nexus_ack_message",
            new { messageId });

        var ackContent = ackNode["result"]!["structuredContent"]!;
        Assert.True(ackContent["ok"]!.GetValue<bool>());
        Assert.True(ackContent["acked"]!.GetValue<bool>());
        Assert.False(ackContent["alreadyAcked"]!.GetValue<bool>());
        Assert.StartsWith("simbus_", ackContent["busCommitId"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(ackContent["advisoryOnly"]!.GetValue<bool>());
        Assert.False(ackContent["triggersAction"]!.GetValue<bool>());
        Assert.False(ackContent["triggersWake"]!.GetValue<bool>());
        Assert.Equal("acked", ackContent["deliveryState"]!.GetValue<string>());
        Assert.True(ackContent["storedInMailbox"]!.GetValue<bool>());
        Assert.True(ackContent["busCommitted"]!.GetValue<bool>());
        Assert.True(ackContent["recipientAcked"]!.GetValue<bool>());

        var listUnackedAfterAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            13,
            "nexus_list_messages",
            new { includeAcked = false });
        Assert.Empty(listUnackedAfterAck["result"]!["structuredContent"]!["messages"]!.AsArray());

        var listAllAfterAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            14,
            "nexus_list_messages",
            new { includeAcked = true });
        var ackedItem = Assert.Single(listAllAfterAck["result"]!["structuredContent"]!["messages"]!.AsArray())!;
        Assert.True(ackedItem["isAcked"]!.GetValue<bool>());
        Assert.Equal("acked", ackedItem["deliveryState"]!.GetValue<string>());
        Assert.True(ackedItem["recipientAcked"]!.GetValue<bool>());
        Assert.Equal(ackContent["busCommitId"]!.GetValue<string>(), ackedItem["busCommitId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Send_And_Ack_AreIdempotent_AndDetectIdempotencyConflict()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        var firstSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Idempotency test",
                body = "Same payload",
                idempotencyKey = "idem-1",
            });
        var firstId = firstSend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();
        Assert.False(firstSend["result"]!["structuredContent"]!["deduplicated"]!.GetValue<bool>());

        var retrySend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            2,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Idempotency test",
                body = "Same payload",
                idempotencyKey = "idem-1",
            });
        var retryId = retrySend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();
        Assert.Equal(firstId, retryId);
        Assert.True(retrySend["result"]!["structuredContent"]!["deduplicated"]!.GetValue<bool>());

        var conflictSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            3,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Idempotency test",
                body = "Different payload",
                idempotencyKey = "idem-1",
            });
        Assert.True(conflictSend["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("IDEMPOTENCY_CONFLICT", conflictSend["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        var listed = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            4,
            "nexus_list_messages",
            new { });
        Assert.Single(listed["result"]!["structuredContent"]!["messages"]!.AsArray());

        var firstAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            5,
            "nexus_ack_message",
            new { messageId = firstId });
        Assert.False(firstAck["result"]!["structuredContent"]!["alreadyAcked"]!.GetValue<bool>());

        var retryAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            6,
            "nexus_ack_message",
            new { messageId = firstId });
        Assert.True(retryAck["result"]!["structuredContent"]!["acked"]!.GetValue<bool>());
        Assert.True(retryAck["result"]!["structuredContent"]!["alreadyAcked"]!.GetValue<bool>());
        Assert.Equal(
            firstAck["result"]!["structuredContent"]!["busCommitId"]!.GetValue<string>(),
            retryAck["result"]!["structuredContent"]!["busCommitId"]!.GetValue<string>());

        // F6: Deduplicated Send on an already-acked message must reflect deliveryState="acked" & recipientAcked=true
        var postAckSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            7,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Idempotency test",
                body = "Same payload",
                idempotencyKey = "idem-1",
            });
        var postAckContent = postAckSend["result"]!["structuredContent"]!;
        Assert.True(postAckContent["deduplicated"]!.GetValue<bool>());
        Assert.Equal("acked", postAckContent["deliveryState"]!.GetValue<string>());
        Assert.True(postAckContent["recipientAcked"]!.GetValue<bool>());
    }

    [Fact]
    public async Task SessionLifecycle_ArrayRejection_InvalidIds_AndNullArgRejection_BehavePerProtocol()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var client = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);

        // GET with active session returns 405 Method Not Allowed
        using var activeGet = await client.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, activeGet.StatusCode);

        // Unsupported MCP-Protocol-Version header returns 400 Bad Request
        using var badVersionReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"ping\"}", Encoding.UTF8, "application/json"),
        };
        badVersionReq.Headers.Add("MCP-Protocol-Version", "1999-01-01");
        using var badVersionResp = await client.SendAsync(badVersionReq);
        Assert.Equal(HttpStatusCode.BadRequest, badVersionResp.StatusCode);

        // initialize carrying an existing Mcp-Session-Id is rejected with 400 Bad Request
        using var reinitWithSessionResp = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 99, method = "initialize", @params = new { } });
        Assert.Equal(HttpStatusCode.BadRequest, reinitWithSessionResp.StatusCode);

        // JSON-RPC array batch rejected under 2025-06-18 single-object transport
        using var batchContent = new StringContent("[{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"ping\"}]", Encoding.UTF8, "application/json");
        using var batchResp = await client.PostAsync("/mcp", batchContent);
        Assert.Equal(HttpStatusCode.BadRequest, batchResp.StatusCode);
        var batchErr = JsonNode.Parse(await batchResp.Content.ReadAsStringAsync())!;
        Assert.Equal(-32600, batchErr["error"]!["code"]!.GetValue<int>());

        // Terminate session via DELETE /mcp; subsequent POST and GET return 404
        using var delResp = await client.DeleteAsync("/mcp");
        Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);

        using var stalePost = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 12, method = "ping" });
        Assert.Equal(HttpStatusCode.NotFound, stalePost.StatusCode);

        using var staleGet = await client.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.NotFound, staleGet.StatusCode);

        // Re-initialize for validation checks
        await GatewayWebApplicationFactory.InitializeSessionAsync(client);

        // Non-string jsonrpc, null id, and fractional id all return HTTP 400 + JSON-RPC -32600
        using var nonStringVersion = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = 2.0, id = 13, method = "ping" });
        Assert.Equal(HttpStatusCode.BadRequest, nonStringVersion.StatusCode);
        Assert.Equal(-32600, JsonNode.Parse(await nonStringVersion.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());

        using var nullId = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = (string?)null, method = "ping" });
        Assert.Equal(HttpStatusCode.BadRequest, nullId.StatusCode);
        Assert.Equal(-32600, JsonNode.Parse(await nullId.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());

        using var floatId = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new { jsonrpc = "2.0", id = 1.5, method = "ping" });
        Assert.Equal(HttpStatusCode.BadRequest, floatId.StatusCode);
        Assert.Equal(-32600, JsonNode.Parse(await floatId.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());

        // Wrong-type and explicit-null optional tool arguments return -32602
        using var wrongArgType = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new
            {
                jsonrpc = "2.0",
                id = 14,
                method = "tools/call",
                @params = new { name = "nexus_list_messages", arguments = new { includeAcked = "yes" } },
            });
        Assert.Equal(-32602, JsonNode.Parse(await wrongArgType.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());

        using var explicitNullArg = await GatewayWebApplicationFactory.PostMcpAsync(
            client,
            new
            {
                jsonrpc = "2.0",
                id = 15,
                method = "tools/call",
                @params = new { name = "nexus_list_messages", arguments = new { includeAcked = (bool?)null } },
            });
        Assert.Equal(-32602, JsonNode.Parse(await explicitNullArg.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>());
    }
}
