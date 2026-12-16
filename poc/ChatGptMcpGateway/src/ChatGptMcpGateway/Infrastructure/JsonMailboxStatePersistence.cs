using System.Text.Json;
using System.Text.Json.Serialization;
using ChatGptMcpGateway.Domain;

namespace ChatGptMcpGateway.Infrastructure;

internal static class JsonMailboxStatePersistence
{
    public const int CurrentSchemaVersion = 1;
    private const string MailboxFileName = "mailbox-state.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static MailboxStateDocument CloneState(MailboxStateDocument source)
    {
        var copy = new MailboxStateDocument
        {
            SchemaVersion = source.SchemaVersion,
            HmacKeyId = source.HmacKeyId,
        };
        copy.Messages.AddRange(source.Messages);
        foreach (var kvp in source.IdempotencyIndex)
        {
            copy.IdempotencyIndex[kvp.Key] = kvp.Value;
        }

        return copy;
    }

    public static bool TryMakeCapacityForNewMessage(MailboxStateDocument state, int maxStoredMessages)
    {
        while (state.Messages.Count >= maxStoredMessages)
        {
            var evictIndex = state.Messages.FindIndex(static m => m.IsAcked);
            if (evictIndex < 0)
            {
                // Never evict open (un-acked) messages.
                return false;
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

        return true;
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
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            ValidateRootSchema(doc.RootElement, filePath);

            var loaded = doc.RootElement.Deserialize<MailboxStateDocument>(JsonOptions);
            if (loaded is null || loaded.SchemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException("Mailbox state document failed schema validation.");
            }

            if (loaded.Messages.Any(static m => m is null))
            {
                throw new InvalidDataException("Mailbox state document contains null message entry.");
            }

            if (loaded.Messages.Count > 0 && loaded.IdempotencyIndex.Count == 0)
            {
                throw new InvalidDataException("Mailbox state document is missing required idempotencyIndex entries.");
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

    private static void ValidateRootSchema(JsonElement root, string filePath)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Mailbox state file '{filePath}' must be a JSON object.");
        }

        if (!root.TryGetProperty("schemaVersion", out var versionProp) ||
            versionProp.ValueKind != JsonValueKind.Number ||
            !versionProp.TryGetInt32(out var version) ||
            version != CurrentSchemaVersion)
        {
            throw new InvalidDataException("Mailbox state file has missing or unsupported schemaVersion.");
        }

        if (!root.TryGetProperty("messages", out var messagesProp) ||
            messagesProp.ValueKind != JsonValueKind.Array ||
            !root.TryGetProperty("idempotencyIndex", out var indexProp) ||
            indexProp.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Mailbox state file is missing required 'messages' or 'idempotencyIndex' property.");
        }
    }

    internal sealed class MailboxStateDocument
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        public string? HmacKeyId { get; set; }

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<AdvisoryMessage> Messages { get; } = [];

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public Dictionary<string, string> IdempotencyIndex { get; } = new(StringComparer.Ordinal);
    }
}
