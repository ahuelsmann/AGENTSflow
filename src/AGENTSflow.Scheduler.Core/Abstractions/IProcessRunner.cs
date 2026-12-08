namespace AGENTSflow.Scheduler.Core.Abstractions;

/// <summary>
/// Result of executing an external CLI command without shell interpolation.
/// </summary>
public sealed record ProcessRunResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut = false,
    bool NotFound = false)
{
    public bool Succeeded => !TimedOut && !NotFound && ExitCode == 0;
}

/// <summary>
/// Injectable process execution abstraction for zero-token local CLI checks (such as <c>git</c>).
/// </summary>
public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}
