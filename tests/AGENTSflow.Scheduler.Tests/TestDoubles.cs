using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Scheduler.Core.Abstractions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Scheduler.Tests;

internal sealed class TempSchedulerFixture : IDisposable
{
    public string RootPath { get; }

    public string DbPath { get; }

    public TempSchedulerFixture()
    {
        RootPath = Path.Combine(Path.GetTempPath(), $"agentsflow-sched-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootPath);
        DbPath = Path.Combine(RootPath, "swarm-bus-v2.db");
    }

    public string CreateWorkspaceDir(
        string name,
        string? changelogContent = null,
        string? propsContent = null,
        string? readmeContent = "# Sample Workspace\n",
        bool createDocsDir = true)
    {
        var dir = Path.Combine(RootPath, name);
        Directory.CreateDirectory(dir);
        if (changelogContent is not null)
        {
            File.WriteAllText(Path.Combine(dir, "CHANGELOG.md"), changelogContent);
        }

        if (propsContent is not null)
        {
            File.WriteAllText(Path.Combine(dir, "Directory.Build.props"), propsContent);
        }

        if (readmeContent is not null)
        {
            File.WriteAllText(Path.Combine(dir, "README.md"), readmeContent);
        }

        if (createDocsDir)
        {
            Directory.CreateDirectory(Path.Combine(dir, "docs"));
        }

        return dir;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient SQLite lock on temp dir cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore transient file handle lock on temp dir cleanup.
        }
    }
}

internal sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
{
    private DateTimeOffset _utcNow = initialUtc;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}

internal sealed class FakeProcessRunner(
    Func<string, IReadOnlyList<string>, ProcessRunResult> handler) : IProcessRunner
{
    public List<(string FileName, IReadOnlyList<string> Args)> Calls { get; } = [];

    public Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        Calls.Add((fileName, arguments));
        return Task.FromResult(handler(fileName, arguments));
    }
}

internal sealed class FakeWorkspaceFileSystem : IWorkspaceFileSystem
{
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _files = new(StringComparer.OrdinalIgnoreCase);

    public FakeWorkspaceFileSystem AddDirectory(string path)
    {
        _directories.Add(Normalize(path));
        return this;
    }

    public FakeWorkspaceFileSystem AddFile(string path, params string[] lines)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            _directories.Add(Normalize(dir));
        }

        _files[Normalize(path)] = lines;
        return this;
    }

    public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

    public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

    public bool EntryExists(string path) => FileExists(path) || DirectoryExists(path);

    public bool IsSafeContainedEntry(string workspaceRoot, string targetPath)
    {
        var normRoot = Normalize(workspaceRoot) + "/";
        var normTarget = Normalize(targetPath);
        return (normTarget.Equals(Normalize(workspaceRoot), StringComparison.OrdinalIgnoreCase) ||
                normTarget.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase)) &&
               EntryExists(targetPath);
    }

    public IReadOnlyList<string> ReadLines(string path, int maxLines) =>
        _files.TryGetValue(Normalize(path), out var lines)
            ? [.. lines.Take(maxLines)]
            : [];

    public IReadOnlyList<string> EnumerateMarkdownFiles(string rootDirectory, int maxFiles)
    {
        var normRoot = Normalize(rootDirectory) + "/";
        return _files.Keys
            .Where(k => k.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase) &&
                        k.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .Take(maxFiles)
            .ToList();
    }

    private static string Normalize(string path) =>
        path.Replace('\\', '/').TrimEnd('/');
}

internal sealed class FakeCommandRunner(
    Func<string, IReadOnlyList<string>, CommandResult> handler) : ICommandRunner
{
    public List<(string FileName, IReadOnlyList<string> Args)> Calls { get; } = [];

    public Task<CommandResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        Calls.Add((fileName, arguments));
        return Task.FromResult(handler(fileName, arguments));
    }
}

internal sealed class FakeResolvedPathsProvider(ResolvedDashboardPaths paths) : IResolvedPathsProvider
{
    public ResolvedDashboardPaths GetResolvedPaths() => paths;

    public void Invalidate()
    {
    }
}

internal sealed class SimpleOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
{
    public T CurrentValue { get; set; } = currentValue;

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

internal sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = environmentName;

    public string ApplicationName { get; set; } = "AGENTSflow.Dashboard.Api";

    public string ContentRootPath { get; set; } = Path.GetTempPath();

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

internal sealed class NullLogger<T> : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => false;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
    }
}
