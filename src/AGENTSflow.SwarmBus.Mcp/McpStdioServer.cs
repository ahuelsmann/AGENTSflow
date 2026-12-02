using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

/// <summary>
/// Line-delimited stdio JSON-RPC 2.0 MCP server.
/// Strictly reserves <c>stdout</c> for single-line JSON-RPC 2.0 responses; diagnostics go to <c>stderr</c>.
/// </summary>
internal static partial class McpStdioServer
{
    public const string ServerName = "agentsflow-swarm-bus-mcp";
    public const string ServerVersion = "1.0.0";
    public const string DefaultProtocolVersion = "2024-11-05";
    private const int MaxConcurrentFastRequests = 12;
    private const int MaxConcurrentWaitRequests = 4;
    private static readonly string[] SupportedProtocolVersions = [DefaultProtocolVersion];

    public static async Task<int> RunAsync(
        SwarmBusStore store,
        TextReader input,
        TextWriter output,
        TextWriter errorOutput,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errorOutput);

        var toolsNode = SwarmBusToolCatalog.BuildToolDefinitions();
        using var outputLock = new SemaphoreSlim(1, 1);
        using var errorLock = new SemaphoreSlim(1, 1);
        using var fastConcurrency = new SemaphoreSlim(MaxConcurrentFastRequests, MaxConcurrentFastRequests);
        using var waitConcurrency = new SemaphoreSlim(MaxConcurrentWaitRequests, MaxConcurrentWaitRequests);
        using var waitShutdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var inFlightRequests = new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        var fastTasks = new List<Task>();
        var waitTasks = new List<Task>();

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(trimmed);
            }
            catch (JsonException)
            {
                await WriteResponseAsync(
                    output,
                    outputLock,
                    BuildErrorResponse(null, -32700, "Parse error"),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    await WriteResponseAsync(
                        output,
                        outputLock,
                        BuildErrorResponse(null, -32600, "Invalid Request"),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var hasId = root.TryGetProperty("id", out var idElem);
                var idIsValid = !hasId || idElem.ValueKind is JsonValueKind.String or JsonValueKind.Number;
                JsonNode? validIdNode = hasId && idIsValid ? JsonNode.Parse(idElem.GetRawText()) : null;

                var hasValidJsonRpc = root.TryGetProperty("jsonrpc", out var jsonRpcElem) &&
                                      jsonRpcElem.ValueKind == JsonValueKind.String &&
                                      string.Equals(jsonRpcElem.GetString(), "2.0", StringComparison.Ordinal);
                if (!hasValidJsonRpc)
                {
                    await WriteResponseAsync(
                        output,
                        outputLock,
                        BuildErrorResponse(validIdNode, -32600, "Invalid Request: 'jsonrpc' must be \"2.0\"."),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!idIsValid)
                {
                    await WriteResponseAsync(
                        output,
                        outputLock,
                        BuildErrorResponse(null, -32600, "Invalid Request: 'id' must be a string or number."),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var method = root.TryGetProperty("method", out var methodElem) && methodElem.ValueKind == JsonValueKind.String
                    ? methodElem.GetString()
                    : null;

                if (!hasId)
                {
                    if (string.IsNullOrWhiteSpace(method))
                    {
                        await WriteResponseAsync(
                            output,
                            outputLock,
                            BuildErrorResponse(null, -32600, "Invalid Request: missing or invalid 'method'."),
                            cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (string.Equals(method, "notifications/cancelled", StringComparison.Ordinal))
                    {
                        TryCancelInFlightRequest(root, inFlightRequests);
                    }

                    continue;
                }

                if (string.IsNullOrWhiteSpace(method))
                {
                    await WriteResponseAsync(
                        output,
                        outputLock,
                        BuildErrorResponse(validIdNode, -32600, "Invalid Request: missing or invalid 'method'."),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var paramsClone = root.TryGetProperty("params", out var paramsElem) ? paramsElem.Clone() : default;
                var isWaitToolCall = string.Equals(method, "tools/call", StringComparison.Ordinal) &&
                                     paramsClone.ValueKind == JsonValueKind.Object &&
                                     paramsClone.TryGetProperty("name", out var toolNameElem) &&
                                     toolNameElem.ValueKind == JsonValueKind.String &&
                                     string.Equals(toolNameElem.GetString(), "bus_wait", StringComparison.Ordinal);

                var pool = isWaitToolCall ? waitConcurrency : fastConcurrency;
                if (!pool.Wait(0))
                {
                    var poolLabel = isWaitToolCall ? "concurrent bus_wait" : "concurrent";
                    var limit = isWaitToolCall ? MaxConcurrentWaitRequests : MaxConcurrentFastRequests;
                    await WriteResponseAsync(
                        output,
                        outputLock,
                        BuildErrorResponse(validIdNode, -32001, $"Server busy: too many {poolLabel} requests (max {limit})."),
                        cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var requestKey = TryGetCanonicalRequestIdKey(idElem, out var key) ? key : null;
                var requestResponseToken = isWaitToolCall ? waitShutdownCts.Token : cancellationToken;
                var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestResponseToken);
                if (requestKey is not null)
                {
                    inFlightRequests[requestKey] = linkedCts;
                }

                fastTasks.RemoveAll(static t => t.IsCompleted);
                waitTasks.RemoveAll(static t => t.IsCompleted);
                var taskList = isWaitToolCall ? waitTasks : fastTasks;
                var capturedMethod = method;
                var capturedRequestKey = requestKey;
                var capturedIdNode = validIdNode;
                var capturedPool = pool;
                var capturedLinkedCts = linkedCts;
                var capturedResponseToken = requestResponseToken;
                var task = Task.Run(
                    () => DispatchRequestAsync(
                        store,
                        output,
                        outputLock,
                        errorOutput,
                        errorLock,
                        capturedPool,
                        inFlightRequests,
                        capturedRequestKey,
                        capturedIdNode,
                        capturedMethod,
                        paramsClone,
                        toolsNode,
                        capturedLinkedCts,
                        capturedResponseToken),
                    CancellationToken.None);
                taskList.Add(task);
            }
        }

        // Let already-queued fast RPCs (one-shot pipes closing stdin right after send) finish writing their replies
        // before cancelling remaining long-poll waits so server shutdown stays prompt without truncating one-shot calls.
        if (fastTasks.Count > 0)
        {
            await Task.WhenAll(fastTasks).ConfigureAwait(false);
        }

        waitShutdownCts.Cancel();
        if (waitTasks.Count > 0)
        {
            await Task.WhenAll(waitTasks).ConfigureAwait(false);
        }

        return 0;
    }
}
