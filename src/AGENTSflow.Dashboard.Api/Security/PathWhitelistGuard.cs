using System.Net;

namespace AGENTSflow.Dashboard.Api.Security;

/// <summary>
/// Enforces the strict file denylist/whitelist so credential files and sensitive tokens are never read.
/// </summary>
public static partial class PathWhitelistGuard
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

        var normalized = path.Trim().Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);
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
    /// Throws an <see cref="UnauthorizedAccessException"/> if the file path is forbidden.
    /// </summary>
    public static void ThrowIfForbidden(string? path)
    {
        if (!IsAllowedFilePath(path))
        {
            var leafName = Path.GetFileName((path ?? string.Empty).Trim().Replace('\\', '/'));
            throw new UnauthorizedAccessException(
                $"Access to forbidden or credential-bearing file '{leafName}' was blocked.");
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
