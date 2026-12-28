using System.Net;
using AGENTSflow.Dashboard.Api.Contracts;
using Microsoft.Extensions.Primitives;

namespace AGENTSflow.Dashboard.Api.Security;

/// <summary>
/// Classification of a remote client or bind IP address under the dashboard's fail-closed LAN policy.
/// </summary>
public enum ClientAddressScope
{
    Loopback,
    PrivateLan,
    Denied,
}

/// <summary>
/// Decision returned by <see cref="LanAccessPolicy.Evaluate"/>.
/// </summary>
public readonly record struct LanAccessDecision(
    bool IsAllowed,
    ClientAddressScope ClientScope,
    string Reason)
{
    public static LanAccessDecision Allow(ClientAddressScope scope) => new(true, scope, "allowed");
    public static LanAccessDecision Deny(ClientAddressScope scope, string reason) => new(false, scope, reason);
}

/// <summary>
/// Enforces strict loopback-only default access and opt-in (<c>AGENTSFLOW_DASHBOARD_ALLOW_LAN=1</c>)
/// read-only RFC-1918 home-LAN access (AGENTSflow #90). Fail-closed on any unknown, public, link-local,
/// or non-RFC-1918 IP address, and restricts LAN clients to a strict read-only path and verb allowlist.
/// </summary>
public sealed partial class LanAccessPolicy
{
    public const string AllowLanEnvVar = "AGENTSFLOW_DASHBOARD_ALLOW_LAN";
    public const string AllowLanOptionKey = "Dashboard:AllowLan";
    public const string LanRedactedMessageBody = "[Redacted on LAN — view on loopback]";

    private static readonly PathString SwarmHubPrefix = new("/hubs/swarm");
    private static readonly PathString SwarmNegotiatePath = new("/hubs/swarm/negotiate");
    private static readonly PathString HubsPrefix = new("/hubs");
    private static readonly PathString ApiPrefix = new("/api");

    private static readonly PathString[] AllowedLanApiPaths =
    [
        new("/api/health"),
        new("/api/health/live"),
        new("/api/snapshot"),
        new("/api/review-findings"),
        new("/api/pipeline"),
        new("/api/monitors"),
        new("/api/evidence"),
    ];

