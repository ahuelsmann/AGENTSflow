using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Endpoint mappings for read-only FlowDeck session capability bootstrap, read-only log drill-down,
/// and the conditionally mapped <c>ADR-0004</c> opt-in command surface (<c>/api/flowdeck/*</c>).
/// </summary>
public static class FlowDeckEndpointMappings
{
    private const int MaxCommandBodyBytes = 16 * 1024;
    private const int MaxClientCommandIdLength = 256;

    private static readonly JsonSerializerOptions CommandJsonOptions = new(JsonSerializerDefaults.Web);

    public static WebApplication MapFlowDeckEndpoints(
        this WebApplication app,
        DashboardOptions effectiveOptions)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(effectiveOptions);

        var flowDeck = app.MapGroup("/api/flowdeck");

        flowDeck.MapGet("/session", HandleSessionBootstrap);

        flowDeck.MapGet("/logs", static async (
            FlowDeckLogProvider logProvider,
            IResolvedPathsProvider pathsProvider,
            CancellationToken ct) =>
        {
            var paths = pathsProvider.GetResolvedPaths();
            return Results.Ok(await logProvider.GetLogsAsync(paths, ct));
        });

        flowDeck.MapGet("/logs/tail", static async (
            FlowDeckLogProvider logProvider,
            IResolvedPathsProvider pathsProvider,
            string? sourceId,
            int? maxLines,
            CancellationToken ct) =>
        {
            try
            {
                var paths = pathsProvider.GetResolvedPaths();
                var tail = await logProvider.GetLogTailAsync(paths, sourceId, maxLines, ct);
                return tail is null ? Results.NotFound() : Results.Ok(tail);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        if (effectiveOptions.FlowDeck is { EnableActions: true })
        {
            var commands = flowDeck.MapGroup("/commands")
                .RequireCors(FlowDeckSecurityHeaders.CommandsCorsPolicyName)
                .AddEndpointFilter<FlowDeckMutationFilter>();

            commands.MapPost("/ping", HandlePingCommandAsync);
        }

        return app;
    }

    private static IResult HandleSessionBootstrap(
        HttpContext httpContext,
        IOptionsMonitor<DashboardOptions> optionsMonitor,
        IHostEnvironment hostEnvironment,
        FlowDeckTokenService tokenService)
    {
        httpContext.Response.Headers.CacheControl = "no-store";

        var options = optionsMonitor.CurrentValue;
        if (options.FlowDeck is not { EnableActions: true })
        {
            return Results.Ok(new FlowDeckSessionResponse(ActionsEnabled: false, Token: null));
        }

        var request = httpContext.Request;
        if (!FlowDeckSecurityHeaders.IsStrictIpv4LoopbackHost(request.Host))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!request.Headers.TryGetValue(FlowDeckSecurityHeaders.RequestedWithHeaderName, out var requestedWith) ||
            requestedWith.Count != 1 ||
            !string.Equals(requestedWith[0], FlowDeckSecurityHeaders.RequestedWithExpectedValue, StringComparison.Ordinal))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request.Headers.TryGetValue(FlowDeckSecurityHeaders.SecFetchSiteHeaderName, out var secFetchValues) &&
            secFetchValues.Count > 0)
        {
            if (secFetchValues.Count != 1 ||
                !string.Equals(secFetchValues[0], "same-origin", StringComparison.OrdinalIgnoreCase))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
        }

        if (request.Headers.TryGetValue(HeaderNames.Origin, out var originValues) &&
            originValues.Count > 0)
        {
            var allowedOrigins = FlowDeckSecurityHeaders.GetAllowedLoopbackOrigins(options, hostEnvironment);
            if (originValues.Count != 1 ||
                string.IsNullOrWhiteSpace(originValues[0]) ||
                !allowedOrigins.Contains(originValues[0]!))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
        }

        return Results.Ok(new FlowDeckSessionResponse(ActionsEnabled: true, Token: tokenService.Token));
    }

    private static async Task<IResult> HandlePingCommandAsync(
        HttpContext httpContext,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var payload = await TryReadJsonObjectAsync<PingCommandRequest>(httpContext.Request.Body, ct);
        if (payload is null)
        {
            return Results.BadRequest(new { error = "Request body must be a valid non-null JSON object." });
        }

        if (payload.ClientCommandId is { } id &&
            (id.Length > MaxClientCommandIdLength || id.Contains('\0', StringComparison.Ordinal)))
        {
            return Results.BadRequest(new { error = "Invalid clientCommandId." });
        }

        return Results.Ok(new PingCommandResponse(
            Ok: true,
            EchoedCommandId: payload.ClientCommandId,
            ServerTimeUtc: timeProvider.GetUtcNow()));
    }

    private static async Task<T?> TryReadJsonObjectAsync<T>(Stream body, CancellationToken ct)
        where T : class
    {
        var buffer = new byte[MaxCommandBodyBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await body.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total == 0 || total > MaxCommandBodyBytes)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return doc.RootElement.Deserialize<T>(CommandJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
