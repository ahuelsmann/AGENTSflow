using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Wake;

/// <summary>
/// Codex wake adapter supporting live steering via Codex App-Server (<c>turn/steer</c> / <c>turn/start</c>)
/// with automatic fallback to <c>codex.exe queue</c> when <c>AGENTSFLOW_CODEX_APP_SERVER_URL</c> is unset.
/// </summary>
public sealed partial class CodexWakeDispatcher
{
    public const string AppServerUrlEnvVar = "AGENTSFLOW_CODEX_APP_SERVER_URL";
    public const string CodexExeEnvVar = "AGENTSFLOW_CODEX_EXE";
    public const string CodexThreadIdEnvVar = "AGENTSFLOW_CODEX_THREAD_ID";

    private readonly CodexWakeDispatcherOptions _options;
    private readonly ConcurrentDictionary<string, string> _activeTurnIds = new(StringComparer.OrdinalIgnoreCase);

    public CodexWakeDispatcher(CodexWakeDispatcherOptions? options = null)
    {
        _options = options ?? new CodexWakeDispatcherOptions();
    }

    /// <summary>
    /// Creates a <see cref="Store.SwarmBusStoreOptions.WakeDispatcher"/>-compatible delegate.
    /// </summary>
    public Func<SwarmWakeContext, CancellationToken, Task<SwarmWakeResult>> CreateWakeDelegate() =>
        async (context, cancellationToken) =>
        {
            var outcome = await DispatchAsync(context, cancellationToken).ConfigureAwait(false);
            var attempted = !string.Equals(outcome.Reason, "codex_exe_not_found", StringComparison.Ordinal) &&
                            !string.Equals(outcome.Reason, "no_thread_id", StringComparison.Ordinal);
            return new SwarmWakeResult(
                Attempted: attempted,
                Ok: outcome.Ok,
                Target: context.Recipient,
                ThreadId: outcome.ThreadId,
                Reason: outcome.Ok ? outcome.DeliveryMode : outcome.Reason ?? outcome.DeliveryMode,
                Error: outcome.Error);
        };

