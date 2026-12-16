using System.Security.Cryptography;
using System.Text;
using ChatGptMcpGateway.Configuration;

namespace ChatGptMcpGateway.Infrastructure;

internal static class IdempotencyHmacProvider
{
    private const string HmacKeyFileName = "idempotency-hmac.key";
    private const string HmacLockFileName = "idempotency-hmac.lock";

    public static async Task<byte[]> GetOrCreateKeyAsync(
        GatewayOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.IdempotencyHmacKey))
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(options.IdempotencyHmacKey.Trim()));
        }

        var fileLock = await StorageFileLock.AcquireAsync(options.StorageDirectory, HmacLockFileName, cancellationToken)
            .ConfigureAwait(false);
        await using (fileLock.ConfigureAwait(false))
        {
            var keyPath = StoragePathGuard.ResolveContainedFilePath(options.StorageDirectory, HmacKeyFileName);
            if (File.Exists(keyPath))
            {
                var existing = await File.ReadAllBytesAsync(keyPath, cancellationToken).ConfigureAwait(false);
                if (existing.Length != 32)
                {
                    throw new InvalidDataException("Persisted idempotency HMAC key file has invalid length.");
                }

                return existing;
            }

            var generated = RandomNumberGenerator.GetBytes(32);
            var tempName = $"{HmacKeyFileName}.{Guid.NewGuid():N}.tmp";
            var tempPath = StoragePathGuard.ResolveContainedFilePath(options.StorageDirectory, tempName);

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

                var finalTemp = StoragePathGuard.ResolveContainedFilePath(options.StorageDirectory, tempName);
                var finalTarget = StoragePathGuard.ResolveContainedFilePath(options.StorageDirectory, HmacKeyFileName);
                File.Move(finalTemp, finalTarget, overwrite: false);
                return generated;
            }
            catch
            {
                try
                {
                    var safeCleanup = StoragePathGuard.ResolveContainedFilePath(options.StorageDirectory, tempName);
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

    public static string ComputeHmacHex(byte[] key, string input)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(input);

        var bytes = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
