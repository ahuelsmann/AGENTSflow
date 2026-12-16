using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Infrastructure;

internal sealed class FileSimulatedSwarmBus : ISimulatedSwarmBus, IDisposable
{
    private const int CurrentSchemaVersion = 1;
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

    public async Task<SimulatedBusDeliveryResult> RecordAdvisoryAcceptedAsync(
        SimulatedBusSendRequest request,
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
                var ledger = await LoadLedgerUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);

                var existing = ledger.Deliveries.FirstOrDefault(d =>
                    string.Equals(d.MessageId, request.MessageId, StringComparison.Ordinal) &&
                    string.Equals(d.Recipient, request.Recipient, StringComparison.Ordinal));

                if (existing is not null)
                {
                    return new SimulatedBusDeliveryResult(
                        Accepted: true,
                        DeliveryId: existing.DeliveryId,
                        DeliveryState: existing.DeliveryState,
                        AcceptedAtUtc: existing.AcceptedAtUtc,
                        FailureReason: null);
                }

                var acceptedAt = _timeProvider.GetUtcNow();
                var deliveryRecord = new SimulatedBusDeliveryRecord(
                    DeliveryId: ComputeDeterministicId("simsend", request.MessageId, request.Recipient),
                    MessageId: request.MessageId,
                    Recipient: request.Recipient,
                    Sender: request.Sender,
                    DeliveryState: "accepted",
                    AcceptedAtUtc: acceptedAt);

                var updated = CloneLedger(ledger);
                updated.Deliveries.Add(deliveryRecord);
                while (updated.Deliveries.Count > _maxStoredCommits)
                {
                    updated.Deliveries.RemoveAt(0);
                }

                await SaveLedgerUnlockedAsync(_storageDirectory, filePath, updated, beforeMoveHook: null, cancellationToken)
                    .ConfigureAwait(false);

                return new SimulatedBusDeliveryResult(
                    Accepted: true,
                    DeliveryId: deliveryRecord.DeliveryId,
                    DeliveryState: deliveryRecord.DeliveryState,
                    AcceptedAtUtc: deliveryRecord.AcceptedAtUtc,
                    FailureReason: null);
            }
        }
        finally
        {
            _gate.Release();
        }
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
                var ledger = await LoadLedgerUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);

                var existing = ledger.AckCommits.FirstOrDefault(c =>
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
                    CommitId: ComputeDeterministicId("simbus", request.MessageId, request.Recipient),
                    MessageId: request.MessageId,
                    Recipient: request.Recipient,
                    Sender: request.Sender,
                    CommittedAtUtc: committedAt);

                var updated = CloneLedger(ledger);
                updated.AckCommits.Add(commitRecord);
                while (updated.AckCommits.Count > _maxStoredCommits)
                {
                    updated.AckCommits.RemoveAt(0);
                }

                await SaveLedgerUnlockedAsync(_storageDirectory, filePath, updated, _beforeCommitMoveHook, cancellationToken)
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
                var ledger = await LoadLedgerUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);
                return ledger.AckCommits.ToList();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<IReadOnlyList<SimulatedBusDeliveryRecord>> GetDeliveriesAsync(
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
                var ledger = await LoadLedgerUnlockedAsync(filePath, cancellationToken).ConfigureAwait(false);
                return ledger.Deliveries.ToList();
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

    private static string ComputeDeterministicId(string prefix, string messageId, string recipient)
    {
        var canonical = $"{messageId.Length}:{messageId}|{recipient.Length}:{recipient}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"{prefix}_{Convert.ToHexStringLower(hash)[..32]}";
    }

    private static SimulatedBusLedgerDocument CloneLedger(SimulatedBusLedgerDocument source)
    {
        var copy = new SimulatedBusLedgerDocument { SchemaVersion = source.SchemaVersion };
        copy.Deliveries.AddRange(source.Deliveries);
        copy.AckCommits.AddRange(source.AckCommits);
        return copy;
    }

    private static async Task<SimulatedBusLedgerDocument> LoadLedgerUnlockedAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return new SimulatedBusLedgerDocument();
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
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("schemaVersion", out var verProp) ||
                verProp.ValueKind != JsonValueKind.Number ||
                !verProp.TryGetInt32(out var ver) ||
                ver != CurrentSchemaVersion ||
                !doc.RootElement.TryGetProperty("deliveries", out var delProp) ||
                delProp.ValueKind != JsonValueKind.Array ||
                !doc.RootElement.TryGetProperty("ackCommits", out var ackProp) ||
                ackProp.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Simulated SwarmBus ledger file failed schema validation.");
            }

            var loaded = doc.RootElement.Deserialize<SimulatedBusLedgerDocument>(JsonOptions);
            return loaded ?? throw new InvalidDataException("Simulated SwarmBus ledger file deserialized to null.");
        }
    }

    private static async Task SaveLedgerUnlockedAsync(
        string storageDirectory,
        string filePath,
        SimulatedBusLedgerDocument ledger,
        Action? beforeMoveHook,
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
                ? new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true)
                : new FileStream(tempPath, new FileStreamOptions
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
                await JsonSerializer.SerializeAsync(stream, ledger, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            beforeMoveHook?.Invoke();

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

    private sealed class SimulatedBusLedgerDocument
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<SimulatedBusDeliveryRecord> Deliveries { get; } = [];

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<SimulatedBusCommitRecord> AckCommits { get; } = [];
    }
}
