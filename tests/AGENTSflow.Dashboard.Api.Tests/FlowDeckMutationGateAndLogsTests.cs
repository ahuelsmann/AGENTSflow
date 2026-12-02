using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.FlowDeck;
using AGENTSflow.Dashboard.Api.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class FlowDeckMutationGateAndLogsTests
{
    [Fact]
    public async Task EnableActionsFalse_UnmapsCommandRoutes_KeepsSnapshotPost405_AndEmitsCspHeaders()
    {
        using var fx = new TempDashboardFixture();
        await using var factory = CreateFactory(fx, environment: "Production", enableActions: null);
        using var client = factory.CreateClient();

        // 1. CSP and hardening headers are present on GET /api/health/live
        using var liveRes = await client.GetAsync("/api/health/live");
        Assert.Equal(HttpStatusCode.OK, liveRes.StatusCode);
        AssertSecurityHeadersPresent(liveRes);

        // 2. Session bootstrap reports actionsEnabled = false and null token
        using var sessionRes = await client.GetAsync("/api/flowdeck/session");
        Assert.Equal(HttpStatusCode.OK, sessionRes.StatusCode);
        AssertSecurityHeadersPresent(sessionRes);
        var session = await sessionRes.Content.ReadFromJsonAsync<FlowDeckSessionResponse>();
        Assert.NotNull(session);
        Assert.False(session.ActionsEnabled);
        Assert.Null(session.Token);
        Assert.False(session.CanResolveApprovals);
        Assert.False(session.CanDispatchTurns);

        // 3. /api/flowdeck/commands/ping is NOT mapped at all -> 404 Not Found
        using var pingReq = CreateCommandRequest(
            HttpMethod.Post,
            "/api/flowdeck/commands/ping",
            origin: "http://127.0.0.1:5179",
            token: "unused-token",
            jsonBody: "{\"clientCommandId\":\"probe-1\"}");
        using var pingRes = await client.SendAsync(pingReq);
        Assert.Equal(HttpStatusCode.NotFound, pingRes.StatusCode);
        AssertSecurityHeadersPresent(pingRes);

        // 4. Existing read-only /api/snapshot endpoint still rejects POST with 405 Method Not Allowed
        using var snapshotPostRes = await client.PostAsJsonAsync("/api/snapshot", new { });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, snapshotPostRes.StatusCode);
    }

    [Fact]
    public void DashboardOptions_FlowDeckEnableActions_HonorsEnvVarUnlessExplicitlyOverridden()
    {
        var repoRoot = FindWorktreeRoot();
        var appSettingsPath = Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Api", "appsettings.json");

        var baselineConfig = new ConfigurationBuilder()
            .AddJsonFile(appSettingsPath, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:AgentsFlowRepoPath"] = repoRoot,
            })
            .Build();
        var baselineExplicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(baselineConfig);

        // Shipped baseline defaults to false
        var defaultResolved = baselineConfig.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(new Dictionary<string, string?>(), baselineExplicitKeys);
        Assert.False(defaultResolved.FlowDeck.EnableActions);

        // Env var AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS=true or 1 opts in when not explicitly overridden
        foreach (var truthy in new[] { "true", "TRUE", "1" })
        {
            var envEnabled = baselineConfig.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
                .ResolveWithSwarmConfig(
                    new Dictionary<string, string?> { ["AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS"] = truthy },
                    baselineExplicitKeys);
            Assert.True(envEnabled.FlowDeck.EnableActions);
        }

        // Non-truthy env values fail closed
        foreach (var falsy in new[] { "false", "0", "yes", "invalid", "" })
        {
            var envDisabled = baselineConfig.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
                .ResolveWithSwarmConfig(
                    new Dictionary<string, string?> { ["AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS"] = falsy },
                    baselineExplicitKeys);
            Assert.False(envDisabled.FlowDeck.EnableActions);
        }

        // Explicit Dashboard:FlowDeck:EnableActions=false overrides AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS=true
        var explicitFalseConfig = new ConfigurationBuilder()
            .AddJsonFile(appSettingsPath, optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dashboard:AgentsFlowRepoPath"] = repoRoot,
                ["Dashboard:FlowDeck:EnableActions"] = "false",
            })
            .Build();
        var explicitFalseKeys = DashboardOptions.CaptureExplicitOverrideKeys(explicitFalseConfig);
        var preservedFalse = explicitFalseConfig.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()!
            .ResolveWithSwarmConfig(
                new Dictionary<string, string?> { ["AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS"] = "true" },
                explicitFalseKeys);
        Assert.False(preservedFalse.FlowDeck.EnableActions);
    }

    [Fact]
    public async Task SessionBootstrap_WhenActionsEnabled_EnforcesRequestedWithSecFetchSiteOriginAndHost()
    {
        using var fx = new TempDashboardFixture();
        await using var prodFactory = CreateFactory(fx, environment: "Production", enableActions: true);
        using var prodClient = prodFactory.CreateClient();

        // Missing X-Requested-With -> 403
        using (var noHeaderRes = await prodClient.GetAsync("/api/flowdeck/session"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noHeaderRes.StatusCode);
        }

        // Wrong X-Requested-With -> 403
        using (var wrongHeaderReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session"))
        {
            wrongHeaderReq.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            using var res = await prodClient.SendAsync(wrongHeaderReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Sec-Fetch-Site: cross-site -> 403
        using (var crossSiteReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session"))
        {
            crossSiteReq.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
            crossSiteReq.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
            using var res = await prodClient.SendAsync(crossSiteReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Foreign Origin -> 403
        using (var foreignOriginReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session"))
        {
            foreignOriginReq.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
            foreignOriginReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            using var res = await prodClient.SendAsync(foreignOriginReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Vite :5173 Origin in Production -> 403
        using (var viteProdReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session"))
        {
            viteProdReq.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
            viteProdReq.Headers.TryAddWithoutValidation("Origin", "http://localhost:5173");
            using var res = await prodClient.SendAsync(viteProdReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // IPv6 Host [::1]:5179 -> 403
        using (var ipv6Req = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session"))
        {
            ipv6Req.Headers.Host = "[::1]:5179";
            ipv6Req.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
            using var res = await prodClient.SendAsync(ipv6Req);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Valid loopback session bootstrap -> 200 OK with 256-bit base64url token
        using var validReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session");
        validReq.Headers.Host = "127.0.0.1:5179";
        validReq.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
        validReq.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        validReq.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:5179");
        using var validRes = await prodClient.SendAsync(validReq);
        Assert.Equal(HttpStatusCode.OK, validRes.StatusCode);
        Assert.Equal("no-store", validRes.Headers.CacheControl?.ToString());

        var payload = await validRes.Content.ReadFromJsonAsync<FlowDeckSessionResponse>();
        Assert.NotNull(payload);
        Assert.True(payload.ActionsEnabled);
        Assert.NotNull(payload.Token);
        Assert.Equal(43, payload.Token!.Length);
        Assert.True(payload.CanResolveApprovals);
        Assert.True(payload.CanDispatchTurns);
    }

    [Fact]
    public async Task EnableActionsTrue_ProductionMutationGate_EnforcesFullOpusP1Matrix()
    {
        using var fx = new TempDashboardFixture();
        await using var factory = CreateFactory(fx, environment: "Production", enableActions: true);
        using var client = factory.CreateClient();

        var token = await BootstrapTokenAsync(client);

        // 1. Missing Origin -> 403
        using (var missingOriginReq = CreateCommandRequest(
                   HttpMethod.Post,
                   "/api/flowdeck/commands/ping",
                   origin: null,
                   token: token,
                   jsonBody: "{\"clientCommandId\":\"c1\"}"))
        {
            using var res = await client.SendAsync(missingOriginReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 2. Foreign Origin -> 403
        foreach (var badOrigin in new[] { "https://attacker.example", "http://127.0.0.1:3000", "null" })
        {
            using var foreignOriginReq = CreateCommandRequest(
                HttpMethod.Post,
                "/api/flowdeck/commands/ping",
                origin: badOrigin,
                token: token,
                jsonBody: "{\"clientCommandId\":\"c2\"}");
            using var res = await client.SendAsync(foreignOriginReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 3. :5173 Origin in Production -> 403
        foreach (var devOrigin in new[] { "http://localhost:5173", "http://127.0.0.1:5173" })
        {
            using var devOriginInProdReq = CreateCommandRequest(
                HttpMethod.Post,
                "/api/flowdeck/commands/ping",
                origin: devOrigin,
                token: token,
                jsonBody: "{\"clientCommandId\":\"c3\"}");
            using var res = await client.SendAsync(devOriginInProdReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 4. text/plain or form-urlencoded or missing Content-Type -> 415 Unsupported Media Type
        foreach (var invalidMediaType in new[] { "text/plain", "application/x-www-form-urlencoded" })
        {
            using var wrongContentTypeReq = new HttpRequestMessage(HttpMethod.Post, "/api/flowdeck/commands/ping")
            {
                Content = new StringContent("{\"clientCommandId\":\"c4\"}", Encoding.UTF8, invalidMediaType),
            };
            wrongContentTypeReq.Headers.Host = "127.0.0.1:5179";
            wrongContentTypeReq.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:5179");
            wrongContentTypeReq.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
            wrongContentTypeReq.Headers.TryAddWithoutValidation("X-FlowDeck-Token", token);

            using var res = await client.SendAsync(wrongContentTypeReq);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
        }

        using (var noContentTypeReq = new HttpRequestMessage(HttpMethod.Post, "/api/flowdeck/commands/ping")
               {
                   Content = new ByteArrayContent(Encoding.UTF8.GetBytes("{}")),
               })
        {
            noContentTypeReq.Content.Headers.ContentType = null;
            noContentTypeReq.Headers.Host = "127.0.0.1:5179";
            noContentTypeReq.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:5179");
            noContentTypeReq.Headers.TryAddWithoutValidation("X-FlowDeck-Token", token);
            using var res = await client.SendAsync(noContentTypeReq);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, res.StatusCode);
        }

        // 5. Missing or wrong X-FlowDeck-Token -> 403
        foreach (var badToken in new string?[] { null, "", "wrong-token", new string('A', 43) })
        {
            using var badTokenReq = CreateCommandRequest(
                HttpMethod.Post,
                "/api/flowdeck/commands/ping",
                origin: "http://127.0.0.1:5179",
                token: badToken,
                jsonBody: "{\"clientCommandId\":\"c5\"}");
            using var res = await client.SendAsync(badTokenReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 6. Sec-Fetch-Site: cross-site (or same-site / none) -> 403
        foreach (var badSecFetch in new[] { "cross-site", "same-site", "none" })
        {
            using var crossSiteReq = CreateCommandRequest(
                HttpMethod.Post,
                "/api/flowdeck/commands/ping",
                origin: "http://127.0.0.1:5179",
                token: token,
                jsonBody: "{\"clientCommandId\":\"c6\"}",
                secFetchSite: badSecFetch);
            using var res = await client.SendAsync(crossSiteReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 7. Host: [::1]:5179 -> 403
        using (var ipv6HostReq = CreateCommandRequest(
                   HttpMethod.Post,
                   "/api/flowdeck/commands/ping",
                   origin: "http://127.0.0.1:5179",
                   token: token,
                   jsonBody: "{\"clientCommandId\":\"c7\"}",
                   host: "[::1]:5179"))
        {
            using var res = await client.SendAsync(ipv6HostReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 8. Non-POST method -> 405
        using (var getPingReq = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/commands/ping"))
        {
            getPingReq.Headers.Host = "127.0.0.1:5179";
            using var res = await client.SendAsync(getPingReq);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, res.StatusCode);
        }

        // 9. Null / empty / malformed JSON -> 400 Bad Request
        foreach (var malformedJson in new[] { "", "null", "[]", "{invalid" })
        {
            using var badJsonReq = CreateCommandRequest(
                HttpMethod.Post,
                "/api/flowdeck/commands/ping",
                origin: "http://127.0.0.1:5179",
                token: token,
                jsonBody: malformedJson);
            using var res = await client.SendAsync(badJsonReq);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 10. Valid request -> 200 OK
        using var validPingReq = CreateCommandRequest(
            HttpMethod.Post,
            "/api/flowdeck/commands/ping",
            origin: "http://127.0.0.1:5179",
            token: token,
            jsonBody: "{\"clientCommandId\":\"ping-ok-70\"}",
            secFetchSite: "same-origin");
        using var validPingRes = await client.SendAsync(validPingReq);
        Assert.Equal(HttpStatusCode.OK, validPingRes.StatusCode);
        AssertSecurityHeadersPresent(validPingRes);

        var pingPayload = await validPingRes.Content.ReadFromJsonAsync<PingCommandResponse>();
        Assert.NotNull(pingPayload);
        Assert.True(pingPayload.Ok);
        Assert.Equal("ping-ok-70", pingPayload.EchoedCommandId);
        Assert.True(pingPayload.ServerTimeUtc > DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task EnableActionsTrue_DevelopmentEnvironment_AllowsVite5173OriginAndCorsPreflight()
    {
        using var fx = new TempDashboardFixture();
        await using var devFactory = CreateFactory(fx, environment: "Development", enableActions: true);
        using var devClient = devFactory.CreateClient();

        // CORS preflight OPTIONS on /api/flowdeck/commands/ping honors "FlowDeckCommands" policy
        using var preflightReq = new HttpRequestMessage(HttpMethod.Options, "/api/flowdeck/commands/ping");
        preflightReq.Headers.Host = "localhost:5179";
        preflightReq.Headers.TryAddWithoutValidation("Origin", "http://localhost:5173");
        preflightReq.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
        preflightReq.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "content-type,x-flowdeck-token");
        using var preflightRes = await devClient.SendAsync(preflightReq);
        Assert.Equal(HttpStatusCode.NoContent, preflightRes.StatusCode);
        Assert.Contains("http://localhost:5173", preflightRes.Headers.GetValues("Access-Control-Allow-Origin"));

        // Bootstrap & execute ping from http://localhost:5173 in Development -> 200 OK
        var token = await BootstrapTokenAsync(devClient, origin: "http://localhost:5173");
        using var pingReq = CreateCommandRequest(
            HttpMethod.Post,
            "/api/flowdeck/commands/ping",
            origin: "http://localhost:5173",
            token: token,
            jsonBody: "{\"clientCommandId\":\"dev-5173\"}");
        using var pingRes = await devClient.SendAsync(pingReq);
        Assert.Equal(HttpStatusCode.OK, pingRes.StatusCode);
    }

    [Fact]
    public async Task FlowDeckMutationFilter_DirectInvocation_RejectsBareIpv6AndNonPostDeterministically()
    {
        var optionsMonitor = new StaticOptionsMonitor(new DashboardOptions
        {
            BindUrl = "http://127.0.0.1:5179",
            FlowDeck = new FlowDeckOptions { EnableActions = true },
        });
        var env = new FakeHostEnvironment { EnvironmentName = Environments.Production };
        var tokenService = new FlowDeckTokenService();
        var filter = new FlowDeckMutationFilter(optionsMonitor, env, tokenService);

        // Bare ::1 host -> 403
        var ipv6Context = new DefaultHttpContext();
        ipv6Context.Request.Host = new HostString("::1");
        ipv6Context.Request.Method = HttpMethods.Post;
        var ipv6Result = await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(ipv6Context),
            _ => ValueTask.FromResult<object?>(Results.Ok()));
        var ipv6Status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(ipv6Result);
        Assert.Equal(StatusCodes.Status403Forbidden, ipv6Status.StatusCode);

        // Valid loopback host with GET method -> 405
        var getContext = new DefaultHttpContext();
        getContext.Request.Host = new HostString("127.0.0.1", 5179);
        getContext.Request.Method = HttpMethods.Get;
        var getResult = await filter.InvokeAsync(
            new DefaultEndpointFilterInvocationContext(getContext),
            _ => ValueTask.FromResult<object?>(Results.Ok()));
        var getStatus = Assert.IsAssignableFrom<IStatusCodeHttpResult>(getResult);
        Assert.Equal(StatusCodes.Status405MethodNotAllowed, getStatus.StatusCode);
    }

    [Fact]
    public async Task LogDrillDown_DiscoversTempLogs_TailsAndRedactsSecrets_RejectsTamperedSourceId_AndBlocksReparseFiles()
    {
        using var fx = new TempDashboardFixture();
        var fakeLocalAppData = Path.Combine(fx.RootPath, "localappdata");
        var workersDir = Path.Combine(fakeLocalAppData, "AGENTSflow");
        Directory.CreateDirectory(workersDir);

        // Construct synthetic tokens dynamically so zero literal secret substrings exist in tracked source
        var syntheticGhToken = "ghp_" + new string('a', 26);
        var syntheticSkKey = "sk-" + new string('B', 28);
        var syntheticBearer = "Bearer " + new string('t', 24);

        var claudeProjDir = Path.Combine(fx.ClaudeHomePath, "projects", "workspace-alpha");
        Directory.CreateDirectory(claudeProjDir);
        var claudeLog = Path.Combine(claudeProjDir, "session-01.jsonl");
        await File.WriteAllTextAsync(
            claudeLog,
            $"line-1 start\nline-2 gh={syntheticGhToken}\nline-3 key={syntheticSkKey} auth={syntheticBearer}\n");

        // Credential-named files inside allowed roots MUST be excluded by PathWhitelistGuard
        await File.WriteAllTextAsync(Path.Combine(claudeProjDir, "oauth_token.log"), "should-never-appear\n");

        var codexDayDir = Path.Combine(fx.CodexHomePath, "sessions", "2026", "12", "02");
        Directory.CreateDirectory(codexDayDir);
        var codexLog = Path.Combine(codexDayDir, "rollout-codex.jsonl");
        await File.WriteAllTextAsync(codexLog, "{\"type\":\"turn_complete\"}\n");

        var agyLogsDir = Path.Combine(fx.AntigravityHomePath, "brain", "conv9876543210", ".system_generated", "logs");
        Directory.CreateDirectory(agyLogsDir);
        var agyLog = Path.Combine(agyLogsDir, "transcript.jsonl");
        await File.WriteAllTextAsync(agyLog, "{\"step\":1}\n{\"step\":2}\n");

        // Create 100 noisy .system_generated/steps/* directories to verify bounded traversal skips steps/
        var agyStepsRoot = Path.Combine(fx.AntigravityHomePath, "brain", "conv9876543210", ".system_generated", "steps");
        for (var s = 0; s < 100; s++)
        {
            var stepDir = Path.Combine(agyStepsRoot, s.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(stepDir);
            await File.WriteAllTextAsync(Path.Combine(stepDir, "output.log"), "internal-step\n");
        }

        var workersLog = Path.Combine(workersDir, "claude-workers.log");
        var oversizedPrefix = new string('x', FlowDeckLogProvider.MaxTailBytes + 4096) + "\n";
        await File.WriteAllTextAsync(workersLog, oversizedPrefix + "worker-tail-penultimate\nworker-tail-final\n");

        // Directory junction (reparse point) pointing outside the allowed root must be blocked
        var outsideDir = Path.Combine(fx.RootPath, "outside-logs");
        Directory.CreateDirectory(outsideDir);
        var outsideLeakLog = Path.Combine(outsideDir, "escaped.log");
        await File.WriteAllTextAsync(outsideLeakLog, "escaped-secret-line\n");

        var junctionDir = Path.Combine(fx.ClaudeHomePath, "projects", "junction-escape");
        var junctionCreated = LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(junctionDir, outsideDir);

        var symlinkFile = Path.Combine(codexDayDir, "symlink-escape.log");
        _ = LinkTestHelper.TryCreateFileSymlink(symlinkFile, outsideLeakLog);

        await using var factory = CreateFactory(
            fx,
            environment: "Production",
            enableActions: false,
            localAppDataOverride: fakeLocalAppData);
        using var client = factory.CreateClient();

        // 1. Discover logs via GET /api/flowdeck/logs
        using var catalogRes = await client.GetAsync("/api/flowdeck/logs");
        Assert.Equal(HttpStatusCode.OK, catalogRes.StatusCode);
        var catalog = await catalogRes.Content.ReadFromJsonAsync<FlowDeckLogCatalogResponse>();
        Assert.NotNull(catalog);
        Assert.Equal(4, catalog.Sources.Count);
        Assert.DoesNotContain(catalog.Sources, s => s.DisplayName.Contains("oauth", StringComparison.OrdinalIgnoreCase));
        if (junctionCreated)
        {
            Assert.DoesNotContain(catalog.Sources, s => s.DisplayName.Contains("escaped", StringComparison.OrdinalIgnoreCase));
        }

        // 2. Tail Claude log with maxLines=2 -> truncated=true and all secret substrings redacted
        var claudeSource = Assert.Single(catalog.Sources, s => s.Tool == "Claude Code");
        using var claudeTailRes = await client.GetAsync($"/api/flowdeck/logs/tail?sourceId={claudeSource.SourceId}&maxLines=2");
        Assert.Equal(HttpStatusCode.OK, claudeTailRes.StatusCode);
        var claudeTail = await claudeTailRes.Content.ReadFromJsonAsync<FlowDeckLogTailResponse>();
        Assert.NotNull(claudeTail);
        Assert.True(claudeTail.Truncated);
        Assert.Equal(2, claudeTail.Lines.Count);
        Assert.Contains("[REDACTED_GITHUB_TOKEN]", claudeTail.Lines[0], StringComparison.Ordinal);
        Assert.Contains("[REDACTED_API_KEY]", claudeTail.Lines[1], StringComparison.Ordinal);
        Assert.Contains("Bearer [REDACTED_TOKEN]", claudeTail.Lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticGhToken, claudeTail.Lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticSkKey, claudeTail.Lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticBearer, claudeTail.Lines[1], StringComparison.Ordinal);

        // 3. Tail >64 KiB workers log -> enforces 64 KiB cap cleanly and returns tail lines
        var workersSource = Assert.Single(catalog.Sources, s => s.Tool == "Claude Workers");
        using var workersTailRes = await client.GetAsync($"/api/flowdeck/logs/tail?sourceId={workersSource.SourceId}&maxLines=120");
        Assert.Equal(HttpStatusCode.OK, workersTailRes.StatusCode);
        var workersTail = await workersTailRes.Content.ReadFromJsonAsync<FlowDeckLogTailResponse>();
        Assert.NotNull(workersTail);
        Assert.True(workersTail.Truncated);
        Assert.Equal(["worker-tail-penultimate", "worker-tail-final"], workersTail.Lines);

        // 4. Reject tampered / traversal / raw-path sourceId with 400 Bad Request
        foreach (var tampered in new[] { "", "../.env", Uri.EscapeDataString(claudeLog), "claude_nothex", "evil_00000000000000000000000000000000" })
        {
            using var badRes = await client.GetAsync($"/api/flowdeck/logs/tail?sourceId={tampered}");
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // 5. Reject unknown syntactically valid sourceId with 404 Not Found
        using (var missingRes = await client.GetAsync("/api/flowdeck/logs/tail?sourceId=claude_00000000000000000000000000000000"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
        }

        // 6. Post-discovery reparse swap: replacing a discovered folder with a junction blocks tailing (404)
        if (junctionCreated)
        {
            Directory.Delete(claudeProjDir, recursive: true);
            File.WriteAllText(Path.Combine(outsideDir, "session-01.jsonl"), "swapped-outside\n");
            Assert.True(LinkTestHelper.CreateDirectoryLinkOrRequireOnWindows(claudeProjDir, outsideDir));

            using var swappedRes = await client.GetAsync($"/api/flowdeck/logs/tail?sourceId={claudeSource.SourceId}");
            Assert.Equal(HttpStatusCode.NotFound, swappedRes.StatusCode);
        }

        // 7. Catalog caps output at 30 entries sorted newest-first
        for (var i = 0; i < 35; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(codexDayDir, $"extra-{i:D2}.log"), $"entry-{i}\n");
        }

        using var cappedCatalogRes = await client.GetAsync("/api/flowdeck/logs");
        Assert.Equal(HttpStatusCode.OK, cappedCatalogRes.StatusCode);
        var cappedCatalog = await cappedCatalogRes.Content.ReadFromJsonAsync<FlowDeckLogCatalogResponse>();
        Assert.NotNull(cappedCatalog);
        Assert.Equal(FlowDeckLogProvider.MaxCatalogEntries, cappedCatalog.Sources.Count);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        TempDashboardFixture fx,
        string environment,
        bool? enableActions,
        string? localAppDataOverride = null)
    {
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((_, _) =>
            new CommandResult(0, "[]", string.Empty));

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseUrls("http://127.0.0.1:5179");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    var settings = new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath,
                    };
                    if (enableActions.HasValue)
                    {
                        settings["Dashboard:FlowDeck:EnableActions"] = enableActions.Value ? "true" : "false";
                    }

                    config.AddInMemoryCollection(settings);
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                    if (!string.IsNullOrWhiteSpace(localAppDataOverride))
                    {
                        services.RemoveAll<FlowDeckLogProvider>();
                        services.AddSingleton(sp => new FlowDeckLogProvider(
                            sp.GetRequiredService<TimeProvider>(),
                            localAppDataOverride));
                    }
                });
            });
    }

    private static async Task<string> BootstrapTokenAsync(
        HttpClient client,
        string origin = "http://127.0.0.1:5179")
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session");
        req.Headers.Host = "127.0.0.1:5179";
        req.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Origin", origin);

        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var session = await res.Content.ReadFromJsonAsync<FlowDeckSessionResponse>();
        Assert.NotNull(session?.Token);
        return session.Token!;
    }

    private static HttpRequestMessage CreateCommandRequest(
        HttpMethod method,
        string path,
        string? origin,
        string? token,
        string jsonBody,
        string? secFetchSite = "same-origin",
        string host = "127.0.0.1:5179")
    {
        var req = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(jsonBody, Encoding.UTF8),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Host = host;

        if (origin is not null)
        {
            req.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (secFetchSite is not null)
        {
            req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", secFetchSite);
        }

        if (token is not null)
        {
            req.Headers.TryAddWithoutValidation("X-FlowDeck-Token", token);
        }

        return req;
    }

    private static void AssertSecurityHeadersPresent(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = Assert.Single(cspValues);
        Assert.Equal(FlowDeckSecurityHeaders.ContentSecurityPolicy, csp);

        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")) &&
                File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate worktree root.");
    }

    private sealed class StaticOptionsMonitor(DashboardOptions currentValue) : IOptionsMonitor<DashboardOptions>
    {
        public DashboardOptions CurrentValue => currentValue;

        public DashboardOptions Get(string? name) => currentValue;

        public IDisposable? OnChange(Action<DashboardOptions, string?> listener) => null;
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "AGENTSflow.Dashboard.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
