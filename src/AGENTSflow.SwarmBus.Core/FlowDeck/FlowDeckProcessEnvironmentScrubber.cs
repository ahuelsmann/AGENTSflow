using System.Diagnostics;
using System.Text;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

/// <summary>
/// Scrubs pay-per-token provider API key environment variables from child CLI processes so all sessionless
/// FlowDeck turns remain strictly on flat-rate consumer subscriptions (<c>0 €</c> extra API spend).
/// Also provides BatBadBut-safe child process startup and process-tree termination helpers.
/// </summary>
public static class FlowDeckProcessEnvironmentScrubber
{
    public static readonly IReadOnlyList<string> ScrubbedVariableNames =
    [
        "ANTHROPIC_API_KEY",
        "OPENAI_API_KEY",
        "GEMINI_API_KEY",
        "GOOGLE_API_KEY",
    ];

    private static readonly HashSet<string> ForbiddenNames = new(ScrubbedVariableNames, StringComparer.OrdinalIgnoreCase);

    private static readonly UTF8Encoding Utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    public static bool IsForbiddenApiKeyVariable(string? variableName) =>
        !string.IsNullOrWhiteSpace(variableName) && ForbiddenNames.Contains(variableName.Trim());

    /// <summary>
    /// Removes <c>ANTHROPIC_API_KEY</c>, <c>OPENAI_API_KEY</c>, <c>GEMINI_API_KEY</c>, and <c>GOOGLE_API_KEY</c>
    /// case-insensitively from <paramref name="startInfo"/>'s <see cref="ProcessStartInfo.Environment"/> dictionary.
    /// </summary>
    public static int Scrub(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        return Scrub(startInfo.Environment);
    }

    /// <summary>
    /// Removes all forbidden pay-per-token API key variables case-insensitively from <paramref name="environment"/>.
    /// </summary>
    public static int Scrub(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var matchingKeys = environment.Keys
            .Where(IsForbiddenApiKeyVariable)
            .ToList();

        foreach (var key in matchingKeys)
        {
            environment.Remove(key);
        }

        return matchingKeys.Count;
    }

    /// <summary>
    /// Builds a shell-free, environment-scrubbed <see cref="ProcessStartInfo"/> for an allowlisted CLI binary
    /// (<c>.exe</c>, extensionless Unix executable, <c>.mjs</c> via <c>node</c>, or <c>.dll</c> via <c>dotnet</c>),
    /// rejecting unsafe shell batch wrappers (<c>.cmd</c>, <c>.bat</c>, <c>.ps1</c>, <c>.sh</c>).
    /// </summary>
    internal static ProcessStartInfo CreateSafeCliStartInfo(
        string executableOrScriptPath,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string?>? extraEnvironment = null)
    {
        if (string.IsNullOrWhiteSpace(executableOrScriptPath) ||
            executableOrScriptPath.Contains('\0', StringComparison.Ordinal))
        {
            throw new InvalidOperationException("CLI executable path must not be empty or contain NUL.");
        }

        var trimmedExe = executableOrScriptPath.Trim();
        var extension = Path.GetExtension(trimmedExe);
        if (!IsAllowedCliExecutable(trimmedExe, extension))
        {
            throw new InvalidOperationException(
                $"Refusing unsafe CLI executable extension '{extension}' for '{trimmedExe}'.");
        }

        string hostFileName;
        string? leadingScriptArg = null;
        if (string.Equals(extension, ".mjs", StringComparison.OrdinalIgnoreCase))
        {
            hostFileName = "node";
            leadingScriptArg = trimmedExe;
        }
        else if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
        {
            hostFileName = ResolveDotnetHostExecutable();
            leadingScriptArg = trimmedExe;
        }
        else
        {
            hostFileName = trimmedExe;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = hostFileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8WithoutBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (leadingScriptArg is not null)
        {
            startInfo.ArgumentList.Add(leadingScriptArg);
        }

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    startInfo.Environment[key] = value;
                }
            }
        }

        // Always scrub last so even caller-supplied extraEnvironment cannot smuggle pay-per-token API keys.
        Scrub(startInfo);
        return startInfo;
    }

    internal static async Task WritePromptAndCloseStdinAsync(
        Process process,
        string promptMarkdown,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!string.IsNullOrEmpty(promptMarkdown))
            {
                await process.StandardInput.WriteAsync(promptMarkdown.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Child process closed stdin early before consuming full input; stdout/stderr + exit code capture the reason.
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Ignore close race on exited child process.
            }
        }
    }

    internal static void TryKillProcessTree(Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // Process already exited or OS handle closed concurrently.
        }
    }

    internal static async Task<(int ExitCode, string Stderr)> RunCliProcessAsync(
        ProcessStartInfo startInfo,
        string cliDisplayName,
        string promptMarkdown,
        Func<string, CancellationToken, ValueTask> onStdoutLine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(onStdoutLine);
        cancellationToken.ThrowIfCancellationRequested();

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {cliDisplayName} CLI process '{startInfo.FileName}'.");

        using var killRegistration = cancellationToken.Register(
            static state => TryKillProcessTree((Process?)state),
            process);

        try
        {
            var writeStdinTask = WritePromptAndCloseStdinAsync(
                process,
                promptMarkdown,
                cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await onStdoutLine(line, cancellationToken).ConfigureAwait(false);
            }

            // Re-check cancellation after EOF and WaitForExitAsync: killing the process tree can close
            // stdout with EOF and mark HasExited=true before ReadLineAsync/WaitForExitAsync observes ct.
            cancellationToken.ThrowIfCancellationRequested();
            await writeStdinTask.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
            cancellationToken.ThrowIfCancellationRequested();

            return (process.ExitCode, stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            throw;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException && cancellationToken.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            TryKillProcessTree(process);
        }
    }

    private static bool IsAllowedCliExecutable(string executablePath, string extension)
    {
        if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".mjs", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(extension))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        // Allow bare command names ("claude", "codex") when resolved via OS CreateProcess without a shell,
        // while still rejecting any path bearing a batch/script extension.
        return executablePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0;
    }

    private static string ResolveDotnetHostExecutable()
    {
        var currentProcess = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentProcess))
        {
            var leaf = Path.GetFileNameWithoutExtension(currentProcess);
            if (string.Equals(leaf, "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return currentProcess;
            }
        }

        return OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    }
}
