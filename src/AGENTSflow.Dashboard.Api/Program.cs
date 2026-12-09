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
if (!string.Equals(builder.Environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase))
{
    var startupExplicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(builder.Configuration);
    var startupOptions = (dashboardSection.Get<DashboardOptions>() ?? new DashboardOptions())
        .ResolveWithSwarmConfig(explicitOverrideKeys: startupExplicitKeys);
    var safeBindUrl = LoopbackBindingGuard.EnsureLoopbackUrl(startupOptions.BindUrl);
    builder.WebHost.UseUrls(safeBindUrl);
}

builder.Services.Configure<DashboardOptions>(dashboardSection);
builder.Services.Configure<DashboardOptions>(options =>
{
    var explicitKeys = DashboardOptions.CaptureExplicitOverrideKeys(builder.Configuration);
    options.ApplySwarmConfigInPlace(explicitOverrideKeys: explicitKeys);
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
builder.Services.AddSingleton<DashboardSnapshotService>();
builder.Services.AddFlowDeckServices();
builder.Services.AddHostedService<SwarmLiveBroadcastService>();
builder.Services.Configure<RoutineSchedulerOptions>(builder.Configuration.GetSection(RoutineSchedulerOptions.SectionName));
builder.Services.AddHostedService<RoutineSchedulerHostedService>();

var app = builder.Build();

app.UseFlowDeckSecurityHeaders();

var allowedLoopbackOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "http://127.0.0.1:5173",
    "http://localhost:5173",
    "http://127.0.0.1:5179",
    "http://localhost:5179"
};

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        var host = context.Request.Host.Host;
        var isLoopbackHost = string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
        if (!isLoopbackHost)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (context.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase) &&
            context.Request.Headers.TryGetValue("Origin", out var originValues))
        {
            var origin = originValues.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(origin) && !allowedLoopbackOrigins.Contains(origin))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }
    }

    await next();
});

app.UseCors("LocalFrontendOnly");

var effectiveOptions = app.Services
    .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions>>()
    .CurrentValue;
LoopbackBindingGuard.EnsureLoopbackUrl(effectiveOptions.BindUrl);
var resolvedPaths = app.Services.GetRequiredService<IResolvedPathsProvider>().GetResolvedPaths();
if (!string.IsNullOrWhiteSpace(resolvedPaths.StaticWebRootPath) &&
    Directory.Exists(resolvedPaths.StaticWebRootPath))
{
    var fileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(resolvedPaths.StaticWebRootPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
}

var api = app.MapGroup("/api");

api.MapGet("/health/live", (Microsoft.Extensions.Options.IOptionsMonitor<DashboardOptions> opts) =>
    Results.Ok(new { status = "live", readOnly = true, bindAddress = opts.CurrentValue.BindUrl }));

api.MapGet("/health", async (DashboardSnapshotService service, CancellationToken ct) =>
    Results.Ok(await service.GetHealthAsync(ct)));

api.MapGet("/snapshot", async (DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetSnapshotAsync(refresh ?? false, workspace, ct));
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

api.MapGet("/monitors", async (DashboardSnapshotService service, bool? refresh, CancellationToken ct) =>
    Results.Ok(await service.GetMonitorsAsync(refresh ?? false, ct)));

api.MapGet("/governance", async (DashboardSnapshotService service, bool? refresh, CancellationToken ct) =>
    Results.Ok(await service.GetGovernanceAsync(refresh ?? false, ct)));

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

api.MapGet("/pipeline", async (DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetPipelineAsync(refresh ?? false, workspace, ct));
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

api.MapGet("/hygiene", async (DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetHygieneAsync(refresh ?? false, workspace, ct));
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

api.MapGet("/review-findings", async (DashboardSnapshotService service, bool? refresh, string? workspace, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetReviewFindingsAsync(refresh ?? false, workspace, ct));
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

api.MapGet("/bus", async (DashboardSnapshotService service, bool? refresh, HttpResponse response, CancellationToken ct) =>
{
    try
    {
        return Results.Ok(await service.GetSwarmBusAsync(refresh ?? false, ct));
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

app.MapFlowDeckEndpoints(effectiveOptions);

app.MapHub<SwarmDashboardHub>("/hubs/swarm").RequireCors("LocalSignalROnly");
app.MapHub<FlowDeckHub>("/hubs/flowdeck").RequireCors("LocalSignalROnly");

var startupWorkspaceIds = string.Join(
    ", ",
    app.Services.GetRequiredService<DashboardSnapshotService>().GetConfiguredWorkspaceIds());
var startupSummary =
    $"[AGENTSflow.Dashboard] Ready at {effectiveOptions.BindUrl} | SwarmBus DB: {resolvedPaths.SwarmBusDbPath} | Workspaces: {startupWorkspaceIds}";
app.Logger.LogInformation("{StartupSummary}", startupSummary);

app.Run();

public partial class Program;
