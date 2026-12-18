using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads git worktrees for the primary workspace strictly read-only and flags stale/merged worktrees above active ones.
/// </summary>
public sealed partial class WorktreeProvider
{
    private readonly ICommandRunner _commandRunner;

    public WorktreeProvider(ICommandRunner commandRunner)
    {
        _commandRunner = commandRunner;
    }

    public async Task<(IReadOnlyList<WorktreeInfo> Worktrees, SourceHealth Source)> GetWorktreesAsync(
        ResolvedDashboardPaths paths,
        IReadOnlyList<PullRequestInfo> openPullRequests,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var primaryLabel = ResolvePrimaryWorkspaceLabel(paths);

        if (string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) || !Directory.Exists(paths.MobaFlowRepoPath))
        {
            return ([], new SourceHealth("unavailable", now, $"{primaryLabel} repository path not found."));
        }

        var listTask = RunReadOnlyGitAsync(
            paths.MobaFlowRepoPath,
            ["worktree", "list", "--porcelain"],
            TimeSpan.FromSeconds(8),
            cancellationToken);
        var mergeStateTask = ReadLocalBranchMergeStateAsync(paths.MobaFlowRepoPath, cancellationToken);

        await Task.WhenAll(listTask, mergeStateTask).ConfigureAwait(false);

        var result = listTask.Result;
        if (!result.Succeeded)
        {
            return ([], new SourceHealth("unavailable", now, "Unable to execute git worktree list."));
        }

        var openPrByBranch = openPullRequests
            .Where(p => !string.IsNullOrWhiteSpace(p.Branch))
            .GroupBy(p => p.Branch, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Number, StringComparer.OrdinalIgnoreCase);

        var parsed = ParsePorcelain(result.StdOut, paths.MobaFlowRepoPath, primaryLabel, openPrByBranch, mergeStateTask.Result);
        var checkedWorktrees = await PopulateDirtyFlagsAsync(parsed, paths.MobaFlowRepoPath, cancellationToken).ConfigureAwait(false);
        var sorted = checkedWorktrees
            .OrderBy(w => w.Status switch
            {
                "stale" when !w.IsDirty && !w.IsStatusUnknown => 0,
                "stale" => 1,
                "active" => 2,
                _ => 3
            })
            .ThenBy(w => w.FolderName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (sorted, new SourceHealth("ok", now));
    }

    private async Task<List<WorktreeInfo>> PopulateDirtyFlagsAsync(
        IReadOnlyList<ParsedWorktree> parsed,
        string repoRootPath,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(6, 6);
        var tasks = parsed.Select(async entry =>
        {
            if (!Directory.Exists(entry.FullPath))
            {
                return entry.Info with { IsDirty = false, IsStatusUnknown = true };
            }

            if (entry.Info.IsMain)
            {
                return entry.Info;
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var verifiedMetadata = ResolveVerifiedWorktreeMetadata(entry.FullPath, repoRootPath);
                if (verifiedMetadata is null)
                {
                    // Avoid walking up to the parent checkout's .git or following redirected junctions.
                    return entry.Info with { IsDirty = false, IsStatusUnknown = true };
                }

                var (verifiedGitDir, verifiedCommonDir) = verifiedMetadata.Value;
                var statusResult = await _commandRunner.RunAsync(
                    "git",
                    [
                        "--no-optional-locks",
                        "-c",
                        "core.fsmonitor=false",
                        "-c",
                        "core.hooksPath=",
                        "-C",
                        entry.FullPath,
                        $"--git-dir={verifiedGitDir}",
                        $"--work-tree={entry.FullPath}",
                        "status",
                        "--porcelain"
                    ],
                    workingDirectory: null,
                    timeout: TimeSpan.FromSeconds(4),
                    new Dictionary<string, string?> { ["GIT_COMMON_DIR"] = verifiedCommonDir },
                    cancellationToken).ConfigureAwait(false);

                if (!statusResult.Succeeded)
                {
                    return entry.Info with { IsDirty = false, IsStatusUnknown = true };
                }

                var isDirty = !string.IsNullOrWhiteSpace(statusResult.StdOut);
                return entry.Info with { IsDirty = isDirty, IsStatusUnknown = entry.Info.IsStatusUnknown };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (ex is OperationCanceledException)
                {
                    throw;
                }

                return entry.Info with { IsDirty = false, IsStatusUnknown = true };
            }
            finally
            {
                gate.Release();
            }
        });

        return [.. await Task.WhenAll(tasks).ConfigureAwait(false)];
    }

