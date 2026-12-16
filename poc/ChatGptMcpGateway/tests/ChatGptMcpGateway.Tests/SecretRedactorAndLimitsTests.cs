using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace ChatGptMcpGateway.Tests;

public sealed class SecretRedactorAndLimitsTests
{
    [Fact]
    public async Task SendAdvisory_RedactsSecretLikePatternsBeforePersistence()
    {
        // Construct synthetic secret-like strings dynamically so zero literal secret patterns exist in source.
        var syntheticGh = "ghp_" + new string('a', 24);
        var syntheticOpenAi = "sk-proj-" + new string('m', 12) + "_" + new string('N', 12);
        var syntheticAws = "AKIA" + new string('G', 16);
        var syntheticBearer = "Bearer " + new string('z', 20);
        var syntheticPem = "-----BEGIN " + "ENCRYPTED PRIVATE KEY-----\n" +
            new string('B', 32) + "\n-----END " + "ENCRYPTED PRIVATE KEY-----";
        var syntheticQuotedSecret = "{\"password\": \"my \\\"escaped\\\" secret value\"}";
        var syntheticExtendedSecrets = "Basic understanding stays intact; client_secret=cs_val POSTGRES_PASSWORD=db_pw token=tok_val Basic " +
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("user:pass1234")) +
            " eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.signaturePart123" +
            " AccountKey=ZmFrZUFjY291bnRLZXkxMjM0NTY3ODkw==;";
        var rawIdempotencyKey = "secret-idem-" + new string('k', 12);

        using var factory = new GatewayWebApplicationFactory();
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        var send = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = $"Key leak {syntheticGh}",
                body = $"Keys: {syntheticOpenAi}, {syntheticAws}, {syntheticBearer}, {syntheticQuotedSecret}, {syntheticExtendedSecrets}\n{syntheticPem}",
                idempotencyKey = rawIdempotencyKey,
            });

        var sendContent = send["result"]!["structuredContent"]!;
        Assert.True(sendContent["redactionsApplied"]!.GetValue<bool>());
        Assert.True(sendContent["redactionCount"]!.GetValue<int>() >= 12);
        Assert.Null(sendContent["idempotencyKey"]);
        Assert.False(string.IsNullOrWhiteSpace(sendContent["idempotencyKeyHmacSha256"]!.GetValue<string>()));

        var persistedBody = sendContent["body"]!.GetValue<string>();
        Assert.Contains("Basic understanding stays intact", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticOpenAi, persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticAws, persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticBearer, persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("escaped", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("secret value", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("cs_val", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("db_pw", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_val", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("dXNlcjpwYXNzMTIzNA==", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("signaturePart123", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("ZmFrZUFjY291bnRLZXkxMjM0NTY3ODkw==", persistedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('B', 32), persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:OPENAI_KEY]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:AWS_ACCESS_KEY]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:BEARER_TOKEN]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:KEY_VALUE_SECRET]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:BASIC_AUTH]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:JWT]", persistedBody, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:PRIVATE_KEY_BLOCK]", persistedBody, StringComparison.Ordinal);

        var stateFile = Path.Combine(factory.StorageDirectory, "mailbox-state.json");
        var rawFile = await File.ReadAllTextAsync(stateFile);
        Assert.DoesNotContain(syntheticGh, rawFile, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticOpenAi, rawFile, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticAws, rawFile, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticBearer, rawFile, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('B', 32), rawFile, StringComparison.Ordinal);
        Assert.DoesNotContain(rawIdempotencyKey, rawFile, StringComparison.Ordinal);

        var listed = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            2,
            "nexus_list_messages",
            new { });
        var msg = Assert.Single(listed["result"]!["structuredContent"]!["messages"]!.AsArray())!;
        Assert.DoesNotContain(syntheticGh, msg["subject"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("[REDACTED:GITHUB_TOKEN]", msg["subject"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAdvisory_RejectsEmptyOversizedAndInvalidInputs_AndEnforcesHttpPayloadCap()
    {
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Gateway:MaxSubjectLength"] = "32",
            ["Gateway:MaxBodyLength"] = "64",
            ["Gateway:MaxRequestBodyBytes"] = "512",
        };

        using var factory = new GatewayWebApplicationFactory(extraConfig: extra);
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);

        var emptyBody = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = "Valid",
                body = "   ",
                idempotencyKey = "empty-1",
            });
        Assert.True(emptyBody["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("INVALID_BODY", emptyBody["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        var oversizedSubject = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            2,
            "nexus_send_advisory",
            new
            {
                recipient = "atlas",
                subject = new string('s', 33),
                body = "Short",
                idempotencyKey = "big-subj-1",
            });
        Assert.True(oversizedSubject["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("INVALID_SUBJECT", oversizedSubject["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        var invalidRecipient = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            3,
            "nexus_send_advisory",
            new
            {
                recipient = "../escape",
                subject = "Subj",
                body = "Body",
                idempotencyKey = "bad-rcpt-1",
            });
        Assert.True(invalidRecipient["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("INVALID_RECIPIENT", invalidRecipient["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        using var oversizedHttpResp = await GatewayWebApplicationFactory.PostMcpAsync(
            mikoClient,
            new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new
                {
                    name = "nexus_send_advisory",
                    arguments = new
                    {
                        recipient = "atlas",
                        subject = "Big HTTP body",
                        body = new string('x', 600),
                        idempotencyKey = "big-http-1",
                    },
                },
            });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedHttpResp.StatusCode);
    }

    [Fact]
    public async Task SendAdvisory_EnforcesPerCallerRateLimit()
    {
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Gateway:RateLimitMaxSends"] = "2",
            ["Gateway:RateLimitWindowSeconds"] = "60",
        };

        using var factory = new GatewayWebApplicationFactory(extraConfig: extra);
        using var mikoClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.MikoToken);
        using var atlasClient = await factory.CreateInitializedClientAsync(GatewayWebApplicationFactory.AtlasToken);

        var send1 = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            1,
            "nexus_send_advisory",
            new { recipient = "atlas", subject = "One", body = "Msg 1", idempotencyKey = "rl-1" });
        Assert.False(send1["result"]!["isError"]!.GetValue<bool>());

        var send2 = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            2,
            "nexus_send_advisory",
            new { recipient = "atlas", subject = "Two", body = "Msg 2", idempotencyKey = "rl-2" });
        Assert.False(send2["result"]!["isError"]!.GetValue<bool>());

        var send3 = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            3,
            "nexus_send_advisory",
            new { recipient = "atlas", subject = "Three", body = "Msg 3", idempotencyKey = "rl-3" });
        Assert.True(send3["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal("RATE_LIMITED", send3["result"]!["structuredContent"]!["errorCode"]!.GetValue<string>());

        // Idempotent retry of send1 still succeeds cleanly
        var retry1 = await GatewayWebApplicationFactory.CallToolAsync(
            mikoClient,
            4,
            "nexus_send_advisory",
            new { recipient = "atlas", subject = "One", body = "Msg 1", idempotencyKey = "rl-1" });
        Assert.False(retry1["result"]!["isError"]!.GetValue<bool>());
        Assert.True(retry1["result"]!["structuredContent"]!["deduplicated"]!.GetValue<bool>());

        // Another caller (atlas) has its own independent bucket
        var atlasSend = await GatewayWebApplicationFactory.CallToolAsync(
            atlasClient,
            5,
            "nexus_send_advisory",
            new { recipient = "miko", subject = "Reply", body = "Atlas bucket", idempotencyKey = "rl-atlas-1" });
        Assert.False(atlasSend["result"]!["isError"]!.GetValue<bool>());
    }
}
