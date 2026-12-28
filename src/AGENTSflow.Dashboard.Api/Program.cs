using System.Net;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.FlowDeck;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.Dashboard.Api.Services;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;

var builder = WebApplication.CreateBuilder(args);

// Bind documented AGENTSFLOW_DASHBOARD__* environment overrides (dashboard/DESIGN.md) and the deprecated
// MOBADEV_DASHBOARD__* names; AGENTSFLOW_* is added last so it wins over the legacy prefix. Command-line
// arguments are re-added afterwards to keep their highest precedence (AGENTSflow #69).
builder.Configuration.AddEnvironmentVariables(prefix: AgentsFlowEnvironment.LegacyVariablePrefix);
builder.Configuration.AddEnvironmentVariables(prefix: AgentsFlowEnvironment.VariablePrefix);
if (args.Length > 0)
{
    builder.Configuration.AddCommandLine(args);
}

var dashboardSection = builder.Configuration.GetSection(DashboardOptions.SectionName);
var allowLan = LanAccessPolicy.IsLanAllowed(builder.Configuration);
if (string.Equals(builder.Configuration["FORWARDEDHEADERS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase) ||
    string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        "ASPNETCORE_FORWARDEDHEADERS_ENABLED is prohibited because client classification must use the direct transport peer.");
}

builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
{
    forwarded.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.None;
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
});

if (!string.Equals(builder.Environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase))
{
    var startupExplicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(builder.Configuration);
    var startupOptions = (dashboardSection.Get<DashboardOptions>() ?? new DashboardOptions())
        .ResolveWithSwarmConfig(explicitOverrideKeys: startupExplicitKeys);
    var configuredServerUrls = builder.Configuration[WebHostDefaults.ServerUrlsKey];
    var candidateBindUrl = !string.IsNullOrWhiteSpace(configuredServerUrls)
        ? configuredServerUrls
        : startupOptions.BindUrl;
    var safeBindUrl = LanAccessPolicy.EnsureAllowedBindUrl(candidateBindUrl, allowLan);
    LanAccessPolicy.ValidateConfiguredKestrelEndpoints(builder.Configuration, allowLan);
    builder.WebHost.UseSockets(sockets =>
    {
        sockets.CreateBoundListenSocket = DashboardSingleInstanceGuard.CreateExclusiveBoundListenSocket;
    });
    builder.WebHost.ConfigureKestrel((context, kestrel) =>
    {
        kestrel.Configure(context.Configuration.GetSection("Kestrel"), reloadOnChange: false);
    });
    builder.WebHost.UseUrls(safeBindUrl);
}

builder.Services.AddSingleton(sp => LanAccessPolicy.FromConfiguration(sp.GetRequiredService<IConfiguration>()));

