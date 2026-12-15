using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using ChatGptMcpGateway.Configuration;

namespace ChatGptMcpGateway.Mcp;

internal enum SessionValidationStatus
{
    Ready,
    NotFound,
    PendingInitialization,
}

internal sealed class McpTransportGuard
{
    private const int MaxTrackedSessions = 1024;
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _allowedOrigins;

    public McpTransportGuard(GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _allowedOrigins = new HashSet<string>(
            options.AllowedOrigins.Where(static o => !string.IsNullOrWhiteSpace(o)).Select(static o => o.Trim().TrimEnd('/')),
            StringComparer.OrdinalIgnoreCase);
    }

    public bool IsOriginAllowed(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var originValues = request.Headers.Origin;
        if (originValues.Count == 0)
        {
            return true;
        }

        if (originValues.Count > 1)
        {
            return false;
        }

        var rawOrigin = originValues[0];
        if (string.IsNullOrWhiteSpace(rawOrigin))
        {
            return false;
        }

        var normalized = rawOrigin.Trim().TrimEnd('/');
        if (_allowedOrigins.Contains(normalized))
        {
            return true;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip);
    }

    public string CreateSession(string actorId)
    {
        if (_sessions.Count >= MaxTrackedSessions)
        {
            var oldest = _sessions.OrderBy(static kvp => kvp.Value.CreatedAtUtc).FirstOrDefault().Key;
            if (!string.IsNullOrEmpty(oldest))
            {
                _sessions.TryRemove(oldest, out _);
            }
        }

        var sessionId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _sessions[sessionId] = new SessionEntry(actorId, DateTimeOffset.UtcNow, IsInitialized: false);
        return sessionId;
    }

    public SessionValidationStatus ValidateSession(string sessionId, string actorId)
    {
        if (!_sessions.TryGetValue(sessionId, out var entry) ||
            !string.Equals(entry.ActorId, actorId, StringComparison.Ordinal))
        {
            return SessionValidationStatus.NotFound;
        }

        return entry.IsInitialized
            ? SessionValidationStatus.Ready
            : SessionValidationStatus.PendingInitialization;
    }

    public bool MarkInitialized(string sessionId, string actorId)
    {
        while (_sessions.TryGetValue(sessionId, out var entry))
        {
            if (!string.Equals(entry.ActorId, actorId, StringComparison.Ordinal))
            {
                return false;
            }

            if (entry.IsInitialized)
            {
                return true;
            }

            if (_sessions.TryUpdate(sessionId, entry with { IsInitialized = true }, entry))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsProtocolVersionHeaderValid(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var values = request.Headers["MCP-Protocol-Version"];
        if (values.Count == 0)
        {
            return true;
        }

        if (values.Count > 1)
        {
            return false;
        }

        var version = values[0]?.Trim();
        return string.Equals(version, McpJsonRpcModels.ProtocolVersion, StringComparison.Ordinal);
    }

    public bool TerminateSession(string sessionId, string actorId)
    {
        if (!_sessions.TryGetValue(sessionId, out var entry) ||
            !string.Equals(entry.ActorId, actorId, StringComparison.Ordinal))
        {
            return false;
        }

        return _sessions.TryRemove(sessionId, out _);
    }

    private sealed record SessionEntry(string ActorId, DateTimeOffset CreatedAtUtc, bool IsInitialized);
}
