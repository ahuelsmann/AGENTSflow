using AGENTSflow.Dashboard.Api.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Fail-closed endpoint filter protecting <c>POST /api/flowdeck/commands/*</c> (<c>ADR-0004</c>).
/// Enforces IPv4 loopback <c>Host</c>, <c>POST</c> verb, <c>application/json</c> media type,
/// exact allowlisted loopback <c>Origin</c>, <c>Sec-Fetch-Site: same-origin</c>, and constant-time
/// <c>X-FlowDeck-Token</c> verification before any command payload is read.
/// </summary>
public sealed class FlowDeckMutationFilter(
    IOptionsMonitor<DashboardOptions> optionsMonitor,
    IHostEnvironment hostEnvironment,
    FlowDeckTokenService tokenService) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var options = optionsMonitor.CurrentValue;
        if (options.FlowDeck is not { EnableActions: true })
        {
            return Results.NotFound();
        }

        var request = context.HttpContext.Request;

        // 1. Reject IPv6 loopback (::1 / [::1]) and any host other than 127.0.0.1 or localhost.
        if (!FlowDeckSecurityHeaders.IsStrictIpv4LoopbackHost(request.Host))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        // 2. Method must be POST.
        if (!HttpMethods.IsPost(request.Method))
        {
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }

        // 3. Content-Type media type must be application/json.
        if (!IsApplicationJsonContentType(request.ContentType))
        {
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        // 4. Origin header must be present (single value) and match allowed loopback origins.
        if (!request.Headers.TryGetValue(HeaderNames.Origin, out var originValues) ||
            originValues.Count != 1)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var origin = originValues[0];
        var allowedOrigins = FlowDeckSecurityHeaders.GetAllowedLoopbackOrigins(options, hostEnvironment);
        if (string.IsNullOrWhiteSpace(origin) || !allowedOrigins.Contains(origin))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        // 5. If Sec-Fetch-Site header is present, it must equal "same-origin".
        if (request.Headers.TryGetValue(FlowDeckSecurityHeaders.SecFetchSiteHeaderName, out var secFetchValues) &&
            secFetchValues.Count > 0)
        {
            if (secFetchValues.Count != 1 ||
                !string.Equals(secFetchValues[0], "same-origin", StringComparison.OrdinalIgnoreCase))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
        }

        // 6. X-FlowDeck-Token header must be present and match the per-process CSPRNG token in constant time.
        if (!request.Headers.TryGetValue(FlowDeckSecurityHeaders.TokenHeaderName, out var tokenValues) ||
            tokenValues.Count != 1 ||
            !tokenService.IsValid(tokenValues[0]))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return await next(context);
    }

    private static bool IsApplicationJsonContentType(string? rawContentType)
    {
        if (string.IsNullOrWhiteSpace(rawContentType) ||
            !MediaTypeHeaderValue.TryParse(rawContentType, out var parsed))
        {
            return false;
        }

        return string.Equals(parsed.MediaType.Value, "application/json", StringComparison.OrdinalIgnoreCase);
    }
}