builder.Services.Configure<DashboardOptions>(dashboardSection);
builder.Services.Configure<DashboardOptions>(options =>
{
    var explicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(builder.Configuration);
    options.ApplySwarmConfigInPlace(explicitOverrideKeys: explicitKeys);
    var serverUrls = builder.Configuration[WebHostDefaults.ServerUrlsKey];
    if (!string.IsNullOrWhiteSpace(serverUrls))
    {
        options.BindUrl = serverUrls;
    }
});
builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddCors(cors =>
{
    cors.AddPolicy("LocalFrontendOnly", policy =>
    {
        policy
            .WithOrigins(
                "http://127.0.0.1:5173",
                "http://localhost:5173",
                "http://127.0.0.1:5179",
                "http://localhost:5179")
            .WithMethods(HttpMethods.Get)
            .AllowAnyHeader();
    });

    cors.AddPolicy("LocalSignalROnly", policy =>
    {
        policy
            .WithOrigins(
                "http://127.0.0.1:5173",
                "http://localhost:5173",
                "http://127.0.0.1:5179",
                "http://localhost:5179")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

builder.Services.AddSignalR().AddJsonProtocol(json =>
{
    json.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddSingleton<ICommandRunner, ProcessCommandRunner>();
builder.Services.AddSingleton<ClaudeMonitorProvider>();
builder.Services.AddSingleton<CodexMonitorProvider>();
builder.Services.AddSingleton<AntigravityMonitorProvider>();
builder.Services.AddSingleton<GovernanceProvider>();
builder.Services.AddSingleton<ConfigDocsProvider>();
builder.Services.AddSingleton<PipelineProvider>();
builder.Services.AddSingleton<WorktreeProvider>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IResolvedPathsProvider, CachedResolvedPathsProvider>();
builder.Services.AddSingleton<ISwarmBusReadModel, SqliteSwarmBusReadModel>();
builder.Services.AddSingleton<SwarmBusProvider>();
builder.Services.AddSingleton<MultiWorkspaceProvider>();
builder.Services.AddSingleton<ReviewFindingsProvider>();
builder.Services.AddSingleton<EvidenceProvider>();
builder.Services.AddSingleton<DashboardSnapshotService>();
builder.Services.AddFlowDeckServices();
builder.Services.AddSingleton<KanbanSyncEventTrigger>();
builder.Services.AddHostedService<SwarmLiveBroadcastService>();
builder.Services.Configure<RoutineSchedulerOptions>(builder.Configuration.GetSection(RoutineSchedulerOptions.SectionName));
builder.Services.AddHostedService<RoutineSchedulerHostedService>();

var app = builder.Build();

app.UseFlowDeckSecurityHeaders();

var lanPolicy = app.Services.GetRequiredService<LanAccessPolicy>();
var effectiveOptions = app.Services
    .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions>>()
    .CurrentValue;
LanAccessPolicy.EnsureAllowedBindUrl(effectiveOptions.BindUrl, lanPolicy.AllowLan);
var allowedLoopbackOrigins = FlowDeckSecurityHeaders.GetAllowedLoopbackOrigins(effectiveOptions, app.Environment);
const string ClientScopeItemKey = "AGENTSflow.ClientAddressScope";

var isTestServer = string.Equals(
    app.Services.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>()?.GetType().FullName,
    "Microsoft.AspNetCore.TestHost.TestServer",
    StringComparison.Ordinal);

app.Use(async (context, next) =>
{
    var remoteIp = context.Connection.RemoteIpAddress;
    if (remoteIp is null &&
        isTestServer &&
        context.Connection.LocalIpAddress is null &&
        context.Connection.RemotePort == 0)
    {
        remoteIp = IPAddress.Loopback;
    }

    var decision = lanPolicy.Evaluate(
        remoteIp,
        context.Request.Host,
        context.Request.Scheme,
        context.Request.Method,
        context.Request.Path,
        context.Request.Headers.Origin,
        context.Request.Headers[FlowDeckSecurityHeaders.SecFetchSiteHeaderName],
        allowedLoopbackOrigins,
        context.Request.Query.ContainsKey("id"));

    if (!decision.IsAllowed)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    context.Items[ClientScopeItemKey] = decision.ClientScope;
    await next();
});

app.UseCors("LocalFrontendOnly");

static ClientAddressScope GetClientScope(HttpContext httpContext) =>
    httpContext.Items.TryGetValue(ClientScopeItemKey, out var scopeObj) &&
    scopeObj is ClientAddressScope scope
        ? scope
        : ClientAddressScope.Denied;

static bool CanForceRefresh(HttpContext httpContext, bool? requestedRefresh) =>
    LanAccessPolicy.CanForceRefresh(GetClientScope(httpContext), requestedRefresh);
var resolvedPaths = app.Services.GetRequiredService<IResolvedPathsProvider>().GetResolvedPaths();
if (!string.IsNullOrWhiteSpace(resolvedPaths.StaticWebRootPath) &&
    Directory.Exists(resolvedPaths.StaticWebRootPath))
{
    var fileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(resolvedPaths.StaticWebRootPath);
    var contentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
    contentTypeProvider.Mappings[".webmanifest"] = "application/manifest+json";
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = fileProvider,
        ContentTypeProvider = contentTypeProvider
    });
}

var api = app.MapGroup("/api");

api.MapGet("/health/live", (
    Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions> opts,
    LanAccessPolicy policy,
    Microsoft.AspNetCore.Hosting.Server.IServer server) =>
{
    var addresses = server.Features
        .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?
        .Addresses?
        .ToArray() ?? [];
    return Results.Ok(new
    {
        status = "live",
        readOnly = true,
        bindAddress = opts.CurrentValue.BindUrl,
        allowLan = policy.AllowLan,
        listeningAddresses = addresses,
    });
});

api.MapGet("/health", async (DashboardSnapshotService service, CancellationToken ct) =>
    Results.Ok(await service.GetHealthAsync(ct)));

api.MapGet("/snapshot", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        var snapshot = await service.GetSnapshotAsync(CanForceRefresh(httpContext, refresh), workspace, ct);
        return Results.Ok(LanAccessPolicy.RedactSnapshotForScope(snapshot, GetClientScope(httpContext)));
    }
    catch (ArgumentException ex) when (ex.ParamName == nameof(workspace))
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (WorkspacePipelineContentionException ex)
    {
        response.Headers.RetryAfter = "1";
        return Results.Problem(
            title: "All Projects pipeline refresh superseded by concurrent refresh",
            detail: ex.Message,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

api.MapGet("/monitors", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, CancellationToken ct) =>
    Results.Ok(await service.GetMonitorsAsync(CanForceRefresh(httpContext, refresh), ct)));

api.MapGet("/governance", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, CancellationToken ct) =>
    Results.Ok(await service.GetGovernanceAsync(CanForceRefresh(httpContext, refresh), ct)));

api.MapGet("/governance/diff", async (
    DashboardSnapshotService service,
    string tool,
    string kind,
    string fileName,
    CancellationToken ct) =>
{
    try
    {
        var diff = await service.GetRuleDiffAsync(tool, kind, fileName, ct);
        return diff is null ? Results.NotFound() : Results.Ok(diff);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

api.MapGet("/docs", async (
    DashboardSnapshotService service,
    string scope,
    CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetConfigDocsCatalogAsync(scope, ct));
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

api.MapGet("/docs/content", async (
    DashboardSnapshotService service,
    string scope,
    string path,
    CancellationToken ct) =>
{
    try
    {
        var doc = await service.GetConfigDocContentAsync(scope, path, ct);
        return doc is null ? Results.NotFound() : Results.Ok(doc);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

api.MapGet("/pipeline", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetPipelineAsync(CanForceRefresh(httpContext, refresh), workspace, ct));
    }
    catch (ArgumentException ex) when (ex.ParamName == nameof(workspace))
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (WorkspacePipelineContentionException ex)
    {
        response.Headers.RetryAfter = "1";
        return Results.Problem(
            title: "All Projects pipeline refresh superseded by concurrent refresh",
            detail: ex.Message,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

api.MapGet("/hygiene", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetHygieneAsync(CanForceRefresh(httpContext, refresh), workspace, ct));
    }
    catch (ArgumentException ex) when (ex.ParamName == nameof(workspace))
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (WorkspacePipelineContentionException ex)
    {
        response.Headers.RetryAfter = "1";
        return Results.Problem(
            title: "All Projects pipeline refresh superseded by concurrent refresh",
            detail: ex.Message,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

api.MapGet("/review-findings", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetReviewFindingsAsync(CanForceRefresh(httpContext, refresh), workspace, ct));
    }
    catch (ArgumentException ex) when (ex.ParamName == nameof(workspace))
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    catch (WorkspacePipelineContentionException ex)
    {
        response.Headers.RetryAfter = "1";
        return Results.Problem(
            title: "All Projects pipeline refresh superseded by concurrent refresh",
            detail: ex.Message,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

api.MapGet("/bus", async (HttpContext httpContext, DashboardSnapshotService service, bool? refresh, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetSwarmBusAsync(CanForceRefresh(httpContext, refresh), ct));
    }
    catch (SwarmBusContentionException ex)
    {
        response.Headers.RetryAfter = "1";
        return Results.Problem(
            title: "Swarm bus refresh superseded by concurrent workspace change",
            detail: ex.Message,
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

api.MapGet("/evidence", async (EvidenceProvider provider, string? workspace, string? domain, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await provider.GetEvidenceAsync(workspace, domain, ct));
    }
    catch (ArgumentException ex) when (ex.ParamName == nameof(workspace))
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapFlowDeckEndpoints(effectiveOptions);

app.MapHub<SwarmDashboardHub>("/hubs/swarm").RequireCors("LocalSignalROnly");
app.MapHub<FlowDeckHub>("/hubs/flowdeck").RequireCors("LocalSignalROnly");

var startupWorkspaceIds = string.Join(
    ", ",
    app.Services.GetRequiredService<DashboardSnapshotService>().GetConfiguredWorkspaceIds());
var startupSummary =
    $"[AGENTSflow.Dashboard] Ready at {effectiveOptions.BindUrl} | SwarmBus DB: {resolvedPaths.SwarmBusDbPath} | Workspaces: {startupWorkspaceIds}";

if (!app.Environment.IsEnvironment("Testing") && !isTestServer)
{
    var singleInstanceEndpoints = DashboardSingleInstanceGuard.ResolveEndpoints(builder.Configuration, effectiveOptions.BindUrl);
    var singleInstanceProbeUris = DashboardSingleInstanceGuard.ResolveProbeUris(builder.Configuration, effectiveOptions.BindUrl);
    var singleInstancePortList = string.Join(", ", singleInstanceEndpoints.Select(static ep => ep.Port).Distinct().OrderBy(static p => p));
    if (!DashboardSingleInstanceGuard.TryAcquire(
            singleInstanceEndpoints,
            TimeSpan.FromSeconds(2),
            out var singleInstanceGuard,
            configuredProbeUris: singleInstanceProbeUris))
    {
        app.Logger.LogWarning(
            "Single-instance guard: another AGENTSflow.Dashboard.Api instance is already running for port(s) {Ports}; exiting.",
            singleInstancePortList);
        return;
    }

    using (singleInstanceGuard)
    {
        app.Logger.LogInformation("{StartupSummary}", startupSummary);
        try
        {
            app.Run();
        }
        catch (Exception ex) when (DashboardSingleInstanceGuard.IsPortBindingConflict(ex, singleInstanceEndpoints) &&
                                   DashboardSingleInstanceGuard.IsAgentsFlowDashboardRunning(ex, singleInstanceEndpoints, singleInstanceProbeUris))
        {
            app.Logger.LogWarning(
                "Single-instance guard: TCP port(s) {Ports} already bound by another AGENTSflow.Dashboard.Api instance; exiting.",
                singleInstancePortList);
        }
    }

    return;
}

app.Logger.LogInformation("{StartupSummary}", startupSummary);
app.Run();

public partial class Program;
