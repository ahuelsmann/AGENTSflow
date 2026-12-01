using System.Net;

namespace AGENTSflow.Dashboard.Api.Security;

/// <summary>
/// Enforces the strict file denylist/whitelist so credential files and sensitive tokens are never read.
/// </summary>
public static class PathWhitelistGuard
{
    private static readonly HashSet<string> ForbiddenExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "auth.json",
        ".credentials.json",
        "oauth_creds.json",
        "google_accounts.json",
        "jetski-standalone-oauth-token",
        ".env"
    };

    private static readonly HashSet<string> ForbiddenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem",
        ".key",
        ".pfx",
        ".p12"
    };

    private static readonly string[] SensitiveNameKeywords =
    [
        "secret",
        "credential",
        "oauth",
        "token"
    ];

    /// <summary>
    /// Returns true when the given file path does not match any forbidden credential or secret pattern.
    /// </summary>
    public static bool IsAllowedFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fileName = Path.GetFileName(path.Trim());
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        if (ForbiddenExactNames.Contains(fileName) ||
            fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var extension = Path.GetExtension(fileName);
        if (ForbiddenExtensions.Contains(extension))
        {
            return false;
        }

        // Markdown documentation files in the repos (for example, docs mentioning tokens) remain readable,
        // while JSON/config/extensionless files containing credential keywords are strictly blocked.
        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var keyword in SensitiveNameKeywords)
            {
                if (fileName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Validates that a repository directory path is non-empty, free of traversal/placeholder tokens,
    /// not a reparse point (symlink/junction), and confined within <paramref name="allowedRoots"/> when supplied.
    /// </summary>
    public static bool IsAllowedDirectoryPath(string? path, IReadOnlyList<string>? allowedRoots = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (trimmed.Contains("${", StringComparison.Ordinal))
        {
            return false;
        }

        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal)))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!IsAllowedFilePath(fullPath) || !Directory.Exists(fullPath))
        {
            return false;
        }

        try
        {
            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (allowedRoots is null || allowedRoots.Count == 0)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        foreach (var root in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string fullRoot;
            try
            {
                fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (string.Equals(fullPath, fullRoot, comparison) ||
                fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Default upper bound (2 MiB) for files served through <see cref="IsAllowedContainedFilePath"/>.
    /// </summary>
    public const long DefaultMaxContainedFileBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Returns true only when <paramref name="filePath"/> is an existing, non-credential regular file of at most
    /// <paramref name="maxBytes"/> bytes that resolves strictly inside <paramref name="allowedRootPath"/>, and neither
    /// the root, any intermediate directory segment, nor the file itself is a reparse point (symlink/junction).
    /// Fails closed on any null/empty/NUL input or I/O error.
    /// </summary>
    public static bool IsAllowedContainedFilePath(
        string? filePath,
        string? allowedRootPath,
        long maxBytes = DefaultMaxContainedFileBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            string.IsNullOrWhiteSpace(allowedRootPath) ||
            filePath.Contains('\0', StringComparison.Ordinal) ||
            allowedRootPath.Contains('\0', StringComparison.Ordinal) ||
            maxBytes < 0)
        {
            return false;
        }

        if (!IsAllowedFilePath(filePath))
        {
            return false;
        }

        string fullRoot;
        string fullFile;
        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRootPath.Trim()));
            fullFile = Path.GetFullPath(filePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var rootWithSeparator = Path.EndsInDirectorySeparator(fullRoot)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // Strict containment: the file must live below the root (never equal to it), on a separator boundary.
        if (fullFile.Length <= rootWithSeparator.Length ||
            !fullFile.StartsWith(rootWithSeparator, comparison))
        {
            return false;
        }

        var relative = fullFile[rootWithSeparator.Length..];

        // Reject NTFS alternate data streams ("file.md:stream") and any residual traversal segments.
        if (OperatingSystem.IsWindows() && relative.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 ||
            segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal) || string.Equals(s, ".", StringComparison.Ordinal)))
        {
            return false;
        }

        try
        {
            var rootInfo = new DirectoryInfo(fullRoot);
            if (!rootInfo.Exists || IsReparsePointOrLink(rootInfo))
            {
                return false;
            }

            var current = fullRoot;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                current = Path.Combine(current, segments[i]);
                var segmentInfo = new DirectoryInfo(current);
                if (!segmentInfo.Exists || IsReparsePointOrLink(segmentInfo))
                {
                    return false;
                }
            }

            var fileInfo = new FileInfo(fullFile);
            if (!fileInfo.Exists || IsReparsePointOrLink(fileInfo))
            {
                return false;
            }

            return fileInfo.Length <= maxBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool IsReparsePointOrLink(FileSystemInfo info)
    {
        info.Refresh();
        return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;
    }

    /// <summary>
    /// Throws an <see cref="UnauthorizedAccessException"/> if the file path is forbidden.
    /// </summary>
    public static void ThrowIfForbidden(string? path)
    {
        if (!IsAllowedFilePath(path))
        {
            throw new UnauthorizedAccessException(
                $"Access to forbidden or credential-bearing file '{Path.GetFileName(path ?? string.Empty)}' was blocked.");
        }
    }
}

/// <summary>
/// Enforces that Kestrel binds exclusively to loopback addresses (127.0.0.1, localhost, or ::1).
/// </summary>
public static class LoopbackBindingGuard
{
    /// <summary>
    /// Returns true if the URL uses HTTP/HTTPS and targets a loopback host only.
    /// </summary>
    public static bool IsLoopbackUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> if the URL does not target loopback.
    /// </summary>
    public static string EnsureLoopbackUrl(string? url)
    {
        if (!IsLoopbackUrl(url))
        {
            throw new InvalidOperationException(
                $"Dashboard bind URL '{url}' must be a loopback address (127.0.0.1, localhost, or [::1]).");
        }

        return url!.Trim();
    }
}
