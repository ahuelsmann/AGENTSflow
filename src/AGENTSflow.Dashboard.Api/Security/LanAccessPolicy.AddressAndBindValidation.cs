using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace AGENTSflow.Dashboard.Api.Security;

public sealed partial class LanAccessPolicy
{
    /// <summary>
    /// Reads whether LAN read-only mode is explicitly opted in via non-env configuration
    /// (<c>--Dashboard:AllowLan=true</c>, test overrides, or <c>appsettings.json</c>)
    /// or <c>AGENTSFLOW_DASHBOARD_ALLOW_LAN=1</c>. Legacy <c>MOBADEV_*</c> env vars are ignored.
    /// </summary>
    public static bool IsLanAllowed(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration is IConfigurationRoot root)
        {
            foreach (var provider in root.Providers.Reverse())
            {
                if (provider is EnvironmentVariablesConfigurationProvider)
                {
                    continue;
                }

                if (provider.TryGet(AllowLanOptionKey, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return IsTruthyFlag(value);
                }
            }
        }
        else
        {
            var explicitOption = configuration[AllowLanOptionKey];
            if (!string.IsNullOrWhiteSpace(explicitOption))
            {
                return IsTruthyFlag(explicitOption);
            }
        }

        return IsTruthyFlag(Environment.GetEnvironmentVariable(AllowLanEnvVar));
    }

    public static LanAccessPolicy FromConfiguration(IConfiguration configuration) =>
        new(IsLanAllowed(configuration));

    /// <summary>
    /// Unmaps IPv4-mapped IPv6 addresses (such as <c>::ffff:192.168.1.50</c> or <c>::ffff:127.0.0.1</c>)
    /// to their underlying IPv4 <see cref="IPAddress"/>.
    /// </summary>
    public static IPAddress? UnmapIpv4(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    /// <summary>
    /// Classifies an <see cref="IPAddress"/> into <see cref="ClientAddressScope.Loopback"/>,
    /// <see cref="ClientAddressScope.PrivateLan"/> (RFC-1918 IPv4 only), or <see cref="ClientAddressScope.Denied"/>.
    /// </summary>
    public static ClientAddressScope ClassifyAddress(IPAddress? address)
    {
        var ip = UnmapIpv4(address);
        if (ip is null)
        {
            return ClientAddressScope.Denied;
        }

        if (IPAddress.IsLoopback(ip))
        {
            return ClientAddressScope.Loopback;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork && IsPrivateRfc1918Ipv4(ip))
        {
            return ClientAddressScope.PrivateLan;
        }

        return ClientAddressScope.Denied;
    }

    /// <summary>
    /// Returns true only for private RFC-1918 IPv4 addresses:
    /// <c>10.0.0.0/8</c>, <c>172.16.0.0/12</c>, and <c>192.168.0.0/16</c>.
    /// </summary>
    public static bool IsPrivateRfc1918Ipv4(IPAddress? address)
    {
        var ip = UnmapIpv4(address);
        if (ip is null || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        if (!ip.TryWriteBytes(bytes, out var written) || written != 4)
        {
            return false;
        }

        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>
    /// Validates a Kestrel bind URL (or semicolon-delimited URL list when <paramref name="allowLan"/> is true).
    /// When <paramref name="allowLan"/> is false, delegates strictly to <see cref="LoopbackBindingGuard.EnsureLoopbackUrl"/>.
    /// </summary>
    public static string EnsureAllowedBindUrl(string? url, bool allowLan)
    {
        if (!allowLan)
        {
            return LoopbackBindingGuard.EnsureLoopbackUrl(url);
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("Dashboard bind URL must not be empty.");
        }

        var segments = url.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            throw new InvalidOperationException("Dashboard bind URL must not be empty.");
        }

        foreach (var segment in segments)
        {
            if (!IsAllowedLanBindUri(segment))
            {
                throw new InvalidOperationException(
                    $"Dashboard LAN bind URL '{segment}' must use http(s) on loopback, 0.0.0.0, or a private RFC-1918 IPv4 address.");
            }
        }

        return string.Join(';', segments);
    }

    /// <summary>
    /// Validates every <c>Kestrel:Endpoints:*:Url</c> entry so endpoint config cannot bypass the loopback/LAN bind guard.
    /// </summary>
    public static void ValidateConfiguredKestrelEndpoints(IConfiguration configuration, bool allowLan)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var endpointsSection = configuration.GetSection("Kestrel:Endpoints");
        if (!endpointsSection.Exists())
        {
            return;
        }

        foreach (var child in endpointsSection.GetChildren())
        {
            var url = child["Url"];
            if (!string.IsNullOrWhiteSpace(url))
            {
                _ = EnsureAllowedBindUrl(url, allowLan);
            }
        }
    }

    /// <summary>
    /// Extracts the validated RFC-1918 IPv4 literal if <paramref name="hostString"/> targets a private LAN IP.
    /// </summary>
    public static bool TryGetPrivateLanHost(HostString hostString, out string ipText)
    {
        ipText = string.Empty;
        if (!hostString.HasValue || string.IsNullOrWhiteSpace(hostString.Host))
        {
            return false;
        }

        if (TryParseHostIp(hostString.Host, out var ip) && IsPrivateRfc1918Ipv4(ip))
        {
            ipText = UnmapIpv4(ip)!.ToString();
            return true;
        }

        return false;
    }

    private static bool IsAllowedLanBindUri(string segment)
    {
        if (!Uri.TryCreate(segment, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.DnsSafeHost;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out var ip))
        {
            return false;
        }

        var unmapped = UnmapIpv4(ip)!;
        return IPAddress.IsLoopback(unmapped) ||
               unmapped.Equals(IPAddress.Any) ||
               IsPrivateRfc1918Ipv4(unmapped);
    }

    private static bool TryParseHostIp(string host, out IPAddress address)
    {
        var trimmed = host.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            trimmed = trimmed[1..^1];
        }

        // Reject IPv6 zone-IDs and non-IP hostnames cleanly.
        if (trimmed.Contains('%', StringComparison.Ordinal))
        {
            address = IPAddress.None;
            return false;
        }

        return IPAddress.TryParse(trimmed, out address!);
    }

    private static bool IsTruthyFlag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal) ||
               string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }
}
