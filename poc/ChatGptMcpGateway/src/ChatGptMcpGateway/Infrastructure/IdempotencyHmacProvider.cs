using System.Security.Cryptography;
using System.Text;
using ChatGptMcpGateway.Configuration;

namespace ChatGptMcpGateway.Infrastructure;

internal static class IdempotencyHmacProvider
{
    private const string HmacKeyFileName = "idempotency-hmac.key";
    private const string HmacLockFileName = "idempotency-hmac.lock";

    public static async Task<(byte[] Key, string KeyId)> GetOrValidateKeyAsync(
        GatewayOptions options,
        string? expectedKeyId,
        bool hasExistingMessages,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        byte[] key;
        if (!string.IsNullOrWhiteSpace(options.IdempotencyHmacKey))
        {
            key = SHA256.HashData(Encoding.UTF8.GetBytes(options.IdempotencyHmacKey.Trim()));
        }
        else
        {
            key = await LoadOrCreatePersistedKeyAsync(options.StorageDirectory, hasExistingMessages, cancellationToken)
                .ConfigureAwait(false);
        }

        var actualKeyId = ComputeKeyId(key);
        if (hasExistingMessages && string.IsNullOrEmpty(expectedKeyId))
        {
            throw new InvalidDataException("Existing non-empty mailbox state is missing required hmacKeyId.");
        }

        if (!string.IsNullOrEmpty(expectedKeyId) &&
            !string.Equals(expectedKeyId, actualKeyId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Idempotency HMAC key fingerprint does not match existing mailbox state.");
        }

        return (key, actualKeyId);
    }

    public static string ComputeKeyId(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var digest = SHA256.HashData(key);
        return Convert.ToHexStringLower(digest)[..16];
    }

    public static string ComputeHmacHex(byte[] key, string input)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(input);

        var bytes = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private static async Task<byte[]> LoadOrCreatePersistedKeyAsync(
        string storageDirectory,
        bool hasExistingMessages,
        CancellationToken cancellationToken)
    {
        var fileLock = await StorageFileLock.AcquireAsync(storageDirectory, HmacLockFileName, cancellationToken)
            .ConfigureAwait(false);
        await using (fileLock.ConfigureAwait(false))
        {
            var keyPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, HmacKeyFileName);
            if (File.Exists(keyPath))
            {
                var existing = await File.ReadAllBytesAsync(keyPath, cancellationToken).ConfigureAwait(false);
                if (existing.Length != 32)
                {
                    throw new InvalidDataException("Persisted idempotency HMAC key file has invalid length.");
                }

                return existing;
            }

            if (hasExistingMessages)
            {
                throw new InvalidDataException("Idempotency HMAC key file is missing for existing non-empty mailbox.");
            }

            var generated = RandomNumberGenerator.GetBytes(32);
            var tempName = $"{HmacKeyFileName}.{Guid.NewGuid():N}.tmp";
            var tempPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempName);

            try
            {
                var stream = OperatingSystem.IsWindows()
                    ? new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 32, useAsync: true)
                    : new FileStream(tempPath, new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew,
                        Access = FileAccess.Write,
                        Share = FileShare.None,
                        BufferSize = 32,
                        Options = FileOptions.Asynchronous,
                        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    });
                await using (stream.ConfigureAwait(false))
                {
                    await stream.WriteAsync(generated, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                var finalTemp = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempName);
                var finalTarget = StoragePathGuard.ResolveContainedFilePath(storageDirectory, HmacKeyFileName);
                File.Move(finalTemp, finalTarget, overwrite: false);
                return generated;
            }
            catch
            {
                try
                {
                    var safeCleanup = StoragePathGuard.ResolveContainedFilePath(storageDirectory, tempName);
                    if (File.Exists(safeCleanup))
                    {
                        File.Delete(safeCleanup);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    // Fail closed on cleanup errors; preserve original failure.
                }

                throw;
            }
        }
    }
}
