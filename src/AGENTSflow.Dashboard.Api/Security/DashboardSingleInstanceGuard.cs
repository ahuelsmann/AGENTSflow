using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace AGENTSflow.Dashboard.Api.Security;

/// <summary>
/// Cross-process, cross-session OS file-lock guard keyed by listening port so Windows cannot bind
/// <c>127.0.0.1:&lt;port&gt;</c> alongside an already-running <c>0.0.0.0:&lt;port&gt;</c> instance.
/// </summary>
public sealed partial class DashboardSingleInstanceGuard : IDisposable
{
    private const string FailedBindEndpointKey = "AGENTSflow.FailedBindEndpoint";
    private readonly List<FileStream> _ownedLocks;
    private int _disposed;

    private DashboardSingleInstanceGuard(List<FileStream> ownedLocks)
    {
        _ownedLocks = ownedLocks;
    }

    public static IReadOnlyList<int> ResolvePorts(IConfiguration configuration, string? primaryBindUrl)
    {
        var endpoints = ResolveEndpoints(configuration, primaryBindUrl);
        if (endpoints.Count == 0)
        {
            return [];
        }

        return [.. endpoints.Select(static ep => ep.Port).Where(static p => p > 0).Distinct().OrderBy(static p => p)];
    }

    public static IReadOnlyList<IPEndPoint> ResolveEndpoints(IConfiguration configuration, string? primaryBindUrl)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var candidateUrls = ResolveCandidateUrls(configuration, primaryBindUrl);
        if (candidateUrls.Count == 0)
        {
            return [new IPEndPoint(IPAddress.Loopback, 5179)];
        }

        var endpoints = new List<IPEndPoint>();
        var sawExplicitEphemeral = false;
        foreach (var rawUrl in candidateUrls)
        {
            foreach (var ep in ParseUrlEndpoints(rawUrl))
            {
                if (ep.Port == 0)
                {
                    sawExplicitEphemeral = true;
                }
                else if (!endpoints.Contains(ep))
                {
                    endpoints.Add(ep);
                }
            }
        }

        if (endpoints.Count == 0 && sawExplicitEphemeral)
        {
            return [];
        }

