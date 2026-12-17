using System.Globalization;
using AGENTSflow.Scheduler.Core.Abstractions;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;

namespace AGENTSflow.Scheduler.Core.Runners;

public sealed partial class DailyAuditRunner
{
    private sealed record GitWorktreeEntry(string Path, string? Branch, bool IsPrunable);

    private async Task<int?> ReadCommitsSinceLastAuditAsync(
        string workspacePath,
        SwarmBusProjectSnapshot? projectState,
        CancellationToken cancellationToken)
    {
        if (projectState is null)
        {
            return null;
        }

        var rawSha = projectState.LastAuditSha?.Trim();
        if (!string.IsNullOrWhiteSpace(rawSha) &&
            rawSha.Length is >= 7 and <= 40 &&
            rawSha.All(char.IsAsciiHexDigit))
        {
            var mainTipResult = await RunSafeGitAsync(
                workspacePath,
                ["rev-parse", "--verify", "--quiet", "main"],
                cancellationToken).ConfigureAwait(false);
            var mainTipSha = mainTipResult.Succeeded ? mainTipResult.StdOut.Trim().ToLowerInvariant() : string.Empty;
            if (mainTipSha.Length is < 7 or > 40 || !mainTipSha.All(char.IsAsciiHexDigit))
            {
                return null;
            }

            var normalizedSha = rawSha.ToLowerInvariant();
            var ancestor = await RunSafeGitAsync(
                workspacePath,
                ["merge-base", "--is-ancestor", normalizedSha, mainTipSha],
                cancellationToken).ConfigureAwait(false);
            if (!ancestor.Succeeded)
            {
                return null;
            }

            var countResult = await RunSafeGitAsync(
                workspacePath,
                ["rev-list", "--count", $"{normalizedSha}..{mainTipSha}"],
                cancellationToken).ConfigureAwait(false);

            return countResult.Succeeded &&
                   int.TryParse(countResult.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                   parsed >= 0
                ? parsed
                : null;
        }

        if (projectState.LastAuditAtUtc is { } lastAuditAt)
        {
            var iso = lastAuditAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            var sinceResult = await RunSafeGitAsync(
                workspacePath,
                ["rev-list", "--count", $"--since={iso}", "main"],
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

    private async Task<int?> ReadSrcCommitsSinceLastDocUpdateAsync(
        string workspacePath,
        CancellationToken cancellationToken)
    {
        var docLog = await RunSafeGitAsync(
            workspacePath,
            ["log", "-n", "1", "--format=%H", "--", "README.md", "CHANGELOG.md", "docs"],
            cancellationToken).ConfigureAwait(false);

        var lastDocSha = docLog.Succeeded ? docLog.StdOut.Trim() : string.Empty;
        if (lastDocSha.Length is < 7 or > 40 || !lastDocSha.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        var countResult = await RunSafeGitAsync(
            workspacePath,
            ["rev-list", "--count", $"{lastDocSha}..HEAD", "--", "src"],
            cancellationToken).ConfigureAwait(false);

        return countResult.Succeeded &&
               int.TryParse(countResult.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) &&
               count >= 0
            ? count
            : null;
    }

    private Task<ProcessRunResult> RunSafeGitAsync(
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
            repoPath,
        };
        args.AddRange(gitSubArgs);

        return _processRunner.RunAsync("git", args, workingDirectory: null, GitTimeout, cancellationToken);
    }

    private string ResolveWorkspaceId(string workspacePath)
    {
        if (_fileSystem.FileExists(Path.Combine(workspacePath, "AGENTSflow.slnx")))
        {
            return "agentsflow";
        }

        var folder = Path.GetFileName(workspacePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return WorkspaceIdAliases.Normalize(string.IsNullOrWhiteSpace(folder) ? "default" : folder);
    }

    private static SwarmBusProjectSnapshot? FindMatchingProject(
        IReadOnlyList<SwarmBusProjectSnapshot> projects,
        string workspaceId) =>
        projects.FirstOrDefault(p => WorkspaceIdAliases.AreEquivalent(p.WorkspaceId, workspaceId));

    private static List<GitWorktreeEntry> ParseWorktreePorcelain(string stdout)
    {
        var entries = new List<GitWorktreeEntry>();
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return entries;
        }

        string? currentPath = null;
        string? currentBranch = null;
        var isPrunable = false;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(currentPath))
            {
                entries.Add(new GitWorktreeEntry(currentPath, currentBranch, isPrunable));
            }

            currentPath = null;
            currentBranch = null;
            isPrunable = false;
        }

        var normalized = stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalized.Split('\n'))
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
            else if (line.StartsWith("branch ", StringComparison.Ordinal))
            {
                var fullRef = line["branch ".Length..].Trim();
                currentBranch = fullRef.StartsWith("refs/heads/", StringComparison.Ordinal)
                    ? fullRef["refs/heads/".Length..]
                    : fullRef;
            }
            else if (line.Equals("prunable", StringComparison.Ordinal) ||
                     line.StartsWith("prunable ", StringComparison.Ordinal))
            {
                isPrunable = true;
            }
        }

        Flush();
        return entries;
    }

    private static int CountNonEmptyLines(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return 0;
        }

        var normalized = stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Count(static l => !string.IsNullOrWhiteSpace(l));
    }

    private static bool PathsEqual(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(
            left.Replace('\\', '/').TrimEnd('/'),
            right.Replace('\\', '/').TrimEnd('/'),
            comparison);
    }

    private static string FormatGitError(ProcessRunResult result)
    {
        if (result.TimedOut) return "timed out";
        if (result.NotFound) return "git executable not found";
        return string.IsNullOrWhiteSpace(result.StdErr) ? $"exit code {result.ExitCode}" : result.StdErr.Trim();
    }
}
