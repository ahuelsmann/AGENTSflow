using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AGENTSflow.Dashboard.Api.Security;

public static partial class PathWhitelistGuard
{
    /// <summary>
    /// Default upper bound (2 MiB) for files served through <see cref="IsAllowedContainedFilePath"/>.
    /// </summary>
    public const long DefaultMaxContainedFileBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Returns true only when <paramref name="filePath"/> is an existing, non-credential regular file of at most
    /// <paramref name="maxBytes"/> bytes that resolves strictly inside <paramref name="allowedRootPath"/>, and none of
    /// the root's ancestor directories (up to, excluding, the volume root), the root itself, any intermediate
    /// directory segment, nor the file itself is a reparse point (symlink/junction).
    /// Fails closed on any null/empty/NUL input or I/O error.
    /// </summary>
    public static bool IsAllowedContainedFilePath(
        string? filePath,
        string? allowedRootPath,
        long maxBytes = DefaultMaxContainedFileBytes)
    {
        if (maxBytes < 0 || !IsAllowedFilePath(filePath))
        {
            return false;
        }

        if (!TryResolveContainedSegments(filePath, allowedRootPath, allowRootItself: false, out var fullRoot, out var fullFile, out var segments))
        {
            return false;
        }

        try
        {
            if (!AreRootAncestryAndDirectorySegmentsReparseFree(fullRoot, segments, segments.Length - 1))
            {
                return false;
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

    /// <summary>
    /// Returns true only when <paramref name="dirPath"/> is an existing directory equal to or strictly inside
    /// <paramref name="allowedRootPath"/> (on a separator boundary), and none of the root's ancestor directories,
    /// the root itself, nor any directory segment down to <paramref name="dirPath"/> is a reparse point.
    /// Use this before <see cref="Directory.EnumerateFiles(string)"/> / <see cref="Directory.EnumerateDirectories(string)"/>.
    /// Fails closed on any null/empty/NUL input or I/O error.
    /// </summary>
    public static bool IsAllowedContainedDirectoryPath(string? dirPath, string? allowedRootPath)
    {
        if (!TryResolveContainedSegments(dirPath, allowedRootPath, allowRootItself: true, out var fullRoot, out _, out var segments))
        {
            return false;
        }

        try
        {
            return AreRootAncestryAndDirectorySegmentsReparseFree(fullRoot, segments, segments.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies an already OPENED file handle (closing the check-to-open swap window): the handle's canonical final
    /// path must lie strictly inside the canonical <paramref name="allowedRootPath"/> on a separator boundary, and the
    /// opened object must be a regular, single-link, non-reparse file. Fails closed when the platform cannot resolve
    /// the handle's path or on any error.
    /// </summary>
    public static bool IsOpenedFileHandleContained(SafeFileHandle? handle, string? allowedRootPath)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed ||
            !IsAllowedContainedDirectoryPath(allowedRootPath, allowedRootPath))
        {
            return false;
        }

        try
        {
            string? handlePath;
            string? canonicalRoot;
            if (OperatingSystem.IsWindows())
            {
                if (!WindowsHandleInfo.TryGetFileInfo(handle, out var attributes, out var linkCount) ||
                    (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                    linkCount != 1)
                {
                    return false;
                }

                handlePath = WindowsHandleInfo.TryGetFinalPath(handle);
                canonicalRoot = WindowsHandleInfo.TryGetFinalDirectoryPath(Path.GetFullPath(allowedRootPath!.Trim()));
            }
            else if (OperatingSystem.IsLinux())
            {
                var attributes = File.GetAttributes(handle);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                {
                    return false;
                }

                var fdLink = $"/proc/self/fd/{handle.DangerousGetHandle().ToInt64()}";
                handlePath = new FileInfo(fdLink).LinkTarget;
                canonicalRoot = Path.GetFullPath(allowedRootPath!.Trim());
            }
            else
            {
                // No portable handle-to-path primitive: fail closed.
                return false;
            }

            if (string.IsNullOrEmpty(handlePath) || string.IsNullOrEmpty(canonicalRoot))
            {
                return false;
            }

            var root = Path.TrimEndingDirectorySeparator(canonicalRoot);
            var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return handlePath.Length > rootWithSeparator.Length &&
                   handlePath.StartsWith(rootWithSeparator, comparison);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static bool TryResolveContainedSegments(
        string? path,
        string? allowedRootPath,
        bool allowRootItself,
        out string fullRoot,
        out string fullPath,
        out string[] segments)
    {
        fullRoot = string.Empty;
        fullPath = string.Empty;
        segments = [];

        if (string.IsNullOrWhiteSpace(path) ||
            string.IsNullOrWhiteSpace(allowedRootPath) ||
            path.Contains('\0', StringComparison.Ordinal) ||
            allowedRootPath.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRootPath.Trim()));
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullPath, fullRoot, comparison))
        {
            return allowRootItself;
        }

        var rootWithSeparator = Path.EndsInDirectorySeparator(fullRoot)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        // Strict containment below the root, on a separator boundary.
        if (fullPath.Length <= rootWithSeparator.Length ||
            !fullPath.StartsWith(rootWithSeparator, comparison))
        {
            return false;
        }

        var relative = fullPath[rootWithSeparator.Length..];

        // Reject NTFS alternate data streams ("file.md:stream") and any residual traversal segments.
        if (OperatingSystem.IsWindows() && relative.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 &&
               !segments.Any(s => string.Equals(s, "..", StringComparison.Ordinal) || string.Equals(s, ".", StringComparison.Ordinal));
    }

    /// <summary>
    /// Checks every ancestor directory of <paramref name="fullRoot"/> that has a parent (the volume root itself has
    /// none), the root itself, and the first <paramref name="directorySegmentCount"/> relative segments below it.
    /// </summary>
    private static bool AreRootAncestryAndDirectorySegmentsReparseFree(string fullRoot, string[] segments, int directorySegmentCount)
    {
        var rootInfo = new DirectoryInfo(fullRoot);
        if (!rootInfo.Exists || IsReparsePointOrLink(rootInfo))
        {
            return false;
        }

        for (var ancestor = rootInfo.Parent; ancestor is not null && ancestor.Parent is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.Exists || IsReparsePointOrLink(ancestor))
            {
                return false;
            }
        }

        var current = fullRoot;
        for (var i = 0; i < directorySegmentCount; i++)
        {
            current = Path.Combine(current, segments[i]);
            var segmentInfo = new DirectoryInfo(current);
            if (!segmentInfo.Exists || IsReparsePointOrLink(segmentInfo))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReparsePointOrLink(FileSystemInfo info)
    {
        info.Refresh();
        return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;
    }
}

/// <summary>
/// Minimal Win32 handle inspection used by <see cref="PathWhitelistGuard.IsOpenedFileHandleContained"/>.
/// </summary>
internal static class WindowsHandleInfo
{
    private const uint FileShareReadWriteDelete = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileNameNormalizedVolumeNameDos = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle hFile, [Out] char[] lpszFilePath, uint cchFilePath, uint dwFlags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    public static bool TryGetFileInfo(SafeFileHandle handle, out FileAttributes attributes, out uint linkCount)
    {
        attributes = 0;
        linkCount = 0;
        if (!GetFileInformationByHandle(handle, out var info))
        {
            return false;
        }

        attributes = (FileAttributes)info.FileAttributes;
        linkCount = info.NumberOfLinks;
        return true;
    }

    /// <summary>Returns the canonical DOS path of an open handle without the <c>\\?\</c> prefix, or null.</summary>
    public static string? TryGetFinalPath(SafeFileHandle handle)
    {
        var buffer = new char[512];
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, FileNameNormalizedVolumeNameDos);
            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                return StripExtendedPrefix(new string(buffer, 0, (int)length));
            }

            buffer = new char[length + 1];
        }

        return null;
    }

    /// <summary>Opens a directory (attribute-query only) and returns its canonical DOS path, or null.</summary>
    public static string? TryGetFinalDirectoryPath(string directoryPath)
    {
        using var handle = CreateFile(directoryPath, 0, FileShareReadWriteDelete, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        return handle.IsInvalid ? null : TryGetFinalPath(handle);
    }

    internal static string StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[@"\\?\UNC\".Length..];
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[@"\\?\".Length..] : path;
    }
}
