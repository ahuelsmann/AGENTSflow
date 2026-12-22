using System.Net;
using System.Net.Sockets;
using AGENTSflow.Dashboard.Api.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

[Collection(TimingSensitiveGroup.Name)]
public sealed class DashboardSingleInstanceGuardTests
{
    [Fact]
    public async Task TryAcquire_BlocksSecondOwnerOnSamePort_AndReleasesWaiterOnDispose()
    {
        var lockDir = Path.Combine(Path.GetTempPath(), $"af-guard-{Guid.NewGuid():N}");
        try
        {
            Assert.True(DashboardSingleInstanceGuard.TryAcquire(
                [5179],
                TimeSpan.FromMilliseconds(50),
                out var firstGuard,
                lockDir));
            Assert.NotNull(firstGuard);

            // Second owner on the same port fails immediately while lock is held.
            Assert.False(DashboardSingleInstanceGuard.TryAcquire(
                [5179],
                TimeSpan.FromMilliseconds(50),
                out var blockedGuard,
                lockDir));
            Assert.Null(blockedGuard);

            // Different port can still be acquired concurrently.
            Assert.True(DashboardSingleInstanceGuard.TryAcquire(
                [5180],
                TimeSpan.FromMilliseconds(50),
                out var otherPortGuard,
                lockDir));
            otherPortGuard!.Dispose();

            // Active waiter blocks while held and acquires immediately once the first guard disposes.
            var waiterStarted = new ManualResetEventSlim(false);
            var waiterTask = Task.Run(() =>
            {
                waiterStarted.Set();
                var ok = DashboardSingleInstanceGuard.TryAcquire(
                    [5179],
                    TimeSpan.FromSeconds(5),
                    out var reacquiredGuard,
                    lockDir);
                reacquiredGuard?.Dispose();
                return ok;
            });

            Assert.True(waiterStarted.Wait(TimeSpan.FromSeconds(2)));
            await Task.Delay(80);
            firstGuard!.Dispose();

            Assert.True(await waiterTask);
        }
        finally
        {
            if (Directory.Exists(lockDir))
            {
                Directory.Delete(lockDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolvePorts_MirrorsProgramCsPrecedenceAndHandlesEphemeralZero()
    {
        // --urls overrides Dashboard:BindUrl (5179) so only 5188 is locked.
        var urlsOverrideConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["urls"] = "http://127.0.0.1:5188",
            })
            .Build();
        Assert.Equal([5188], DashboardSingleInstanceGuard.ResolvePorts(urlsOverrideConfig, "http://127.0.0.1:5179"));

        // Kestrel:Endpoints overrides --urls and Dashboard:BindUrl when configured.
        var kestrelConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["urls"] = "http://127.0.0.1:5188",
                ["Kestrel:Endpoints:Http:Url"] = "http://0.0.0.0:5191",
                ["Kestrel:Endpoints:Extra:Url"] = "http://*:5192",
            })
            .Build();
        Assert.Equal([5191, 5192], DashboardSingleInstanceGuard.ResolvePorts(kestrelConfig, "http://127.0.0.1:5179"));

        // preferHostingUrls=true / 1 lets --urls override Kestrel:Endpoints.
        foreach (var truthy in new[] { "true", "1" })
        {
            var preferUrlsConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["preferHostingUrls"] = truthy,
                    ["urls"] = "http://127.0.0.1:5188",
                    ["Kestrel:Endpoints:Http:Url"] = "http://0.0.0.0:5191",
                })
                .Build();
            Assert.Equal([5188], DashboardSingleInstanceGuard.ResolvePorts(preferUrlsConfig, "http://127.0.0.1:5179"));
        }

        // Ephemeral :0 returns empty port list; null falls back to 5179.
        var emptyConfig = new ConfigurationBuilder().Build();
        Assert.Empty(DashboardSingleInstanceGuard.ResolvePorts(emptyConfig, "http://127.0.0.1:0"));
        Assert.Equal([5179], DashboardSingleInstanceGuard.ResolvePorts(emptyConfig, null));
    }

    [Fact]
    public void CreateExclusiveBoundListenSocket_OnWindows_BlocksLoopbackBindOverWildcardOnSamePort()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var wildcardSocket = DashboardSingleInstanceGuard.CreateExclusiveBoundListenSocket(
            new IPEndPoint(IPAddress.Any, 0));
        wildcardSocket.Listen(1);
        var boundPort = ((IPEndPoint)wildcardSocket.LocalEndPoint!).Port;

        Assert.Throws<SocketException>(() =>
        {
            using var loopbackSocket = DashboardSingleInstanceGuard.CreateExclusiveBoundListenSocket(
                new IPEndPoint(IPAddress.Loopback, boundPort));
        });
    }

    [Fact]
    public void IsPortBindingConflict_DistinguishesTrueBindCollisionFromPermissionFailure()
    {
        var wrappedInUse = new IOException(
            "Failed to bind",
            new SocketException((int)SocketError.AddressAlreadyInUse));
        Assert.True(DashboardSingleInstanceGuard.IsPortBindingConflict(wrappedInUse));

        var accessDenied = new IOException(
            "Bind denied",
            new SocketException((int)SocketError.AccessDenied));
        IReadOnlyList<IPEndPoint> targets = [new IPEndPoint(IPAddress.Loopback, 5179)];
        Assert.False(DashboardSingleInstanceGuard.IsPortBindingConflict(accessDenied, targets));
        Assert.True(DashboardSingleInstanceGuard.IsPortBindingConflict(accessDenied, targets, static _ => true));
        Assert.False(DashboardSingleInstanceGuard.IsPortBindingConflict(accessDenied, targets, static _ => false));
    }

    [Fact]
    public void AreEndpointsOverlapping_AllowsDistinctLoopbackAddressesAndFlagsWildcardOverlap()
    {
        var wildcard = new IPEndPoint(IPAddress.Any, 5179);
        var ipv6Wildcard = new IPEndPoint(IPAddress.IPv6Any, 5179);
        var loopback1 = new IPEndPoint(IPAddress.Loopback, 5179);
        var loopback2 = new IPEndPoint(IPAddress.Parse("127.0.0.2"), 5179);
        var ipv6Loopback = new IPEndPoint(IPAddress.IPv6Loopback, 5179);

        Assert.True(DashboardSingleInstanceGuard.AreEndpointsOverlapping(wildcard, loopback1));
        Assert.True(DashboardSingleInstanceGuard.AreEndpointsOverlapping(ipv6Wildcard, ipv6Loopback));
        Assert.False(DashboardSingleInstanceGuard.AreEndpointsOverlapping(ipv6Wildcard, loopback1));
        Assert.False(DashboardSingleInstanceGuard.AreEndpointsOverlapping(loopback1, loopback2));
    }

    [Fact]
    public void ProbeUriMatchesEndpoint_RejectsOffHostAddressesForWildcardBind()
    {
        var wildcard = new IPEndPoint(IPAddress.Any, 5179);
        var ipv6Wildcard = new IPEndPoint(IPAddress.IPv6Any, 5179);

        Assert.True(DashboardSingleInstanceGuard.ProbeUriMatchesEndpoint(new Uri("http://127.0.0.1:5179"), wildcard));
        Assert.True(DashboardSingleInstanceGuard.ProbeUriMatchesEndpoint(new Uri("http://[::1]:5179"), ipv6Wildcard));
        Assert.False(DashboardSingleInstanceGuard.ProbeUriMatchesEndpoint(new Uri("http://203.0.113.10:5179"), wildcard));
        Assert.False(DashboardSingleInstanceGuard.ProbeUriMatchesEndpoint(new Uri("http://[2001:db8::1]:5179"), ipv6Wildcard));
    }

    [Fact]
    public async Task IsAgentsFlowDashboardRunning_DirectLocalProbeBypassesProxySettings()
    {
        using var dashboardListener = new TcpListener(IPAddress.Loopback, 0);
        dashboardListener.Start();
        var port = ((IPEndPoint)dashboardListener.LocalEndpoint).Port;

        using var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var proxyHitCount = 0;
        var proxyTask = Task.Run(async () =>
        {
            while (!acceptCts.IsCancellationRequested)
            {
                try
                {
                    using var client = await proxyListener.AcceptTcpClientAsync(acceptCts.Token);
                    Interlocked.Increment(ref proxyHitCount);
                    using var stream = client.GetStream();
                    var reqBuf = new byte[1024];
                    _ = await stream.ReadAsync(reqBuf, acceptCts.Token);
                    var bytes = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(bytes, acceptCts.Token);
                    await stream.FlushAsync(acceptCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, acceptCts.Token);

        var serverTask = Task.Run(async () =>
        {
            using var client = await dashboardListener.AcceptTcpClientAsync(acceptCts.Token);
            using var stream = client.GetStream();
            var buf = new byte[1024];
            _ = await stream.ReadAsync(buf, acceptCts.Token);
            var body = "{\"status\":\"live\",\"readOnly\":true,\"bindAddress\":\"http://127.0.0.1:" + port +
                       "\",\"allowLan\":false,\"listeningAddresses\":[\"http://127.0.0.1:" + port + "\"]}";
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            var bytes = System.Text.Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes, acceptCts.Token);
        }, acceptCts.Token);

        var prevDefaultProxy = HttpClient.DefaultProxy;
        try
        {
            // Force DefaultProxy (used if UseProxy=true) through our 502 proxy trap with BypassOnLocal=false.
            var controlledProxy = new WebProxy(new Uri($"http://127.0.0.1:{proxyPort}"), BypassOnLocal: false);
            HttpClient.DefaultProxy = controlledProxy;

            // Sanity proof: a normal handler with UseProxy=true WOULD hit the controlled proxy and fail with 502.
            using var proxiedClient = new HttpClient(new SocketsHttpHandler { UseProxy = true, Proxy = controlledProxy });
            var proxiedResp = await proxiedClient.GetAsync($"http://127.0.0.1:{port}/api/health/live", acceptCts.Token);
            Assert.Equal(HttpStatusCode.BadGateway, proxiedResp.StatusCode);
            Assert.Equal(1, Volatile.Read(ref proxyHitCount));

            var detected = DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(
                [new IPEndPoint(IPAddress.Loopback, port)],
                [new Uri($"http://127.0.0.1:{port}")]);
            Assert.True(detected);
            Assert.Equal(1, Volatile.Read(ref proxyHitCount));
        }
        finally
        {
            HttpClient.DefaultProxy = prevDefaultProxy;
            await acceptCts.CancelAsync();
        }

        await serverTask;
        await proxyTask;
    }

    [Fact]
    public async Task IsAgentsFlowDashboardRunning_RequiresAllConfiguredPortsToBeServed()
    {
        using var servedListener = new TcpListener(IPAddress.Loopback, 0);
        servedListener.Start();
        var servedPort = ((IPEndPoint)servedListener.LocalEndpoint).Port;

        using var unservedProbe = new TcpListener(IPAddress.Loopback, 0);
        unservedProbe.Start();
        var unservedPort = ((IPEndPoint)unservedProbe.LocalEndpoint).Port;
        unservedProbe.Stop();

        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var client = await servedListener.AcceptTcpClientAsync(acceptCts.Token);
            using var stream = client.GetStream();
            var buf = new byte[1024];
            _ = await stream.ReadAsync(buf, acceptCts.Token);
            var body = "{\"status\":\"live\",\"readOnly\":true,\"bindAddress\":\"http://127.0.0.1:" + servedPort +
                       "\",\"allowLan\":false,\"listeningAddresses\":[\"http://127.0.0.1:" + servedPort + "\"]}";
            var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), acceptCts.Token);
        }, acceptCts.Token);

        var partialMatch = DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(
            [new IPEndPoint(IPAddress.Loopback, servedPort), new IPEndPoint(IPAddress.Loopback, unservedPort)]);
        Assert.False(partialMatch);

        await serverTask;
    }

    [Fact]
    public async Task TryAcquire_AllowsStartupWhenOnlySubsetOfConfiguredPortsIsServed_AndBlocksWhenAllPortsAreServed()
    {
        var lockDir = Path.Combine(Path.GetTempPath(), $"af-guard-multi-{Guid.NewGuid():N}");
        using var servedListener1 = new TcpListener(IPAddress.Loopback, 0);
        servedListener1.Start();
        var servedPort1 = ((IPEndPoint)servedListener1.LocalEndpoint).Port;

        using var servedListener2 = new TcpListener(IPAddress.Loopback, 0);
        servedListener2.Start();
        var servedPort2 = ((IPEndPoint)servedListener2.LocalEndpoint).Port;

        using var vacantProbe = new TcpListener(IPAddress.Loopback, 0);
        vacantProbe.Start();
        var vacantPort = ((IPEndPoint)vacantProbe.LocalEndpoint).Port;
        vacantProbe.Stop();

        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        static async Task ServeHealthLoop(TcpListener listener, int port, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(ct);
                    using var stream = client.GetStream();
                    var buf = new byte[1024];
                    _ = await stream.ReadAsync(buf, ct);
                    var body = "{\"status\":\"live\",\"readOnly\":true,\"bindAddress\":\"http://127.0.0.1:" + port +
                               "\",\"allowLan\":false,\"listeningAddresses\":[\"http://127.0.0.1:" + port + "\"]}";
                    var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        var server1Task = ServeHealthLoop(servedListener1, servedPort1, acceptCts.Token);
        var server2Task = ServeHealthLoop(servedListener2, servedPort2, acceptCts.Token);
        DashboardSingleInstanceGuard? partialGuard = null;
        DashboardSingleInstanceGuard? fullGuard = null;
        try
        {
            // Partial coverage (servedPort1 running, vacantPort idle) must NOT silently exit via TryAcquire.
            Assert.True(DashboardSingleInstanceGuard.TryAcquire(
                [new IPEndPoint(IPAddress.Loopback, servedPort1), new IPEndPoint(IPAddress.Loopback, vacantPort)],
                TimeSpan.FromMilliseconds(50),
                out partialGuard,
                lockDir,
                configuredProbeUris: null,
                checkExistingDashboards: true));
            Assert.NotNull(partialGuard);
            partialGuard!.Dispose();
            partialGuard = null;

            // Full coverage (both servedPort1 and servedPort2 already served) blocks duplicate startup.
            Assert.False(DashboardSingleInstanceGuard.TryAcquire(
                [new IPEndPoint(IPAddress.Loopback, servedPort1), new IPEndPoint(IPAddress.Loopback, servedPort2)],
                TimeSpan.FromMilliseconds(50),
                out fullGuard,
                lockDir,
                configuredProbeUris: null,
                checkExistingDashboards: true));
            Assert.Null(fullGuard);
        }
        finally
        {
            partialGuard?.Dispose();
            fullGuard?.Dispose();
            await acceptCts.CancelAsync();
            if (Directory.Exists(lockDir))
            {
                Directory.Delete(lockDir, recursive: true);
            }
        }

        await Task.WhenAll(server1Task, server2Task);
    }

    [Fact]
    public async Task TryAcquire_AndIdentityProbe_RejectLoopbackOnlyInstanceWhenWildcardLanBindIsRequested()
    {
        var lockDir = Path.Combine(Path.GetTempPath(), $"af-guard-lan-{Guid.NewGuid():N}");
        using var loopbackOnlyListener = new TcpListener(IPAddress.Loopback, 0);
        loopbackOnlyListener.Start();
        var port = ((IPEndPoint)loopbackOnlyListener.LocalEndpoint).Port;

        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var liveStatusCode = 200;
        var liveAllowLan = false;
        var liveListenerUrl = $"http://127.0.0.1:{port}";
        var healthBindUrl = $"http://127.0.0.1:{port}";
        var serverTask = Task.Run(async () =>
        {
            while (!acceptCts.IsCancellationRequested)
            {
                try
                {
                    using var client = await loopbackOnlyListener.AcceptTcpClientAsync(acceptCts.Token);
                    using var stream = client.GetStream();
                    var buf = new byte[1024];
                    var read = await stream.ReadAsync(buf, acceptCts.Token);
                    var reqLine = System.Text.Encoding.ASCII.GetString(buf, 0, read);
                    var isLiveReq = reqLine.StartsWith("GET /api/health/live ", StringComparison.Ordinal);

                    string statusLine;
                    string body;
                    if (isLiveReq && liveStatusCode == 404)
                    {
                        statusLine = "HTTP/1.1 404 Not Found";
                        body = string.Empty;
                    }
                    else if (isLiveReq)
                    {
                        statusLine = "HTTP/1.1 200 OK";
                        body = "{\"status\":\"live\",\"readOnly\":true,\"bindAddress\":\"" + liveListenerUrl +
                               "\",\"allowLan\":" + (liveAllowLan ? "true" : "false") +
                               ",\"listeningAddresses\":[\"" + liveListenerUrl + "\"]}";
                    }
                    else
                    {
                        statusLine = "HTTP/1.1 200 OK";
                        body = "{\"status\":\"ok\",\"readOnly\":true,\"bindAddress\":\"" + healthBindUrl + "\",\"sources\":{}}";
                    }

                    var response = $"{statusLine}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), acceptCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, acceptCts.Token);

        DashboardSingleInstanceGuard? lanGuard = null;
        DashboardSingleInstanceGuard? dupLanGuard = null;
        try
        {
            IReadOnlyList<IPEndPoint> lanTarget = [new IPEndPoint(IPAddress.Any, port)];
            IReadOnlyList<Uri> probeUris = [new Uri($"http://127.0.0.1:{port}")];

            // 1. Live returns allowLan=false even with wildcard listener + warm /api/health LAN bindAddress: must reject (no /api/health override).
            liveStatusCode = 200;
            liveAllowLan = false;
            liveListenerUrl = $"http://0.0.0.0:{port}";
            healthBindUrl = $"http://0.0.0.0:{port}";
            Assert.False(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(lanTarget, probeUris));
            var collisionEx = new IOException("Bind denied", new SocketException((int)SocketError.AccessDenied));
            Assert.False(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(collisionEx, lanTarget, probeUris));

            // 2. Live returns allowLan=true with loopback listener even while warm /api/health claims 0.0.0.0: must still reject.
            liveAllowLan = true;
            liveListenerUrl = $"http://127.0.0.1:{port}";
            healthBindUrl = $"http://0.0.0.0:{port}";
            Assert.False(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(lanTarget, probeUris));
            Assert.True(DashboardSingleInstanceGuard.TryAcquire(
                lanTarget,
                TimeSpan.FromMilliseconds(50),
                out lanGuard,
                lockDir,
                probeUris,
                checkExistingDashboards: true));
            Assert.NotNull(lanGuard);
            lanGuard!.Dispose();
            lanGuard = null;

            // 3. Explicit multi-endpoint [127.0.0.1:port, 0.0.0.0:port] rejects when only 127.0.0.1:port is covered (even though 127.0.0.1 family responds).
            Assert.False(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(
                [new IPEndPoint(IPAddress.Loopback, port), new IPEndPoint(IPAddress.Any, port)],
                probeUris));

            // 4. Pre-live 404 fallback checks /api/health bindAddress independently.
            liveStatusCode = 404;
            healthBindUrl = $"http://127.0.0.1:{port}";
            Assert.False(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(lanTarget, probeUris));
            healthBindUrl = $"http://0.0.0.0:{port}";
            Assert.True(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(lanTarget, probeUris));

            // 5. Actual live LAN listener (0.0.0.0:<port>, allowLan=true) satisfies both identity probe and TryAcquire.
            liveStatusCode = 200;
            liveAllowLan = true;
            liveListenerUrl = $"http://0.0.0.0:{port}";
            Assert.True(DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(lanTarget, probeUris));
            Assert.False(DashboardSingleInstanceGuard.TryAcquire(
                lanTarget,
                TimeSpan.FromMilliseconds(50),
                out dupLanGuard,
                lockDir,
                probeUris,
                checkExistingDashboards: true));
            Assert.Null(dupLanGuard);
        }
        finally
        {
            lanGuard?.Dispose();
            dupLanGuard?.Dispose();
            await acceptCts.CancelAsync();
            if (Directory.Exists(lockDir))
            {
                Directory.Delete(lockDir, recursive: true);
            }
        }

        await serverTask;
    }

    [Fact]
    public void CreateExclusiveBoundListenSocket_OnWindows_TagsAccessDeniedBindCollision()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var wildcardSocket = DashboardSingleInstanceGuard.CreateExclusiveBoundListenSocket(
            new IPEndPoint(IPAddress.Any, 0));
        wildcardSocket.Listen(1);
        var boundPort = ((IPEndPoint)wildcardSocket.LocalEndPoint!).Port;

        var ex = Assert.Throws<SocketException>(() =>
        {
            using var loopbackSocket = DashboardSingleInstanceGuard.CreateExclusiveBoundListenSocket(
                new IPEndPoint(IPAddress.Loopback, boundPort));
        });

        Assert.True(DashboardSingleInstanceGuard.IsPortBindingConflict(ex));
    }
}
