namespace AGENTSflow.Scheduler.Core.Abstractions;

/// <summary>
/// Injectable filesystem abstraction so <c>DailyAuditRunner</c> stays deterministic and 100% unit-testable.
/// </summary>
public interface IWorkspaceFileSystem
{
    bool DirectoryExists(string path);

    bool FileExists(string path);

    bool EntryExists(string path);

    bool IsSafeContainedEntry(string workspaceRoot, string targetPath);

    IReadOnlyList<string> ReadLines(string path, int maxLines);

    IReadOnlyList<string> EnumerateMarkdownFiles(string rootDirectory, int maxFiles);
}

/// <summary>
/// Default <see cref="IWorkspaceFileSystem"/> backed by <see cref="System.IO"/>,
/// enforcing reparse-point / symlink rejection and workspace containment.
/// </summary>
public sealed class PhysicalWorkspaceFileSystem : IWorkspaceFileSystem
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
        "dist",
        "artifacts",
        ".artifacts",
    };

    public static PhysicalWorkspaceFileSystem Shared { get; } = new();

    public bool DirectoryExists(string path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public bool FileExists(string path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public bool EntryExists(string path) =>
        FileExists(path) || DirectoryExists(path);

    public bool IsSafeContainedEntry(string workspaceRoot, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        try
        {
            var fullRoot = Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullTarget = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            if (!string.Equals(fullTarget, fullRoot, comparison) &&
                !fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison))
            {
                return false;
            }

            if (IsReparsePoint(fullRoot) || !Directory.Exists(fullRoot))
            {
                return false;
            }

            if (!EntryExists(fullTarget))
            {
                return false;
            }

            // Walk every segment from root to target and reject any symlink / junction / reparse point.
            var relative = Path.GetRelativePath(fullRoot, fullTarget);
            if (relative == ".")
            {
                return true;
            }

            var current = fullRoot;
            foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (IsReparsePoint(current))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> ReadLines(string path, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(path) || maxLines <= 0 || !File.Exists(path) || IsReparsePoint(path))
        {
            return [];
        }

        return [.. File.ReadLines(path).Take(maxLines)];
    }

    public IReadOnlyList<string> EnumerateMarkdownFiles(string rootDirectory, int maxFiles)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) ||
            maxFiles <= 0 ||
            !Directory.Exists(rootDirectory) ||
            IsReparsePoint(rootDirectory))
        {
            return [];
        }

        var results = new List<string>();
        foreach (var topFile in Directory.EnumerateFiles(rootDirectory, "*.md", SearchOption.TopDirectoryOnly)
                     .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (IsReparsePoint(topFile))
            {
                continue;
            }

            results.Add(topFile);
            if (results.Count >= maxFiles)
            {
                return results;
            }
        }

        var docsDir = Path.Combine(rootDirectory, "docs");
        if (!Directory.Exists(docsDir) || IsReparsePoint(docsDir))
        {
            return results;
        }

        var pending = new Stack<string>();
        pending.Push(docsDir);
        while (pending.Count > 0 && results.Count < maxFiles)
        {
            var dir = pending.Pop();
            if (IsReparsePoint(dir))
            {
                continue;
            }

            foreach (var sub in Directory.EnumerateDirectories(dir).OrderByDescending(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(sub)) && !IsReparsePoint(sub))
                {
                    pending.Push(sub);
                }
            }

            foreach (var md in Directory.EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly)
                         .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (IsReparsePoint(md))
                {
                    continue;
                }

                results.Add(md);
                if (results.Count >= maxFiles)
                {
                    return results;
                }
            }
        }

        return results;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return attrs.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return true;
        }
    }
}
