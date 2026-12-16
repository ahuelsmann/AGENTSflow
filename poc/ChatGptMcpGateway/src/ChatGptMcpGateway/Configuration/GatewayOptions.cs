using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace ChatGptMcpGateway.Configuration;

internal sealed class GatewayOptions
{
    public const string SectionName = "Gateway";
    public const string DefaultBindUrl = "http://127.0.0.1:5194";

    private static readonly JsonSerializerOptions TokenJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Configuration value bound from appsettings/env and validated as strict loopback URI.")]
    public string BindUrl { get; set; } = DefaultBindUrl;

    public bool AllowContainerBridgeBind { get; set; }

    public string StorageDirectory { get; set; } = Path.Combine(
        Path.GetTempPath(),
        "agentsflow-chatgpt-mcp-poc");

    public string? IdempotencyHmacKey { get; set; }

    public int MaxSubjectLength { get; set; } = 200;

    public int MaxBodyLength { get; set; } = 8192;

    public int MaxRecipientLength { get; set; } = 64;

    public int MaxIdempotencyKeyLength { get; set; } = 128;

    public int MaxRequestBodyBytes { get; set; } = 32768;

    public int RateLimitMaxSends { get; set; } = 30;

    public int RateLimitWindowSeconds { get; set; } = 60;

    public int MaxStoredMessages { get; set; } = 500;

    public int MaxStoredCommits { get; set; } = 500;

    public int MaxListLimit { get; set; } = 100;

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<string> AllowedOrigins { get; } = [];

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<TokenCredentialOptions> Tokens { get; } = [];

    public void ApplyEnvironmentOverrides(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var storageOverride = configuration["GATEWAY_STORAGE_DIR"];
        if (!string.IsNullOrWhiteSpace(storageOverride))
        {
            StorageDirectory = storageOverride.Trim();
        }

        var hmacKeyOverride = configuration["GATEWAY_IDEMPOTENCY_HMAC_KEY"];
        if (!string.IsNullOrWhiteSpace(hmacKeyOverride))
        {
            IdempotencyHmacKey = hmacKeyOverride.Trim();
        }

        var containerBridgeRaw = configuration["GATEWAY_CONTAINER_BRIDGE"];
        if (bool.TryParse(containerBridgeRaw, out var allowBridge))
        {
            AllowContainerBridgeBind = allowBridge;
        }

        var tokensJson = configuration["GATEWAY_TOKENS_JSON"];
        if (!string.IsNullOrWhiteSpace(tokensJson))
        {
            var parsed = JsonSerializer.Deserialize<List<TokenCredentialOptions>>(tokensJson, TokenJsonOptions);
            if (parsed is not null)
            {
                Tokens.Clear();
                Tokens.AddRange(parsed);
            }
        }
    }

    public static Uri ValidateLoopbackBindUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            throw new InvalidOperationException("Gateway:BindUrl must not be empty.");
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"Gateway:BindUrl '{rawUrl}' is not a valid absolute URI.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Gateway:BindUrl '{rawUrl}' must use http (TLS is not configured on the local PoC listener).");
        }

        if (!IPAddress.TryParse(uri.Host, out var ip) || !IPAddress.IsLoopback(ip))
        {
            throw new InvalidOperationException(
                $"Gateway:BindUrl '{rawUrl}' must bind strictly to a loopback IP address (default 127.0.0.1).");
        }

        return uri;
    }

    public static void ValidateNoNonLoopbackListenerOverrides(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var aspnetUrls = configuration["ASPNETCORE_URLS"];
        if (!string.IsNullOrWhiteSpace(aspnetUrls))
        {
            foreach (var raw in aspnetUrls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                ValidateLoopbackBindUrl(raw);
            }
        }

        if (!string.IsNullOrWhiteSpace(configuration["ASPNETCORE_HTTP_PORTS"]) ||
            !string.IsNullOrWhiteSpace(configuration["ASPNETCORE_HTTPS_PORTS"]))
        {
            throw new InvalidOperationException(
                "ASPNETCORE_HTTP_PORTS/ASPNETCORE_HTTPS_PORTS cannot be used without Gateway:AllowContainerBridgeBind=true because they bind non-loopback interfaces.");
        }

        var kestrelSection = configuration.GetSection("Kestrel:Endpoints");
        foreach (var endpoint in kestrelSection.GetChildren())
        {
            var endpointUrl = endpoint["Url"];
            if (!string.IsNullOrWhiteSpace(endpointUrl))
            {
                ValidateLoopbackBindUrl(endpointUrl);
            }
        }
    }
}

internal sealed class TokenCredentialOptions
{
    public string Token { get; set; } = string.Empty;

    public string ActorId { get; set; } = string.Empty;

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public List<string> Scopes { get; } = [];
}
