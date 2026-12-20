using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private static bool TryVerifyContainedGitMetadata(
        string repoPath,
        IReadOnlyCollection<string>? approvedRoots,
        out string? verifiedGitDir,
        out string? verifiedCommonGitDir)
    {
        verifiedGitDir = null;
        verifiedCommonGitDir = null;
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(repoPath, repoPath))
        {
            return false;
        }

        var dotGit = Path.Combine(repoPath, ".git");
        if (Directory.Exists(dotGit))
        {
            // A primary .git directory must own its refs/objects locally and must not redirect via commondir or gitdir.
            if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(dotGit, repoPath) ||
                !PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(dotGit, "HEAD"), dotGit) ||
                Path.Exists(Path.Combine(dotGit, "commondir")) ||
                Path.Exists(Path.Combine(dotGit, "gitdir")) ||
                !WorktreeProvider.AreOptionalWorktreeMetadataEntriesReparseFree(dotGit, dotGit) ||
                !AreGitMetadataContentsContainedAndComplete(dotGit, requireRefsAndObjects: true))
            {
                return false;
            }

            var fullDotGit = Path.GetFullPath(dotGit);
            verifiedGitDir = fullDotGit;
            verifiedCommonGitDir = fullDotGit;
            return true;
        }

        var resolvedGitDir = WorktreeProvider.ResolveContainedDotGitPointer(dotGit, repoPath, repoPath);
        if (resolvedGitDir is null)
        {
            return false;
        }

        // Approve the enclosing primary repository BEFORE opening any file inside resolvedGitDir (including commondir).
        var approvedRoot = FindApprovedPrimaryRootForLinkedGitDir(repoPath, resolvedGitDir, approvedRoots);
        if (approvedRoot is null)
        {
            return false;
        }

        var verified = WorktreeProvider.ResolveVerifiedWorktreeMetadata(repoPath, approvedRoot);
        if (verified is null)
        {
            return false;
        }

        if (!PathWhitelistGuard.IsAllowedContainedFilePath(Path.Combine(verified.Value.GitDir, "HEAD"), verified.Value.GitDir) ||
            !AreGitMetadataContentsContainedAndComplete(verified.Value.GitDir, verified.Value.CommonGitDir, requireRefsAndObjects: true))
        {
            return false;
        }

        verifiedGitDir = verified.Value.GitDir;
        verifiedCommonGitDir = verified.Value.CommonGitDir;
        return true;
    }

    private static string? FindApprovedPrimaryRootForLinkedGitDir(
        string worktreeRepoPath,
        string resolvedGitDir,
        IReadOnlyCollection<string>? approvedRoots)
    {
        if (approvedRoots is null || approvedRoots.Count == 0)
        {
            return null;
        }

        var pathComparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var worktreeApproved = false;
        foreach (var root in approvedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var candidateRoot = Path.GetFullPath(root.Trim());
            if (IsLinkedGitDirContainedInPrimaryRoot(candidateRoot, resolvedGitDir))
            {
                return candidateRoot;
            }

            if (PathWhitelistGuard.IsAllowedContainedDirectoryPath(worktreeRepoPath, candidateRoot))
            {
                worktreeApproved = true;
            }
        }

        // When launched inside a standard `<primary>/artifacts/worktrees/<slug>` checkout without a separate primary
        // workspace entry in `approvedRoots`, derive `<primary>` strictly from that contained layout.
        if (worktreeApproved)
        {
            var layoutPrimary = TryResolveStandardWorktreePrimaryRoot(worktreeRepoPath, pathComparer);
            if (layoutPrimary is not null && IsLinkedGitDirContainedInPrimaryRoot(layoutPrimary, resolvedGitDir))
            {
                return layoutPrimary;
            }
        }

        return null;
    }

    private static bool IsLinkedGitDirContainedInPrimaryRoot(string candidatePrimaryRoot, string resolvedGitDir)
    {
        var primaryDotGit = Path.Combine(candidatePrimaryRoot, ".git");
        var worktreesRoot = Path.Combine(primaryDotGit, "worktrees");
        return PathWhitelistGuard.IsAllowedContainedDirectoryPath(candidatePrimaryRoot, candidatePrimaryRoot) &&
               PathWhitelistGuard.IsAllowedContainedDirectoryPath(primaryDotGit, candidatePrimaryRoot) &&
               PathWhitelistGuard.IsAllowedContainedDirectoryPath(worktreesRoot, primaryDotGit) &&
               PathWhitelistGuard.IsAllowedContainedDirectoryPath(resolvedGitDir, worktreesRoot);
    }

    private static string? TryResolveStandardWorktreePrimaryRoot(string worktreeRepoPath, StringComparison pathComparison)
    {
        var fullWorktree = Path.GetFullPath(worktreeRepoPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Directory.GetParent(fullWorktree);
        while (current is not null)
        {
            if (string.Equals(current.Name, "worktrees", pathComparison) &&
                current.Parent is { } artifactsDir &&
                string.Equals(artifactsDir.Name, "artifacts", pathComparison) &&
                artifactsDir.Parent is { } primaryDir)
            {
                var primaryFull = Path.GetFullPath(primaryDir.FullName);
                var expectedWorktreesRoot = Path.Combine(primaryFull, "artifacts", "worktrees");
                if (PathWhitelistGuard.IsAllowedContainedDirectoryPath(primaryFull, primaryFull) &&
                    PathWhitelistGuard.IsAllowedContainedDirectoryPath(fullWorktree, expectedWorktreesRoot))
                {
                    return primaryFull;
                }

                return null;
            }

            current = current.Parent;
        }

        return null;
    }

    private static bool AreGitMetadataContentsContainedAndComplete(
        string commonGitDir,
        bool requireRefsAndObjects) =>
        AreGitMetadataContentsContainedAndComplete(commonGitDir, commonGitDir, requireRefsAndObjects);

    private static bool AreGitMetadataContentsContainedAndComplete(
        string worktreeGitDir,
        string commonGitDir,
        bool requireRefsAndObjects)
    {
        // Reject shallow checkouts and graft files because incomplete commit graphs cannot verify behind counts.
        if (Path.Exists(Path.Combine(commonGitDir, "shallow")) ||
            Path.Exists(Path.Combine(commonGitDir, "info", "grafts")))
        {
            return false;
        }

        var packedRefsPath = Path.Combine(commonGitDir, "packed-refs");
        if (Path.Exists(packedRefsPath) &&
            !PathWhitelistGuard.IsAllowedContainedFilePath(packedRefsPath, commonGitDir))
        {
            return false;
        }

        var configPath = Path.Combine(commonGitDir, "config");
        if (Path.Exists(configPath) && HasUnsafeGitConfigDirectives(configPath, commonGitDir))
        {
            return false;
        }

        var worktreeConfigPath = Path.Combine(worktreeGitDir, "config.worktree");
        if (Path.Exists(worktreeConfigPath) && HasUnsafeGitConfigDirectives(worktreeConfigPath, worktreeGitDir))
        {
            return false;
        }

        if (!AreRelevantMainRefsContained(commonGitDir, requireRefsAndObjects))
        {
            return false;
        }

        return IsContainedObjectsStoreSafe(commonGitDir, requireRefsAndObjects);
    }

    private static bool AreRelevantMainRefsContained(string commonGitDir, bool requireRefsDir)
    {
        var refsDir = Path.Combine(commonGitDir, "refs");
        if (!Path.Exists(refsDir))
        {
            return !requireRefsDir;
        }

        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(refsDir, commonGitDir))
        {
            return false;
        }

        string[] candidateSubDirs =
        [
            Path.Combine(refsDir, "heads"),
            Path.Combine(refsDir, "remotes"),
            Path.Combine(refsDir, "remotes", "origin"),
            Path.Combine(refsDir, "remotes", "github")
        ];
        foreach (var subDir in candidateSubDirs)
        {
            if (Path.Exists(subDir) && !PathWhitelistGuard.IsAllowedContainedDirectoryPath(subDir, commonGitDir))
            {
                return false;
            }
        }

        string[] candidateRefFiles =
        [
            Path.Combine(refsDir, "heads", "main"),
            Path.Combine(refsDir, "remotes", "origin", "main"),
            Path.Combine(refsDir, "remotes", "github", "main")
        ];
        foreach (var refFile in candidateRefFiles)
        {
            var isHead = refFile.EndsWith(Path.Combine("heads", "main"), StringComparison.OrdinalIgnoreCase);
            if (Path.Exists(refFile) && !AreRefChainContained(commonGitDir, refsDir, refFile, allowSymbolicRef: isHead))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreCandidateRemoteMainRefContained(string commonGitDir, string remoteName)
    {
        var refsDir = Path.Combine(commonGitDir, "refs");
        if (!Path.Exists(refsDir))
        {
            return false;
        }

        var remoteDir = Path.Combine(refsDir, "remotes", remoteName);
        if (Path.Exists(remoteDir) && !PathWhitelistGuard.IsAllowedContainedDirectoryPath(remoteDir, refsDir))
        {
            return false;
        }

        var refFile = Path.Combine(remoteDir, "main");
        return !Path.Exists(refFile) || AreRefChainContained(commonGitDir, refsDir, refFile, allowSymbolicRef: false);
    }

    private static bool AreRefChainContained(
        string commonGitDir,
        string refsDir,
        string initialRefFile,
        bool allowSymbolicRef = true)
    {
        const int maxSymbolicRefHops = 4;
        var currentRefFile = initialRefFile;
        var visited = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        for (var hop = 0; hop <= maxSymbolicRefHops; hop++)
        {
            if (!visited.Add(currentRefFile) ||
                !TryReadContainedTextFile(currentRefFile, refsDir, maxBytes: 4096, out var rawContent, out _))
            {
                return false;
            }

            var lines = rawContent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var line = lines.Length == 1 ? lines[0].Trim() : string.Empty;
            if (string.IsNullOrEmpty(line))
            {
                return false;
            }

            if (!line.StartsWith("ref:", StringComparison.Ordinal))
            {
                return true;
            }

            if (!allowSymbolicRef)
            {
                return false;
            }

            var targetRef = line["ref:".Length..].Trim();
            if (!targetRef.StartsWith("refs/", StringComparison.Ordinal) ||
                targetRef.Contains('\0', StringComparison.Ordinal) ||
                targetRef.Contains('\\', StringComparison.Ordinal))
            {
                return false;
            }

            var relative = targetRef["refs/".Length..];
            var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || Array.Exists(segments, static s => s is "." or ".."))
            {
                return false;
            }

            var nextRefPath = Path.GetFullPath(Path.Combine(refsDir, string.Join(Path.DirectorySeparatorChar, segments)));
            if (!Path.Exists(nextRefPath))
            {
                var parentDir = Path.GetDirectoryName(nextRefPath);
                return !string.IsNullOrEmpty(parentDir) &&
                       (!Path.Exists(parentDir) || PathWhitelistGuard.IsAllowedContainedDirectoryPath(parentDir, refsDir));
            }

            currentRefFile = nextRefPath;
        }

        return false;
    }

    internal static bool IsUnsafeGitConfigContent(string content) =>
        content.Contains("promisor", StringComparison.OrdinalIgnoreCase) ||
        content.Contains("partialclone", StringComparison.OrdinalIgnoreCase) ||
        content.Contains("insteadOf", StringComparison.OrdinalIgnoreCase) ||
        content.Contains("[include", StringComparison.OrdinalIgnoreCase) ||
        content.Contains("includeIf", StringComparison.OrdinalIgnoreCase);

    private static bool HasUnsafeGitConfigDirectives(string configPath, string commonGitDir) =>
        !TryReadContainedTextFile(configPath, commonGitDir, maxBytes: 256 * 1024, out var content, out _) ||
        IsUnsafeGitConfigContent(content);

    private static bool IsContainedObjectsStoreSafe(string gitDir, bool required)
    {
        var objectsDir = Path.Combine(gitDir, "objects");
        if (!Path.Exists(objectsDir))
        {
            return !required;
        }

        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(objectsDir, gitDir))
        {
            return false;
        }

        var infoDir = Path.Combine(objectsDir, "info");
        if (Path.Exists(infoDir))
        {
            if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(infoDir, objectsDir) ||
                Path.Exists(Path.Combine(infoDir, "alternates")) ||
                Path.Exists(Path.Combine(infoDir, "http-alternates")))
            {
                return false;
            }
        }

        var packDir = Path.Combine(objectsDir, "pack");
        if (Path.Exists(packDir))
        {
            if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(packDir, objectsDir))
            {
                return false;
            }

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(packDir))
                {
                    if (entry.EndsWith(".promisor", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }

            // Validate pack/idx entries once while letting ContainedOdbReader validate only the loose buckets/objects it opens.
            if (!AreDirectoryEntriesContained(packDir, gitDir, maxDepth: 1))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreDirectoryEntriesContained(string rootDir, string allowedRoot, int maxDepth)
    {
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(rootDir, allowedRoot))
        {
            return false;
        }

        if (maxDepth <= 0)
        {
            return false;
        }

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(rootDir))
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    if (!AreDirectoryEntriesContained(entry, allowedRoot, maxDepth - 1))
                    {
                        return false;
                    }
                }
                else if (!PathWhitelistGuard.IsAllowedContainedFilePath(
                             entry,
                             allowedRoot,
                             maxBytes: entry.EndsWith(".pack", StringComparison.OrdinalIgnoreCase)
                                 ? 2048L * 1024 * 1024
                                 : 256L * 1024 * 1024))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
