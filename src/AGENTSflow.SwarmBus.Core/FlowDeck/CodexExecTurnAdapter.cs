using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed class CodexExecTurnAdapterOptions
{
    public string? ExecutablePath { get; init; }

    public IReadOnlyDictionary<string, string?>? ExtraEnvironment { get; init; }
}

/// <summary>
/// Sessionless read-only <c>ChatGPT Codex</c> turn adapter (<c>codex exec --json --sandbox read-only -m &lt;model&gt; -</c>),
/// streaming prompt input over <c>stdin</c> to avoid Windows <c>argv</c> length limits, scrubbing API keys,
/// enforcing worktree boundaries, tolerating malformed JSONL lines, and killing the entire process tree on cancel.
/// </summary>
public sealed class CodexExecTurnAdapter : IAgentTurnAdapter
{
    public const string CodexExeEnvVar = "AGENTSFLOW_CODEX_EXE";
    public const string DefaultAdapterId = "codex-exec";
    private const int MaxRawErrorLineChars = 512;

    private static readonly AgentTurnCapabilities StaticCapabilities = new(
        Streaming: true,
        SupportsCancellation: true,
        SupportsIsolatedWorktree: true,
        SupportedModes: FlowDeckModelAllowlist.AllowedSlice5Modes);

    private readonly CodexExecTurnAdapterOptions _options;

    public CodexExecTurnAdapter(CodexExecTurnAdapterOptions? options = null)
    {
        _options = options ?? new CodexExecTurnAdapterOptions();
    }

    public string AdapterId => DefaultAdapterId;

    public string Family => "openai";

    public AgentTurnCapabilities Capabilities => StaticCapabilities;

    public static IReadOnlyList<string> BuildCliArguments(string allowlistedModel = "gpt-6.2-sol") =>
    [
        "exec",
        "--json",
        "--sandbox",
        "read-only",
        "-m",
        allowlistedModel,
        "-",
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
        var modelSpec = FlowDeckModelAllowlist.EnsureAllowedForCodexCli(request.Model);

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
            ?? throw new InvalidOperationException($"Failed to start Codex CLI process '{startInfo.FileName}'.");

        using var killRegistration = cancellationToken.Register(
            static state => FlowDeckProcessEnvironmentScrubber.TryKillProcessTree((Process?)state),
            process);

        var summaryBuilder = new StringBuilder();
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

                var parsedEvent = ParseJsonlLine(line, ref lastErrorDetail);
                if (!string.IsNullOrEmpty(parsedEvent.TextDelta))
                {
                    if (summaryBuilder.Length > 0 && !summaryBuilder.ToString().EndsWith('\n'))
                    {
                        summaryBuilder.AppendLine();
                    }

                    summaryBuilder.Append(parsedEvent.TextDelta);
                }

                await onEvent(parsedEvent, cancellationToken).ConfigureAwait(false);
            }

            await writeStdinTask.ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
            var summary = summaryBuilder.ToString();

            if (process.ExitCode == 0)
            {
                return new AgentTurnResult(
                    Status: "completed",
                    ExitCode: 0,
                    SummaryMarkdown: summary);
            }

            var errMsg = !string.IsNullOrEmpty(stderr)
                ? stderr
                : lastErrorDetail ?? $"Codex CLI exited with code {process.ExitCode}.";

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

    internal static AgentTurnEvent ParseJsonlLine(string rawLine, ref string? lastErrorDetail)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return CreateMalformedLineError(rawLine);
            }

            var rawType = TryGetString(root, "type")?.Trim().ToLowerInvariant() ?? "status";
            switch (rawType)
            {
                case "text_delta":
                {
                    var text = TryGetString(root, "text") ?? TryGetString(root, "delta") ?? string.Empty;
                    return new AgentTurnEvent("text_delta", rawLine, text);
                }

                case "tool_call":
                    return new AgentTurnEvent("tool_call", rawLine);

                case "tool_result":
                    return new AgentTurnEvent("tool_result", rawLine);

                case "diff":
                    return new AgentTurnEvent("diff", rawLine);

                case "item.started":
                case "item.updated":
                case "item.completed":
                    return ParseCodexItemEvent(root, rawType, rawLine);

                case "turn.failed":
                case "error":
                    lastErrorDetail = TryGetNestedErrorMessage(root) ?? rawLine;
                    return new AgentTurnEvent("error", rawLine);

                default:
                    return new AgentTurnEvent("status", rawLine);
            }
        }
        catch (JsonException)
        {
            return CreateMalformedLineError(rawLine);
        }
    }

    private static AgentTurnEvent ParseCodexItemEvent(JsonElement root, string outerType, string rawLine)
    {
        if (!root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
        {
            return new AgentTurnEvent("status", rawLine);
        }

        var itemType = TryGetString(item, "type")?.Trim().ToLowerInvariant() ?? string.Empty;
        var isCompleted = string.Equals(outerType, "item.completed", StringComparison.Ordinal);

        if (itemType is "agent_message" or "message" or "assistant_message")
        {
            var text = TryGetString(item, "text") ?? string.Empty;
            return isCompleted || !string.IsNullOrEmpty(text)
                ? new AgentTurnEvent("text_delta", rawLine, text)
                : new AgentTurnEvent("status", rawLine);
        }

        if (itemType is "command_execution" or "mcp_tool_call" or "tool_call" or "file_search" or "web_search")
        {
            return new AgentTurnEvent(isCompleted ? "tool_result" : "tool_call", rawLine);
        }

        if (itemType is "file_change")
        {
            return new AgentTurnEvent("diff", rawLine);
        }

        if (itemType is "error")
        {
            return new AgentTurnEvent("error", rawLine);
        }

        return new AgentTurnEvent("status", rawLine);
    }

    private static string? TryGetNestedErrorMessage(JsonElement root)
    {
        if (root.TryGetProperty("error", out var errProp))
        {
            if (errProp.ValueKind == JsonValueKind.String)
            {
                return errProp.GetString();
            }

            if (errProp.ValueKind == JsonValueKind.Object &&
                errProp.TryGetProperty("message", out var nestedMsg) &&
                nestedMsg.ValueKind == JsonValueKind.String)
            {
                return nestedMsg.GetString();
            }
        }

        return TryGetString(root, "message");
    }

    private static AgentTurnEvent CreateMalformedLineError(string rawLine)
    {
        var preview = rawLine.Length <= MaxRawErrorLineChars ? rawLine : rawLine[..MaxRawErrorLineChars];
        var payload = JsonSerializer.Serialize(new
        {
            error = "Malformed JSONL line emitted by Codex CLI.",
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

        var fromEnv = AgentsFlowEnvironment.GetVariable(CodexExeEnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        return "codex";
    }
}