        return endpoints.Count > 0 ? endpoints : [new IPEndPoint(IPAddress.Loopback, 5179)];
    }

    public static bool TryAcquire(
        IReadOnlyList<int> ports,
        TimeSpan waitTimeout,
        out DashboardSingleInstanceGuard? guard,
        string? lockDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(ports);
        var endpoints = ports.Where(static p => p is > 0 and <= 65535).Distinct()
            .Select(static p => new IPEndPoint(IPAddress.Any, p)).ToArray();
        return TryAcquire(endpoints, waitTimeout, out guard, lockDirectory);
    }

    public static bool TryAcquire(
        IReadOnlyList<IPEndPoint> endpoints,
        TimeSpan waitTimeout,
        out DashboardSingleInstanceGuard? guard,
        string? lockDirectory = null,
        IReadOnlyList<Uri>? configuredProbeUris = null) =>
        TryAcquire(endpoints, waitTimeout, out guard, lockDirectory, configuredProbeUris, checkExistingDashboards: lockDirectory is null);

    internal static bool TryAcquire(
        IReadOnlyList<IPEndPoint> endpoints,
        TimeSpan waitTimeout,
        out DashboardSingleInstanceGuard? guard,
        string? lockDirectory,
        IReadOnlyList<Uri>? configuredProbeUris,
        bool checkExistingDashboards)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var distinctPorts = endpoints.Select(static ep => ep.Port).Where(static p => p is > 0 and <= 65535)
            .Distinct().OrderBy(static p => p).ToArray();
        if (distinctPorts.Length == 0)
        {
            guard = new DashboardSingleInstanceGuard([]);
            return true;
        }

        var targetDir = ResolveLockDirectory(lockDirectory);
        Directory.CreateDirectory(targetDir);

        var acquired = new List<FileStream>(distinctPorts.Length);
        var anyLockContended = false;
        try
        {
            foreach (var port in distinctPorts)
            {
                var lockPath = Path.Combine(targetDir, string.Create(CultureInfo.InvariantCulture, $"dashboard-port-{port}.lock"));
                var stream = TryAcquireFileLockWithTimeout(lockPath, waitTimeout);
                if (stream is null)
                {
                    anyLockContended = true;
                }
                else
                {
                    acquired.Add(stream);
                }
            }

            if (anyLockContended)
            {
                if (checkExistingDashboards &&
                    !AreAllConfiguredEndpointsCoveredByDashboard(endpoints, configuredProbeUris, failOnEnumerationError: true))
                {
                    // At least one requested port is vacant or held by an unrelated listener; do not mask startup failure as exit 0.
                    guard = new DashboardSingleInstanceGuard(acquired);
                    return true;
                }

                ReleaseAll(acquired);
                guard = null;
                return false;
            }

            if (checkExistingDashboards &&
                AreAllConfiguredEndpointsCoveredByDashboard(endpoints, configuredProbeUris, failOnEnumerationError: false))
            {
                ReleaseAll(acquired);
                guard = null;
                return false;
            }

            guard = new DashboardSingleInstanceGuard(acquired);
            return true;
        }
        catch
        {
            ReleaseAll(acquired);
            throw;
        }
    }

    public static Socket CreateExclusiveBoundListenSocket(EndPoint endpoint)
    {
        if (endpoint is not IPEndPoint ipEndpoint)
        {
            return SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
        }

        var isDualMode = ipEndpoint.Address.Equals(IPAddress.IPv6Any);
        var socket = new Socket(ipEndpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                socket.ExclusiveAddressUse = true;
            }

            if (isDualMode)
            {
                socket.DualMode = true;
            }

            socket.Bind(ipEndpoint);
            return socket;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
        {
            socket.Dispose();
            if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                IsOverlappingTcpListenerActive(ipEndpoint, isDualMode))
            {
                ex.Data[FailedBindEndpointKey] = ipEndpoint;
            }

            throw;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsPortBindingConflict(
        Exception exception,
        IReadOnlyList<IPEndPoint>? targetEndpoints = null,
        Func<IPEndPoint, bool>? hasOverlappingListener = null)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is not SocketException se)
            {
                continue;
            }

            if (se.SocketErrorCode == SocketError.AddressAlreadyInUse) { return true; }
            if (se.SocketErrorCode == SocketError.AccessDenied)
            {
                return se.Data.Contains(FailedBindEndpointKey) ||
                       (hasOverlappingListener is not null && targetEndpoints is not null &&
                        targetEndpoints.Any(hasOverlappingListener));
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            ReleaseAll(_ownedLocks);
        }
    }


    private static string ResolveLockDirectory(string? explicitDirectory) =>
        !string.IsNullOrWhiteSpace(explicitDirectory)
            ? Path.GetFullPath(explicitDirectory)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } dir
                    ? dir
                    : Path.GetTempPath(),
                "AGENTSflow",
                "locks");

    private static FileStream? TryAcquireFileLockWithTimeout(string lockPath, TimeSpan waitTimeout)
    {
        var deadline = Environment.TickCount64 + Math.Max(0, (long)waitTimeout.TotalMilliseconds);
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (IOException ex) when (IsLockContention(ex))
            {
                if (Environment.TickCount64 >= deadline) { return null; }
                Thread.Sleep(40);
            }
        }
    }

    private static bool IsOverlappingTcpListenerActive(IPEndPoint target, bool dualMode = false)
    {
        IReadOnlyList<IPEndPoint> scanTargets = dualMode && target.Address.Equals(IPAddress.IPv6Any)
            ? [target, new IPEndPoint(IPAddress.Any, target.Port)]
            : [target];
        return IsAnyOverlappingEndpointListening(scanTargets) || CanConnectOverlappingListener(target, dualMode);
    }

    private static bool CanConnectOverlappingListener(IPEndPoint target, bool dualMode)
    {
        if (target.Port <= 0)
        {
            return false;
        }

        IReadOnlyList<IPAddress> probeAddresses = target.Address switch
        {
            var a when a.Equals(IPAddress.IPv6Any) && dualMode => [IPAddress.IPv6Loopback, IPAddress.Loopback],
            var a when a.Equals(IPAddress.IPv6Any) => [IPAddress.IPv6Loopback],
            var a when a.Equals(IPAddress.Any) => [IPAddress.Loopback],
            var specific => [specific]
        };

        foreach (var address in probeAddresses)
        {
            try
            {
                using var probe = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    Blocking = false
                };
                try
                {
                    probe.Connect(address, target.Port);
                    return true;
                }
                catch (SocketException se) when (se.SocketErrorCode is SocketError.WouldBlock or SocketError.InProgress)
                {
                    if (probe.Poll(250_000, SelectMode.SelectWrite) &&
                        Equals(probe.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error), 0))
                    {
                        return true;
                    }
                }
            }
            catch { /* ECONNREFUSED / timeout means no active listener on this endpoint. */ }
        }

        return false;
    }

    private static bool IsAnyOverlappingEndpointListening(IReadOnlyList<IPEndPoint> targets)
    {
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            return listeners.Any(active => targets.Any(target => AreEndpointsOverlapping(target, active)));
        }
        catch
        {
            return false; // Fall back to the file lock if network enumeration is unavailable in a restricted sandbox.
        }
    }

    internal static bool AreEndpointsOverlapping(IPEndPoint left, IPEndPoint right)
    {
        if (left.Port != right.Port || left.Port == 0)
        {
            return false;
        }

        var leftAddr = left.Address.IsIPv4MappedToIPv6 ? left.Address.MapToIPv4() : left.Address;
        var rightAddr = right.Address.IsIPv4MappedToIPv6 ? right.Address.MapToIPv4() : right.Address;

        if (leftAddr.AddressFamily != rightAddr.AddressFamily) { return false; }
        return leftAddr.Equals(IPAddress.IPv6Any) || rightAddr.Equals(IPAddress.IPv6Any) ||
               leftAddr.Equals(IPAddress.Any) || rightAddr.Equals(IPAddress.Any) ||
               leftAddr.Equals(rightAddr);
    }

    private static List<string> ResolveCandidateUrls(IConfiguration configuration, string? primaryBindUrl)
    {
        var candidateUrls = new List<string>();
        var configuredServerUrls = configuration[WebHostDefaults.ServerUrlsKey];
        var preferHostingUrls = IsTruthySetting(configuration[WebHostDefaults.PreferHostingUrlsKey]);

        if (preferHostingUrls && !string.IsNullOrWhiteSpace(configuredServerUrls))
        {
            AddSplitUrls(candidateUrls, configuredServerUrls);
            return candidateUrls;
        }

        var endpointsSection = configuration.GetSection("Kestrel:Endpoints");
        foreach (var endpoint in endpointsSection.GetChildren())
        {
            AddSplitUrls(candidateUrls, endpoint["Url"]);
        }

        // Mirror ASP.NET Core host precedence: Kestrel:Endpoints applies when configured unless
        // preferHostingUrls=true; otherwise ASP.NET Core server URLs override Dashboard:BindUrl.
        if (candidateUrls.Count == 0)
        {
            var effectiveUrl = !string.IsNullOrWhiteSpace(configuredServerUrls)
                ? configuredServerUrls
                : primaryBindUrl;
            AddSplitUrls(candidateUrls, effectiveUrl);
        }

        return candidateUrls;
    }

    private static IReadOnlyList<IPEndPoint> ParseUrlEndpoints(string rawUrl)
    {
        var trimmed = rawUrl.Trim();
        if (trimmed.Length == 0)
        {
            return [];
        }

        var isWildcardStarOrPlus = trimmed.Contains("://*:", StringComparison.Ordinal) ||
                                   trimmed.Contains("://+:", StringComparison.Ordinal);

        // Normalize ASP.NET Core wildcard hosts (*, +) so Uri.TryCreate can parse the port.
        var normalized = trimmed
            .Replace("://*:", "://0.0.0.0:", StringComparison.Ordinal)
            .Replace("://+:", "://0.0.0.0:", StringComparison.Ordinal);

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) || uri.Port is < 0 or > 65535)
        {
            return [];
        }

        var port = uri.GetLeftPart(UriPartial.Authority).EndsWith(":0", StringComparison.Ordinal) ? 0 : uri.Port;
        if (isWildcardStarOrPlus)
        {
            return [new IPEndPoint(IPAddress.Any, port), new IPEndPoint(IPAddress.IPv6Any, port)];
        }

        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return [new IPEndPoint(IPAddress.Loopback, port), new IPEndPoint(IPAddress.IPv6Loopback, port)];
        }

        return IPAddress.TryParse(host, out var ip)
            ? [new IPEndPoint(ip, port)]
            : [new IPEndPoint(IPAddress.Any, port)];
    }

    private static bool IsTruthySetting(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "1", StringComparison.Ordinal);

    private static bool IsLockContention(IOException ex) =>
        OperatingSystem.IsWindows()
            ? (ex.HResult & 0xFFFF) is 32 or 33 // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION
            : (ex.HResult & 0xFFFF) != 28; // ENOSPC

    private static void AddSplitUrls(List<string> target, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { return; }
        target.AddRange(raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static p => !string.IsNullOrWhiteSpace(p)));
    }

    private static void ReleaseAll(List<FileStream> locks)
    {
        for (var i = locks.Count - 1; i >= 0; i--)
        {
            try { locks[i].Dispose(); } catch { /* Best-effort handle close on shutdown. */ }
        }

        locks.Clear();
    }
}
