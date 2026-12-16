using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using ChatGptMcpGateway.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Tests;

internal sealed class GatewayWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string MikoToken = "test-miko-synthetic-token";
    public const string NovaToken = "test-nova-synthetic-token";
    public const string AtlasToken = "test-atlas-synthetic-token";
    public const string ReadOnlyAtlasToken = "test-atlas-readonly-token";
    public const string NoScopeToken = "test-noscope-synthetic-token";

    private readonly string _storageDirectory;
    private readonly bool _ownsStorageDirectory;
    private readonly Dictionary<string, string?> _extraConfig;
    private readonly Func<IOptions<GatewayOptions>, ISimulatedSwarmBus>? _busFactory;

    public GatewayWebApplicationFactory(
        string? storageDirectory = null,
        Dictionary<string, string?>? extraConfig = null,
        Func<IOptions<GatewayOptions>, ISimulatedSwarmBus>? busFactory = null)
    {
        _ownsStorageDirectory = string.IsNullOrWhiteSpace(storageDirectory);
        _storageDirectory = string.IsNullOrWhiteSpace(storageDirectory)
            ? Path.Combine(Path.GetTempPath(), "chatgpt-mcp-poc-tests", Guid.NewGuid().ToString("N"))
            : storageDirectory;
        _extraConfig = extraConfig ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        _busFactory = busFactory;
    }

    public string StorageDirectory => _storageDirectory;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Gateway:BindUrl"] = GatewayOptions.DefaultBindUrl,
                ["Gateway:StorageDirectory"] = _storageDirectory,
                ["Gateway:Tokens:0:Token"] = MikoToken,
                ["Gateway:Tokens:0:ActorId"] = "miko",
                ["Gateway:Tokens:0:Scopes:0"] = "mcp:advisory",
                ["Gateway:Tokens:1:Token"] = AtlasToken,
                ["Gateway:Tokens:1:ActorId"] = "atlas",
                ["Gateway:Tokens:1:Scopes:0"] = "mcp:advisory",
                ["Gateway:Tokens:2:Token"] = ReadOnlyAtlasToken,
                ["Gateway:Tokens:2:ActorId"] = "atlas",
                ["Gateway:Tokens:2:Scopes:0"] = "nexus:advisory:list",
                ["Gateway:Tokens:3:Token"] = NoScopeToken,
                ["Gateway:Tokens:3:ActorId"] = "guest",
                ["Gateway:Tokens:3:Scopes:0"] = "unrelated:scope",
                ["Gateway:Tokens:4:Token"] = NovaToken,
                ["Gateway:Tokens:4:ActorId"] = "nova",
                ["Gateway:Tokens:4:Scopes:0"] = "mcp:advisory",
            };

            foreach (var kvp in _extraConfig)
            {
                values[kvp.Key] = kvp.Value;
            }

            config.AddInMemoryCollection(values);
        });

        if (_busFactory is not null)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISimulatedSwarmBus>();
                services.AddSingleton(sp => _busFactory(sp.GetRequiredService<IOptions<GatewayOptions>>()));
            });
        }
    }

    public HttpClient CreateAuthenticatedClient(string? bearerToken)
    {
        var client = CreateClient();
        if (!string.IsNullOrEmpty(bearerToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return client;
    }

    public async Task<HttpClient> CreateInitializedClientAsync(string bearerToken, CancellationToken cancellationToken = default)
    {
        var client = CreateAuthenticatedClient(bearerToken);
        await InitializeSessionAsync(client, cancellationToken).ConfigureAwait(false);
        return client;
    }

    public static async Task<string> InitializeSessionAsync(HttpClient client, CancellationToken cancellationToken = default)
    {
        client.DefaultRequestHeaders.Remove("Mcp-Session-Id");
        using var initResp = await PostMcpAsync(
            client,
            new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { },
                    clientInfo = new { name = "test", version = "1.0" },
                },
            },
            cancellationToken).ConfigureAwait(false);
        initResp.EnsureSuccessStatusCode();
        var sessionId = initResp.Headers.GetValues("Mcp-Session-Id").Single();
        client.DefaultRequestHeaders.Remove("Mcp-Session-Id");
        client.DefaultRequestHeaders.Add("Mcp-Session-Id", sessionId);

        using var notifyResp = await PostMcpAsync(
            client,
            new { jsonrpc = "2.0", method = "notifications/initialized" },
            cancellationToken).ConfigureAwait(false);
        notifyResp.EnsureSuccessStatusCode();
        return sessionId;
    }

    public static async Task<HttpResponseMessage> PostMcpAsync(
        HttpClient client,
        object payload,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync("/mcp", content, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<JsonNode> CallToolAsync(
        HttpClient client,
        int id,
        string toolName,
        object arguments,
        CancellationToken cancellationToken = default)
    {
        using var response = await PostMcpAsync(
            client,
            new
            {
                jsonrpc = "2.0",
                id,
                method = "tools/call",
                @params = new
                {
                    name = toolName,
                    arguments,
                },
            },
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonNode.Parse(body) ?? throw new InvalidOperationException("Null JSON response.");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _ownsStorageDirectory && Directory.Exists(_storageDirectory))
        {
            try
            {
                Directory.Delete(_storageDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup of temporary test directory.
            }
        }
    }
}

internal sealed class FaultInjectableSimulatedSwarmBus : ISimulatedSwarmBus, IDisposable
{
    private readonly FileSimulatedSwarmBus _inner;

    public FaultInjectableSimulatedSwarmBus(IOptions<GatewayOptions> options)
    {
        _inner = new FileSimulatedSwarmBus(options);
    }

    public bool FailNextCommitWithResult { get; set; }

    public bool ThrowOnNextCommit { get; set; }

    public Task<SimulatedBusDeliveryResult> RecordAdvisoryAcceptedAsync(
        SimulatedBusSendRequest request,
        CancellationToken cancellationToken) =>
        _inner.RecordAdvisoryAcceptedAsync(request, cancellationToken);

    public Task<SimulatedBusCommitResult> CommitAckAsync(
        SimulatedBusAckRequest request,
        CancellationToken cancellationToken)
    {
        if (ThrowOnNextCommit)
        {
            ThrowOnNextCommit = false;
            throw new InvalidOperationException("Simulated SwarmBus transport outage.");
        }

        if (FailNextCommitWithResult)
        {
            FailNextCommitWithResult = false;
            return Task.FromResult(new SimulatedBusCommitResult(
                Committed: false,
                CommitId: null,
                CommittedAtUtc: null,
                FailureReason: "Simulated SwarmBus rejected commit."));
        }

        return _inner.CommitAckAsync(request, cancellationToken);
    }

    public Task<IReadOnlyList<SimulatedBusCommitRecord>> GetCommittedAcksAsync(
        CancellationToken cancellationToken) =>
        _inner.GetCommittedAcksAsync(cancellationToken);

    public void Dispose() => _inner.Dispose();
}
