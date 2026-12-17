using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace AGENTSflow.Dashboard.Api.Security;

public sealed partial class DashboardSingleInstanceGuard
{
    public static IReadOnlyList<Uri> ResolveProbeUris(IConfiguration configuration, string? primaryBindUrl)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var uris = new List<Uri>();
        foreach (var rawUrl in ResolveCandidateUrls(configuration, primaryBindUrl))
        {
            var normalized = rawUrl.Trim()
                .Replace("://*:", "://127.0.0.1:", StringComparison.Ordinal)
                .Replace("://+:", "://127.0.0.1:", StringComparison.Ordinal)
                .Replace("://0.0.0.0:", "://127.0.0.1:", StringComparison.Ordinal)
                .Replace("://[::]:", "://[::1]:", StringComparison.Ordinal);

            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                uri.Port is > 0 and <= 65535 &&
                !uris.Contains(uri))
            {
                uris.Add(uri);
            }
        }

        return uris;
    }

    public static bool IsAgentsFlowDashboardRunning(
        Exception collisionException,
        IReadOnlyList<IPEndPoint> fallbackEndpoints,
        IReadOnlyList<Uri>? configuredProbeUris = null)
    {
        ArgumentNullException.ThrowIfNull(collisionException);
        ArgumentNullException.ThrowIfNull(fallbackEndpoints);

        IReadOnlyList<IPEndPoint> targets = TryGetFailedBindEndpoint(collisionException, out var failedEndpoint)
            ? [failedEndpoint!]
            : fallbackEndpoints;

        // Confirm all requested endpoints are served by verified Dashboards and no foreign listener holds any overlapping endpoint.
        return IsAgentsFlowDashboardRunning(targets, configuredProbeUris) &&
               AreAllConfiguredEndpointsCoveredByDashboard(fallbackEndpoints, configuredProbeUris, failOnEnumerationError: true) &&
               AreAllListeningEndpointsDashboards(targets, requireAtLeastOneListener: false, failOnEnumerationError: true, configuredProbeUris: configuredProbeUris);
    }

    private static bool AreAllConfiguredEndpointsCoveredByDashboard(
        IReadOnlyList<IPEndPoint> endpoints,
        IReadOnlyList<Uri>? configuredProbeUris,
        bool failOnEnumerationError) =>
        AreAllListeningEndpointsDashboards(
            endpoints,
            requireAtLeastOneListener: false,
            failOnEnumerationError: failOnEnumerationError,
            configuredProbeUris: configuredProbeUris) &&
        IsAgentsFlowDashboardRunning(endpoints, configuredProbeUris);

    private static bool AreAllListeningEndpointsDashboards(
        IReadOnlyList<IPEndPoint> endpoints,
        bool requireAtLeastOneListener,
        bool failOnEnumerationError = false,
        IReadOnlyList<Uri>? configuredProbeUris = null)
    {
        IPEndPoint[] activeListeners;
        try
        {
            activeListeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        }
        catch
        {
            return !failOnEnumerationError && !requireAtLeastOneListener;
        }

        var matchingListeners = new List<IPEndPoint>();
        foreach (var ep in endpoints)
        {
            // Kestrel's [::] binds in dual mode, so inspect both IPv6 and IPv4 listeners on that port.
            IReadOnlyList<IPEndPoint> effectiveTargets = ep.Address.Equals(IPAddress.IPv6Any)
                ? [ep, new IPEndPoint(IPAddress.Any, ep.Port)]
                : [ep];

            foreach (var active in activeListeners)
            {
                if (effectiveTargets.Any(t => AreEndpointsOverlapping(t, active)) && !matchingListeners.Contains(active))
                {
                    matchingListeners.Add(active);
                }
            }

            // An active [::]:port listener on Windows may be dual-stack and also accept IPv4 traffic for ep.
            if (ep.AddressFamily == AddressFamily.InterNetwork &&
                activeListeners.Any(a => a.Port == ep.Port && UnmapIPv4(a.Address).Equals(IPAddress.IPv6Any)) &&
                CanConnectOverlappingListener(ep, dualMode: false) &&
                !matchingListeners.Contains(ep))
            {
                matchingListeners.Add(ep);
            }
        }

        if (matchingListeners.Count == 0)
        {
            return !requireAtLeastOneListener;
        }

        return matchingListeners.All(active => IsAgentsFlowDashboardRunning([active], configuredProbeUris));
    }

    private static IPAddress UnmapIPv4(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    public static bool IsAgentsFlowDashboardRunning(
        IReadOnlyList<IPEndPoint> targetEndpoints,
        IReadOnlyList<Uri>? configuredProbeUris = null)
    {
        ArgumentNullException.ThrowIfNull(targetEndpoints);
        if (targetEndpoints.Count == 0)
        {
            return false;
        }

        // Every configured port must be served across all requested endpoints; allow single-family coverage only for a pure localhost (127.0.0.1 + ::1) pair.
        foreach (var portGroup in targetEndpoints.GroupBy(static ep => ep.Port))
        {
            var portEndpoints = portGroup.ToList();
            var isLocalhostDualStackOnly = portEndpoints.Count == 2 &&
                portEndpoints.Any(static ep => NormalizeComparableAddress(ep.Address).Equals(IPAddress.Loopback)) &&
                portEndpoints.Any(static ep => NormalizeComparableAddress(ep.Address).Equals(IPAddress.IPv6Loopback));
            var covered = isLocalhostDualStackOnly
                ? portEndpoints.Any(ep => IsSingleEndpointDashboard(ep, configuredProbeUris))
                : portEndpoints.All(ep => IsSingleEndpointDashboard(ep, configuredProbeUris));
            if (!covered)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSingleEndpointDashboard(IPEndPoint ep, IReadOnlyList<Uri>? configuredProbeUris)
    {
        if (configuredProbeUris is not null)
        {
            foreach (var uri in configuredProbeUris)
            {
                if (uri.Port == ep.Port &&
                    TryResolveValidatedProbeAddress(uri, ep, out var validatedIp) &&
                    ProbeAuthorityForDashboard(uri.GetLeftPart(UriPartial.Authority), validatedIp!, ep))
                {
                    return true;
                }
            }
        }

        var connectIp = ep.Address.Equals(IPAddress.Any) ? IPAddress.Loopback
            : ep.Address.Equals(IPAddress.IPv6Any) ? IPAddress.IPv6Loopback
            : NormalizeComparableAddress(ep.Address);
        if (!IsLocalAddress(connectIp, GetLocalUnicastAddresses()))
        {
            return false;
        }

        var host = connectIp.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{connectIp}]" : connectIp.ToString();
        foreach (var scheme in new[] { "http", "https" })
        {
            if (ProbeAuthorityForDashboard($"{scheme}://{host}:{ep.Port}", connectIp, ep))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ProbeAuthorityForDashboard(string authority, IPAddress pinnedAddress, IPEndPoint requiredEndpoint)
    {
        using var handler = CreatePinnedLocalHttpHandler(pinnedAddress);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(500) };
        if (TryMatchDashboardHealthJson(client, $"{authority}/api/health/live", expectLive: true, requiredEndpoint, out var liveStatusCode))
        {
            return true;
        }

        // Fall back to /api/health only when /api/health/live is absent (HTTP 404 on pre-live binaries).
        return liveStatusCode == (int)HttpStatusCode.NotFound &&
               TryMatchDashboardHealthJson(client, $"{authority}/api/health", expectLive: false, requiredEndpoint, out _);
    }

    private static SocketsHttpHandler CreatePinnedLocalHttpHandler(IPAddress pinnedAddress)
    {
        var safeIp = NormalizeComparableAddress(pinnedAddress);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.Online
            },
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (!IsLocalAddress(safeIp, GetLocalUnicastAddresses()))
                {
                    throw new HttpRequestException("Refused non-local dashboard identity probe target.");
                }

                var socket = new Socket(safeIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(safeIp, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
    }

    internal static bool ProbeUriMatchesEndpoint(Uri uri, IPEndPoint target) =>
        TryResolveValidatedProbeAddress(uri, target, out _);

    internal static bool TryResolveValidatedProbeAddress(Uri uri, IPEndPoint target, out IPAddress? resolvedAddress)
    {
        resolvedAddress = null;
        var host = uri.Host.Trim('[', ']');
        var localAddresses = GetLocalUnicastAddresses();
        if (IPAddress.TryParse(host, out var uriIp))
        {
            if (IsLocalAddress(uriIp, localAddresses) &&
                AreEndpointsOverlapping(new IPEndPoint(uriIp, uri.Port), target))
            {
                resolvedAddress = NormalizeComparableAddress(uriIp);
                return true;
            }

            return false;
        }

        try
        {
            var addresses = Dns.GetHostAddresses(host);
            if (addresses.Length > 0 &&
                addresses.All(ip => IsLocalAddress(ip, localAddresses) &&
                                    AreEndpointsOverlapping(new IPEndPoint(ip, uri.Port), target)))
            {
                resolvedAddress = NormalizeComparableAddress(addresses[0]);
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static HashSet<IPAddress> GetLocalUnicastAddresses()
    {
        var result = new HashSet<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    result.Add(NormalizeComparableAddress(unicast.Address));
                }
            }
        }
        catch
        {
            // Fall back to loopback-only recognition if NIC enumeration fails.
        }

        return result;
    }

    private static bool IsLocalAddress(IPAddress address, HashSet<IPAddress> localAddresses)
    {
        var normalized = NormalizeComparableAddress(address);
        return IPAddress.IsLoopback(normalized) || localAddresses.Contains(normalized);
    }

    private static IPAddress NormalizeComparableAddress(IPAddress address)
    {
        var unmapped = UnmapIPv4(address);
        return unmapped.AddressFamily == AddressFamily.InterNetworkV6 && unmapped.ScopeId != 0
            ? new IPAddress(unmapped.GetAddressBytes())
            : unmapped;
    }

    private static bool TryGetFailedBindEndpoint(Exception exception, out IPEndPoint? endpoint)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException se && se.Data[FailedBindEndpointKey] is IPEndPoint ipEndpoint)
            {
                endpoint = ipEndpoint;
                return true;
            }
        }

        endpoint = null;
        return false;
    }

    private static bool TryMatchDashboardHealthJson(
        HttpClient client,
        string url,
        bool expectLive,
        IPEndPoint requiredEndpoint,
        out int statusCode)
    {
        statusCode = 0;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = client.Send(req);
            statusCode = (int)resp.StatusCode;
            if (statusCode is < 200 or >= 300)
            {
                return false;
            }

            using var stream = resp.Content.ReadAsStream();
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var hasStatus = root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String;
            var hasReadOnly = root.TryGetProperty("readOnly", out var ro) && ro.ValueKind == JsonValueKind.True;
            var hasBind = root.TryGetProperty("bindAddress", out var bind) && bind.ValueKind == JsonValueKind.String;
            if (!hasStatus || !hasReadOnly || !hasBind)
            {
                return false;
            }

            var requiresNonLoopback = !IPAddress.IsLoopback(NormalizeComparableAddress(requiredEndpoint.Address));
            if (expectLive)
            {
                if (!string.Equals(status.GetString(), "live", StringComparison.Ordinal) ||
                    !root.TryGetProperty("allowLan", out var lan) ||
                    lan.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !root.TryGetProperty("listeningAddresses", out var addrs) ||
                    addrs.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                if (requiresNonLoopback && lan.ValueKind != JsonValueKind.True)
                {
                    return false;
                }

                return DoesHealthPayloadCoverEndpoint(addrs, bind.GetString(), requiredEndpoint);
            }

            return status.GetString() is "ok" or "healthy" or "degraded" &&
                   root.TryGetProperty("sources", out var sources) &&
                   sources.ValueKind == JsonValueKind.Object &&
                   (!requiresNonLoopback || DoesRawUrlCoverEndpoint(bind.GetString(), requiredEndpoint));
        }
        catch
        {
            return false;
        }
    }

    private static bool DoesHealthPayloadCoverEndpoint(
        JsonElement listeningAddresses,
        string? bindAddress,
        IPEndPoint requiredEndpoint)
    {
        var anyEntry = false;
        foreach (var item in listeningAddresses.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            anyEntry = true;
            if (DoesRawUrlCoverEndpoint(item.GetString(), requiredEndpoint))
            {
                return true;
            }
        }

        return !anyEntry && DoesRawUrlCoverEndpoint(bindAddress, requiredEndpoint);
    }

    private static bool DoesRawUrlCoverEndpoint(string? rawUrl, IPEndPoint requiredEndpoint)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        foreach (var advertised in ParseUrlEndpoints(rawUrl))
        {
            if (DoesAdvertisedEndpointCoverRequested(advertised, requiredEndpoint))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DoesAdvertisedEndpointCoverRequested(IPEndPoint advertised, IPEndPoint requested)
    {
        if (advertised.Port != requested.Port || requested.Port == 0)
        {
            return false;
        }

        var adv = NormalizeComparableAddress(advertised.Address);
        var req = NormalizeComparableAddress(requested.Address);

        // Kestrel's dual-mode [::] accepts both IPv6 and IPv4 connections on the port.
        if (adv.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        return adv.AddressFamily == req.AddressFamily && (adv.Equals(IPAddress.Any) || adv.Equals(req));
    }
}
