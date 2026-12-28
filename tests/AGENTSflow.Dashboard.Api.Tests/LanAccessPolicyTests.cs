using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.FlowDeck;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class LanAccessPolicyTests
{
    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
    [Theory]
    [InlineData("127.0.0.1", ClientAddressScope.Loopback)]
    [InlineData("::1", ClientAddressScope.Loopback)]
    [InlineData("::ffff:127.0.0.1", ClientAddressScope.Loopback)]
    [InlineData("10.0.0.5", ClientAddressScope.PrivateLan)]
    [InlineData("10.255.255.254", ClientAddressScope.PrivateLan)]
    [InlineData("172.16.0.10", ClientAddressScope.PrivateLan)]
    [InlineData("172.31.255.254", ClientAddressScope.PrivateLan)]
    [InlineData("192.168.0.1", ClientAddressScope.PrivateLan)]
    [InlineData("192.168.1.50", ClientAddressScope.PrivateLan)]
    [InlineData("::ffff:192.168.1.50", ClientAddressScope.PrivateLan)]
    [InlineData("::ffff:10.0.0.5", ClientAddressScope.PrivateLan)]
    [InlineData("::ffff:172.16.0.10", ClientAddressScope.PrivateLan)]
    [InlineData("8.8.8.8", ClientAddressScope.Denied)]
    [InlineData("172.15.255.254", ClientAddressScope.Denied)]
    [InlineData("172.32.0.1", ClientAddressScope.Denied)]
    [InlineData("169.254.1.1", ClientAddressScope.Denied)]
    [InlineData("100.64.0.1", ClientAddressScope.Denied)]
    [InlineData("0.0.0.0", ClientAddressScope.Denied)]
    [InlineData("224.0.0.1", ClientAddressScope.Denied)]
    [InlineData("2001:db8::1", ClientAddressScope.Denied)]
    public void ClassifyAddress_DistinguishesLoopbackRfc1918AndPublicIps(string ipText, ClientAddressScope expected)
    {
        var ip = IPAddress.Parse(ipText);
        Assert.Equal(expected, LanAccessPolicy.ClassifyAddress(ip));
    }

    [Fact]
    public void ClassifyAddress_NullFailsClosed()
    {
        Assert.Equal(ClientAddressScope.Denied, LanAccessPolicy.ClassifyAddress(null));
    }

    [Theory]
    [InlineData("192.168.1.50")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.10")]
    [InlineData("::ffff:192.168.1.50")]
    [InlineData("8.8.8.8")]
    [InlineData("169.254.1.1")]
    public void Evaluate_AllowLanOff_RejectsAllNonLoopbackClients(string remoteIpText)
    {
        var policy = new LanAccessPolicy(allowLan: false);
        var decision = policy.Evaluate(
            IPAddress.Parse(remoteIpText),
            new HostString("127.0.0.1", 5179),
            "http",
            HttpMethods.Get,
            "/api/snapshot",
            StringValues.Empty,
            StringValues.Empty);

        Assert.False(decision.IsAllowed);
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "localhost")]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1")]
    public void Evaluate_AllowLanOff_AllowsLoopbackClients(string remoteIpText, string hostName)
    {
        var policy = new LanAccessPolicy(allowLan: false);
        var decision = policy.Evaluate(
            IPAddress.Parse(remoteIpText),
            new HostString(hostName, 5179),
            "http",
            HttpMethods.Get,
            "/api/snapshot",
            StringValues.Empty,
            StringValues.Empty);

        Assert.True(decision.IsAllowed);
        Assert.Equal(ClientAddressScope.Loopback, decision.ClientScope);
    }

    [Fact]
    public void Evaluate_AllowLanOn_EnforcesReadOnlyAndOriginAndBlocksPublicIps()
    {
        var policy = new LanAccessPolicy(allowLan: true);
        var lanClient = IPAddress.Parse("::ffff:192.168.0.91");
        var lanHost = new HostString("192.168.0.73", 5179);
        var sameOrigin = new StringValues("http://192.168.0.73:5179");

        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/snapshot", StringValues.Empty, StringValues.Empty).IsAllowed);
        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/evidence", StringValues.Empty, StringValues.Empty).IsAllowed);
        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Head, "/", StringValues.Empty, StringValues.Empty).IsAllowed);
        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Options, "/api/snapshot", StringValues.Empty, StringValues.Empty).IsAllowed);
        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm/negotiate", sameOrigin, new StringValues("same-origin")).IsAllowed);
        Assert.True(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm", sameOrigin, new StringValues("same-origin"), hasSignalRConnectionId: true).IsAllowed);

        // Mutating verbs & non-allowlisted / FlowDeck routes must fail closed
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/api/evidence", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm", sameOrigin, StringValues.Empty, hasSignalRConnectionId: false).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/api/snapshot", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Put, "/api/snapshot", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Patch, "/api/snapshot", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Delete, "/api/snapshot", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/api/flowdeck/commands/ping", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/flowdeck/session", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/docs", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/governance", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/hygiene", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Get, "/api/bus", sameOrigin, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/flowdeck/negotiate", sameOrigin, StringValues.Empty).IsAllowed);

        // Cross-origin & DNS rebinding must fail closed
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm/negotiate", new StringValues("http://evil.example"), StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm/negotiate", new StringValues("http://192.168.0.99:5179"), StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, lanHost, "http", HttpMethods.Post, "/hubs/swarm/negotiate", sameOrigin, new StringValues("cross-site")).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, new HostString("evil.example", 5179), "http", HttpMethods.Get, "/api/snapshot", StringValues.Empty, StringValues.Empty).IsAllowed);
        Assert.False(policy.Evaluate(lanClient, new HostString("localhost", 5179), "http", HttpMethods.Get, "/api/snapshot", StringValues.Empty, StringValues.Empty).IsAllowed);

        // Public / link-local IPs remain strictly denied
        foreach (var deniedIp in new[] { "8.8.8.8", "172.32.0.1", "172.15.0.1", "169.254.1.1" })
        {
            Assert.False(policy.Evaluate(IPAddress.Parse(deniedIp), lanHost, "http", HttpMethods.Get, "/api/snapshot", StringValues.Empty, StringValues.Empty).IsAllowed);
        }
    }

    [Fact]
    public void EnsureAllowedBindUrl_And_IsLanAllowed_BehaveFailClosed()
    {
        var offConfig = new ConfigurationBuilder().Build();
        Assert.False(LanAccessPolicy.IsLanAllowed(offConfig));

        var explicitOnConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dashboard:AllowLan"] = "1" })
            .Build();
        Assert.True(LanAccessPolicy.IsLanAllowed(explicitOnConfig));

        // Legacy MOBADEV_ or env-loaded Dashboard:AllowLan keys must not silently enable LAN
        var legacyEnvConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DASHBOARD_ALLOW_LAN"] = "1" })
            .Build();
        Assert.False(LanAccessPolicy.IsLanAllowed(legacyEnvConfig));

        var prevLegacyAllowLan = Environment.GetEnvironmentVariable("MOBADEV_DASHBOARD__ALLOWLAN");
        try
        {
            Environment.SetEnvironmentVariable("MOBADEV_DASHBOARD__ALLOWLAN", "1");
            var legacyProviderConfig = new ConfigurationBuilder()
                .AddEnvironmentVariables("MOBADEV_")
                .Build();
            Assert.False(LanAccessPolicy.IsLanAllowed(legacyProviderConfig));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOBADEV_DASHBOARD__ALLOWLAN", prevLegacyAllowLan);
        }

        Assert.Throws<InvalidOperationException>(() => LanAccessPolicy.EnsureAllowedBindUrl("http://0.0.0.0:5179", allowLan: false));
        Assert.Equal("http://0.0.0.0:5179", LanAccessPolicy.EnsureAllowedBindUrl("http://0.0.0.0:5179", allowLan: true));
        Assert.Equal("http://192.168.0.73:5179", LanAccessPolicy.EnsureAllowedBindUrl("http://192.168.0.73:5179", allowLan: true));
        Assert.Throws<InvalidOperationException>(() => LanAccessPolicy.EnsureAllowedBindUrl("http://8.8.8.8:5179", allowLan: true));
        Assert.Throws<InvalidOperationException>(() => LanAccessPolicy.EnsureAllowedBindUrl("http://*:5179", allowLan: true));
        Assert.Throws<InvalidOperationException>(() => LanAccessPolicy.EnsureAllowedBindUrl("http://evil.example:5179", allowLan: true));

        var kestrelOverrideConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Http:Url"] = "http://0.0.0.0:5179",
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() =>
            LanAccessPolicy.ValidateConfiguredKestrelEndpoints(kestrelOverrideConfig, allowLan: false));
        LanAccessPolicy.ValidateConfiguredKestrelEndpoints(kestrelOverrideConfig, allowLan: true);

        // Custom loopback ports (e.g. -Port 5200) must succeed for same-origin loopback browser requests
        var loopbackPolicy = new LanAccessPolicy(allowLan: false);
        Assert.True(loopbackPolicy.Evaluate(
            IPAddress.Loopback,
            new HostString("127.0.0.1", 5200),
            "http",
            HttpMethods.Post,
            "/api/flowdeck/commands/ping",
            new StringValues("http://127.0.0.1:5200"),
            new StringValues("same-origin")).IsAllowed);
    }

    [Fact]
    public async Task Integration_AllowLanOff_RejectsRfc1918AndAllowsLoopback()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");
        var remoteIpSlot = new RemoteIpSlot();

        await using var factory = CreateFactory(fx, allowLan: false, remoteIpSlot);
        using var client = factory.CreateClient();

        foreach (var lanIp in new[] { "192.168.1.50", "10.0.0.5", "172.16.0.10", "::ffff:192.168.1.50" })
        {
            remoteIpSlot.Value = IPAddress.Parse(lanIp);
            using var res = await client.GetAsync("/api/snapshot");
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        foreach (var loopbackIp in new[] { "127.0.0.1", "::1" })
        {
            remoteIpSlot.Value = IPAddress.Parse(loopbackIp);
            using var res = await client.GetAsync("/api/health/live");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task Integration_AllowLanOn_AllowsReadOnlyAndSwarmNegotiate_BlocksMutationsAndPublicIps()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");
        var distDir = Path.Combine(fx.RootPath, "web-dist");
        Directory.CreateDirectory(distDir);
        await File.WriteAllTextAsync(Path.Combine(distDir, "index.html"), "<!doctype html><html><body>AGENTSflow</body></html>");
        await File.WriteAllTextAsync(Path.Combine(distDir, "manifest.webmanifest"), "{\"name\":\"AGENTSflow\"}");

        var remoteIpSlot = new RemoteIpSlot();
        await using var factory = CreateFactory(fx, allowLan: true, remoteIpSlot, staticWebRoot: distDir);
        using var client = factory.CreateClient();

        // RFC-1918 IPv4 and IPv4-mapped IPv6 clients hitting LAN Host: 192.168.0.73:5179
        foreach (var lanIp in new[] { "192.168.1.50", "10.0.0.5", "172.16.0.10", "::ffff:192.168.1.50" })
        {
            remoteIpSlot.Value = IPAddress.Parse(lanIp);

            using var snapReq = new HttpRequestMessage(HttpMethod.Get, "/api/snapshot");
            snapReq.Headers.Host = "192.168.0.73:5179";
            using var snapRes = await client.SendAsync(snapReq);
            Assert.Equal(HttpStatusCode.OK, snapRes.StatusCode);
            var csp = Assert.Single(snapRes.Headers.GetValues("Content-Security-Policy"));
            Assert.Contains("ws://192.168.0.73:5179", csp, StringComparison.Ordinal);

            using var findingsReq = new HttpRequestMessage(HttpMethod.Get, "/api/review-findings");
            findingsReq.Headers.Host = "192.168.0.73:5179";
            using var findingsRes = await client.SendAsync(findingsReq);
            Assert.Equal(HttpStatusCode.OK, findingsRes.StatusCode);

            using var manifestReq = new HttpRequestMessage(HttpMethod.Get, "/manifest.webmanifest");
            manifestReq.Headers.Host = "192.168.0.73:5179";
            using var manifestRes = await client.SendAsync(manifestReq);
            Assert.Equal(HttpStatusCode.OK, manifestRes.StatusCode);
            Assert.Equal("application/manifest+json", manifestRes.Content.Headers.ContentType?.MediaType);

            using var negReq = new HttpRequestMessage(HttpMethod.Post, "/hubs/swarm/negotiate?negotiateVersion=1");
            negReq.Headers.Host = "192.168.0.73:5179";
            negReq.Headers.TryAddWithoutValidation("Origin", "http://192.168.0.73:5179");
            using var negRes = await client.SendAsync(negReq);
            Assert.Equal(HttpStatusCode.OK, negRes.StatusCode);

            // Mutating verbs & FlowDeck rejected with 403
            foreach (var badMethod in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
            {
                using var mutReq = new HttpRequestMessage(badMethod, "/api/snapshot")
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                };
                mutReq.Headers.Host = "192.168.0.73:5179";
                mutReq.Headers.TryAddWithoutValidation("Origin", "http://192.168.0.73:5179");
                using var mutRes = await client.SendAsync(mutReq);
                Assert.Equal(HttpStatusCode.Forbidden, mutRes.StatusCode);
            }

            using var flowDeckReq = new HttpRequestMessage(HttpMethod.Post, "/api/flowdeck/commands/ping")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            flowDeckReq.Headers.Host = "192.168.0.73:5179";
            flowDeckReq.Headers.TryAddWithoutValidation("Origin", "http://192.168.0.73:5179");
            using var flowDeckRes = await client.SendAsync(flowDeckReq);
            Assert.Equal(HttpStatusCode.Forbidden, flowDeckRes.StatusCode);

            using var evilNegReq = new HttpRequestMessage(HttpMethod.Post, "/hubs/swarm/negotiate?negotiateVersion=1");
            evilNegReq.Headers.Host = "192.168.0.73:5179";
            evilNegReq.Headers.TryAddWithoutValidation("Origin", "http://evil.example");
            using var evilNegRes = await client.SendAsync(evilNegReq);
            Assert.Equal(HttpStatusCode.Forbidden, evilNegRes.StatusCode);
        }

        // Public / non-RFC-1918 IPs always return 403 even when ALLOW_LAN=true
        foreach (var publicIp in new[] { "8.8.8.8", "172.32.0.1", "172.15.0.1", "169.254.1.1" })
        {
            remoteIpSlot.Value = IPAddress.Parse(publicIp);
            using var pubReq = new HttpRequestMessage(HttpMethod.Get, "/api/snapshot");
            pubReq.Headers.Host = "192.168.0.73:5179";
            using var pubRes = await client.SendAsync(pubReq);
            Assert.Equal(HttpStatusCode.Forbidden, pubRes.StatusCode);
        }
    }

    [Fact]
    public void WebPwaAssets_ExistAndMatchManifestContract()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTSflow.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var webRoot = Path.Combine(dir.FullName, "src", "AGENTSflow.Dashboard.Web");
        var indexHtml = File.ReadAllText(Path.Combine(webRoot, "index.html"));
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\" />", indexHtml, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"theme-color\" content=\"#1F1F1F\" />", indexHtml, StringComparison.Ordinal);
        Assert.Contains("<meta name=\"mobile-web-app-capable\" content=\"yes\" />", indexHtml, StringComparison.Ordinal);

        var manifestPath = Path.Combine(webRoot, "public", "manifest.webmanifest");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal("AGENTSflow", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal("AGENTSflow", doc.RootElement.GetProperty("short_name").GetString());
        Assert.Equal("standalone", doc.RootElement.GetProperty("display").GetString());
        Assert.Equal("/", doc.RootElement.GetProperty("start_url").GetString());
        Assert.Equal("#1F1F1F", doc.RootElement.GetProperty("background_color").GetString());
        Assert.Equal("#1F1F1F", doc.RootElement.GetProperty("theme_color").GetString());

        Assert.True(File.Exists(Path.Combine(webRoot, "public", "icon.svg")));
        Assert.True(File.Exists(Path.Combine(webRoot, "public", "icon-192.png")));
        Assert.True(File.Exists(Path.Combine(webRoot, "public", "icon-512.png")));
    }

    [Theory]
    [InlineData(ClientAddressScope.Loopback, true, true)]
    [InlineData(ClientAddressScope.Loopback, false, false)]
    [InlineData(ClientAddressScope.Loopback, null, false)]
    [InlineData(ClientAddressScope.PrivateLan, true, false)]
    [InlineData(ClientAddressScope.PrivateLan, false, false)]
    [InlineData(ClientAddressScope.Denied, true, false)]
    public void CanForceRefresh_BlocksNonLoopbackClients(ClientAddressScope scope, bool? requested, bool expected)
    {
        Assert.Equal(expected, LanAccessPolicy.CanForceRefresh(scope, requested));
    }

    [Fact]
    public async Task Integration_AllowLanOn_RedactsSnapshotMessageBodiesAndSessionIds_AndAllowsEvidence()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        const string secretThreadUuid = "11111111-2222-3333-4444-555555555555";
        const string privateMessageBody = "Confidential SwarmBus handoff body for loopback only";
        var dbPath = Path.Combine(fx.RootPath, "AGENTSflow", "swarm-bus-lan-redaction.db");
        var store = new SwarmBusStore(dbPath);
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "agentsflow",
            Agent: "codex",
            SessionId: secretThreadUuid,
            Tool: "codex-cli",
            State: "reviewing",
            Activity: "Running security review"));
        await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "review",
            Body: privateMessageBody,
            WorkspaceId: "agentsflow"));

        var remoteIpSlot = new RemoteIpSlot();
        await using var factory = CreateFactory(fx, allowLan: true, remoteIpSlot, swarmBusDbPath: dbPath);
        using var client = factory.CreateClient();

        // PrivateLan request: /api/evidence allowed, /api/snapshot redacts message bodies & session UUIDs
        remoteIpSlot.Value = IPAddress.Parse("192.168.1.50");

        using var evidenceReq = new HttpRequestMessage(HttpMethod.Get, "/api/evidence");
        evidenceReq.Headers.Host = "192.168.0.73:5179";
        using var evidenceRes = await client.SendAsync(evidenceReq);
        Assert.Equal(HttpStatusCode.OK, evidenceRes.StatusCode);

        using var lanSnapReq = new HttpRequestMessage(HttpMethod.Get, "/api/snapshot");
        lanSnapReq.Headers.Host = "192.168.0.73:5179";
        using var lanSnapRes = await client.SendAsync(lanSnapReq);
        Assert.Equal(HttpStatusCode.OK, lanSnapRes.StatusCode);
        var lanRawJson = await lanSnapRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretThreadUuid, lanRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(privateMessageBody, lanRawJson, StringComparison.Ordinal);

        var lanSnapshot = JsonSerializer.Deserialize<DashboardSnapshot>(
            lanRawJson,
            CaseInsensitiveJsonOptions);
        Assert.NotNull(lanSnapshot?.SwarmBus);
        Assert.All(lanSnapshot!.SwarmBus!.RecentMessages, m =>
            Assert.Equal(LanAccessPolicy.LanRedactedMessageBody, m.Body));
        Assert.All(lanSnapshot.SwarmBus.Sessions!, s => Assert.Null(s.SessionId));
        Assert.Contains(lanSnapshot.SwarmBus.Sessions!, s => s.Agent == "codex" && s.HasSessionId);
        if (lanSnapshot.MultiWorkspace is { CrossProjectMessages.Count: > 0 })
        {
            Assert.All(lanSnapshot.MultiWorkspace.CrossProjectMessages, m =>
                Assert.Equal(LanAccessPolicy.LanRedactedMessageBody, m.Body));
        }

        // Loopback request: message body visible on loopback, but raw session UUID still redacted
        remoteIpSlot.Value = IPAddress.Loopback;
        using var loopbackSnapReq = new HttpRequestMessage(HttpMethod.Get, "/api/snapshot");
        loopbackSnapReq.Headers.Host = "127.0.0.1:5179";
        using var loopbackSnapRes = await client.SendAsync(loopbackSnapReq);
        Assert.Equal(HttpStatusCode.OK, loopbackSnapRes.StatusCode);
        var loopbackRawJson = await loopbackSnapRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretThreadUuid, loopbackRawJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(privateMessageBody, loopbackRawJson, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        TempDashboardFixture fx,
        bool allowLan,
        RemoteIpSlot remoteIpSlot,
        string? staticWebRoot = null,
        string? swarmBusDbPath = null)
    {
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((fileName, args) =>
        {
            if (fileName == "gh" && (args.Contains("pr") || args.Contains("issue")))
            {
                return new CommandResult(0, "[]", string.Empty);
            }

            if (fileName == "git" && args.Contains("worktree"))
            {
                return new CommandResult(0, string.Empty, string.Empty);
            }

            return new CommandResult(1, string.Empty, "skip");
        });

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dashboard:BindUrl"] = allowLan ? "http://0.0.0.0:5179" : "http://127.0.0.1:5179",
                    ["Dashboard:AllowLan"] = allowLan ? "true" : "false",
                    ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                    ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                    ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                    ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                    ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                    ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath,
                    ["Dashboard:StaticWebRootPath"] = staticWebRoot ?? string.Empty,
                    ["Dashboard:SwarmBusDbPath"] = swarmBusDbPath ?? string.Empty,
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ICommandRunner>();
                services.AddSingleton<ICommandRunner>(runner);
                services.AddSingleton<IStartupFilter>(new SimulatedRemoteIpStartupFilter(remoteIpSlot));
            });
        });
    }

    private sealed class RemoteIpSlot
    {
        public IPAddress? Value { get; set; }
    }

    private sealed class SimulatedRemoteIpStartupFilter(RemoteIpSlot slot) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (slot.Value is not null)
                    {
                        context.Connection.RemoteIpAddress = slot.Value;
                    }

                    await nextMiddleware();
                });

                next(app);
            };
    }
}
