namespace ChatGptMcpGateway.Infrastructure;

internal static class StoragePathGuard
{
    public static string ResolveContainedFilePath(string storageDirectory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory))
        {
            throw new InvalidOperationException("Gateway:StorageDirectory must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            throw new InvalidOperationException($"Invalid storage file name '{fileName}'.");
        }

        var fullRoot = Path.GetFullPath(storageDirectory);
        if (!Path.IsPathFullyQualified(fullRoot))
        {
            throw new InvalidOperationException($"Storage directory '{storageDirectory}' must resolve to a fully qualified path.");
        }

        EnsureNoReparsePointsInPathChain(fullRoot);

        var candidatePath = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        var normalizedRoot = AppendTrailingSeparator(fullRoot);
        if (!candidatePath.StartsWith(normalizedRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Storage file '{candidatePath}' escapes approved root '{fullRoot}'.");
        }

        EnsureFileNotReparsePointFailClosed(candidatePath);
        return candidatePath;
    }

    private static void EnsureNoReparsePointsInPathChain(string fullDirectoryPath)
    {
        var root = Path.GetPathRoot(fullDirectoryPath);
        if (string.IsNullOrEmpty(root))
        {
            throw new InvalidOperationException($"Cannot determine root for path '{fullDirectoryPath}'.");
        }

        var relative = Path.GetRelativePath(root, fullDirectoryPath);
        var current = root;
        if (string.Equals(relative, ".", StringComparison.Ordinal))
        {
            CheckDirectoryAttributesFailClosed(current);
            return;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            CheckDirectoryAttributesFailClosed(current);
        }
    }

    private static void CheckDirectoryAttributesFailClosed(string directoryPath)
    {
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(directoryPath);
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new InvalidOperationException($"Failed to inspect storage path '{directoryPath}'.", ex);
        }

        if ((attrs & FileAttributes.Directory) == 0)
        {
            throw new InvalidOperationException($"Expected directory but found non-directory at '{directoryPath}'.");
        }

        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException($"Reparse point or symbolic link rejected in storage path '{directoryPath}'.");
        }

        var info = new DirectoryInfo(directoryPath);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Symbolic link target rejected in storage path '{directoryPath}'.");
        }
    }

    private static void EnsureFileNotReparsePointFailClosed(string filePath)
    {
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(filePath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new InvalidOperationException($"Failed to inspect storage file '{filePath}'.", ex);
        }

        if ((attrs & FileAttributes.Directory) != 0)
        {
            throw new InvalidOperationException($"Expected file but found directory at '{filePath}'.");
        }

        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException($"Reparse point or symbolic link rejected for storage file '{filePath}'.");
        }

        var info = new FileInfo(filePath);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Symbolic link target rejected for storage file '{filePath}'.");
        }
    }

    private static string AppendTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
