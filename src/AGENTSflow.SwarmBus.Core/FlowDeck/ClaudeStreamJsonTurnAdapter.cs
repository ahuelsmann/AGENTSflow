using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed class ClaudeStreamJsonTurnAdapterOptions
{
    public string? ExecutablePath { get; init; }

    public IReadOnlyDictionary<string, string?>? ExtraEnvironment { get; init; }
}

/// <summary>
/// Sessionless read-only <c>Claude Code</c> turn adapter (<c>-p --output-format stream-json</c>)
/// enforcing <c>--no-session-persistence</c>, <c>--permission-mode plan</c>, <c>Read,Grep,Glob</c> tool restriction,
/// <c>0 €</c> API-key scrubbing, worktree boundary validation, malformed-NDJSON resilience, and tree-kill on cancel.
/// </summary>
public sealed class ClaudeStreamJsonTurnAdapter : IAgentTurnAdapter
{
    public const string ClaudeExeEnvVar = "AGENTSFLOW_CLAUDE_EXE";
    public const string DefaultAdapterId = "claude-stream-json";
    private const string ReadOnlyToolsCsv = "Read,Grep,Glob";
    private const int MaxRawErrorLineChars = 512;

    private static readonly AgentTurnCapabilities StaticCapabilities = new(
        Streaming: true,
        SupportsCancellation: true,
        SupportsIsolatedWorktree: true,
        SupportedModes: FlowDeckModelAllowlist.AllowedSlice5Modes);

    private readonly ClaudeStreamJsonTurnAdapterOptions _options;

    public ClaudeStreamJsonTurnAdapter(ClaudeStreamJsonTurnAdapterOptions? options = null)
    {
        _options = options ?? new ClaudeStreamJsonTurnAdapterOptions();
    }

    public string AdapterId => DefaultAdapterId;

    public string Family => "claude";

    public AgentTurnCapabilities Capabilities => StaticCapabilities;

    public static IReadOnlyList<string> BuildCliArguments(string allowlistedModel) =>
    [
        "-p",
        "--output-format",
        "stream-json",
        "--verbose",
        "--no-session-persistence",
        "--model",
        allowlistedModel,
        "--permission-mode",
        "plan",
        "--tools",
        ReadOnlyToolsCsv,
        "--allowedTools",
        ReadOnlyToolsCsv,
    ];

    public async Task<AgentTurnResult> ExecuteTurnAsync(
        AgentTurnRequest request,
        Func<AgentTurnEvent, CancellationToken, ValueTask> onEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onEvent);
        cancellationToken.ThrowIfCancellationRequested();

        _ = FlowDeckModelAllowlist.NormalizeSlice5Mode(request.Mode);
        var modelSpec = FlowDeckModelAllowlist.EnsureAllowedForClaudeCli(request.Model);

        var safeWorkDir = request.RequireIsolatedWorktree
            ? FlowDeckWorktreeBoundaryGuard.EnsureIsolatedWorktree(request.WorkingDirectory, request.RepositoryRootPath).WorktreePath
            : FlowDeckWorktreeBoundaryGuard.EnsureSafeWorkingDirectory(request.WorkingDirectory, request.RepositoryRootPath);

        var executable = ResolveExecutablePath();
        var args = BuildCliArguments(modelSpec.CanonicalId);
        var startInfo = FlowDeckProcessEnvironmentScrubber.CreateSafeCliStartInfo(
            executable,
            safeWorkDir,
            args,
            _options.ExtraEnvironment);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start Claude CLI process '{startInfo.FileName}'.");

        using var killRegistration = cancellationToken.Register(
            static state => FlowDeckProcessEnvironmentScrubber.TryKillProcessTree((Process?)state),
            process);

        var summaryBuilder = new StringBuilder();
        string? resultFallbackText = null;
        string? lastErrorDetail = null;

