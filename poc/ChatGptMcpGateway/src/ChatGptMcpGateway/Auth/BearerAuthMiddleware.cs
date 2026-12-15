using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGptMcpGateway.Configuration;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Auth;

internal sealed class BearerAuthMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RequestDelegate _next;
    private readonly IReadOnlyList<HashedCredential> _credentials;

    public BearerAuthMiddleware(RequestDelegate next, IOptions<GatewayOptions> options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(options);

        _next = next;
        _credentials = BuildCredentials(options.Value.Tokens);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (!TryExtractBearerToken(context.Request.Headers.Authorization, out var presentedToken))
        {
            await WriteAuthErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "unauthorized",
                "Missing or malformed Bearer token.",
                includeAuthenticateHeader: true).ConfigureAwait(false);
            return;
        }

        var caller = AuthenticateConstantTime(presentedToken);
        if (caller is null)
        {
            await WriteAuthErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "unauthorized",
                "Invalid bearer token.",
                includeAuthenticateHeader: true).ConfigureAwait(false);
            return;
        }

        if (!caller.HasAnyAdvisoryScope())
        {
            await WriteAuthErrorAsync(
                context,
                StatusCodes.Status403Forbidden,
                "insufficient_scope",
                "Token lacks required advisory MCP scope.",
                includeAuthenticateHeader: false).ConfigureAwait(false);
            return;
        }

        context.Items[CallerContext.HttpContextItemKey] = caller;
        await _next(context).ConfigureAwait(false);
    }

    private CallerContext? AuthenticateConstantTime(string presentedToken)
    {
        var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(presentedToken));
        CallerContext? matched = null;

        // Iterate every credential without early return to avoid timing leakage across entries.
        foreach (var credential in _credentials)
        {
            if (CryptographicOperations.FixedTimeEquals(presentedHash, credential.TokenSha256))
            {
                matched = credential.Caller;
            }
        }

        return matched;
    }

    private static List<HashedCredential> BuildCredentials(IEnumerable<TokenCredentialOptions> tokens)
    {
        var list = new List<HashedCredential>();
        foreach (var entry in tokens)
        {
            if (string.IsNullOrWhiteSpace(entry.Token) || string.IsNullOrWhiteSpace(entry.ActorId))
            {
                continue;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(entry.Token));
            var scopeSet = new HashSet<string>(
                entry.Scopes.Where(static s => !string.IsNullOrWhiteSpace(s)).Select(static s => s.Trim()),
                StringComparer.Ordinal);
            list.Add(new HashedCredential(hash, new CallerContext(entry.ActorId.Trim(), scopeSet)));
        }

        return list;
    }

    private static bool TryExtractBearerToken(string? authorizationHeader, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(authorizationHeader))
        {
            return false;
        }

        const string prefix = "Bearer ";
        if (!authorizationHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = authorizationHeader[prefix.Length..].Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    private static async Task WriteAuthErrorAsync(
        HttpContext context,
        int statusCode,
        string errorCode,
        string message,
        bool includeAuthenticateHeader)
    {
        context.Response.StatusCode = statusCode;
        if (includeAuthenticateHeader)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer realm=\"ChatGptMcpGateway\"";
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = JsonSerializer.Serialize(new { error = errorCode, message }, JsonOptions);
        await context.Response.WriteAsync(payload, context.RequestAborted).ConfigureAwait(false);
    }

    private sealed record HashedCredential(byte[] TokenSha256, CallerContext Caller);
}
