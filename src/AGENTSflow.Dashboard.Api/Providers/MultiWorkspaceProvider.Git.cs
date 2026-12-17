using System.Globalization;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class MultiWorkspaceProvider
{
    private async Task<WorkspaceGitResult> InspectWorkspaceGitAsync(
        ResolvedWorkspace ws,
        SwarmBusProjectStateInfo? wsProjectState,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ws.RepoPath) || !Directory.Exists(ws.RepoPath))
        {
            return new WorkspaceGitResult(
                RepoAvailable: false,
                HeadShort: null,
                HeadSubject: null,
                HeadCommittedAtUtc: null,
                ActiveWorktrees: [],
                Shipped24h: [],
                Commits24hCount: 0,
                StatusNotice: ws.PathNotice,
                CommitsSinceLastAudit: null);
        }

        var worktreeTask = ReadActiveWorktreesAsync(ws.RepoPath, cancellationToken);
        var log24hTask = ReadCommitsAsync(ws, since24Hours: true, limit: 12, cancellationToken);
        var revCountTask = ReadCommitCount24hAsync(ws.RepoPath, cancellationToken);
        var auditCountTask = ReadCommitsSinceLastAuditAsync(ws.RepoPath, wsProjectState, cancellationToken);

        await Task.WhenAll(worktreeTask, log24hTask, revCountTask, auditCountTask).ConfigureAwait(false);

        var (worktrees, worktreeError) = worktreeTask.Result;
        var (commits24h, logError) = log24hTask.Result;
        var (revCount, revCountError) = revCountTask.Result;
        var commitsSinceLastAudit = auditCountTask.Result;

        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(worktreeError)) errors.Add(worktreeError);
        if (!string.IsNullOrWhiteSpace(logError)) errors.Add(logError);
        if (!string.IsNullOrWhiteSpace(revCountError)) errors.Add(revCountError);

        string? headShort = null;
        string? headSubject = null;
        DateTimeOffset? headCommittedAtUtc = null;

        if (commits24h.Count > 0)
        {
            headShort = commits24h[0].ShortSha;
            headSubject = commits24h[0].Subject;
            headCommittedAtUtc = commits24h[0].CommittedAtUtc;
        }
        else if (string.IsNullOrWhiteSpace(logError))
        {
            var (latest, latestError) = await ReadCommitsAsync(ws, since24Hours: false, limit: 1, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(latestError))
            {
                errors.Add(latestError);
            }
            else if (latest.Count > 0)
            {
                headShort = latest[0].ShortSha;
                headSubject = latest[0].Subject;
                headCommittedAtUtc = latest[0].CommittedAtUtc;
            }
        }

        var accurateCount = revCount.HasValue
            ? Math.Max(revCount.Value, commits24h.Count)
            : commits24h.Count;

        return new WorkspaceGitResult(
            RepoAvailable: true,
            HeadShort: headShort,
            HeadSubject: headSubject,
            HeadCommittedAtUtc: headCommittedAtUtc,
            ActiveWorktrees: worktrees,
            Shipped24h: commits24h,
            Commits24hCount: accurateCount,
            StatusNotice: errors.Count > 0 ? string.Join("; ", errors) : null,
            CommitsSinceLastAudit: commitsSinceLastAudit);
    }

    private Task<CommandResult> RunSafeGitAsync(
        string repoPath,
        IReadOnlyList<string> gitSubArgs,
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
            timeout: GitTimeout,
            cancellationToken);
    }

    private async Task<(List<WorktreeInfo> Worktrees, string? Error)> ReadActiveWorktreesAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunSafeGitAsync(repoPath, ["worktree", "list", "--porcelain"], cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return ([], FormatGitFailure("git worktree list", result));
        }

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            return ([], null);
        }

        var normalizedRoot = NormalizeSlashes(repoPath).TrimEnd('/');
        var list = new List<WorktreeInfo>();

        string? currentPath = null;
        var currentHead = string.Empty;
        var currentBranch = "(detached)";

        void Flush()
        {
            if (currentPath is null)
            {
                return;
            }

            var normalizedPath = NormalizeSlashes(currentPath.Trim()).TrimEnd('/');
            var isMain = string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(currentBranch, "main", StringComparison.OrdinalIgnoreCase);

            if (!isMain)
            {
                var folderName = !string.IsNullOrEmpty(normalizedRoot) &&
                                 normalizedPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase)
                    ? normalizedPath[(normalizedRoot.Length + 1)..]
                    : Path.GetFileName(normalizedPath);

                list.Add(new WorktreeInfo(
                    FolderName: folderName,
                    Branch: currentBranch,
                    HeadShort: currentHead.Length > 8 ? currentHead[..8] : currentHead,
                    IsMain: false,
                    Status: "active",
                    LinkedPrNumber: null,
                    IsDirty: false));
            }

            currentPath = null;
            currentHead = string.Empty;
            currentBranch = "(detached)";
        }

        var normalizedStdOut = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalizedStdOut.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                Flush();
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

        Flush();
        return (list, null);
    }

    private async Task<(int? Count, string? Error)> ReadCommitCount24hAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunSafeGitAsync(
            repoPath,
            ["rev-list", "--count", "--since=24.hours.ago", "HEAD"],
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return (null, FormatGitFailure("git rev-list", result));
        }

        return int.TryParse(result.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? (parsed, null)
            : (null, null);
    }

    private async Task<int?> ReadCommitsSinceLastAuditAsync(
        string repoPath,
        SwarmBusProjectStateInfo? wsProjectState,
        CancellationToken cancellationToken)
    {
        if (wsProjectState is null)
        {
            return null;
        }

        var rawSha = wsProjectState.LastAuditSha?.Trim();
        if (!string.IsNullOrWhiteSpace(rawSha) &&
            rawSha.Length is >= 7 and <= 40 &&
            rawSha.All(char.IsAsciiHexDigit))
        {
            var mainTipResult = await RunSafeGitAsync(
                repoPath,
                ["rev-parse", "--verify", "--quiet", "main"],
                cancellationToken).ConfigureAwait(false);
            var mainTipSha = mainTipResult.Succeeded ? mainTipResult.StdOut.Trim().ToLowerInvariant() : string.Empty;
            if (mainTipSha.Length is < 7 or > 40 || !mainTipSha.All(char.IsAsciiHexDigit))
            {
                return null;
            }

            var normalizedSha = rawSha.ToLowerInvariant();
            var ancestorResult = await RunSafeGitAsync(
                repoPath,
                ["merge-base", "--is-ancestor", normalizedSha, mainTipSha],
                cancellationToken).ConfigureAwait(false);

            if (!ancestorResult.Succeeded)
            {
                return null;
            }

            var shaResult = await RunSafeGitAsync(
                repoPath,
                ["rev-list", "--count", $"{normalizedSha}..{mainTipSha}"],
                cancellationToken).ConfigureAwait(false);

            return shaResult.Succeeded &&
                   int.TryParse(shaResult.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) &&
                   count >= 0
                ? count
                : null;
        }

        if (wsProjectState.LastAuditAtUtc is { } lastAuditAtUtc)
        {
            var sinceIso = lastAuditAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            var sinceResult = await RunSafeGitAsync(
                repoPath,
                ["rev-list", "--count", $"--since={sinceIso}", "main"],
                cancellationToken).ConfigureAwait(false);

            if (sinceResult.Succeeded &&
                int.TryParse(sinceResult.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) &&
                count >= 0)
            {
                return count;
            }
        }

        return null;
    }

    private async Task<(List<ShippedCommitInfo> Commits, string? Error)> ReadCommitsAsync(
        ResolvedWorkspace ws,
        bool since24Hours,
        int limit,
        CancellationToken cancellationToken)
    {
        var args = new List<string> { "log", "-n", limit.ToString(CultureInfo.InvariantCulture) };
        if (since24Hours)
        {
            args.Add("--since=24 hours ago");
        }

        args.Add("--format=%H%x09%h%x09%cI%x09%s");

        var result = await RunSafeGitAsync(ws.RepoPath, args, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return ([], FormatGitFailure("git log", result));
        }

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            return ([], null);
        }

        var commits = new List<ShippedCommitInfo>();
        var normalizedStdOut = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalizedStdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('\t', 4);
            if (parts.Length < 4)
            {
                continue;
            }

            var sha = parts[0].Trim();
            var shortSha = parts[1].Trim();
            var dateRaw = parts[2].Trim();
            var subject = parts[3].Trim();
            if (string.IsNullOrWhiteSpace(sha) || string.IsNullOrWhiteSpace(shortSha))
            {
                continue;
            }

            var committedAt = DateTimeOffset.TryParse(
                dateRaw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed)
                ? parsed
                : DateTimeOffset.UtcNow;

            commits.Add(new ShippedCommitInfo(
                WorkspaceId: ws.WorkspaceId,
                ProjectName: ws.DisplayName,
                GitHubRepository: ws.GitHubRepository,
                CommitSha: sha,
                ShortSha: shortSha,
                Subject: subject,
                CommittedAtUtc: committedAt,
                CommitUrl: $"https://github.com/{ws.GitHubRepository}/commit/{sha}"));
        }

        return (commits, null);
    }

    private static string FormatGitFailure(string operation, CommandResult result)
    {
        if (result.TimedOut) return $"{operation} timed out";
        if (result.NotFound) return $"{operation}: git executable not found";

        var detail = string.IsNullOrWhiteSpace(result.StdErr) ? $"exit {result.ExitCode}" : result.StdErr.Trim();
        return $"{operation} failed ({detail})";
    }

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    private sealed record WorkspaceGitResult(
        bool RepoAvailable,
        string? HeadShort,
        string? HeadSubject,
        DateTimeOffset? HeadCommittedAtUtc,
        IReadOnlyList<WorktreeInfo> ActiveWorktrees,
        IReadOnlyList<ShippedCommitInfo> Shipped24h,
        int Commits24hCount,
        string? StatusNotice,
        int? CommitsSinceLastAudit);
}
