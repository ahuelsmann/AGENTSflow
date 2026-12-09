using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AGENTSflow.SwarmBus.Core.Store;

/// <summary>
/// Pre-open reparse checks and opened-handle containment verification for sibling review-finding ledger files.
/// </summary>
internal static class LedgerHandleGuard
{
    private const uint FileShareReadWriteDelete = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileNameNormalizedVolumeNameDos = 0;

    public static void EnsurePathNotReparsePoint(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        var root = Path.GetPathRoot(full);
        var current = Path.GetDirectoryName(full);
        while (!string.IsNullOrEmpty(current) && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException($"Refusing review ledger access through reparse directory '{current}'.");
            }

            current = Path.GetDirectoryName(current);
        }

        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"Refusing review ledger access through reparse file '{full}'.");
        }
    }

    public static string CaptureVerifiedParentDirectory(string filePath)
    {
        EnsurePathNotReparsePoint(filePath);
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? ".";
        EnsureDirectoryChainNotReparsePoint(dir);
        if (OperatingSystem.IsWindows())
        {
            return TryGetFinalDirectoryPath(dir)
                ?? throw new UnauthorizedAccessException("Unable to verify canonical ledger directory path.");
        }

        return Path.GetFullPath(dir);
    }

    public static void EnsureOpenedHandleContained(SafeFileHandle handle, string rawDirectoryPath, string preVerifiedCanonicalDir)
    {
        if (handle.IsInvalid || handle.IsClosed)
        {
            throw new UnauthorizedAccessException("Refusing review ledger I/O on invalid or closed file handle.");
        }

        EnsureDirectoryChainNotReparsePoint(rawDirectoryPath);

        string? handlePath;
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(handle, out var info) ||
                ((FileAttributes)info.FileAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                info.NumberOfLinks != 1)
            {
                throw new UnauthorizedAccessException("Refusing review ledger I/O on symlink, directory, or hard-linked handle.");
            }

            handlePath = TryGetFinalPath(handle);
        }
        else if (OperatingSystem.IsLinux())
        {
            var attrs = File.GetAttributes(handle);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                throw new UnauthorizedAccessException("Refusing review ledger I/O on reparse or directory handle.");
            }

            var fdLink = $"/proc/self/fd/{handle.DangerousGetHandle().ToInt64()}";
            handlePath = new FileInfo(fdLink).LinkTarget;
        }
        else
        {
            throw new UnauthorizedAccessException("Refusing review ledger I/O without OS handle containment verification.");
        }

        if (string.IsNullOrEmpty(handlePath) || string.IsNullOrEmpty(preVerifiedCanonicalDir))
        {
            throw new UnauthorizedAccessException("Unable to verify canonical path of opened review ledger handle.");
        }

        var dir = Path.TrimEndingDirectorySeparator(preVerifiedCanonicalDir);
        var dirWithSep = Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (handlePath.Length <= dirWithSep.Length || !handlePath.StartsWith(dirWithSep, comparison))
        {
            throw new UnauthorizedAccessException("Refusing review ledger I/O: opened handle resolves outside expected ledger directory.");
        }
    }

    private static void EnsureDirectoryChainNotReparsePoint(string directoryPath)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        var root = Path.GetPathRoot(fullDir);
        var current = fullDir;
        while (!string.IsNullOrEmpty(current) && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException($"Refusing review ledger access through reparse directory '{current}'.");
            }

            current = Path.GetDirectoryName(current);
        }
    }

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

    private static string? TryGetFinalPath(SafeFileHandle handle)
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

    private static string? TryGetFinalDirectoryPath(string directoryPath)
    {
        using var handle = CreateFile(directoryPath, 0, FileShareReadWriteDelete, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        return handle.IsInvalid ? null : TryGetFinalPath(handle);
    }

    private static string StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[@"\\?\UNC\".Length..];
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[@"\\?\".Length..] : path;
    }
}
