using System.Globalization;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.FlowDeck;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Emits strict browser defense-in-depth headers (CSP, <c>nosniff</c>, <c>DENY</c>, <c>no-referrer</c>)
/// and centralizes loopback origin/host rules for FlowDeck (<c>ADR-0004</c>).
/// </summary>
public static class FlowDeckSecurityHeaders
{
    public const string CommandsCorsPolicyName = "FlowDeckCommands";
    public const string RequestedWithHeaderName = "X-Requested-With";
    public const string RequestedWithExpectedValue = "FlowDeck";
    public const string TokenHeaderName = "X-FlowDeck-Token";
    public const string SecFetchSiteHeaderName = "Sec-Fetch-Site";

    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self' data:; " +
        "connect-src 'self' ws://127.0.0.1:* ws://localhost:* http://127.0.0.1:* http://localhost:*; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "frame-ancestors 'none'";

    public static IServiceCollection AddFlowDeckServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<FlowDeckTokenService>();
        services.AddSingleton<FlowDeckLogProvider>();
        services.TryAddSingleton<IFlowDeckLiveNotifier, SignalRFlowDeckLiveNotifier>();
        services.TryAddSingleton<FlowDeckStoreAccessor>();
        services.TryAddSingleton<ClaudeStreamJsonTurnAdapterOptions>();
        services.TryAddSingleton<CodexExecTurnAdapterOptions>();
        services.AddSingleton<IAgentTurnAdapter>(sp =>
            new ClaudeStreamJsonTurnAdapter(sp.GetRequiredService<ClaudeStreamJsonTurnAdapterOptions>()));
        services.AddSingleton<IAgentTurnAdapter>(sp =>
            new CodexExecTurnAdapter(sp.GetRequiredService<CodexExecTurnAdapterOptions>()));
        services.AddSingleton<IAgentTurnAdapter>(sp =>
            new AntigravityStatusTurnAdapter(sp.GetRequiredService<FlowDeckStoreAccessor>().GetActiveStore));
        services.TryAddSingleton(sp =>
        {
            var storeAccessor = sp.GetRequiredService<FlowDeckStoreAccessor>();
            var notifier = sp.GetRequiredService<IFlowDeckLiveNotifier>();
            var adapters = sp.GetServices<IAgentTurnAdapter>().ToList();
            return new FlowDeckTurnCoordinator(
                storeAccessor.GetActiveStore,
                targetAgentId => FlowDeckStoreAccessor.ResolveAdapterForAgent(targetAgentId, adapters),
                new FlowDeckTurnCoordinatorOptions
                {
                    OnTurnNotificationAsync = (reason, workspaceId, threadId, turnId, ct) =>
                        notifier.NotifyAsync(reason, workspaceId, threadId, turnId, ct),
                });
        });

        services.AddOptions<CorsOptions>()
            .Configure<IOptionsMonitor<DashboardOptions>, IHostEnvironment>((cors, dashboardOptions, environment) =>
            {
                var allowedOrigins = GetAllowedLoopbackOrigins(dashboardOptions.CurrentValue, environment);
                cors.AddPolicy(CommandsCorsPolicyName, policy =>
                {
                    policy
                        .WithOrigins([.. allowedOrigins])
                        .WithMethods(HttpMethods.Post)
                        .WithHeaders("Content-Type", TokenHeaderName, RequestedWithHeaderName);
                });
            });

        return services;
    }

    public static IApplicationBuilder UseFlowDeckSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(static async (context, next) =>
        {
            var lanPolicy = context.RequestServices.GetService<LanAccessPolicy>();
            var csp = BuildContentSecurityPolicy(context.Request.Host, lanPolicy?.AllowLan ?? false);
            ApplySecurityHeaders(context.Response.Headers, csp);
            context.Response.OnStarting(static state =>
            {
                var (httpContext, headerCsp) = ((HttpContext, string))state;
                ApplySecurityHeaders(httpContext.Response.Headers, headerCsp);
                return Task.CompletedTask;
            }, (context, csp));

            await next();
        });
    }

    public static string BuildContentSecurityPolicy(HostString host, bool allowLan)
    {
        if (!allowLan || !LanAccessPolicy.TryGetPrivateLanHost(host, out var lanIp))
        {
            return ContentSecurityPolicy;
        }

        var portSuffix = host.Port is > 0
            ? $":{host.Port.Value.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;
        return "default-src 'self'; " +
               "script-src 'self'; " +
               "style-src 'self' 'unsafe-inline'; " +
               "img-src 'self' data:; " +
               "font-src 'self' data:; " +
               $"connect-src 'self' ws://{lanIp}{portSuffix} http://{lanIp}{portSuffix} ws://127.0.0.1:* ws://localhost:* http://127.0.0.1:* http://localhost:*; " +
               "object-src 'none'; " +
               "base-uri 'self'; " +
               "frame-ancestors 'none'";
    }

    public static bool IsStrictIpv4LoopbackHost(HostString hostString)
    {
        if (!hostString.HasValue)
        {
            return false;
        }

        var host = hostString.Host;
        return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlySet<string> GetAllowedLoopbackOrigins(
        DashboardOptions options,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(options.BindUrl))
        {
            foreach (var rawEntry in options.BindUrl.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Uri.TryCreate(rawEntry, UriKind.Absolute, out var bindUri) &&
                    (string.Equals(bindUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(bindUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
                {
                    var scheme = bindUri.Scheme.ToLowerInvariant();
                    var portText = bindUri.Port.ToString(CultureInfo.InvariantCulture);
                    origins.Add($"{scheme}://127.0.0.1:{portText}");
                    origins.Add($"{scheme}://localhost:{portText}");
                    if (bindUri.IsDefaultPort)
                    {
                        origins.Add($"{scheme}://127.0.0.1");
                        origins.Add($"{scheme}://localhost");
                    }
                }
            }
        }

        if (origins.Count == 0)
        {
            origins.Add("http://127.0.0.1:5179");
            origins.Add("http://localhost:5179");
        }

        if (environment.IsDevelopment())
        {
            origins.Add("http://127.0.0.1:5173");
            origins.Add("http://localhost:5173");
        }

        return origins;
    }

    private static void ApplySecurityHeaders(IHeaderDictionary headers, string contentSecurityPolicy)
    {
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("X-Frame-Options", "DENY");
        headers.TryAdd("Referrer-Policy", "no-referrer");
        headers.TryAdd("Content-Security-Policy", contentSecurityPolicy);
    }
}
