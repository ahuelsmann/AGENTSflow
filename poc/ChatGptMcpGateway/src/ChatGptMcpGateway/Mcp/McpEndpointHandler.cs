using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGptMcpGateway.Auth;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Mcp;

internal sealed class McpEndpointHandler
{
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObjectElement();

    private readonly GatewayOptions _options;
    private readonly McpTransportGuard _transportGuard;
    private readonly McpToolExecutor _toolExecutor;

    public McpEndpointHandler(IAgentNexusMailboxPort mailboxPort, IOptions<GatewayOptions> options)
    {
        ArgumentNullException.ThrowIfNull(mailboxPort);
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _transportGuard = new McpTransportGuard(_options);
        _toolExecutor = new McpToolExecutor(mailboxPort);
    }

    public async Task<IResult> HandlePostAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items[CallerContext.HttpContextItemKey] is not CallerContext caller)
        {
            return Results.Unauthorized();
        }

        if (!_transportGuard.IsOriginAllowed(context.Request))
        {
            return Results.Json(
                new { error = "forbidden_origin", message = "Origin header is not an allowed loopback or configured origin." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!McpTransportGuard.IsProtocolVersionHeaderValid(context.Request))
        {
            return Results.BadRequest(new
            {
                error = "unsupported_protocol_version",
                message = $"Unsupported MCP-Protocol-Version; supported version: {McpJsonRpcModels.ProtocolVersion}.",
            });
        }

        if (context.Request.ContentLength is long contentLength && contentLength > _options.MaxRequestBodyBytes)
        {
            return Results.Json(
                new { error = "payload_too_large", message = $"Request body exceeds {_options.MaxRequestBodyBytes} bytes." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var (readOk, bodyBytes) = await TryReadBoundedBodyAsync(
            context.Request.Body,
            _options.MaxRequestBodyBytes,
            context.RequestAborted).ConfigureAwait(false);
        if (!readOk)
        {
            return Results.Json(
                new { error = "payload_too_large", message = $"Request body exceeds {_options.MaxRequestBodyBytes} bytes." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bodyBytes);
        }
        catch (JsonException)
        {
            return JsonNodeHttpResult(
                McpJsonRpcModels.BuildErrorResponse(null, -32700, "Parse error: invalid JSON."),
                StatusCodes.Status400BadRequest);
        }

        using (doc)
        {
            if (McpJsonRpcModels.HasDuplicateJsonPropertyNames(doc.RootElement))
            {
                return JsonNodeHttpResult(
                    McpJsonRpcModels.BuildErrorResponse(null, -32600, "Invalid Request: duplicate JSON property names are not permitted."),
                    StatusCodes.Status400BadRequest);
            }

            return await DispatchSingleRequestAsync(context, caller, doc.RootElement).ConfigureAwait(false);
        }
    }

    public IResult HandleDelete(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items[CallerContext.HttpContextItemKey] is not CallerContext caller)
        {
            return Results.Unauthorized();
        }

        if (!_transportGuard.IsOriginAllowed(context.Request))
        {
            return Results.Json(
                new { error = "forbidden_origin", message = "Origin header is not an allowed loopback or configured origin." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!McpTransportGuard.IsProtocolVersionHeaderValid(context.Request))
        {
            return Results.BadRequest(new
            {
                error = "unsupported_protocol_version",
                message = $"Unsupported MCP-Protocol-Version; supported version: {McpJsonRpcModels.ProtocolVersion}.",
            });
        }

        var sessionId = context.Request.Headers["Mcp-Session-Id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Results.BadRequest(new { error = "missing_session_id", message = "Mcp-Session-Id header is required." });
        }

        return _transportGuard.TerminateSession(sessionId.Trim(), caller.ActorId)
            ? Results.NoContent()
            : Results.NotFound(new { error = "session_not_found", message = "MCP session was not found or expired." });
    }

    public IResult HandleGet(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items[CallerContext.HttpContextItemKey] is not CallerContext caller)
        {
            return Results.Unauthorized();
        }

        if (!_transportGuard.IsOriginAllowed(context.Request))
        {
            return Results.Json(
                new { error = "forbidden_origin", message = "Origin header is not an allowed loopback or configured origin." },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (!McpTransportGuard.IsProtocolVersionHeaderValid(context.Request))
        {
            return Results.BadRequest(new
            {
                error = "unsupported_protocol_version",
                message = $"Unsupported MCP-Protocol-Version; supported version: {McpJsonRpcModels.ProtocolVersion}.",
            });
        }

        var sessionId = context.Request.Headers["Mcp-Session-Id"].FirstOrDefault();
        if (!McpTransportGuard.IsProtocolVersionHeaderValid(context.Request))
        {
            return Results.BadRequest(new
            {
                error = "unsupported_protocol_version",
                message = $"Unsupported MCP-Protocol-Version; supported version: {McpJsonRpcModels.ProtocolVersion}.",
            });
        }

        if (!string.IsNullOrWhiteSpace(sessionId) &&
            _transportGuard.ValidateSession(sessionId.Trim(), caller.ActorId) == SessionValidationStatus.NotFound)
        {
            return Results.NotFound(new { error = "session_not_found", message = "Unknown or terminated Mcp-Session-Id." });
        }

        context.Response.Headers.Allow = $"{HttpMethods.Post}, {HttpMethods.Delete}";
        return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
    }

    private async Task<IResult> DispatchSingleRequestAsync(
        HttpContext context,
        CallerContext caller,
        JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return JsonNodeHttpResult(
                McpJsonRpcModels.BuildErrorResponse(
                    null,
                    -32600,
                    "Invalid Request: expected a single JSON-RPC 2.0 object."),
                StatusCodes.Status400BadRequest);
        }

        JsonNode? idNode = null;
        var hasId = root.TryGetProperty("id", out var idElement);
        if (hasId)
        {
            if (!McpJsonRpcModels.IsValidRequestId(idElement))
            {
                return JsonNodeHttpResult(
                    McpJsonRpcModels.BuildErrorResponse(
                        null,
                        -32600,
                        "Invalid Request: 'id' must be a non-null string or integer."),
                    StatusCodes.Status400BadRequest);
            }

            idNode = JsonNode.Parse(idElement.GetRawText());
        }

        if (!root.TryGetProperty("jsonrpc", out var versionElem) ||
            versionElem.ValueKind != JsonValueKind.String ||
            !string.Equals(versionElem.GetString(), "2.0", StringComparison.Ordinal) ||
            !root.TryGetProperty("method", out var methodElem) ||
            methodElem.ValueKind != JsonValueKind.String)
        {
            return JsonNodeHttpResult(
                McpJsonRpcModels.BuildErrorResponse(idNode, -32600, "Invalid JSON-RPC 2.0 request."),
                StatusCodes.Status400BadRequest);
        }

        var method = methodElem.GetString() ?? string.Empty;
        var hasParams = root.TryGetProperty("params", out var @params);
        if (hasParams && @params.ValueKind != JsonValueKind.Object)
        {
            return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32602, "Invalid params: expected object."));
        }

        var incomingSessionId = context.Request.Headers["Mcp-Session-Id"].FirstOrDefault();

        if (string.Equals(method, "initialize", StringComparison.Ordinal))
        {
            if (context.Request.Headers.ContainsKey("Mcp-Session-Id"))
            {
                return Results.BadRequest(new
                {
                    error = "unexpected_session_id",
                    message = "initialize must not carry an existing Mcp-Session-Id header.",
                });
            }

            if (!hasId)
            {
                return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(null, -32600, "initialize must include a request id."));
            }

            if (!hasParams ||
                !@params.TryGetProperty("protocolVersion", out var pvProp) ||
                pvProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(pvProp.GetString()) ||
                !@params.TryGetProperty("capabilities", out var capProp) ||
                capProp.ValueKind != JsonValueKind.Object ||
                !@params.TryGetProperty("clientInfo", out var ciProp) ||
                ciProp.ValueKind != JsonValueKind.Object ||
                !ciProp.TryGetProperty("name", out var ciNameProp) ||
                ciNameProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(ciNameProp.GetString()) ||
                !ciProp.TryGetProperty("version", out var ciVersionProp) ||
                ciVersionProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(ciVersionProp.GetString()))
            {
                return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(
                    idNode,
                    -32602,
                    "Invalid params: initialize requires 'protocolVersion', object 'capabilities', and 'clientInfo' with 'name' and 'version'."));
            }

            var newSessionId = _transportGuard.CreateSession(caller.ActorId);
            context.Response.Headers["Mcp-Session-Id"] = newSessionId;
            var initResult = new JsonObject
            {
                ["protocolVersion"] = McpJsonRpcModels.ProtocolVersion,
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject { ["listChanged"] = false },
                },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = "ChatGptMcpGateway",
                    ["version"] = "0.1.0-poc",
                },
                ["instructions"] = "Local-only synthetic advisory MCP PoC. Advisory only; zero execution or wake authority.",
            };
            return JsonNodeHttpResult(McpJsonRpcModels.BuildResultResponse(idNode, initResult));
        }

        if (string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
        {
            if (hasId)
            {
                return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32600, "notifications/initialized must be a notification without id."));
            }

            if (string.IsNullOrWhiteSpace(incomingSessionId))
            {
                return Results.BadRequest(new { error = "missing_session_id", message = "Mcp-Session-Id header is required." });
            }

            if (!_transportGuard.MarkInitialized(incomingSessionId.Trim(), caller.ActorId))
            {
                return Results.NotFound(new { error = "session_not_found", message = "Unknown or terminated Mcp-Session-Id." });
            }

            return Results.Accepted();
        }

        if (!string.IsNullOrWhiteSpace(incomingSessionId) &&
            _transportGuard.ValidateSession(incomingSessionId.Trim(), caller.ActorId) == SessionValidationStatus.NotFound)
        {
            return Results.NotFound(new { error = "session_not_found", message = "Unknown or terminated Mcp-Session-Id; re-initialize required." });
        }

        if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return Results.Accepted();
        }

        if (string.Equals(method, "ping", StringComparison.Ordinal))
        {
            return JsonNodeHttpResult(McpJsonRpcModels.BuildResultResponse(idNode, new JsonObject()));
        }

        if (string.IsNullOrWhiteSpace(incomingSessionId))
        {
            return Results.BadRequest(new
            {
                error = "missing_session_id",
                message = "Mcp-Session-Id header is required after initialize.",
            });
        }

        var sessionStatus = _transportGuard.ValidateSession(incomingSessionId.Trim(), caller.ActorId);
        if (sessionStatus == SessionValidationStatus.NotFound)
        {
            return Results.NotFound(new
            {
                error = "session_not_found",
                message = "Unknown or terminated Mcp-Session-Id; re-initialize required.",
            });
        }

        if (sessionStatus == SessionValidationStatus.PendingInitialization)
        {
            return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(
                idNode,
                -32600,
                "Session is not initialized; send notifications/initialized before calling tools."));
        }

        return method switch
        {
            "tools/list" => JsonNodeHttpResult(McpJsonRpcModels.BuildResultResponse(
                idNode,
                new JsonObject { ["tools"] = McpToolCatalog.BuildToolsArray() })),
            "tools/call" => await HandleToolCallAsync(caller, idNode, @params, context.RequestAborted).ConfigureAwait(false),
            _ => JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32601, $"Method not found: '{method}'.")),
        };
    }

    private async Task<IResult> HandleToolCallAsync(
        CallerContext caller,
        JsonNode? idNode,
        JsonElement @params,
        CancellationToken cancellationToken)
    {
        if (@params.ValueKind != JsonValueKind.Object ||
            !@params.TryGetProperty("name", out var nameElem) ||
            nameElem.ValueKind != JsonValueKind.String)
        {
            return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32602, "Invalid params: 'name' string is required."));
        }

        var toolName = nameElem.GetString() ?? string.Empty;
        if (!McpToolCatalog.TryGetRequiredScope(toolName, out var requiredScope))
        {
            return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32602, $"Unknown advisory tool: '{toolName}'."));
        }

        if (!caller.HasScope(requiredScope))
        {
            return Results.Json(
                new
                {
                    error = "insufficient_scope",
                    requiredScope,
                    message = $"Caller '{caller.ActorId}' lacks scope '{requiredScope}' for tool '{toolName}'.",
                },
                statusCode: StatusCodes.Status403Forbidden);
        }

        JsonElement arguments;
        if (@params.TryGetProperty("arguments", out var argsElem))
        {
            if (argsElem.ValueKind != JsonValueKind.Object)
            {
                return JsonNodeHttpResult(McpJsonRpcModels.BuildErrorResponse(idNode, -32602, "Invalid params: 'arguments' must be an object."));
            }

            arguments = argsElem;
        }
        else
        {
            arguments = EmptyObjectElement;
        }

        var response = await _toolExecutor.ExecuteAsync(toolName, caller, idNode, arguments, cancellationToken).ConfigureAwait(false);
        return JsonNodeHttpResult(response);
    }

    private static JsonElement CreateEmptyObjectElement()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    private static IResult JsonNodeHttpResult(JsonNode node, int statusCode = StatusCodes.Status200OK) =>
        Results.Text(
            node.ToJsonString(McpJsonRpcModels.SerializerOptions),
            "application/json; charset=utf-8",
            Encoding.UTF8,
            statusCode);

    private static async Task<(bool Ok, byte[] Payload)> TryReadBoundedBodyAsync(
        Stream bodyStream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await bodyStream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return (true, buffer.ToArray());
            }

            if (buffer.Length + read > maxBytes)
            {
                return (false, []);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }
}
