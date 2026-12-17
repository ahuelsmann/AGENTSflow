using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class WorktreeProvider
{
    public async Task<(IReadOnlyList<BranchHygieneInfo> Branches, int StaleLocalCount, int StaleRemoteCount)> GetBranchHygieneAsync(
        ResolvedDashboardPaths paths,
        IReadOnlyList<PullRequestInfo> openPullRequests,
        CancellationToken cancellationToken)
    {
        var openPrByBranch = openPullRequests
            .Where(p => !string.IsNullOrWhiteSpace(p.Branch))
            .GroupBy(p => p.Branch, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Number, StringComparer.OrdinalIgnoreCase);

        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sameRepo = !string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) &&
            !string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath) &&
            PathsEqualIgnoringTrailingSeparator(Path.GetFullPath(paths.MobaFlowRepoPath), Path.GetFullPath(paths.AgentsFlowRepoPath), pathComparison);

        var primaryLabel = sameRepo ? "AGENTSflow" : ResolvePrimaryWorkspaceLabel(paths);
        var flowLocalTask = ReadLocalBranchesAsync(paths.MobaFlowRepoPath, primaryLabel, openPrByBranch, cancellationToken);
        var flowRemoteTask = ReadRemoteOriginBranchesAsync(paths.MobaFlowRepoPath, primaryLabel, openPrByBranch, cancellationToken);
        var devLocalTask = sameRepo
            ? Task.FromResult(new List<BranchHygieneInfo>())
            : ReadLocalBranchesAsync(paths.AgentsFlowRepoPath, "AGENTSflow", openPrByBranch: null, cancellationToken);

        await Task.WhenAll(flowLocalTask, flowRemoteTask, devLocalTask).ConfigureAwait(false);

        var all = new List<BranchHygieneInfo>();
        all.AddRange(flowLocalTask.Result);
        all.AddRange(flowRemoteTask.Result);
        all.AddRange(devLocalTask.Result);

        var sorted = all
            .OrderBy(b => b.Status == "stale" ? 0 : 1)
            .ThenBy(b => b.Scope == "local" ? 0 : 1)
            .ThenBy(b => b.Repository, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var staleLocalCount = sorted.Count(b => b.Status == "stale" && b.Scope == "local");
        var staleRemoteCount = sorted.Count(b => b.Status == "stale" && b.Scope == "remote");
        return (sorted, staleLocalCount, staleRemoteCount);
    }

    private async Task<List<BranchHygieneInfo>> ReadLocalBranchesAsync(
        string repoPath,
        string repositoryLabel,
        IReadOnlyDictionary<string, int>? openPrByBranch,
        CancellationToken cancellationToken)
    {
        var list = new List<BranchHygieneInfo>();
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return list;
        }

        var result = await RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)|%(upstream:track)", "refs/heads"],
            TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return list;
        }

        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('|', 2);
            var name = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "main", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var track = parts.Length > 1 ? parts[1].Trim() : string.Empty;
            var upstreamGone = track.Contains("[gone]", StringComparison.OrdinalIgnoreCase);
            var (status, linkedPr) = ClassifyBranchStatus(name, openPrByBranch);

            list.Add(new BranchHygieneInfo(
                Repository: repositoryLabel,
                Name: name,
                Scope: "local",
                Status: status,
                UpstreamGone: upstreamGone,
                LinkedPrNumber: linkedPr));
        }

        return list;
    }

    private async Task<List<BranchHygieneInfo>> ReadRemoteOriginBranchesAsync(
        string repoPath,
        string repositoryLabel,
        IReadOnlyDictionary<string, int> openPrByBranch,
        CancellationToken cancellationToken)
    {
        var list = new List<BranchHygieneInfo>();
        if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
        {
            return list;
        }

        var result = await RunReadOnlyGitAsync(
            repoPath,
            ["for-each-ref", "--format=%(refname:short)", "refs/remotes/origin"],
            TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return list;
        }

        var normalized = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var rawName = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(rawName) ||
                string.Equals(rawName, "origin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawName, "origin/HEAD", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawName, "origin/main", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var branchName = rawName.StartsWith("origin/", StringComparison.OrdinalIgnoreCase)
                ? rawName["origin/".Length..]
                : rawName;

            if (string.IsNullOrWhiteSpace(branchName) ||
                string.Equals(branchName, "main", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (status, linkedPr) = ClassifyBranchStatus(branchName, openPrByBranch);
            list.Add(new BranchHygieneInfo(
                Repository: repositoryLabel,
                Name: branchName,
                Scope: "remote",
                Status: status,
                UpstreamGone: false,
                LinkedPrNumber: linkedPr));
        }

        return list;
    }

    private static (string Status, int? LinkedPr) ClassifyBranchStatus(
        string branchName,
        IReadOnlyDictionary<string, int>? openPrByBranch)
    {
        if (openPrByBranch is null)
        {
            return ("stale", null);
        }

        if (openPrByBranch.TryGetValue(branchName, out var prNumber))
        {
            return ("active", prNumber);
        }

        if (string.Equals(branchName, "claude/review-from-start", StringComparison.OrdinalIgnoreCase))
        {
            return ("active", null);
        }

        return ("stale", null);
    }

    private static (string GitDir, string CommonGitDir)? ResolveVerifiedWorktreeMetadata(string worktreePath, string repoRootPath)
    {
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(worktreePath, worktreePath))
        {
            return null;
        }

        var dotGitPath = Path.Combine(worktreePath, ".git");
        var resolvedGitDir = ResolveContainedDotGitPointer(dotGitPath, worktreePath, worktreePath);
        var expectedCommonGitDir = ResolveExpectedCommonGitDir(repoRootPath);
        if (resolvedGitDir is null || expectedCommonGitDir is null)
        {
            return null;
        }

        var expectedMetadataRoot = Path.Combine(expectedCommonGitDir, "worktrees");
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(expectedMetadataRoot, expectedCommonGitDir) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(resolvedGitDir, expectedMetadataRoot))
        {
            return null;
        }

        var resolvedCandidateCommonDir = ResolveContainedPathReference(
            Path.Combine(resolvedGitDir, "commondir"),
            resolvedGitDir);
        var resolvedBackPointer = ResolveContainedPathReference(
            Path.Combine(resolvedGitDir, "gitdir"),
            resolvedGitDir);

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (resolvedCandidateCommonDir is null ||
            resolvedBackPointer is null ||
            !PathsEqualIgnoringTrailingSeparator(resolvedCandidateCommonDir, expectedCommonGitDir, pathComparison) ||
            !PathsEqualIgnoringTrailingSeparator(resolvedBackPointer, Path.GetFullPath(dotGitPath), pathComparison) ||
            !AreOptionalWorktreeMetadataEntriesReparseFree(resolvedGitDir, expectedCommonGitDir))
        {
            return null;
        }

        return (resolvedGitDir, expectedCommonGitDir);
    }

    private static string? ResolveExpectedCommonGitDir(string repoRootPath)
    {
        if (string.IsNullOrWhiteSpace(repoRootPath))
        {
            return null;
        }

        var repoDotGit = Path.Combine(repoRootPath, ".git");
        if (Directory.Exists(repoDotGit))
        {
            return PathWhitelistGuard.IsAllowedContainedDirectoryPath(repoDotGit, repoDotGit)
                ? Path.GetFullPath(repoDotGit)
                : null;
        }

        var resolvedRepoGitDir = ResolveContainedDotGitPointer(repoDotGit, repoRootPath, repoRootPath);
        if (resolvedRepoGitDir is null ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(resolvedRepoGitDir, resolvedRepoGitDir))
        {
            return null;
        }

        var commonDirFile = Path.Combine(resolvedRepoGitDir, "commondir");
        if (!File.Exists(commonDirFile))
        {
            // Support `git init --separate-git-dir`, where the .git file points directly at the common git dir.
            return Directory.Exists(Path.Combine(resolvedRepoGitDir, "worktrees"))
                ? resolvedRepoGitDir
                : null;
        }

        var commonGitDir = ResolveContainedPathReference(commonDirFile, resolvedRepoGitDir);
        return commonGitDir is not null &&
               PathWhitelistGuard.IsAllowedContainedDirectoryPath(commonGitDir, commonGitDir)
            ? commonGitDir
            : null;
    }

    private static string? ResolveContainedDotGitPointer(string dotGitPath, string fileRoot, string baseDir)
    {
        var content = ReadSingleLineMetadataFile(dotGitPath, fileRoot);
        if (content is null || !content.StartsWith("gitdir: ", StringComparison.Ordinal))
        {
            return null;
        }

        var rawTarget = content["gitdir: ".Length..].TrimEnd(' ', '\t');
        return ResolveTargetPathSafely(rawTarget, baseDir);
    }

    private static string? ResolveContainedPathReference(string filePath, string allowedRoot)
    {
        var rawTarget = ReadSingleLineMetadataFile(filePath, allowedRoot)?.TrimEnd(' ', '\t');
        return ResolveTargetPathSafely(rawTarget, allowedRoot);
    }

    private static readonly System.Text.UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string? ReadSingleLineMetadataFile(string filePath, string allowedRoot)
    {
        const int maxMetadataBytes = 4096;
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, allowedRoot, maxBytes: maxMetadataBytes))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, allowedRoot) || stream.Length > maxMetadataBytes)
            {
                return null;
            }

            var buffer = new byte[maxMetadataBytes];
            var totalRead = 0;
            while (totalRead < maxMetadataBytes)
            {
                var read = stream.Read(buffer, totalRead, maxMetadataBytes - totalRead);
                if (read == 0) { break; }
                totalRead += read;
            }

            if (totalRead == 0 || stream.Length > maxMetadataBytes) { return null; }
            var bytes = buffer.AsSpan(0, totalRead);
            if (HasByteOrderMark(bytes) || bytes.Contains((byte)0)) { return null; }

            // Match Git's single-line metadata file parsing so trailing lines cannot be ignored silently.
            var trimmedEnding = s_strictUtf8.GetString(bytes).TrimEnd('\r', '\n');
            return string.IsNullOrWhiteSpace(trimmedEnding) || trimmedEnding.IndexOfAny(['\r', '\n']) >= 0
                ? null
                : trimmedEnding;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool HasByteOrderMark(ReadOnlySpan<byte> bytes) =>
        (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ||
        (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)));

    private static string? ResolveTargetPathSafely(string? rawTarget, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(rawTarget) || rawTarget.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var normalizedInput = rawTarget.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (normalizedInput.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return null;
        }

        string current;
        string remainder;
        if (Path.IsPathRooted(normalizedInput))
        {
            // Reject drive-relative ("C:foo") or root-relative ("\foo") Windows paths before combining.
            if (!Path.IsPathFullyQualified(normalizedInput))
            {
                return null;
            }

            var root = Path.GetPathRoot(normalizedInput);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            current = root;
            remainder = normalizedInput[root.Length..];
        }
        else
        {
            if (OperatingSystem.IsWindows() && normalizedInput.Contains(':', StringComparison.Ordinal))
            {
                return null;
            }

            current = Path.GetFullPath(baseDir);
            remainder = normalizedInput;
        }

        var segments = remainder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                // Verify the directory being stepped out of exists and is not a reparse point before collapsing '..'.
                if (!TryGetNonReparseAttributes(current, out var parentAttrs) ||
                    (parentAttrs & FileAttributes.Directory) == 0)
                {
                    return null;
                }

                var parent = Directory.GetParent(current);
                if (parent is null)
                {
                    return null;
                }

                current = parent.FullName;
                continue;
            }

            current = Path.Combine(current, segment);
            if (!TryGetNonReparseAttributes(current, out var segmentAttrs))
            {
                return null;
            }

            // Every intermediate segment must be a verified non-reparse directory.
            if (i < segments.Length - 1 && (segmentAttrs & FileAttributes.Directory) == 0)
            {
                return null;
            }
        }

        return Path.GetFullPath(current);
    }

    private static bool TryGetNonReparseAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            attributes = default;
            return false;
        }
    }

    private static bool PathsEqualIgnoringTrailingSeparator(string left, string right, StringComparison comparison) =>
        string.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            comparison);
}
