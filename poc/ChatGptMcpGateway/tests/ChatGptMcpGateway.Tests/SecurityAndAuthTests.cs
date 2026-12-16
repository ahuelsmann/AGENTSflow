using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Infrastructure;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ChatGptMcpGateway.Tests;

public sealed class SecurityAndAuthTests
{
    [Fact]
    public async Task McpEndpoint_RejectsMissingInvalidAndWrongScopeTokens()
    {
        using var factory = new GatewayWebApplicationFactory();

        using var unauthenticatedClient = factory.CreateAuthenticatedClient(null);
        using var missingResp = await GatewayWebApplicationFactory.PostMcpAsync(
            unauthenticatedClient,
            new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, missingResp.StatusCode);

        using var badTokenClient = factory.CreateAuthenticatedClient("wrong-token");
        using var badResp = await GatewayWebApplicationFactory.PostMcpAsync(
            badTokenClient,
            new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, badResp.StatusCode);

        using var noScopeClient = factory.CreateAuthenticatedClient(GatewayWebApplicationFactory.NoScopeToken);
        using var noScopeResp = await GatewayWebApplicationFactory.PostMcpAsync(
            noScopeClient,
            new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Forbidden, noScopeResp.StatusCode);

        using var readOnlyClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.ReadOnlyAtlasToken);
        using var sendDeniedResp = await GatewayWebApplicationFactory.PostMcpAsync(
            readOnlyClient,
            new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new
                {
                    name = "nexus_send_advisory",
                    arguments = new
                    {
                        recipient = "miko",
                        subject = "Blocked",
                        body = "Should be 403",
                        idempotencyKey = "scope-1",
                    },
                },
            });
        Assert.Equal(HttpStatusCode.Forbidden, sendDeniedResp.StatusCode);

        using var ackDeniedResp = await GatewayWebApplicationFactory.PostMcpAsync(
            readOnlyClient,
            new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new
                {
                    name = "nexus_ack_message",
                    arguments = new { messageId = "adv_dummy" },
                },
            });
        Assert.Equal(HttpStatusCode.Forbidden, ackDeniedResp.StatusCode);

        var listAllowed = await GatewayWebApplicationFactory.CallToolAsync(
            readOnlyClient,
            4,
            "nexus_list_messages",
            new { });
        Assert.True(listAllowed["result"]!["structuredContent"]!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task EnvironmentTokensJsonOverride_AuthenticatesConfiguredActor()
    {
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GATEWAY_TOKENS_JSON"] = "[{\"token\":\"env-json-token\",\"actorId\":\"nova\",\"scopes\":[\"mcp:advisory\"]}]",
        };
        using var factory = new GatewayWebApplicationFactory(extraConfig: extra);
        using var novaClient = await factory.CreateInitializedClientAsync("env-json-token");

        var listNode = await GatewayWebApplicationFactory.CallToolAsync(
            novaClient,
            1,
            "nexus_list_messages",
            new { });
        Assert.Equal("nova", listNode["result"]!["structuredContent"]!["recipient"]!.GetValue<string>());
    }

    [Fact]
    public async Task SendAdvisory_RejectsSpoofedSender_And_ListAckDenyCrossRecipientAndUnknownId()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        var spoofedSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                sender = "atlas",
                subject = "Spoof attempt",
                body = "Should fail",
                idempotencyKey = "spoof-1",
            });
        Assert.True(spoofedSend["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("SENDER_SPOOF_REJECTED", spoofedSend["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        var validSend = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            2,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                sender = "miko",
                subject = "Valid advisory",
                body = "Hello atlas",
                idempotencyKey = "cross-1",
            });
        var atlasMessageId = validSend["result"]!["structuredContent"]!["messageId"]!.GetValue<string>();

        // miko listing own mailbox never sees atlas's message
        var mikoList = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            3,
            "nexus_list_messages",
            new { });
        Assert.Empty(mikoList["result"]!["structuredContent"]!["messages"]!.AsArray());

        // miko explicitly asking for atlas mailbox is denied
        var mikoListAtlas = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            4,
            "nexus_list_messages",
            new { recipient = "atlas" });
        Assert.True(mikoListAtlas["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("FORBIDDEN_RECIPIENT", mikoListAtlas["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        // miko attempting to ACK atlas's message and atlas attempting to ACK an unknown message ID
        // must return identical non-leaking errors (no foreign ID existence oracle).
        var mikoAckAtlas = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            5,
            "nexus_ack_message",
            new { messageId = atlasMessageId });
        Assert.True(mikoAckAtlas["result"]!["isError"]!.GetValue<bool>());

        var unknownAck = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            6,
            "nexus_ack_message",
            new { messageId = "adv_does_not_exist" });
        Assert.True(unknownAck["result"]!["isError"]!.GetValue<bool>());

        var mikoErr = mikoAckAtlas["result"]!["structuredContent"]!;
        var unknownErr = unknownAck["result"]!["structuredContent"]!;
        Assert.Equal("MESSAGE_NOT_FOUND_OR_FORBIDDEN", mikoErr["errorCode"]!.GetValue<string>());
        Assert.Equal(mikoErr["errorCode"]!.GetValue<string>(), unknownErr["errorCode"]!.GetValue<string>());
        Assert.Equal(mikoErr["error"]!.GetValue<string>(), unknownErr["error"]!.GetValue<string>());
        Assert.Equal(404, mikoErr["httpStatus"]!.GetValue<int>());
        Assert.Equal(mikoErr["httpStatus"]!.GetValue<int>(), unknownErr["httpStatus"]!.GetValue<int>());
    }

    [Fact]
    public void ValidateLoopbackBindUrl_Accepts127001_AndRejectsNonLoopback()
    {
        var valid = GatewayOptions.ValidateLoopbackBindUrl("http://127.0.0.1:5194");
        Assert.Equal("127.0.0.1", valid.Host);

        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateLoopbackBindUrl("http://192.0.2.10:5194"));
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateLoopbackBindUrl("http://example.org:5194"));
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateLoopbackBindUrl("ftp://127.0.0.1:5194"));
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateLoopbackBindUrl("https://127.0.0.1:5194"));
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateLoopbackBindUrl(string.Empty));

        var badConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Kestrel:Endpoints:Http:Url"] = "http://192.0.2.50:5194",
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateNoNonLoopbackListenerOverrides(badConfig));
        var badPortsConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ASPNETCORE_HTTP_PORTS"] = "5194",
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() => GatewayOptions.ValidateNoNonLoopbackListenerOverrides(badPortsConfig));
    }

    [Fact]
    public async Task McpEndpoint_EnforcesOriginValidation_And_StoragePathGuardRejectsEscapes()
    {
        using var factory = new GatewayWebApplicationFactory();
        using var client = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);

        using var badOriginReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        badOriginReq.Headers.Add("Origin", "https://evil.example");
        using var badOriginResp = await client.SendAsync(badOriginReq);
        Assert.Equal(HttpStatusCode.Forbidden, badOriginResp.StatusCode);

        using var loopbackOriginReq = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        loopbackOriginReq.Headers.Add("Origin", "http://127.0.0.1:3000");
        using var loopbackOriginResp = await client.SendAsync(loopbackOriginReq);
        Assert.Equal(HttpStatusCode.OK, loopbackOriginResp.StatusCode);

        var safeRoot = Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-guard", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(safeRoot);
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                StoragePathGuard.ResolveContainedFilePath(safeRoot, "../escape.json"));

            // File colliding with storage directory path must fail closed.
            var collidingFile = Path.Combine(safeRoot, "not-a-dir");
            await File.WriteAllTextAsync(collidingFile, "x");
            Assert.Throws<InvalidOperationException>(() =>
                StoragePathGuard.ResolveContainedFilePath(collidingFile, "mailbox-state.json"));

            // Reparse / junction point in storage path must be rejected (A6 #4, F8).
            var targetDir = Path.Combine(safeRoot, "real-target");
            var junctionDir = Path.Combine(safeRoot, "junction-dir");
            Directory.CreateDirectory(targetDir);
            var created = TryCreateReparseDirectory(junctionDir, targetDir);
            if (OperatingSystem.IsWindows())
            {
                Assert.True(created, "Expected mklink /J to succeed for reparse-point test on Windows.");
            }

            if (created)
            {
                try
                {
                    Assert.Throws<InvalidOperationException>(() =>
                        StoragePathGuard.ResolveContainedFilePath(junctionDir, "mailbox-state.json"));
                }
                finally
                {
                    if (Directory.Exists(junctionDir))
                    {
                        Directory.Delete(junctionDir, recursive: false);
                    }
                }
            }
        }
        finally
        {
            if (Directory.Exists(safeRoot))
            {
                Directory.Delete(safeRoot, recursive: true);
            }
        }
    }

    private static bool TryCreateReparseDirectory(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetPath);

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }

        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
