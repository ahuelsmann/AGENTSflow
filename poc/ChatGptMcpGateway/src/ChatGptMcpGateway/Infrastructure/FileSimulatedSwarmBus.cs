using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Infrastructure;

internal sealed class FileSimulatedSwarmBus : ISimulatedSwarmBus, IDisposable
{
    private const string CommitsFileName = "simulated-swarmbus-commits.json";
    private const string CommitsLockFileName = "simulated-swarmbus-commits.lock";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _storageDirectory;
    private readonly int _maxStoredCommits;
    private readonly TimeProvider _timeProvider;
    private readonly Action? _beforeCommitMoveHook;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public FileSimulatedSwarmBus(IOptions<GatewayOptions> options, TimeProvider? timeProvider = null)
        : this(options, timeProvider, beforeCommitMoveHook: null)
    {
    }

    internal FileSimulatedSwarmBus(
        IOptions<GatewayOptions> options,
        TimeProvider? timeProvider,
        Action? beforeCommitMoveHook)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Value.StorageDirectory))
        {
            throw new InvalidOperationException("Gateway:StorageDirectory must not be empty.");
        }

        _storageDirectory = options.Value.StorageDirectory;
        _maxStoredCommits = Math.Max(1, options.Value.MaxStoredCommits);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _beforeCommitMoveHook = beforeCommitMoveHook;
    }

    public async Task<SimulatedBusCommitResult> CommitAckAsync(
        SimulatedBusAckRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_storageDirectory, CommitsLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var filePath = StoragePathGuard.ResolveContainedFilePath(_storageDirectory, CommitsFileName);
                var currentCommits = await LoadCommitsUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);

                var existing = currentCommits.FirstOrDefault(c =>
                    string.Equals(c.MessageId, request.MessageId, StringComparison.Ordinal) &&
                    string.Equals(c.Recipient, request.Recipient, StringComparison.Ordinal));

                if (existing is not null)
                {
                    return new SimulatedBusCommitResult(
                        Committed: true,
                        CommitId: existing.CommitId,
                        CommittedAtUtc: existing.CommittedAtUtc,
                        FailureReason: null);
                }

                var committedAt = _timeProvider.GetUtcNow();
                var commitRecord = new SimulatedBusCommitRecord(
                    CommitId: ComputeDeterministicCommitId(request.MessageId, request.Recipient),
                    MessageId: request.MessageId,
                    Recipient: request.Recipient,
                    Sender: request.Sender,
                    CommittedAtUtc: committedAt);

                var updatedCommits = new List<SimulatedBusCommitRecord>(currentCommits) { commitRecord };
                while (updatedCommits.Count > _maxStoredCommits)
                {
                    updatedCommits.RemoveAt(0);
                }

                await SaveCommitsUnlockedAsync(_storageDirectory, filePath, updatedCommits, _beforeCommitMoveHook, cancellationToken)
                    .ConfigureAwait(false);

                return new SimulatedBusCommitResult(
                    Committed: true,
                    CommitId: commitRecord.CommitId,
                    CommittedAtUtc: commitRecord.CommittedAtUtc,
                    FailureReason: null);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SimulatedBusCommitRecord>> GetCommittedAcksAsync(
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_storageDirectory, CommitsLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var filePath = StoragePathGuard.ResolveContainedFilePath(_storageDirectory, CommitsFileName);
                var commits = await LoadCommitsUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);
                return commits.ToList();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private static string ComputeDeterministicCommitId(string messageId, string recipient)
    {
        var canonical = $"{messageId.Length}:{messageId}|{recipient.Length}:{recipient}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"simbus_{Convert.ToHexStringLower(hash)[..32]}";
    }

    private static async Task<List<SimulatedBusCommitRecord>> LoadCommitsUnlockedAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return [];
        }

        var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            var loaded = await JsonSerializer.DeserializeAsync<List<SimulatedBusCommitRecord>>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);

            return loaded ?? throw new InvalidDataException($"Simulated SwarmBus commit file '{filePath}' deserialized to null.");
        }
    }

    private static async Task SaveCommitsUnlockedAsync(
        string storageDirectory,
        string filePath,
        List<SimulatedBusCommitRecord> commits,
        Action? beforeCommitMoveHook,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        _ = StoragePathGuard.ResolveContainedFilePath(storageDirectory, CommitsFileName);
        var tempFileName = $"{CommitsFileName}.{Guid.NewGuid():N}.tmp";
        var tempPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempFileName);

        try
        {
            var stream = OperatingSystem.IsWindows()
                ? new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    useAsync: true)
                : new FileStream(
                    tempPath,
                    new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew,
                        Access = FileAccess.Write,
                        Share = FileShare.None,
                        BufferSize = 4096,
                        Options = FileOptions.Asynchronous,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    });
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, commits, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            beforeCommitMoveHook?.Invoke();

            var finalTempPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempFileName);
            var finalTargetPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, CommitsFileName);
            File.Move(finalTempPath, finalTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                var safeCleanupPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempFileName);
                if (File.Exists(safeCleanupPath))
                {
                    File.Delete(safeCleanupPath);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // Fail closed on path inspection/cleanup errors; preserve original write exception.
            }

            throw;
        }
    }
}
