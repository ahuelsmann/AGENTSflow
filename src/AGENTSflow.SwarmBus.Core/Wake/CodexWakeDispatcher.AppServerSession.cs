using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace AGENTSflow.SwarmBus.Core.Wake;

/// <summary>
/// Rich outcome describing how a Codex wake signal was delivered (<c>steer</c>, <c>start</c>, or <c>cli-queue</c>).
/// </summary>
public sealed record CodexWakeDeliveryOutcome(
    bool Ok,
    string DeliveryMode,
    string ThreadId,
    string? TurnId = null,
    string? Reason = null,
    string? Error = null);

/// <summary>
/// Request descriptor for invoking the fallback <c>codex.exe queue</c> CLI.
/// </summary>
public sealed record CodexCliRequest(
    string ExecutablePath,
    string ThreadId,
    string Message,
    TimeSpan Timeout);

/// <summary>
/// Result of a fallback <c>codex.exe queue</c> CLI invocation.
/// </summary>
public sealed record CodexCliResult(
    int ExitCode,
    string StandardOutput = "",
    string StandardError = "");

/// <summary>
/// Abstraction over a Codex App-Server JSON-RPC session supporting live turn steering and turn creation.
/// </summary>
public interface ICodexAppServerSession : IAsyncDisposable
{
    /// <summary>
    /// Sends the <c>initialize</c> request and <c>initialized</c> notification handshake.
    /// </summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Sends <c>thread/resume</c> for <paramref name="threadId"/> and returns an active turn ID if one is reported.
    /// </summary>
    Task<string?> ResumeThreadAsync(string threadId, CancellationToken cancellationToken);