    public static readonly IReadOnlySet<string> DefaultLoopbackOrigins =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "http://127.0.0.1:5173",
            "http://localhost:5173",
            "http://127.0.0.1:5179",
            "http://localhost:5179",
        };

    public LanAccessPolicy(bool allowLan)
    {
        AllowLan = allowLan;
    }

    public bool AllowLan { get; }

    /// <summary>
    /// Allows forced cache refreshes only for loopback clients.
    /// </summary>
    public static bool CanForceRefresh(ClientAddressScope clientScope, bool? requestedRefresh) =>
        (requestedRefresh ?? false) && clientScope == ClientAddressScope.Loopback;

    /// <summary>
    /// Redacts private SwarmBus message bodies and any raw session IDs when serving a snapshot to
    /// non-loopback clients (fail-closed for <see cref="ClientAddressScope.PrivateLan"/> and
    /// <see cref="ClientAddressScope.Denied"/>).
    /// </summary>
    public static DashboardSnapshot RedactSnapshotForScope(DashboardSnapshot snapshot, ClientAddressScope clientScope)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (clientScope == ClientAddressScope.Loopback)
        {
            return snapshot;
        }

        var redactedSwarmBus = snapshot.SwarmBus is { } swarmBus
            ? swarmBus with
            {
                RecentMessages = swarmBus.RecentMessages
                    .Select(static m => m with { Body = LanRedactedMessageBody })
                    .ToList(),
                Sessions = swarmBus.Sessions?
                    .Select(static s => s with
                    {
                        SessionId = null,
                        HasSessionId = s.HasSessionId || !string.IsNullOrWhiteSpace(s.SessionId)
                    })
                    .ToList()
            }
            : null;

        var redactedMultiWorkspace = snapshot.MultiWorkspace is { } multiWorkspace
            ? multiWorkspace with
            {
                CrossProjectMessages = multiWorkspace.CrossProjectMessages
                    .Select(static m => m with { Body = LanRedactedMessageBody })
                    .ToList()
            }
            : null;

        return snapshot with
        {
            SwarmBus = redactedSwarmBus,
            MultiWorkspace = redactedMultiWorkspace
        };
    }

    /// <summary>
    /// Evaluates whether an incoming HTTP request is permitted under the current LAN policy.
    /// </summary>
    public LanAccessDecision Evaluate(
        IPAddress? remoteIp,
        HostString host,
        string scheme,
        string method,
        PathString path,
        StringValues originValues,
        StringValues secFetchSiteValues,
        IReadOnlySet<string>? allowedLoopbackOrigins = null,
        bool hasSignalRConnectionId = false)
    {
        var scope = ClassifyAddress(remoteIp);
        if (scope == ClientAddressScope.Denied)
        {
            return LanAccessDecision.Deny(scope, "Remote IP is not loopback or RFC-1918 LAN.");
        }

        if (scope == ClientAddressScope.PrivateLan && !AllowLan)
        {
            return LanAccessDecision.Deny(scope, "LAN access is disabled (AGENTSFLOW_DASHBOARD_ALLOW_LAN is off).");
        }

        if (!IsHostAllowedForScope(host, scope))
        {
            return LanAccessDecision.Deny(scope, "Host header is not permitted for this access scope.");
        }

        if (scope == ClientAddressScope.PrivateLan &&
            !IsAllowedLanPathAndMethod(method, path, hasSignalRConnectionId))
        {
            return LanAccessDecision.Deny(scope, $"HTTP {method} '{path}' is forbidden in LAN read-only mode.");
        }

        var loopbackOrigins = allowedLoopbackOrigins ?? DefaultLoopbackOrigins;
        var requiresOriginCheck =
            path.StartsWithSegments(HubsPrefix, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWithSegments(ApiPrefix, StringComparison.OrdinalIgnoreCase) ||
            HttpMethods.IsPost(method);

        if (requiresOriginCheck && !IsOriginAndFetchSiteAllowed(scope, scheme, host, originValues, secFetchSiteValues, loopbackOrigins))
        {
            return LanAccessDecision.Deny(scope, "Cross-origin or untrusted Origin/Sec-Fetch-Site header.");
        }

        return LanAccessDecision.Allow(scope);
    }

    private bool IsHostAllowedForScope(HostString hostString, ClientAddressScope scope)
    {
        if (!hostString.HasValue || string.IsNullOrWhiteSpace(hostString.Host))
        {
            return false;
        }

        if (hostString.Port is < 1 or > 65535)
        {
            return false;
        }

        var host = hostString.Host;
        var isLoopbackHost = IsLoopbackHostName(host);

        if (scope == ClientAddressScope.Loopback)
        {
            if (isLoopbackHost)
            {
                return true;
            }

            return AllowLan && TryParseHostIp(host, out var lanIp) && IsPrivateRfc1918Ipv4(lanIp);
        }

        // PrivateLan requests must carry an explicit RFC-1918 IPv4 Host header (never arbitrary DNS names).
        return TryParseHostIp(host, out var targetIp) && IsPrivateRfc1918Ipv4(targetIp);
    }

    private static bool IsLoopbackHostName(string host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (TryParseHostIp(host, out var ip) && ClassifyAddress(ip) == ClientAddressScope.Loopback);

    private static bool IsAllowedLanPathAndMethod(string method, PathString path, bool hasSignalRConnectionId)
    {
        if (HttpMethods.IsPost(method))
        {
            return path.Equals(SwarmNegotiatePath, StringComparison.OrdinalIgnoreCase) ||
                   (hasSignalRConnectionId && path.Equals(SwarmHubPrefix, StringComparison.OrdinalIgnoreCase));
        }

        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method))
        {
            return false;
        }

        if (path.StartsWithSegments(ApiPrefix, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var allowedPath in AllowedLanApiPaths)
            {
                if (path.Equals(allowedPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        if (path.StartsWithSegments(HubsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return path.Equals(SwarmHubPrefix, StringComparison.OrdinalIgnoreCase) ||
                   path.Equals(SwarmNegotiatePath, StringComparison.OrdinalIgnoreCase);
        }

        // Static web root assets (SPA index, JS/CSS bundles, manifest.webmanifest, icons).
        return true;
    }

    private bool IsOriginAndFetchSiteAllowed(
        ClientAddressScope scope,
        string scheme,
        HostString host,
        StringValues originValues,
        StringValues secFetchSiteValues,
        IReadOnlySet<string> loopbackOrigins)
    {
        if (secFetchSiteValues.Count > 1)
        {
            return false;
        }

        if (secFetchSiteValues.Count == 1 &&
            string.Equals(secFetchSiteValues[0], "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (originValues.Count == 0)
        {
            return true;
        }

        if (originValues.Count != 1 || string.IsNullOrWhiteSpace(originValues[0]))
        {
            return false;
        }

        var origin = originValues[0]!.Trim();
        if (scope == ClientAddressScope.Loopback)
        {
            if (loopbackOrigins.Contains(origin) || IsSameOriginLoopback(origin, scheme, host))
            {
                return true;
            }

            return AllowLan && IsSameOriginPrivateLan(origin, scheme, host);
        }

        return IsSameOriginPrivateLan(origin, scheme, host);
    }

    private static bool IsSameOriginLoopback(string origin, string requestScheme, HostString requestHost)
    {
        if (!TryParseHttpOrigin(origin, requestScheme, requestHost, out var originUri))
        {
            return false;
        }

        return IsLoopbackHostName(requestHost.Host) &&
               IsLoopbackHostName(originUri.DnsSafeHost) &&
               string.Equals(originUri.DnsSafeHost, requestHost.Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOriginPrivateLan(string origin, string requestScheme, HostString requestHost)
    {
        if (!TryParseHttpOrigin(origin, requestScheme, requestHost, out var originUri))
        {
            return false;
        }

        if (!TryGetPrivateLanHost(requestHost, out var expectedIp))
        {
            return false;
        }

        return TryParseHostIp(originUri.DnsSafeHost, out var originIp) &&
               IsPrivateRfc1918Ipv4(originIp) &&
               string.Equals(UnmapIpv4(originIp)!.ToString(), expectedIp, StringComparison.Ordinal);
    }

    private static bool TryParseHttpOrigin(
        string origin,
        string requestScheme,
        HostString requestHost,
        out Uri originUri)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out originUri!) ||
            !string.IsNullOrEmpty(originUri.UserInfo))
        {
            return false;
        }

        if (!string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expectedScheme = string.IsNullOrWhiteSpace(requestScheme) ? Uri.UriSchemeHttp : requestScheme;
        if (!string.Equals(originUri.Scheme, expectedScheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expectedPort = requestHost.Port ?? (string.Equals(expectedScheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return originUri.Port == expectedPort;
    }
}
