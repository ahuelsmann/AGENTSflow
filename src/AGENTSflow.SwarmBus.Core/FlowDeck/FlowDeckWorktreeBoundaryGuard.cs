using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

/// <summary>
/// Enforces working-directory containment, reparse-point (symlink/junction) rejection across target, segments,
/// and ancestor directories, and strict <c>&lt;repoRoot&gt;/artifacts/worktrees/&lt;slug&gt;</c> git-worktree isolation.
/// </summary>
public static partial class FlowDeckWorktreeBoundaryGuard
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex WorktreeSlugRegex();

    public static bool IsValidWorktreeSlug([NotNullWhen(true)] string? slug) =>
        !string.IsNullOrEmpty(slug) && WorktreeSlugRegex().IsMatch(slug);

    /// <summary>
    /// Validates any candidate working directory: rejects null/empty/NUL, NTFS alternate data streams, non-existent
    /// directories, and any symlink or junction on the target directory, its relative segments, or its ancestors.
    /// When <paramref name="allowedRootPath"/> is supplied, also enforces boundary containment under that root.
    /// </summary>
    public static string EnsureSafeWorkingDirectory(string? candidatePath, string? allowedRootPath = null)
    {
        if (!TryValidateWorkingDirectory(candidatePath, allowedRootPath, out var normalizedPath, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return normalizedPath;
    }

    public static bool TryValidateWorkingDirectory(
        string? candidatePath,
        string? allowedRootPath,
        out string normalizedPath,
        [NotNullWhen(false)] out string? failureReason)
    {
        normalizedPath = string.Empty;

        if (!TryNormalizeNonEmptyPath(candidatePath, "Working directory", out var fullCandidate, out failureReason))
        {
            return false;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(allowedRootPath))
            {
                if (!IsDirectoryAndAncestryReparseFree(fullCandidate, out failureReason))
                {
                    return false;
                }

                normalizedPath = fullCandidate;
                return true;
            }

            if (!TryNormalizeNonEmptyPath(allowedRootPath, "Allowed root directory", out var fullRoot, out failureReason))
            {
                return false;
            }

            if (!TrySplitContainedSegments(fullCandidate, fullRoot, allowRootItself: true, out var segments, out failureReason))
            {
                return false;
            }

            if (!IsDirectoryAndAncestryReparseFree(fullRoot, out failureReason) ||
                !AreRelativeSegmentsReparseFree(fullRoot, segments, out failureReason))
            {
                return false;
            }

            normalizedPath = fullCandidate;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            failureReason = $"Working directory validation failed: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Validates an isolated git worktree directory, requiring exact placement at
    /// <c>&lt;repoRoot&gt;/artifacts/worktrees/&lt;slug&gt;</c> with a valid lowercase slug, zero reparse points
    /// anywhere in the ancestry or segments, and a <c>.git</c> regular file (refusing any primary checkout where
    /// <c>.git</c> is a directory).
    /// </summary>
    public static (string WorktreePath, string WorktreeSlug) EnsureIsolatedWorktree(
        string? worktreePath,
        string? repoRootPath = null)
    {
        if (!TryValidateIsolatedWorktree(worktreePath, repoRootPath, out var fullWorktree, out var slug, out var error))
        {
            throw new InvalidOperationException(error);
        }

        return (fullWorktree, slug);
    }

    public static bool TryValidateIsolatedWorktree(
        string? worktreePath,
        string? repoRootPath,
        out string normalizedWorktreePath,
        out string worktreeSlug,
        [NotNullWhen(false)] out string? failureReason)
    {
        normalizedWorktreePath = string.Empty;
        worktreeSlug = string.Empty;

        if (!TryNormalizeNonEmptyPath(worktreePath, "Worktree directory", out var fullWorktree, out failureReason))
        {
            return false;
        }

        string fullRepoRoot;
        if (string.IsNullOrWhiteSpace(repoRootPath))
        {
            if (repoRootPath is not null && repoRootPath.Contains('\0', StringComparison.Ordinal))
            {
                failureReason = "Repository root path must not contain NUL characters.";
                return false;
            }

            var worktreesDir = Path.GetDirectoryName(fullWorktree);
            var artifactsDir = string.IsNullOrEmpty(worktreesDir) ? null : Path.GetDirectoryName(worktreesDir);
            var inferredRoot = string.IsNullOrEmpty(artifactsDir) ? null : Path.GetDirectoryName(artifactsDir);
            if (string.IsNullOrWhiteSpace(inferredRoot))
            {
                failureReason = "Worktree directory must reside under '<repoRoot>/artifacts/worktrees/<slug>'.";
                return false;
            }

            fullRepoRoot = Path.TrimEndingDirectorySeparator(inferredRoot);
        }
        else if (!TryNormalizeNonEmptyPath(repoRootPath, "Repository root directory", out fullRepoRoot, out failureReason))
        {
            return false;
        }

        try
        {
            if (!TrySplitContainedSegments(fullWorktree, fullRepoRoot, allowRootItself: false, out var segments, out failureReason))
            {
                return false;
            }

            if (segments.Length != 3 ||
                !string.Equals(segments[0], "artifacts", StringComparison.Ordinal) ||
                !string.Equals(segments[1], "worktrees", StringComparison.Ordinal))
            {
                failureReason =
                    $"Isolated worktree '{fullWorktree}' must match '<repoRoot>/artifacts/worktrees/<slug>'.";
                return false;
            }

            var candidateSlug = segments[2];
            if (!IsValidWorktreeSlug(candidateSlug))
            {
                failureReason =
                    $"Worktree slug '{candidateSlug}' must match '^[a-z0-9][a-z0-9-]{{0,63}}$'.";
                return false;
            }

            if (!IsDirectoryAndAncestryReparseFree(fullRepoRoot, out failureReason) ||
                !AreRelativeSegmentsReparseFree(fullRepoRoot, segments, out failureReason))
            {
                return false;
            }

            var dotGitPath = Path.Combine(fullWorktree, ".git");
            if (Directory.Exists(dotGitPath))
            {
                failureReason =
                    $"Refusing primary checkout '{fullWorktree}': '.git' is a directory instead of a git worktree file.";
                return false;
            }

            var dotGitFile = new FileInfo(dotGitPath);
            if (!dotGitFile.Exists)
            {
                failureReason = $"Isolated worktree '{fullWorktree}' is missing its '.git' worktree file.";
                return false;
            }

            if (IsReparsePointOrLink(dotGitFile) || (dotGitFile.Attributes & FileAttributes.Directory) != 0)
            {
                failureReason = $"Isolated worktree '.git' marker at '{dotGitPath}' must be a regular non-reparse file.";
                return false;
            }

            normalizedWorktreePath = fullWorktree;
            worktreeSlug = candidateSlug;
            failureReason = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            failureReason = $"Isolated worktree validation failed: {ex.Message}";
            return false;
        }
    }

    private static bool TryNormalizeNonEmptyPath(
        string? rawPath,
        string label,
        out string fullPath,
        [NotNullWhen(false)] out string? failureReason)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            failureReason = $"{label} must not be null or empty.";
            return false;
        }

        if (rawPath.Contains('\0', StringComparison.Ordinal))
        {
            failureReason = $"{label} must not contain NUL characters.";
            return false;
        }

        var trimmed = rawPath.Trim();
        if (OperatingSystem.IsWindows() && HasWindowsAlternateDataStream(trimmed))
        {
            failureReason = $"{label} must not reference NTFS alternate data streams.";
            return false;
        }

        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
            failureReason = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            failureReason = $"{label} is invalid: {ex.Message}";
            return false;
        }
    }

    private static bool HasWindowsAlternateDataStream(string path)
    {
        var startIndex = path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? 2 : 0;
        return path.IndexOf(':', startIndex) >= 0;
    }

    private static bool TrySplitContainedSegments(
        string fullCandidate,
        string fullRoot,
        bool allowRootItself,
        out string[] segments,
        [NotNullWhen(false)] out string? failureReason)
    {
        segments = [];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (string.Equals(fullCandidate, fullRoot, comparison))
        {
            if (allowRootItself)
            {
                failureReason = null;
                return true;
            }

            failureReason = $"Candidate directory '{fullCandidate}' cannot equal the repository root '{fullRoot}'.";
            return false;
        }

        var rootWithSep = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (fullCandidate.Length <= rootWithSep.Length || !fullCandidate.StartsWith(rootWithSep, comparison))
        {
            failureReason = $"Directory '{fullCandidate}' is outside allowed root '{fullRoot}'.";
            return false;
        }

        var relative = fullCandidate[rootWithSep.Length..];
        segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0 ||
            segments.Any(static s => string.Equals(s, ".", StringComparison.Ordinal) || string.Equals(s, "..", StringComparison.Ordinal)))
        {
            failureReason = $"Directory '{fullCandidate}' contains disallowed traversal segments.";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static bool IsDirectoryAndAncestryReparseFree(
        string fullDirectory,
        [NotNullWhen(false)] out string? failureReason)
    {
        var info = new DirectoryInfo(fullDirectory);
        if (!info.Exists)
        {
            failureReason = $"Directory '{fullDirectory}' does not exist.";
            return false;
        }

        if (IsReparsePointOrLink(info))
        {
            failureReason = $"Directory '{fullDirectory}' is a reparse point (symlink or junction).";
            return false;
        }

        for (var ancestor = info.Parent; ancestor is not null && ancestor.Parent is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.Exists)
            {
                failureReason = $"Ancestor directory '{ancestor.FullName}' does not exist.";
                return false;
            }

            if (IsReparsePointOrLink(ancestor))
            {
                failureReason = $"Ancestor directory '{ancestor.FullName}' is a reparse point (symlink or junction).";
                return false;
            }
        }

        failureReason = null;
        return true;
    }

    private static bool AreRelativeSegmentsReparseFree(
        string fullRoot,
        string[] segments,
        [NotNullWhen(false)] out string? failureReason)
    {
        var current = fullRoot;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            var segInfo = new DirectoryInfo(current);
            if (!segInfo.Exists)
            {
                failureReason = $"Directory segment '{current}' does not exist.";
                return false;
            }

            if (IsReparsePointOrLink(segInfo))
            {
                failureReason = $"Directory segment '{current}' is a reparse point (symlink or junction).";
                return false;
            }
        }

        failureReason = null;
        return true;
    }

    private static bool IsReparsePointOrLink(FileSystemInfo info)
    {
        info.Refresh();
        return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;
    }
}
