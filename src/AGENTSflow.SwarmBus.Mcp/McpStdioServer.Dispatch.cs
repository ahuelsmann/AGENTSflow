using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class McpStdioServer
{
    private static async Task DispatchRequestAsync(
        SwarmBusStore store,
        TextWriter output,
        SemaphoreSlim outputLock,
        TextWriter errorOutput,
        SemaphoreSlim errorLock,
        SemaphoreSlim slotPool,
        ConcurrentDictionary<string, CancellationTokenSource> inFlightRequests,
        string? requestKey,
        JsonNode? idNode,
        string method,
        JsonElement @params,
        JsonArray toolsNode,
        CancellationTokenSource linkedCts,
        CancellationToken serverCancellationToken)
    {
        try
        {
            var response = await HandleRequestAsync(store, idNode, method, @params, toolsNode, linkedCts.Token)
                .ConfigureAwait(false);
            try
            {
                await WriteResponseAsync(output, outputLock, response, serverCancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeEx) when (writeEx is IOException or ObjectDisposedException)
            {
                // Broken stdout pipe when client closes early; log best-effort and exit cleanly without faulting shutdown.
                await SafeWriteErrorLogAsync(errorOutput, errorLock, $"[agentsflow-swarm-bus-mcp] {method} stdout closed: {writeEx.Message}").ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || serverCancellationToken.IsCancellationRequested)
        {
            // Request cancelled via notifications/cancelled or server shutdown; per MCP spec, emit no response.
        }
        catch (Exception ex)
        {
            await SafeWriteErrorLogAsync(errorOutput, errorLock, $"[agentsflow-swarm-bus-mcp] {method} error: {ex}").ConfigureAwait(false);
            JsonObject errorEnvelope;
            if (string.Equals(method, "tools/call", StringComparison.Ordinal))
            {
                var errorPayload = JsonSerializer.Serialize(
                    new { ok = false, error = ex.Message },
                    SwarmBusToolDispatcher.CompactJsonOptions);
                errorEnvelope = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idNode,
                    ["result"] = new JsonObject
                    {
                        ["content"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = errorPayload
                            }
                        },
                        ["isError"] = true
                    }
                };
            }
            else
            {
                errorEnvelope = BuildErrorResponse(idNode, -32603, $"Internal error: {ex.Message}");
            }

            try
            {
                await WriteResponseAsync(output, outputLock, errorEnvelope, serverCancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeEx) when (writeEx is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Server shutting down or stdout already closed by peer.
            }
        }
        finally
        {
            if (requestKey is not null)
            {
                inFlightRequests.TryRemove(new KeyValuePair<string, CancellationTokenSource>(requestKey, linkedCts));
            }

            slotPool.Release();
            linkedCts.Dispose();
        }
    }

    private static void TryCancelInFlightRequest(
        JsonElement notificationRoot,
        ConcurrentDictionary<string, CancellationTokenSource> inFlightRequests)
    {
        if (!notificationRoot.TryGetProperty("params", out var paramsElem) ||
            paramsElem.ValueKind != JsonValueKind.Object ||
            !paramsElem.TryGetProperty("requestId", out var requestIdElem) ||
            !TryGetCanonicalRequestIdKey(requestIdElem, out var cancelKey))
        {
            return;
        }

        if (inFlightRequests.TryGetValue(cancelKey, out var targetCts))
        {
            try
            {
                targetCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Request already completed and disposed its CTS.
            }
        }
    }

    private static bool TryGetCanonicalRequestIdKey(JsonElement idElem, out string key)
    {
        switch (idElem.ValueKind)
        {
            case JsonValueKind.String:
                key = "s:" + idElem.GetString();
                return true;
            case JsonValueKind.Number:
                key = idElem.TryGetInt64(out var intId) ? $"n:{intId}" : $"n:{idElem.GetRawText()}";
                return true;
            default:
                key = string.Empty;
                return false;
        }
    }

    private static async Task<JsonObject> HandleRequestAsync(
        SwarmBusStore store,
        JsonNode? idNode,
        string method,
        JsonElement @params,
        JsonArray toolsNode,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "initialize":
            {
                var requestedVersion = @params.ValueKind == JsonValueKind.Object &&
                                       @params.TryGetProperty("protocolVersion", out var verElem) &&
                                       verElem.ValueKind == JsonValueKind.String
                    ? verElem.GetString()?.Trim()
                    : null;

                var negotiatedVersion = SupportedProtocolVersions.Contains(requestedVersion, StringComparer.Ordinal)
                    ? requestedVersion!
                    : DefaultProtocolVersion;

                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idNode,
                    ["result"] = new JsonObject
                    {
                        ["protocolVersion"] = negotiatedVersion,
                        ["capabilities"] = new JsonObject
                        {
                            ["tools"] = new JsonObject
                            {
                                ["listChanged"] = false
                            }
                        },
                        ["serverInfo"] = new JsonObject
                        {
                            ["name"] = ServerName,
                            ["version"] = ServerVersion
                        }
                    }
                };
            }

            case "ping":
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idNode,
                    ["result"] = new JsonObject()
                };

            case "tools/list":
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idNode,
                    ["result"] = new JsonObject
                    {
                        ["tools"] = JsonNode.Parse(toolsNode.ToJsonString())
                    }
                };

            case "tools/call":
            {
                if (@params.ValueKind != JsonValueKind.Object ||
                    !@params.TryGetProperty("name", out var nameElem) ||
                    nameElem.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(nameElem.GetString()))
                {
                    return BuildErrorResponse(idNode, -32602, "tools/call requires non-empty 'params.name'.");
                }

                var toolName = nameElem.GetString()!;
                if (!SwarmBusToolDispatcher.IsKnownTool(toolName))
                {
                    return BuildErrorResponse(idNode, -32602, $"Invalid params: unknown tool '{toolName}'.");
                }

                var toolArgs = @params.TryGetProperty("arguments", out var argsElem) && argsElem.ValueKind == JsonValueKind.Object
                    ? argsElem
                    : default;

                var (payload, isError) = await SwarmBusToolDispatcher
                    .ExecuteAsync(store, toolName, toolArgs, cancellationToken)
                    .ConfigureAwait(false);

                var text = JsonSerializer.Serialize(payload, SwarmBusToolDispatcher.IndentedJsonOptions);
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = idNode,
                    ["result"] = new JsonObject
                    {
                        ["content"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = text
                            }
                        },
                        ["isError"] = isError
                    }
                };
            }

            default:
                return BuildErrorResponse(idNode, -32601, $"Method not found: {method}");
        }
    }

    private static JsonObject BuildErrorResponse(JsonNode? idNode, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idNode,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };

    private static async Task WriteResponseAsync(
        TextWriter output,
        SemaphoreSlim outputLock,
        JsonObject response,
        CancellationToken cancellationToken)
    {
        var singleLine = response.ToJsonString(SwarmBusToolDispatcher.CompactJsonOptions);
        await outputLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteLineAsync(singleLine.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            outputLock.Release();
        }
    }

    private static async Task SafeWriteErrorLogAsync(TextWriter errorOutput, SemaphoreSlim errorLock, string message)
    {
        try
        {
            await errorLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await errorOutput.WriteLineAsync(message).ConfigureAwait(false);
                await errorOutput.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                errorLock.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Ignore broken stderr pipe on shutdown.
        }
    }
}
