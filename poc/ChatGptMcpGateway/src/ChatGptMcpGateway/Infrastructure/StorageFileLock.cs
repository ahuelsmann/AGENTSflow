namespace ChatGptMcpGateway.Infrastructure;

internal sealed class StorageFileLock : IAsyncDisposable
{
    private readonly FileStream _lockStream;

    private StorageFileLock(FileStream lockStream)
    {
        _lockStream = lockStream;
    }

    public static async Task<StorageFileLock> AcquireAsync(
        string storageDirectory,
        string lockFileName,
        CancellationToken cancellationToken)
    {
        var lockPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, lockFileName);
        if (!OperatingSystem.IsWindows())
        {
            var fullRoot = Path.GetFullPath(storageDirectory);
            Directory.CreateDirectory(fullRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(fullRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            var directory = Path.GetDirectoryName(lockPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        // Re-verify containment after directory creation so no reparse point was introduced.
        lockPath = StoragePathGuard.ResolveContainedFilePath(storageDirectory, lockFileName);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stream = OperatingSystem.IsWindows()
                    ? new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        useAsync: false)
                    : new FileStream(
                        lockPath,
                        new FileStreamOptions
                        {
                            Mode = FileMode.OpenOrCreate,
                            Access = FileAccess.ReadWrite,
                            Share = FileShare.None,
                            BufferSize = 1,
                            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                        });
                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetUnixFileMode(lockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                }

                return new StorageFileLock(stream);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public ValueTask DisposeAsync() => _lockStream.DisposeAsync();
}