        try
        {
            var writeStdinTask = FlowDeckProcessEnvironmentScrubber.WritePromptAndCloseStdinAsync(
                process,
                request.PromptMarkdown,
                cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                foreach (var parsedEvent in ParseStreamJsonLine(line, ref resultFallbackText, ref lastErrorDetail))
                {
                    if (!string.IsNullOrEmpty(parsedEvent.TextDelta))
                    {
                        summaryBuilder.Append(parsedEvent.TextDelta);
                    }

                    await onEvent(parsedEvent, cancellationToken).ConfigureAwait(false);
                }
            }

            await writeStdinTask.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

            var summary = summaryBuilder.Length > 0
                ? summaryBuilder.ToString()
                : resultFallbackText ?? string.Empty;

            if (process.ExitCode == 0)
            {
                return new AgentTurnResult(
                    Status: "completed",
                    ExitCode: 0,
                    SummaryMarkdown: summary);
            }

            var errMsg = !string.IsNullOrEmpty(stderr)
                ? stderr
                : lastErrorDetail ?? $"Claude CLI exited with code {process.ExitCode}.";

            await onEvent(
                new AgentTurnEvent("error", JsonSerializer.Serialize(new { exitCode = process.ExitCode, error = errMsg })),
                cancellationToken).ConfigureAwait(false);

            return new AgentTurnResult(
                Status: "failed",
                ExitCode: process.ExitCode,
                SummaryMarkdown: summary.Length > 0 ? summary : errMsg,
                ErrorMessage: errMsg);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            FlowDeckProcessEnvironmentScrubber.TryKillProcessTree(process);
            throw;
        }
        finally
        {
            FlowDeckProcessEnvironmentScrubber.TryKillProcessTree(process);
        }
    }

    internal static IReadOnlyList<AgentTurnEvent> ParseStreamJsonLine(
        string rawLine,
        ref string? resultFallbackText,
        ref string? lastErrorDetail)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return [CreateMalformedLineError(rawLine)];
            }

            var rawType = TryGetString(root, "type")?.Trim().ToLowerInvariant() ?? "status";
            switch (rawType)
            {
                case "text_delta":
                {
                    var text = TryGetString(root, "text") ?? TryGetString(root, "delta") ?? string.Empty;
                    return [new AgentTurnEvent("text_delta", rawLine, text)];
                }

                case "stream_event":
                case "content_block_delta":
                {
                    var deltaContainer = root.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.Object
                        ? ev
                        : root;
                    if (deltaContainer.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                    {
                        var deltaType = TryGetString(delta, "type");
                        if (string.Equals(deltaType, "text_delta", StringComparison.OrdinalIgnoreCase))
                        {
                            var text = TryGetString(delta, "text") ?? string.Empty;
                            return [new AgentTurnEvent("text_delta", rawLine, text)];
                        }

                        if (string.Equals(deltaType, "input_json_delta", StringComparison.OrdinalIgnoreCase))
                        {
                            return [new AgentTurnEvent("tool_call", rawLine)];
                        }
                    }

                    return [new AgentTurnEvent("status", rawLine)];
                }

                case "assistant":
                    return ParseAssistantMessageEvents(root, rawLine);

                case "user":
                    return ParseUserToolResultEvents(root, rawLine);

                case "tool_call":
                case "tool_use":
                    return [new AgentTurnEvent("tool_call", rawLine)];

                case "tool_result":
                    return [new AgentTurnEvent("tool_result", rawLine)];

                case "result":
                {
                    var isError = root.TryGetProperty("is_error", out var errProp) && errProp.ValueKind == JsonValueKind.True;
                    var resultText = TryGetString(root, "result");
                    if (!string.IsNullOrWhiteSpace(resultText))
                    {
                        resultFallbackText = resultText;
                    }

                    if (isError)
                    {
                        lastErrorDetail = resultText ?? "Claude CLI reported an error result.";
                        return [new AgentTurnEvent("error", rawLine)];
                    }

                    return [new AgentTurnEvent("status", rawLine)];
                }

                case "error":
                    lastErrorDetail = TryGetString(root, "error") ?? TryGetString(root, "message") ?? rawLine;
                    return [new AgentTurnEvent("error", rawLine)];

                default:
                    return [new AgentTurnEvent("status", rawLine)];
            }
        }
        catch (JsonException)
        {
            return [CreateMalformedLineError(rawLine)];
        }
    }

    private static List<AgentTurnEvent> ParseAssistantMessageEvents(JsonElement root, string rawLine)
    {
        var list = new List<AgentTurnEvent>();
        if (root.TryGetProperty("message", out var msg) &&
            msg.ValueKind == JsonValueKind.Object &&
            msg.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var blockType = TryGetString(block, "type");
                if (string.Equals(blockType, "text", StringComparison.OrdinalIgnoreCase))
                {
                    var text = TryGetString(block, "text") ?? string.Empty;
                    list.Add(new AgentTurnEvent("text_delta", block.GetRawText(), text));
                }
                else if (string.Equals(blockType, "tool_use", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new AgentTurnEvent("tool_call", block.GetRawText()));
                }
            }
        }

        if (list.Count == 0)
        {
            var directText = TryGetString(root, "text");
            list.Add(directText is not null
                ? new AgentTurnEvent("text_delta", rawLine, directText)
                : new AgentTurnEvent("status", rawLine));
        }

        return list;
    }

    private static List<AgentTurnEvent> ParseUserToolResultEvents(JsonElement root, string rawLine)
    {
        var list = new List<AgentTurnEvent>();
        if (root.TryGetProperty("message", out var msg) &&
            msg.ValueKind == JsonValueKind.Object &&
            msg.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    string.Equals(TryGetString(block, "type"), "tool_result", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new AgentTurnEvent("tool_result", block.GetRawText()));
                }
            }
        }

        if (list.Count == 0)
        {
            list.Add(new AgentTurnEvent("tool_result", rawLine));
        }

        return list;
    }

    private static AgentTurnEvent CreateMalformedLineError(string rawLine)
    {
        var preview = rawLine.Length <= MaxRawErrorLineChars ? rawLine : rawLine[..MaxRawErrorLineChars];
        var payload = JsonSerializer.Serialize(new
        {
            error = "Malformed NDJSON line emitted by Claude CLI.",
            rawLine = preview,
        });
        return new AgentTurnEvent("error", payload);
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private string ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return _options.ExecutablePath.Trim();
        }

        var fromEnv = AgentsFlowEnvironment.GetVariable(ClaudeExeEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        return "claude";
    }
}