    /// <summary>
    /// Sends <c>turn/steer</c> against <paramref name="expectedTurnId"/> and returns the resulting turn ID if reported.
    /// </summary>
    Task<string?> SteerTurnAsync(
        string threadId,
        string expectedTurnId,
        string text,
        string clientUserMessageId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Sends <c>turn/start</c> for an idle thread and returns the created turn ID if reported.
    /// </summary>
    Task<string?> StartTurnAsync(
        string threadId,
        string text,
        string clientUserMessageId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Configuration options for <see cref="CodexWakeDispatcher"/>.
/// </summary>
public sealed class CodexWakeDispatcherOptions
{
    /// <summary>
    /// Optional Codex App-Server WebSocket URL (overrides <c>AGENTSFLOW_CODEX_APP_SERVER_URL</c>).
    /// </summary>
    public string? AppServerUrl { get; init; }

    /// <summary>
    /// Optional factory to create and connect <see cref="ICodexAppServerSession"/> instances.
    /// </summary>
    public Func<Uri, CancellationToken, Task<ICodexAppServerSession>>? SessionFactory { get; init; }

    /// <summary>
    /// Optional path to <c>codex.exe</c> for CLI fallback (overrides <c>AGENTSFLOW_CODEX_EXE</c>).
    /// </summary>
    public string? CodexExecutablePath { get; init; }

    /// <summary>
    /// Optional default Codex thread ID when neither message context nor <c>AGENTSFLOW_CODEX_THREAD_ID</c> supplies one.
    /// </summary>
    public string? DefaultThreadId { get; init; }

    /// <summary>
    /// Timeout applied to the CLI fallback process invocation. Defaults to 6 seconds.
    /// </summary>
    public TimeSpan CliTimeout { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Optional CLI process runner override for deterministic testing.
    /// </summary>
    public Func<CodexCliRequest, CancellationToken, Task<CodexCliResult>>? CliRunner { get; init; }
}

/// <summary>
/// WebSocket JSON-RPC 2.0 implementation of <see cref="ICodexAppServerSession"/> using <see cref="ClientWebSocket"/>.
/// </summary>
public sealed class WebSocketCodexAppServerSession : ICodexAppServerSession
{
    private readonly ClientWebSocket _socket = new();
    private long _nextId;
    private bool _disposed;

    private WebSocketCodexAppServerSession()
    {
    }

    /// <summary>
    /// Connects a new WebSocket session to <paramref name="serverUri"/>.
    /// </summary>
    public static async Task<WebSocketCodexAppServerSession> ConnectAsync(Uri serverUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        var session = new WebSocketCodexAppServerSession();
        try
        {
            await session._socket.ConnectAsync(serverUri, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await SendRequestAsync(
            "initialize",
            new
            {
                clientInfo = new { name = "agentsflow-swarm-bus", version = "1.0.0" },
                capabilities = new { }
            },
            cancellationToken).ConfigureAwait(false);

        await SendNotificationAsync("initialized", new { }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ResumeThreadAsync(string threadId, CancellationToken cancellationToken)
    {
        using var response = await SendRequestAsync(
            "thread/resume",
            new { threadId },
            cancellationToken).ConfigureAwait(false);

        return ExtractTurnId(response.RootElement);
    }

    public async Task<string?> SteerTurnAsync(
        string threadId,
        string expectedTurnId,
        string text,
        string clientUserMessageId,
        CancellationToken cancellationToken)
    {
        using var response = await SendRequestAsync(
            "turn/steer",
            new
            {
                threadId,
                expectedTurnId,
                input = new[] { new { type = "text", text } },
                clientUserMessageId
            },
            cancellationToken).ConfigureAwait(false);

        return ExtractTurnId(response.RootElement) ?? expectedTurnId;
    }

    public async Task<string?> StartTurnAsync(
        string threadId,
        string text,
        string clientUserMessageId,
        CancellationToken cancellationToken)
    {
        using var response = await SendRequestAsync(
            "turn/start",
            new
            {
                threadId,
                input = new[] { new { type = "text", text } },
                clientUserMessageId
            },
            cancellationToken).ConfigureAwait(false);

        return ExtractTurnId(response.RootElement);
    }

    /// <summary>
    /// Extracts <c>turn.id</c>, <c>turnId</c>, <c>activeTurnId</c>, or the latest <c>inProgress</c> turn from <c>thread.turns</c>.
    /// </summary>
    public static string? ExtractTurnId(JsonElement resultElement)
    {
        if (resultElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (resultElement.TryGetProperty("turn", out var turnObj) &&
            turnObj.ValueKind == JsonValueKind.Object &&
            turnObj.TryGetProperty("id", out var nestedId) &&
            nestedId.ValueKind == JsonValueKind.String)
        {
            var value = nestedId.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        foreach (var propName in new[] { "turnId", "activeTurnId" })
        {
            if (resultElement.TryGetProperty(propName, out var directId) && directId.ValueKind == JsonValueKind.String)
            {
                var value = directId.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        if (resultElement.TryGetProperty("thread", out var threadObj) &&
            threadObj.ValueKind == JsonValueKind.Object &&
            threadObj.TryGetProperty("turns", out var turnsElem) &&
            turnsElem.ValueKind == JsonValueKind.Array)
        {
            for (var i = turnsElem.GetArrayLength() - 1; i >= 0; i--)
            {
                var turnItem = turnsElem[i];
                if (turnItem.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (turnItem.TryGetProperty("status", out var statusElem) &&
                    statusElem.ValueKind == JsonValueKind.String &&
                    string.Equals(statusElem.GetString()?.Trim(), "inProgress", StringComparison.OrdinalIgnoreCase) &&
                    turnItem.TryGetProperty("id", out var itemIdElem) &&
                    itemIdElem.ValueKind == JsonValueKind.String)
                {
                    var value = itemIdElem.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value.Trim();
                    }
                }
            }
        }

        return null;
    }

    private async Task<JsonDocument> SendRequestAsync(string method, object @params, CancellationToken cancellationToken)
    {
        var requestId = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = requestId,
            method,
            @params
        });

        await SendTextFrameAsync(payload, cancellationToken).ConfigureAwait(false);
        return await ReceiveResponseForIdAsync(requestId, method, cancellationToken).ConfigureAwait(false);
    }

    private Task SendNotificationAsync(string method, object @params, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method,
            @params
        });

        return SendTextFrameAsync(payload, cancellationToken);
    }

    private Task SendTextFrameAsync(string json, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
    }

    private async Task<JsonDocument> ReceiveResponseForIdAsync(long requestId, string method, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        while (true)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult receiveResult;
            do
            {
                receiveResult = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (receiveResult.MessageType == WebSocketMessageType.Close)
                {
                    throw new InvalidOperationException($"Codex App-Server closed WebSocket while awaiting '{method}'.");
                }

                if (receiveResult.Count > 0)
                {
                    ms.Write(buffer, 0, receiveResult.Count);
                }
            }
            while (!receiveResult.EndOfMessage);

            var rawText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            using var doc = JsonDocument.Parse(rawText);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idElem) || idElem.ValueKind != JsonValueKind.Number || !idElem.TryGetInt64(out var incomingId))
            {
                continue;
            }

            if (incomingId != requestId)
            {
                continue;
            }

            if (root.TryGetProperty("error", out var errorElem) && errorElem.ValueKind != JsonValueKind.Null && errorElem.ValueKind != JsonValueKind.Undefined)
            {
                var errMsg = errorElem.TryGetProperty("message", out var msgElem) && msgElem.ValueKind == JsonValueKind.String
                    ? msgElem.GetString()
                    : errorElem.GetRawText();
                throw new InvalidOperationException($"Codex App-Server '{method}' failed: {errMsg}");
            }

            if (root.TryGetProperty("result", out var resultElem))
            {
                return JsonDocument.Parse(resultElem.GetRawText());
            }

            return JsonDocument.Parse("{}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort close on shutdown.
        }
        finally
        {
            _socket.Dispose();
        }
    }
}
