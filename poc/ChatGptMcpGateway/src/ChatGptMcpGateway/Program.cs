using System.Diagnostics.CodeAnalysis;
using System.Net;
using ChatGptMcpGateway.Auth;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using ChatGptMcpGateway.Infrastructure;
using ChatGptMcpGateway.Mcp;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

if (args.Contains("--healthcheck", StringComparer.Ordinal))
{
    var port = int.TryParse(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"), out var envPort)
        ? envPort
        : 5194;
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    using var response = await http.GetAsync(new Uri($"http://127.0.0.1:{port}/healthz")).ConfigureAwait(false);
    return response.IsSuccessStatusCode ? 0 : 1;
}

var builder = WebApplication.CreateBuilder(args);

var gatewayOptions = new GatewayOptions();
builder.Configuration.GetSection(GatewayOptions.SectionName).Bind(gatewayOptions);
gatewayOptions.ApplyEnvironmentOverrides(builder.Configuration);

var runningInContainer = string.Equals(
    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
    "true",
    StringComparison.OrdinalIgnoreCase);

if (gatewayOptions.AllowContainerBridgeBind && !runningInContainer)
{
    throw new InvalidOperationException(
        "Gateway:AllowContainerBridgeBind=true is only permitted inside a container runtime (DOTNET_RUNNING_IN_CONTAINER=true).");
}

if (!gatewayOptions.AllowContainerBridgeBind)
{
    var loopbackUri = GatewayOptions.ValidateLoopbackBindUrl(gatewayOptions.BindUrl);
    GatewayOptions.ValidateNoNonLoopbackListenerOverrides(builder.Configuration);

    var loopbackUrl = loopbackUri.ToString().TrimEnd('/');
    var loopbackIp = IPAddress.Parse(loopbackUri.Host);
    builder.WebHost.UseUrls(loopbackUrl);
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        // Disable Kestrel:Endpoints config/reload so runtime config changes cannot escape loopback.
        kestrel.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
        kestrel.Listen(loopbackIp, loopbackUri.Port);
    });
}
else
{
    var bridgePort = int.TryParse(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS"), out var parsedPort)
        ? parsedPort
        : 5194;
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
        kestrel.ListenAnyIP(bridgePort);
    });
}

builder.Services.AddOptions<GatewayOptions>()
    .Configure<IConfiguration>((opts, config) =>
    {
        config.GetSection(GatewayOptions.SectionName).Bind(opts);
        opts.ApplyEnvironmentOverrides(config);
    });

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISimulatedSwarmBus, FileSimulatedSwarmBus>();
builder.Services.AddSingleton<IAgentNexusMailboxPort, JsonMailboxStore>();
builder.Services.AddSingleton<McpEndpointHandler>();

var app = builder.Build();
var listenerFailure = false;

if (!gatewayOptions.AllowContainerBridgeBind)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        foreach (var address in addresses)
        {
            try
            {
                GatewayOptions.ValidateLoopbackBindUrl(address);
            }
            catch (InvalidOperationException)
            {
                listenerFailure = true;
                app.Lifetime.StopApplication();
                throw;
            }
        }
    });
}

app.UseMiddleware<BearerAuthMiddleware>();

app.MapGet("/healthz", () => Results.Json(new
{
    status = "ok",
    mode = "local-synthetic-poc",
    advisoryOnly = true,
    triggersAction = false,
    triggersWake = false,
}));

app.MapPost("/mcp", (HttpContext context, McpEndpointHandler handler) =>
    handler.HandlePostAsync(context));

app.MapDelete("/mcp", (HttpContext context, McpEndpointHandler handler) =>
    handler.HandleDelete(context));

app.MapGet("/mcp", (HttpContext context, McpEndpointHandler handler) =>
    handler.HandleGet(context));

await app.RunAsync().ConfigureAwait(false);
return listenerFailure ? 1 : 0;

[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "Required public entry point for WebApplicationFactory<Program> in integration tests.")]
public partial class Program;
