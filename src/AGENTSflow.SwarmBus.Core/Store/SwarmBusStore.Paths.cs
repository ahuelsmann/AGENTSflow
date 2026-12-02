using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static string NormalizePathForComparison(string path)
    {
        var normalizedSeparators = OperatingSystem.IsWindows()
            ? path.Trim()
            : path.Trim().Replace('\\', '/');
        return TrimTrailingSeparatorsUnlessRoot(Path.GetFullPath(normalizedSeparators));
    }

    private static string TrimTrailingSeparatorsUnlessRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        return string.Equals(fullPath, root, StringComparison.Ordinal)
            ? fullPath
            : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static string ResolveCanonicalPhysicalPath(string rawPath) =>
        ResolveCanonicalPhysicalPathCore(rawPath, MaxCanonicalLinkHops, resolveLinkTarget: null);

    internal static string ResolveCanonicalPhysicalPath(string rawPath, Func<FileSystemInfo, string?> resolveLinkTarget) =>
        ResolveCanonicalPhysicalPathCore(rawPath, MaxCanonicalLinkHops, resolveLinkTarget);

    private static string ResolveCanonicalPhysicalPathCore(
        string rawPath,
        int remainingHops,
        Func<FileSystemInfo, string?>? resolveLinkTarget)
    {
        var full = NormalizePathForComparison(rawPath);
        if (remainingHops <= 0)
        {
            return full;
        }

        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return full;
        }

        var relative = full[root.Length..];
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var resolved = root;
        var hitMissingSegment = false;

        foreach (var segment in segments)
        {
            if (hitMissingSegment)
            {
                resolved = Path.Combine(resolved, segment);
                continue;
            }

            resolved = ResolveSegment(resolved, segment, remainingHops, resolveLinkTarget, out var existsOnDisk);
            hitMissingSegment = !existsOnDisk;
        }

        return TrimTrailingSeparatorsUnlessRoot(resolved);
    }

    private static string ResolveSegment(
        string parentDir,
        string segment,
        int remainingHops,
        Func<FileSystemInfo, string?>? resolveLinkTarget,
        out bool existsOnDisk)
    {
        var candidate = Path.Combine(parentDir, segment);
        var linkTarget = TryResolveLinkTarget(candidate, resolveLinkTarget, out existsOnDisk);
        if (linkTarget is null)
        {
            return candidate;
        }

        return ResolveCanonicalPhysicalPathCore(linkTarget, remainingHops - 1, resolveLinkTarget);
    }

    private static string? TryResolveLinkTarget(
        string candidate,
        Func<FileSystemInfo, string?>? resolveLinkTarget,
        out bool existsOnDisk)
    {
        FileSystemInfo? info = File.Exists(candidate)
            ? new FileInfo(candidate)
            : Directory.Exists(candidate)
                ? new DirectoryInfo(candidate)
                : null;

        if (info is null)
        {
            existsOnDisk = false;
            return null;
        }

        try
        {
            existsOnDisk = true;
            if (resolveLinkTarget is not null)
            {
                var overriddenTarget = resolveLinkTarget(info);
                return overriddenTarget is null ? null : StripExtendedDrivePrefix(overriddenTarget);
            }

            var resolvedTarget = info.ResolveLinkTarget(returnFinalTarget: true);
            return resolvedTarget is null ? null : StripExtendedDrivePrefix(resolvedTarget.FullName);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            // Confirmed TOCTOU disappearance between Exists() and link-target read.
            existsOnDisk = false;
            return null;
        }
    }

    private static string StripExtendedDrivePrefix(string path)
    {
        // Strip Windows \\?\C:\ prefix if returned by ResolveLinkTarget so Path.GetFullPath/comparisons stay uniform.
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':')
        {
            return path[4..];
        }

        return path;
    }

    private static bool PathsEqual(
        string leftPath,
        string rightPath,
        Func<FileSystemInfo, string?>? resolveLinkTarget = null)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(
            ResolveCanonicalPhysicalPathCore(leftPath, MaxCanonicalLinkHops, resolveLinkTarget),
            ResolveCanonicalPhysicalPathCore(rightPath, MaxCanonicalLinkHops, resolveLinkTarget),
            comparison);
    }

    internal static void ValidateTargetNotProtectedLegacyPath(
        string targetDbPath,
        string legacyPath,
        Func<FileSystemInfo, string?>? resolveLinkTarget = null)
    {
        if (PathsEqual(targetDbPath, legacyPath, resolveLinkTarget))
        {
            throw new InvalidOperationException(
                $"SwarmBusStore cannot open the live legacy database '{targetDbPath}' in writable mode. Use '{SwarmBusConstants.DefaultDbFileName}' or '{V2DbEnvVar}', and import via ImportFromLegacyDb.");
        }
    }

    private static void ThrowIfProtectedLegacyPath(string targetDbPath)
    {
        foreach (var legacyCandidate in AgentsFlowEnvironment.GetAppDataFileCandidates(
                     ResolveLocalAppDataDir(),
                     SwarmBusConstants.LegacyDbFileName))
        {
            ValidateTargetNotProtectedLegacyPath(targetDbPath, legacyCandidate);
        }

        foreach (var envVarName in new[] { LegacyDbEnvVar, AgentsFlowEnvironment.GetLegacyVariableName(LegacyDbEnvVar) })
        {
            var legacyEnvPath = Environment.GetEnvironmentVariable(envVarName);
            if (!string.IsNullOrWhiteSpace(legacyEnvPath) && PathsEqual(targetDbPath, legacyEnvPath))
            {
                throw new InvalidOperationException(
                    $"SwarmBusStore cannot open '{envVarName}' ('{targetDbPath}') in writable mode. Use '{V2DbEnvVar}' for v2 storage and ImportFromLegacyDb for read-only migration.");
            }
        }
    }

    private static string ResolveLocalAppDataDir()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return localAppData;
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
    }
}