    private Task<CommandResult> RunReadOnlyGitAsync(
        string repoPath,
        IReadOnlyList<string> gitSubArgs,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var args = new List<string>(7 + gitSubArgs.Count)
        {
            "--no-optional-locks",
            "-c",
            "core.fsmonitor=false",
            "-c",
            "core.hooksPath=",
            "-C",
            repoPath
        };
        args.AddRange(gitSubArgs);

        return _commandRunner.RunAsync(
            "git",
            args,
            workingDirectory: null,
            timeout: timeout,
            cancellationToken);
    }

    private static List<ParsedWorktree> ParsePorcelain(
        string stdOut,
        string mobaFlowRepoPath,
        string primaryLabel,
        IReadOnlyDictionary<string, int> openPrByBranch,
        BranchMergeState? mergeState = null)
    {
        var list = new List<ParsedWorktree>();
        var normalizedRoot = NormalizeSlashes(mobaFlowRepoPath).TrimEnd('/');

        string? currentPath = null;
        string currentHead = string.Empty;
        string currentBranch = "(detached)";

        void FlushStanza()
        {
            if (currentPath is null)
            {
                return;
            }

            var fullPath = currentPath.Trim();
            var normalizedPath = NormalizeSlashes(fullPath).TrimEnd('/');
            var isMain = string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(currentBranch, "main", StringComparison.OrdinalIgnoreCase);

            var folderName = ToSafeRelativeFolderName(normalizedPath, normalizedRoot, isMain, primaryLabel);

            int? linkedPr = null;
            string status;
            var isStatusUnknown = false;
            if (isMain)
            {
                status = "main";
            }
            else if (openPrByBranch.TryGetValue(currentBranch, out var prNumber))
            {
                linkedPr = prNumber;
                status = "active";
            }
            else if (string.Equals(currentBranch, "claude/review-from-start", StringComparison.OrdinalIgnoreCase))
            {
                // Standing Claude Monitor checkout worktree.
                status = "active";
            }
            else if (string.IsNullOrWhiteSpace(currentBranch) ||
                     string.Equals(currentBranch, "(detached)", StringComparison.OrdinalIgnoreCase))
            {
                // Detached HEAD worktrees may hold unmerged commits without a branch ref; never mark stale/merged.
                status = "active";
            }
            else if (mergeState is { } verifiedState &&
                     (verifiedState.GoneUpstreamBranches.Contains(currentBranch) ||
                      (verifiedState.MergeCheckSucceeded && verifiedState.MergedBranches.Contains(currentBranch))))
            {
                status = "stale";
            }
            else if (mergeState is null || !mergeState.MergeCheckSucceeded)
            {
                // Fail closed when git integration verification fails so live unmerged work is never flagged stale.
                status = "active";
                isStatusUnknown = true;
            }
            else
            {
                status = "active";
            }

            var info = new WorktreeInfo(
                FolderName: folderName,
                Branch: currentBranch,
                HeadShort: currentHead.Length > 8 ? currentHead[..8] : currentHead,
                IsMain: isMain,
                Status: status,
                LinkedPrNumber: linkedPr,
                IsStatusUnknown: isStatusUnknown);

            list.Add(new ParsedWorktree(info, fullPath));

            currentPath = null;
            currentHead = string.Empty;
            currentBranch = "(detached)";
        }

        var normalizedStdOut = stdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalizedStdOut.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                FlushStanza();
                continue;
            }

            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                currentPath = line["worktree ".Length..].Trim();
            }
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal))
            {
                currentHead = line["HEAD ".Length..].Trim();
            }
            else if (line.StartsWith("branch ", StringComparison.Ordinal))
            {
                var fullRef = line["branch ".Length..].Trim();
                currentBranch = fullRef.StartsWith("refs/heads/", StringComparison.Ordinal)
                    ? fullRef["refs/heads/".Length..]
                    : fullRef;
            }
        }

        FlushStanza();
        return list;
    }

    private static string ToSafeRelativeFolderName(string normalizedPath, string normalizedRoot, bool isMain, string primaryLabel)
    {
        if (isMain)
        {
            return $"{primaryLabel} (main)";
        }

        if (!string.IsNullOrEmpty(normalizedRoot) &&
            normalizedPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[(normalizedRoot.Length + 1)..];
        }

        return Path.GetFileName(normalizedPath);
    }

    internal static string ResolvePrimaryWorkspaceLabel(ResolvedDashboardPaths paths)
    {
        if (string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath))
        {
            return "Workspace";
        }

        var trimmedPrimary = NormalizeComparablePath(paths.MobaFlowRepoPath);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (paths.Workspaces is { Count: > 0 } && !string.IsNullOrEmpty(trimmedPrimary))
        {
            foreach (var ws in paths.Workspaces)
            {
                if (!string.IsNullOrWhiteSpace(ws.RepoPath) &&
                    !string.IsNullOrWhiteSpace(ws.DisplayName) &&
                    string.Equals(NormalizeComparablePath(ws.RepoPath), trimmedPrimary, pathComparison))
                {
                    return ws.DisplayName.Trim();
                }
            }
        }

        var leaf = Path.GetFileName(paths.MobaFlowRepoPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(leaf) ? "Workspace" : leaf;
    }

    private static string NormalizeComparablePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool AreOptionalWorktreeMetadataEntriesReparseFree(string resolvedGitDir, string expectedCommonGitDir)
    {
        const long maxIndexBytes = 64 * 1024 * 1024;
        return IsSafeOptionalMetadataFile(Path.Combine(resolvedGitDir, "index"), resolvedGitDir, maxIndexBytes) &&
               IsSafeOptionalMetadataFile(Path.Combine(resolvedGitDir, "config.worktree"), resolvedGitDir) &&
               IsSafeOptionalMetadataFile(Path.Combine(resolvedGitDir, "HEAD"), resolvedGitDir) &&
               IsSafeOptionalMetadataFile(Path.Combine(expectedCommonGitDir, "config"), expectedCommonGitDir) &&
               IsSafeOptionalMetadataInfoDir(resolvedGitDir) &&
               IsSafeOptionalMetadataInfoDir(expectedCommonGitDir);
    }

    private static bool IsSafeOptionalMetadataInfoDir(string rootGitDir)
    {
        var infoDir = Path.Combine(rootGitDir, "info");
        try
        {
            var attrs = File.GetAttributes(infoDir);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) == 0)
            {
                return false;
            }
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        return PathWhitelistGuard.IsAllowedContainedDirectoryPath(infoDir, rootGitDir) &&
               IsSafeOptionalMetadataFile(Path.Combine(infoDir, "exclude"), rootGitDir) &&
               IsSafeOptionalMetadataFile(Path.Combine(infoDir, "sparse-checkout"), rootGitDir);
    }

    private static bool IsSafeOptionalMetadataFile(
        string filePath,
        string allowedRoot,
        long maxBytes = PathWhitelistGuard.DefaultMaxContainedFileBytes)
    {
        try
        {
            var attrs = File.GetAttributes(filePath);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                return false;
            }
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        return PathWhitelistGuard.IsAllowedContainedFilePath(filePath, allowedRoot, maxBytes);
    }

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    private sealed record ParsedWorktree(WorktreeInfo Info, string FullPath);
}
