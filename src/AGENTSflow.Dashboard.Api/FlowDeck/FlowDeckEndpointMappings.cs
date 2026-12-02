using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.SwarmBus.Core.ReadModel;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Endpoint mappings for read-only FlowDeck session capability bootstrap, overview &amp; thread events projections,
/// read-only log drill-down, and the conditionally mapped <c>ADR-0004</c> opt-in command surface (<c>/api/flowdeck/*</c>).
/// </summary>
public static partial class FlowDeckEndpointMappings
{
    private const int MaxCommandBodyBytes = 64 * 1024;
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
        flowDeck.MapGet("/overview", HandleOverviewAsync);
        flowDeck.MapGet("/threads/{threadId}/events", HandleThreadEventsAsync);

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
            MapOptInCommandEndpoints(flowDeck);
        }

        return app;
    }

    private static async Task<IResult> HandleOverviewAsync(
        ISwarmBusReadModel readModel,
        FlowDeckStoreAccessor storeAccessor,
        string? workspace,
        CancellationToken ct)
    {
        if (workspace is not null && workspace.Contains('\0', StringComparison.Ordinal))
        {
            return Results.BadRequest(new { error = "Invalid workspace scope." });
        }

        var normalizedWorkspace = string.Equals(workspace?.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            ? "*"
            : workspace;

        var dbPath = storeAccessor.GetActiveDatabasePath();
        var snapshot = await readModel.GetFlowDeckSnapshotAsync(
            dbPath,
            normalizedWorkspace,
            cancellationToken: ct);

        return Results.Ok(FlowDeckDtoMapper.MapOverview(snapshot));
    }

    private static async Task<IResult> HandleThreadEventsAsync(
        ISwarmBusReadModel readModel,
        FlowDeckStoreAccessor storeAccessor,
        string threadId,
        long? afterSeq,
        CancellationToken ct)
    {
        if (!FlowDeckHub.IsValidThreadId(threadId))
        {
            return Results.BadRequest(new { error = "Invalid threadId." });
        }

        if (afterSeq is < 0)
        {
            return Results.BadRequest(new { error = "afterSeq must be non-negative." });
        }

        var dbPath = storeAccessor.GetActiveDatabasePath();
        var snapshot = await readModel.GetFlowDeckThreadEventsAsync(
            dbPath,
            threadId.Trim(),
            afterSeq ?? 0,
            cancellationToken: ct);

        return Results.Ok(FlowDeckDtoMapper.MapThreadEvents(snapshot));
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
            return Results.Ok(new FlowDeckSessionResponse(
                ActionsEnabled: false,
                Token: null,
                CanResolveApprovals: false,
                CanDispatchTurns: false));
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

        return Results.Ok(new FlowDeckSessionResponse(
            ActionsEnabled: true,
            Token: tokenService.Token,
            CanResolveApprovals: true,
            CanDispatchTurns: true));
    }
}
