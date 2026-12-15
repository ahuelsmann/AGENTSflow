using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGptMcpGateway.Domain;

namespace ChatGptMcpGateway.Infrastructure;

internal static class JsonMailboxStatePersistence
{
    private const string MailboxFileName = "mailbox-state.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static MailboxStateDocument CloneState(MailboxStateDocument source)
    {
        var copy = new MailboxStateDocument();
        copy.Messages.AddRange(source.Messages);
        foreach (var kvp in source.IdempotencyIndex)
        {
            copy.IdempotencyIndex[kvp.Key] = kvp.Value;
        }

        return copy;
    }

    public static void EnforceRetention(MailboxStateDocument state, int maxStoredMessages)
    {
        while (state.Messages.Count > maxStoredMessages)
        {
            var evictIndex = state.Messages.FindIndex(static m => m.IsAcked);
            if (evictIndex < 0)
            {
                evictIndex = 0;
            }

            var evicted = state.Messages[evictIndex];
            state.Messages.RemoveAt(evictIndex);

            var indexKeysToRemove = state.IdempotencyIndex
                .Where(kvp => string.Equals(kvp.Value, evicted.MessageId, StringComparison.Ordinal))
                .Select(static kvp => kvp.Key)
                .ToList();
            foreach (var key in indexKeysToRemove)
            {
                state.IdempotencyIndex.Remove(key);
            }
        }
    }

    public static async Task<MailboxStateDocument> LoadAsync(
        string storageDirectory,
        CancellationToken cancellationToken)
    {
        var filePath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, MailboxFileName);
        if (!File.Exists(filePath))
        {
            return new MailboxStateDocument();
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
            var loaded = await JsonSerializer.DeserializeAsync<MailboxStateDocument>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);

            if (loaded is null)
            {
                throw new InvalidDataException($"Mailbox state file '{filePath}' deserialized to null.");
            }

            if (loaded.Messages.Count > 0 && loaded.IdempotencyIndex.Count == 0)
            {
                throw new InvalidDataException($"Mailbox state file '{filePath}' is missing required idempotencyIndex.");
            }

            return loaded;
        }
    }

    public static async Task SaveAsync(
        string storageDirectory,
        MailboxStateDocument state,
        CancellationToken cancellationToken)
    {
        var filePath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, MailboxFileName);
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

        _ = StoragePathGuard.ResolveContainedFilePath(storageDirectory, MailboxFileName);
        var tempFileName = $"{MailboxFileName}.{Guid.NewGuid():N}.tmp";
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
                await JsonSerializer.SerializeAsync(stream, state, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            var finalTempPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempFileName);
            var finalTargetPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, MailboxFileName);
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

    internal sealed class MailboxStateDocument
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<AdvisoryMessage> Messages { get; } = [];

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public Dictionary<string, string> IdempotencyIndex { get; } = new(StringComparer.Ordinal);
    }
}
