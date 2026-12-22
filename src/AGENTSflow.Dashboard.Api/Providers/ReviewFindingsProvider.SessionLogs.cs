using System.Collections.Concurrent;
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
    private const int MaxCachedSessionFiles = 512;
    private const int MaxParallelSessionReads = 6;

    private sealed record CachedSessionVerdictScan(
        long FileLength,
        long LastWriteUtcTicks,
        CachedRawVerdict? Verdict);

    private sealed record CachedRawVerdict(
        string Cwd,
        string ModelFamily,
        string Role,
        DateTimeOffset TimestampUtc,
        string VerdictText);

    private static readonly ConcurrentDictionary<string, CachedSessionVerdictScan> SessionScanCache =
        new(StringComparer.OrdinalIgnoreCase);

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
        cancellationToken.ThrowIfCancellationRequested();

        var findings = new List<ParsedFindingCandidate>();
        var passes = new List<ReviewPassMarker>();

        var ledgerTask = ReadStructuredJsonlLedgersAsync(paths, workspaces, findings, notices, cancellationToken);
        var codexTask = CollectCodexReviewVerdictsAsync(paths.CodexHomePath, workspaces, now, cancellationToken);
        var claudeTask = CollectClaudeReviewVerdictsAsync(paths.ClaudeHomePath, workspaces, now, cancellationToken);

        await Task.WhenAll(ledgerTask, codexTask, claudeTask).ConfigureAwait(false);

        var sessionVerdicts = new List<ReviewSessionVerdict>(codexTask.Result.Count + claudeTask.Result.Count);
        sessionVerdicts.AddRange(codexTask.Result);
        sessionVerdicts.AddRange(claudeTask.Result);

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

    private static async Task<List<ReviewSessionVerdict>> CollectCodexReviewVerdictsAsync(
        string codexHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var sessionsRoot = Path.Combine(codexHomePath ?? string.Empty, "sessions");
        if (string.IsNullOrWhiteSpace(codexHomePath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(sessionsRoot, codexHomePath))
        {
            return [];
        }

        var cutoffUtc = now.Subtract(SessionLookbackWindow).UtcDateTime;
        var files = EnumerateRecentJsonlFiles(sessionsRoot, cutoffUtc, MaxSessionFilesPerTool);
        if (files.Count == 0)
        {
            return [];
        }

        var collected = new ConcurrentBag<ReviewSessionVerdict>();
        await Parallel.ForEachAsync(
            files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxParallelSessionReads,
                CancellationToken = cancellationToken
            },
            async (filePath, ct) =>
            {
                var verdict = await ScanCodexVerdictFileAsync(filePath, codexHomePath, workspaces, ct).ConfigureAwait(false);
                if (verdict is not null)
                {
                    collected.Add(verdict);
                }
            }).ConfigureAwait(false);

        return [.. collected];
    }

    private static async Task<ReviewSessionVerdict?> ScanCodexVerdictFileAsync(
        string filePath,
        string codexHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        CancellationToken cancellationToken)
    {
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, codexHomePath, MaxSessionFileBytes))
        {
            return null;
        }

        try
        {
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists || fileInfo.Length > MaxSessionFileBytes)
            {
                return null;
            }

            var length = fileInfo.Length;
            var writeTicks = fileInfo.LastWriteTimeUtc.Ticks;
            var fullPath = Path.GetFullPath(filePath);
            if (SessionScanCache.TryGetValue(fullPath, out var cached) &&
                cached.FileLength == length &&
                cached.LastWriteUtcTicks == writeTicks)
            {
                return MapCachedVerdict(cached.Verdict, workspaces);
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, codexHomePath))
            {
                return null;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? cwd = null;
            string? sessionModel = null;
            string? modelProvider = null;
            string? latestTurnId = null;
            string? latestTurnModel = null;
            bool? latestTurnReadOnly = null;
            var turnMetadata = new Dictionary<string, (string? Model, bool? IsReadOnly)>(StringComparer.Ordinal);
            var fileWriteUtc = new DateTimeOffset(writeTicks, TimeSpan.Zero);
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

            var rawSummary = !string.IsNullOrWhiteSpace(cwd) && matchedVerdict is not null
                ? new CachedRawVerdict(
                    cwd,
                    matchedVerdict.Value.ModelFamily,
                    "Cross-Family Reviewer",
                    matchedVerdict.Value.TimestampUtc,
                    matchedVerdict.Value.VerdictText)
                : null;
            CacheSessionScan(fullPath, length, writeTicks, rawSummary);
            return MapCachedVerdict(rawSummary, workspaces);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<List<ReviewSessionVerdict>> CollectClaudeReviewVerdictsAsync(
        string claudeHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var projectsRoot = Path.Combine(claudeHomePath ?? string.Empty, "projects");
        if (string.IsNullOrWhiteSpace(claudeHomePath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(projectsRoot, claudeHomePath))
        {
            return [];
        }

        var cutoffUtc = now.Subtract(SessionLookbackWindow).UtcDateTime;
        var files = EnumerateRecentJsonlFiles(projectsRoot, cutoffUtc, MaxSessionFilesPerTool);
        if (files.Count == 0)
        {
            return [];
        }

        var collected = new ConcurrentBag<ReviewSessionVerdict>();
        await Parallel.ForEachAsync(
            files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxParallelSessionReads,
                CancellationToken = cancellationToken
            },
            async (filePath, ct) =>
            {
                var verdict = await ScanClaudeVerdictFileAsync(filePath, claudeHomePath, workspaces, ct).ConfigureAwait(false);
                if (verdict is not null)
                {
                    collected.Add(verdict);
                }
            }).ConfigureAwait(false);

        return [.. collected];
    }

    private static async Task<ReviewSessionVerdict?> ScanClaudeVerdictFileAsync(
        string filePath,
        string claudeHomePath,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        CancellationToken cancellationToken)
    {
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, claudeHomePath, MaxSessionFileBytes))
        {
            return null;
        }

        try
        {
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists || fileInfo.Length > MaxSessionFileBytes)
            {
                return null;
            }

            var length = fileInfo.Length;
            var writeTicks = fileInfo.LastWriteTimeUtc.Ticks;
            var fullPath = Path.GetFullPath(filePath);
            if (SessionScanCache.TryGetValue(fullPath, out var cached) &&
                cached.FileLength == length &&
                cached.LastWriteUtcTicks == writeTicks)
            {
                return MapCachedVerdict(cached.Verdict, workspaces);
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, claudeHomePath))
            {
                return null;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? cwd = null;
            var fileWriteUtc = new DateTimeOffset(writeTicks, TimeSpan.Zero);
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

            var rawSummary = !string.IsNullOrWhiteSpace(cwd) && matchedVerdict is not null
                ? new CachedRawVerdict(
                    cwd,
                    matchedVerdict.Value.ModelFamily,
                    "Cross-Family Reviewer",
                    matchedVerdict.Value.TimestampUtc,
                    matchedVerdict.Value.VerdictText)
                : null;
            CacheSessionScan(fullPath, length, writeTicks, rawSummary);
            return MapCachedVerdict(rawSummary, workspaces);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void CacheSessionScan(
        string fullPath,
        long fileLength,
        long lastWriteUtcTicks,
        CachedRawVerdict? summary)
    {
        if (SessionScanCache.Count >= MaxCachedSessionFiles)
        {
            SessionScanCache.Clear();
        }

        SessionScanCache[fullPath] = new CachedSessionVerdictScan(fileLength, lastWriteUtcTicks, summary);
    }

    private static ReviewSessionVerdict? MapCachedVerdict(
        CachedRawVerdict? raw,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces)
    {
        if (raw is null || !TryMapWorktreeContext(raw.Cwd, workspaces, out var ws, out var issueNumber))
        {
            return null;
        }

        return new ReviewSessionVerdict(
            Repo: ws.GitHubRepository,
            WorkspaceId: ws.WorkspaceId,
            IssueNumber: issueNumber,
            ModelFamily: raw.ModelFamily,
            Role: raw.Role,
            TimestampUtc: raw.TimestampUtc,
            VerdictText: raw.VerdictText);
    }
}
