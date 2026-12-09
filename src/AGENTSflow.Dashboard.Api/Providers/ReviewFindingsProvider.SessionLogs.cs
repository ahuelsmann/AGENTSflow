using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    private const int MaxSessionFilesPerTool = 60;
    private const long MaxSessionFileBytes = 4 * 1024 * 1024;
    private const int MaxClaudeHeadLines = 30;

    private sealed record ReviewSessionVerdict(
        string Repo,
        string WorkspaceId,
        int IssueNumber,
        string ModelFamily,
        string Role,
        DateTimeOffset TimestampUtc,
        string VerdictText);

    private static async Task<(List<ParsedFindingCandidate> Findings, List<ReviewPassMarker> Passes)>
        ReadLedgerAndSessionFindingsAsync(
            ResolvedDashboardPaths paths,
            IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
            DateTimeOffset now,
            List<string> notices,
            CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();

        var findings = new List<ParsedFindingCandidate>();
        var passes = new List<ReviewPassMarker>();

        await ReadStructuredJsonlLedgersAsync(paths, workspaces, findings, notices, cancellationToken).ConfigureAwait(false);

        var sessionVerdicts = new List<ReviewSessionVerdict>();
        await CollectCodexReviewVerdictsAsync(paths.CodexHomePath, workspaces, now, sessionVerdicts, cancellationToken).ConfigureAwait(false);
        await CollectClaudeReviewVerdictsAsync(paths.ClaudeHomePath, workspaces, now, sessionVerdicts, cancellationToken).ConfigureAwait(false);

        foreach (var group in sessionVerdicts.GroupBy(static v => (v.Repo.ToLowerInvariant(), v.IssueNumber, v.ModelFamily.ToLowerInvariant())))
        {
            var ordered = group.OrderBy(static v => v.TimestampUtc).ToList();
            var round = 1;
            DateTimeOffset? prevTs = null;

            foreach (var verdict in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (prevTs.HasValue && (verdict.TimestampUtc - prevTs.Value) > TimeSpan.FromMinutes(6))
                {
                    round++;
                }

                var effectiveRound = InferRound(verdict.VerdictText, round);
                prevTs = verdict.TimestampUtc;

                if (IsPassVerdict(verdict.VerdictText))
                {
                    passes.Add(new ReviewPassMarker(verdict.Repo, verdict.IssueNumber, verdict.ModelFamily, verdict.TimestampUtc, effectiveRound));
                }

                var extracted = ExtractStructuredFindingsFromText(verdict.VerdictText, defaultStatus: "open");
                foreach (var (severity, summary, status) in extracted)
                {
                    findings.Add(new ParsedFindingCandidate(
                        Repo: verdict.Repo,
                        WorkspaceId: verdict.WorkspaceId,
                        IssueNumber: verdict.IssueNumber,
                        ModelFamily: verdict.ModelFamily,
                        Role: verdict.Role,
                        Severity: severity,
                        Category: InferCategory(null, summary),
                        Summary: summary,
                        Status: status,
                        Round: effectiveRound,
                        TimestampUtc: verdict.TimestampUtc,
                        Source: "review-ledger"));
                }
            }
        }

        return (findings, passes);
    }

    private static async Task CollectCodexReviewVerdictsAsync(
        string codexHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        DateTimeOffset now,
        List<ReviewSessionVerdict> output,
        CancellationToken cancellationToken)
    {
        var sessionsRoot = Path.Combine(codexHomePath ?? string.Empty, "sessions");
        if (string.IsNullOrWhiteSpace(codexHomePath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(sessionsRoot, codexHomePath))
        {
            return;
        }

        var cutoffUtc = now.Subtract(SessionLookbackWindow).UtcDateTime;
        var files = EnumerateRecentJsonlFiles(sessionsRoot, cutoffUtc, MaxSessionFilesPerTool);
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, codexHomePath, MaxSessionFileBytes))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, codexHomePath))
                {
                    continue;
                }

                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? cwd = null;
                string? sessionModel = null;
                string? modelProvider = null;
                string? latestTurnId = null;
                string? latestTurnModel = null;
                bool? latestTurnReadOnly = null;
                var turnMetadata = new Dictionary<string, (string? Model, bool? IsReadOnly)>(StringComparer.Ordinal);
                var fileWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
                (string ModelFamily, string VerdictText, DateTimeOffset TimestampUtc)? matchedVerdict = null;

                string? line;
                while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
                {
                    if (line.Contains("\"session_meta\"", StringComparison.Ordinal))
                    {
                        TryExtractCodexSessionMeta(line, ref cwd, ref sessionModel, ref modelProvider);
                    }
                    else if (line.Contains("\"turn_context\"", StringComparison.Ordinal))
                    {
                        TryExtractCodexTurnContext(
                            line,
                            turnMetadata,
                            ref latestTurnId,
                            ref latestTurnModel,
                            ref latestTurnReadOnly);
                    }
                    else if (line.Contains("\"task_complete\"", StringComparison.Ordinal))
                    {
                        TryExtractCodexTaskComplete(
                            line,
                            turnMetadata,
                            latestTurnId,
                            latestTurnModel,
                            latestTurnReadOnly,
                            sessionModel,
                            modelProvider,
                            fileWriteUtc,
                            ref matchedVerdict);
                    }
                }

                if (string.IsNullOrWhiteSpace(cwd) ||
                    matchedVerdict is null ||
                    !TryMapWorktreeContext(cwd, workspaces, out var ws, out var issueNumber))
                {
                    continue;
                }

                output.Add(new ReviewSessionVerdict(
                    Repo: ws.GitHubRepository,
                    WorkspaceId: ws.WorkspaceId,
                    IssueNumber: issueNumber,
                    ModelFamily: matchedVerdict.Value.ModelFamily,
                    Role: "Cross-Family Reviewer",
                    TimestampUtc: matchedVerdict.Value.TimestampUtc,
                    VerdictText: matchedVerdict.Value.VerdictText));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Skip unreadable or malformed rollout files fail-closed.
            }
        }
    }

    private static async Task CollectClaudeReviewVerdictsAsync(
        string claudeHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        DateTimeOffset now,
        List<ReviewSessionVerdict> output,
        CancellationToken cancellationToken)
    {
        var projectsRoot = Path.Combine(claudeHomePath ?? string.Empty, "projects");
        if (string.IsNullOrWhiteSpace(claudeHomePath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(projectsRoot, claudeHomePath))
        {
            return;
        }

        var cutoffUtc = now.Subtract(SessionLookbackWindow).UtcDateTime;
        var files = EnumerateRecentJsonlFiles(projectsRoot, cutoffUtc, MaxSessionFilesPerTool);
        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, claudeHomePath, MaxSessionFileBytes))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, claudeHomePath))
                {
                    continue;
                }

                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? cwd = null;
                var fileWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
                (string ModelFamily, string VerdictText, DateTimeOffset TimestampUtc)? matchedVerdict = null;

                string? line;
                var lineIndex = 0;
                while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
                {
                    lineIndex++;
                    if (cwd is null && lineIndex <= MaxClaudeHeadLines && line.Contains("\"cwd\"", StringComparison.Ordinal))
                    {
                        TryExtractClaudeCwd(line, ref cwd);
                    }

                    if (cwd is null && lineIndex > MaxClaudeHeadLines)
                    {
                        break;
                    }

                    if (!line.Contains("\"assistant\"", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    TryExtractClaudeAssistantVerdict(line, fileWriteUtc, ref matchedVerdict);
                }

                if (string.IsNullOrWhiteSpace(cwd) ||
                    matchedVerdict is null ||
                    !TryMapWorktreeContext(cwd, workspaces, out var ws, out var issueNumber))
                {
                    continue;
                }

                output.Add(new ReviewSessionVerdict(
                    Repo: ws.GitHubRepository,
                    WorkspaceId: ws.WorkspaceId,
                    IssueNumber: issueNumber,
                    ModelFamily: matchedVerdict.Value.ModelFamily,
                    Role: "Cross-Family Reviewer",
                    TimestampUtc: matchedVerdict.Value.TimestampUtc,
                    VerdictText: matchedVerdict.Value.VerdictText));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Skip unreadable or malformed session files fail-closed.
            }
        }
    }
}
