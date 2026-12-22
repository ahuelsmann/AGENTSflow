using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Executes read-only CLI tools safely without shell interpolation.
/// </summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    internal static ProcessStartInfo CreateStartInfo(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string?>? environmentOverrides = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var binaryName = Path.GetFileNameWithoutExtension(fileName);
        if (string.Equals(binaryName, "git", StringComparison.OrdinalIgnoreCase))
        {
            // Prevent inherited hook/shell Git overrides (e.g. GIT_COMMON_DIR, GIT_GRAFT_FILE) from redirecting queries.
            foreach (var envVar in s_gitOverrideEnvVars)
            {
                startInfo.Environment.Remove(envVar);
            }
        }

        if (environmentOverrides is not null)
        {
            foreach (var (key, value) in environmentOverrides)
            {
                if (value is null)
                {
                    startInfo.Environment.Remove(key);
                }
                else
                {
                    startInfo.Environment[key] = value;
                }
            }
        }

        return startInfo;
    }

    private static readonly string[] s_gitOverrideEnvVars =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_COMMON_DIR",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_GRAFT_FILE",
        "GIT_SHALLOW_FILE",
        "GIT_NAMESPACE",
        "GIT_CEILING_DIRECTORIES",
        "GIT_DISCOVERY_ACROSS_FILESYSTEM",
        "GIT_QUARANTINE_PATH",
        "GIT_REPLACE_REF_BASE",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_COUNT"
    ];

    public Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        RunAsync(fileName, arguments, workingDirectory, timeout, environmentOverrides: null, cancellationToken);

    public async Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string?>? environmentOverrides,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(fileName, arguments, workingDirectory, environmentOverrides);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new CommandResult(-1, string.Empty, "Process could not be started.");
            }
        }
        catch (Win32Exception ex)
        {
            return new CommandResult(-1, string.Empty, ex.Message, NotFound: true);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdOut = await stdOutTask.ConfigureAwait(false);
            var stdErr = await stdErrTask.ConfigureAwait(false);
            return new CommandResult(process.ExitCode, stdOut, stdErr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await TryTerminateAndWaitAsync(process).ConfigureAwait(false);
            return new CommandResult(-1, string.Empty, "Command timed out.", TimedOut: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryTerminateAndWaitAsync(process).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task TryTerminateAndWaitAsync(Process process)
    {
        TryKill(process);
        try
        {
            using var exitCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Bound child-exit wait so an unkillable child cannot stall timeout or cancellation propagation.
        }
    }

    private static void TryKill(Process process)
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
            // Ignore cleanup failure when process exits concurrently.
        }
    }
}