    /// <summary>
    /// Seeds or clears the tracked active turn ID for <paramref name="threadId"/>.
    /// </summary>
    public void SetActiveTurnId(string threadId, string? turnId)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return;
        }

        var normalizedThread = threadId.Trim();
        if (string.IsNullOrWhiteSpace(turnId))
        {
            _activeTurnIds.TryRemove(normalizedThread, out _);
        }
        else
        {
            _activeTurnIds[normalizedThread] = turnId.Trim();
        }
    }

    /// <summary>
    /// Returns the currently tracked active turn ID for <paramref name="threadId"/>, if any.
    /// </summary>
    public string? GetActiveTurnId(string threadId) =>
        !string.IsNullOrWhiteSpace(threadId) && _activeTurnIds.TryGetValue(threadId.Trim(), out var turnId)
            ? turnId
            : null;

    /// <summary>
    /// Dispatches a wake message to Codex via App-Server live steering or <c>codex.exe queue</c> fallback.
    /// </summary>
    public async Task<CodexWakeDeliveryOutcome> DispatchAsync(SwarmWakeContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var threadId = ResolveThreadId(context.CodexThreadId);
        if (string.IsNullOrWhiteSpace(threadId))
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "none",
                ThreadId: string.Empty,
                Reason: "no_thread_id",
                Error: "No Codex thread ID configured.");
        }

        var rawAppServerUrl = ResolveAppServerUrl();

        if (!string.IsNullOrWhiteSpace(rawAppServerUrl) || _options.SessionFactory is not null)
        {
            return await DispatchViaAppServerAsync(rawAppServerUrl, threadId, context, cancellationToken).ConfigureAwait(false);
        }

        return await DispatchViaCliQueueAsync(threadId, context.FormattedMessage, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CodexWakeDeliveryOutcome> DispatchViaAppServerAsync(
        string? rawAppServerUrl,
        string threadId,
        SwarmWakeContext context,
        CancellationToken cancellationToken)
    {
        Uri serverUri;
        if (!string.IsNullOrWhiteSpace(rawAppServerUrl))
        {
            if (!Uri.TryCreate(rawAppServerUrl, UriKind.Absolute, out var parsed))
            {
                return new CodexWakeDeliveryOutcome(
                    Ok: false,
                    DeliveryMode: "start",
                    ThreadId: threadId,
                    Reason: "invalid_app_server_url",
                    Error: $"Invalid {AppServerUrlEnvVar} URI: '{rawAppServerUrl}'.");
            }

            serverUri = parsed;
        }
        else
        {
            serverUri = new Uri("ws://127.0.0.1:0");
        }

        var factory = _options.SessionFactory ?? (static (uri, ct) => ConnectDefaultSessionAsync(uri, ct));
        var clientUserMessageId = $"swarmbus-{context.MessageId}";

        try
        {
            await using var session = await factory(serverUri, cancellationToken).ConfigureAwait(false);
            await session.InitializeAsync(cancellationToken).ConfigureAwait(false);

            var resumedTurnId = await session.ResumeThreadAsync(threadId, cancellationToken).ConfigureAwait(false);
            var activeTurnId = !string.IsNullOrWhiteSpace(resumedTurnId)
                ? resumedTurnId.Trim()
                : GetActiveTurnId(threadId);

            if (!string.IsNullOrWhiteSpace(activeTurnId))
            {
                _activeTurnIds[threadId] = activeTurnId;
                try
                {
                    var steeredTurnId = await session.SteerTurnAsync(
                        threadId,
                        activeTurnId,
                        context.FormattedMessage,
                        clientUserMessageId,
                        cancellationToken).ConfigureAwait(false);

                    var effectiveTurnId = string.IsNullOrWhiteSpace(steeredTurnId) ? activeTurnId : steeredTurnId.Trim();
                    _activeTurnIds[threadId] = effectiveTurnId;
                    return new CodexWakeDeliveryOutcome(
                        Ok: true,
                        DeliveryMode: "steer",
                        ThreadId: threadId,
                        TurnId: effectiveTurnId);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsTurnStateMismatchException(ex))
                {
                    // Active turn completed concurrently or does not exist; clear tracked turn and fall back to turn/start.
                    _activeTurnIds.TryRemove(threadId, out _);
                }
            }

            var startedTurnId = await session.StartTurnAsync(
                threadId,
                context.FormattedMessage,
                clientUserMessageId,
                cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(startedTurnId))
            {
                _activeTurnIds[threadId] = startedTurnId.Trim();
            }

            return new CodexWakeDeliveryOutcome(
                Ok: true,
                DeliveryMode: "start",
                ThreadId: threadId,
                TurnId: string.IsNullOrWhiteSpace(startedTurnId) ? null : startedTurnId.Trim());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "start",
                ThreadId: threadId,
                Reason: "app_server_error",
                Error: ex.Message);
        }
    }

    private async Task<CodexWakeDeliveryOutcome> DispatchViaCliQueueAsync(
        string threadId,
        string formattedMessage,
        CancellationToken cancellationToken)
    {
        var codexExe = ResolveCodexExecutablePath();
        if (!File.Exists(codexExe))
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "cli-queue",
                ThreadId: threadId,
                Reason: "codex_exe_not_found",
                Error: $"Codex executable not found: {codexExe}");
        }

        var timeout = _options.CliTimeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(6) : _options.CliTimeout;
        var request = new CodexCliRequest(codexExe, threadId, formattedMessage, timeout);
        var runner = _options.CliRunner ?? RunProcessCliAsync;

        try
        {
            var result = await runner(request, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode == 0)
            {
                return new CodexWakeDeliveryOutcome(
                    Ok: true,
                    DeliveryMode: "cli-queue",
                    ThreadId: threadId);
            }

            var detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"codex queue exited with code {result.ExitCode}."
                : result.StandardError.Trim();
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "cli-queue",
                ThreadId: threadId,
                Reason: "cli_exit_nonzero",
                Error: detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException ex)
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "cli-queue",
                ThreadId: threadId,
                Reason: "timeout",
                Error: ex.Message);
        }
        catch (InvalidOperationException ex) when (!IsAllowedCliExecutable(codexExe))
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "cli-queue",
                ThreadId: threadId,
                Reason: "unsafe_executable",
                Error: ex.Message);
        }
        catch (Exception ex)
        {
            return new CodexWakeDeliveryOutcome(
                Ok: false,
                DeliveryMode: "cli-queue",
                ThreadId: threadId,
                Reason: "cli_error",
                Error: ex.Message);
        }
    }

    private static async Task<ICodexAppServerSession> ConnectDefaultSessionAsync(Uri uri, CancellationToken cancellationToken) =>
        await WebSocketCodexAppServerSession.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);

    private static bool IsAllowedCliExecutable(string executablePath)
    {
        var ext = Path.GetExtension(executablePath);
        if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".mjs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !OperatingSystem.IsWindows() && string.IsNullOrEmpty(ext);
    }

    private static bool IsTurnStateMismatchException(Exception ex)
    {
        if (ex is OperationCanceledException or WebSocketException or IOException)
        {
            return false;
        }

        var message = ex.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        const string steerPrefix = "Codex App-Server 'turn/steer' failed:";
        if (message.StartsWith(steerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            message = message[steerPrefix.Length..];
        }

        return message.Contains("turn", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("active", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("expectedTurnId", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("steerable", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("mismatch", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("not found", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<CodexCliResult> RunProcessCliAsync(CodexCliRequest request, CancellationToken cancellationToken)
    {
        if (!IsAllowedCliExecutable(request.ExecutablePath))
        {
            var ext = Path.GetExtension(request.ExecutablePath);
            throw new InvalidOperationException(
                $"Refusing unsafe Codex CLI executable extension '{ext}' for '{request.ExecutablePath}'. Only .exe{(OperatingSystem.IsWindows() ? string.Empty : ", extensionless binaries,")} or .mjs scripts are allowed.");
        }

        var isNodeScript = string.Equals(Path.GetExtension(request.ExecutablePath), ".mjs", StringComparison.OrdinalIgnoreCase);
        var startInfo = new ProcessStartInfo
        {
            FileName = isNodeScript ? "node" : request.ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (isNodeScript)
        {
            startInfo.ArgumentList.Add(request.ExecutablePath);
        }

        startInfo.ArgumentList.Add("queue");
        startInfo.ArgumentList.Add("--thread");
        startInfo.ArgumentList.Add(request.ThreadId);
        startInfo.ArgumentList.Add("--message");
        startInfo.ArgumentList.Add(request.Message);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start Codex CLI process '{startInfo.FileName}'.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(request.Timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"Codex CLI queue timed out after {request.Timeout.TotalSeconds:0.##}s.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CodexCliResult(process.ExitCode, stdout, stderr);
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }

    private string? ResolveAppServerUrl()
    {
        if (!string.IsNullOrWhiteSpace(_options.AppServerUrl))
        {
            return _options.AppServerUrl.Trim();
        }

        var env = AgentsFlowEnvironment.GetVariable(AppServerUrlEnvVar);
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    private string ResolveCodexExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_options.CodexExecutablePath))
        {
            return _options.CodexExecutablePath.Trim();
        }

        var env = AgentsFlowEnvironment.GetVariable(CodexExeEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex",
            ".sandbox-bin",
            "codex.exe");
    }

    private string? ResolveThreadId(string? overrideThreadId)
    {
        if (!string.IsNullOrWhiteSpace(overrideThreadId))
        {
            return overrideThreadId.Trim();
        }

        var env = AgentsFlowEnvironment.GetVariable(CodexThreadIdEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        return string.IsNullOrWhiteSpace(_options.DefaultThreadId)
            ? null
            : _options.DefaultThreadId.Trim();
    }
}
