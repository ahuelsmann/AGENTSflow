using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    private const int GitCommitScanLimit = 40;
    private const long MaxLedgerBytes = 8L * 1024 * 1024;
    private const char RecordSeparator = '\u001E';
    private const char UnitSeparator = '\u001F';

    private async Task<(List<ParsedFindingCandidate> Findings, Dictionary<(string Repo, int IssueNumber), ClosedIssueInfo> ClosedIssues)>
        ReadGitLogMetadataAsync(
            IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
            List<string> notices,
            CancellationToken cancellationToken)
    {
        var findings = new List<ParsedFindingCandidate>();
        var closedIssues = new Dictionary<(string Repo, int IssueNumber), ClosedIssueInfo>();

        var tasks = workspaces
            .Where(static ws => !string.IsNullOrWhiteSpace(ws.RepoPath) && Directory.Exists(ws.RepoPath) && !string.IsNullOrWhiteSpace(ws.GitHubRepository))
            .Select(ws => InspectWorkspaceGitLogAsync(ws, cancellationToken))
            .ToArray();

        if (tasks.Length == 0)
        {
            return (findings, closedIssues);
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var (wsFindings, wsClosed, notice) in results)
        {
            findings.AddRange(wsFindings);
            foreach (var kvp in wsClosed)
            {
                closedIssues.TryAdd(kvp.Key, kvp.Value);
            }

            if (!string.IsNullOrWhiteSpace(notice))
            {
                AddNoticeThreadSafe(notices, notice);
            }
        }

        return (findings, closedIssues);
    }

    private async Task<(List<ParsedFindingCandidate> Findings, Dictionary<(string Repo, int IssueNumber), ClosedIssueInfo> Closed, string? Notice)>
        InspectWorkspaceGitLogAsync(
            MultiWorkspaceProvider.ResolvedWorkspace ws,
            CancellationToken cancellationToken)
    {
        var findings = new List<ParsedFindingCandidate>();
        var closed = new Dictionary<(string Repo, int IssueNumber), ClosedIssueInfo>();

        var result = await _commandRunner.RunAsync(
            "git",
            [
                "--no-optional-locks",
                "-c",
                "core.fsmonitor=false",
                "-c",
                "core.hooksPath=",
                "-C",
                ws.RepoPath,
                "log",
                $"-n{GitCommitScanLimit}",
                "--format=%H%x1F%cI%x1F%s%x1F%b%x1E"
            ],
            workingDirectory: null,
            timeout: GitTimeout,
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
        {
            return (findings, closed, null);
        }

        var records = result.StdOut.Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawRecord in records)
        {
            var parts = rawRecord.Trim('\r', '\n').Split(UnitSeparator);
            if (parts.Length < 3)
            {
                continue;
            }

            if (!DateTimeOffset.TryParse(
                    parts[1].Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var committedAt))
            {
                continue;
            }

            var subject = parts[2].Trim();
            if (RevertCommitSubjectRegex().IsMatch(subject))
            {
                continue;
            }

            var body = parts.Length >= 4 ? parts[3] : string.Empty;
            var fullMessage = $"{subject}\n{body}";

            var closedNumbers = ExtractClosedIssueNumbers(fullMessage);
            var cleanTitle = CleanCommitTitleForIssue(subject);
            foreach (var issueNum in closedNumbers)
            {
                var key = (ws.GitHubRepository.ToLowerInvariant(), issueNum);
                closed.TryAdd(key, new ClosedIssueInfo(ws.GitHubRepository, issueNum, cleanTitle, committedAt));
            }

            ParseGitLogReviewTrailers(ws, body, closedNumbers, cleanTitle, committedAt, findings);
        }

        return (findings, closed, null);
    }

    private static void ParseGitLogReviewTrailers(
        MultiWorkspaceProvider.ResolvedWorkspace ws,
        string body,
        IReadOnlyList<int> closedNumbers,
        string issueTitle,
        DateTimeOffset committedAt,
        List<ParsedFindingCandidate> output)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        var defaultIssue = closedNumbers.Count > 0 ? closedNumbers[0] : (int?)null;
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            var match = GitReviewFindingTrailerRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var payload = match.Groups[1].Value.Trim();
            var fields = payload.Split('|', StringSplitOptions.TrimEntries);
            if (fields.Length < 4)
            {
                continue;
            }

            var issueNum = ExtractIssueNumberFromHeader(line) ?? defaultIssue;
            if (!issueNum.HasValue || issueNum.Value <= 0)
            {
                continue;
            }

            var modelFamily = SanitizeModelName(fields[0]);
            if (string.Equals(modelFamily, "Unknown Model", StringComparison.Ordinal))
            {
                continue;
            }

            var severity = NormalizeSeverity(fields[1]);
            var category = InferCategory(fields[2], fields[^1]);
            var status = fields.Length >= 5 ? NormalizeStatus(fields[3], "fixed") : "fixed";
            var summary = SanitizeSummary(fields[^1]);
            if (string.IsNullOrWhiteSpace(summary))
            {
                continue;
            }

            output.Add(new ParsedFindingCandidate(
                Repo: TruncateBounded(ws.GitHubRepository, MaxRepoChars),
                WorkspaceId: ws.WorkspaceId,
                IssueNumber: issueNum.Value,
                ModelFamily: TruncateBounded(modelFamily, MaxShortFieldChars),
                Role: "Cross-Family Reviewer",
                Severity: severity,
                Category: TruncateBounded(category, 60),
                Summary: summary,
                Status: status,
                Round: 1,
                TimestampUtc: committedAt,
                Source: "git-log",
                IssueTitle: issueTitle));
        }
    }

    private static async Task ReadStructuredJsonlLedgersAsync(
        ResolvedDashboardPaths paths,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        List<ParsedFindingCandidate> output,
        List<string> notices,
        CancellationToken cancellationToken)
    {
        var candidates = new List<(string Root, string FilePath, string? ExpectedRepo)>();
        if (!string.IsNullOrWhiteSpace(paths.SwarmBusDbPath))
        {
            var busDir = Path.GetDirectoryName(Path.GetFullPath(paths.SwarmBusDbPath));
            if (!string.IsNullOrEmpty(busDir))
            {
                candidates.Add((busDir, Path.Combine(busDir, SwarmBusStore.ReviewFindingsLedgerFileName), null));
            }
        }

        foreach (var ws in workspaces)
        {
            if (string.IsNullOrWhiteSpace(ws.RepoPath))
            {
                continue;
            }

            candidates.Add((
                ws.RepoPath,
                Path.Combine(ws.RepoPath, ".agentsflow", SwarmBusStore.ReviewFindingsLedgerFileName),
                ws.GitHubRepository));
            candidates.Add((
                ws.RepoPath,
                Path.Combine(ws.RepoPath, "docs", "reviews", SwarmBusStore.ReviewFindingsLedgerFileName),
                ws.GitHubRepository));
        }

        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, filePath, expectedRepo) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullFile = Path.GetFullPath(filePath);
            if (!seenFiles.Add(fullFile) || !File.Exists(fullFile))
            {
                continue;
            }

            var fileInfo = new FileInfo(fullFile);
            if (fileInfo.Length > MaxLedgerBytes)
            {
                AddNoticeThreadSafe(notices, $"Review ledger '{Path.GetFileName(fullFile)}' exceeds {MaxLedgerBytes / (1024 * 1024)} MiB safety cap.");
                continue;
            }

            if (!PathWhitelistGuard.IsAllowedContainedFilePath(fullFile, root, MaxLedgerBytes))
            {
                AddNoticeThreadSafe(notices, $"Blocked uncontained review ledger file: {Path.GetFileName(fullFile)}");
                continue;
            }

            await ReadContainedJsonlLedgerAsync(fullFile, root, expectedRepo, workspaces, output, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ReadContainedJsonlLedgerAsync(
        string filePath,
        string allowedRoot,
        string? expectedRepo,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        List<ParsedFindingCandidate> output,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, allowedRoot))
            {
                return;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var byWorkspaceAndId = new Dictionary<string, ReviewFindingRecord>(StringComparer.OrdinalIgnoreCase);
            string? line;
            while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var item = JsonSerializer.Deserialize<ReviewFindingRecord>(line, LedgerJsonReadOptions);
                    if (item is null ||
                        string.IsNullOrWhiteSpace(item.Id) ||
                        string.IsNullOrWhiteSpace(item.Repo) ||
                        string.IsNullOrWhiteSpace(item.ModelFamily) ||
                        string.IsNullOrWhiteSpace(item.Summary) ||
                        item.IssueNumber <= 0)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(expectedRepo) &&
                        !string.Equals(item.Repo.Trim(), expectedRepo.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var itemWs = WorkspaceIdAliases.Normalize(item.WorkspaceId);
                    byWorkspaceAndId[$"{itemWs}|{item.Id.Trim()}"] = item;
                }
                catch (JsonException)
                {
                    // Skip malformed JSONL lines fail-closed.
                }
            }

            foreach (var item in byWorkspaceAndId.Values)
            {
                var summary = SanitizeSummary(item.Summary);
                if (string.IsNullOrWhiteSpace(summary))
                {
                    continue;
                }

                var modelFamily = SanitizeModelName(item.ModelFamily);
                if (string.Equals(modelFamily, "Unknown Model", StringComparison.Ordinal))
                {
                    continue;
                }

                var cleanRepo = TruncateBounded(item.Repo.Trim(), MaxRepoChars);
                var wsId = ResolveWorkspaceIdForRepo(cleanRepo, item.WorkspaceId, workspaces);
                var role = string.IsNullOrWhiteSpace(item.Role)
                    ? "Cross-Family Reviewer"
                    : TruncateBounded(item.Role.Trim(), MaxShortFieldChars);

                output.Add(new ParsedFindingCandidate(
                    Repo: cleanRepo,
                    WorkspaceId: wsId,
                    IssueNumber: item.IssueNumber,
                    ModelFamily: TruncateBounded(modelFamily, MaxShortFieldChars),
                    Role: role,
                    Severity: NormalizeSeverity(item.Severity),
                    Category: TruncateBounded(InferCategory(item.Category, summary), 60),
                    Summary: summary,
                    Status: NormalizeStatus(item.Status, "open"),
                    Round: Math.Clamp(item.Round, 1, 99),
                    TimestampUtc: item.TimestampUtc,
                    Source: "review-ledger"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fail closed when ledger cannot be opened safely.
        }
    }

    private static List<int> ExtractClosedIssueNumbers(string text)
    {
        var numbers = new List<int>();
        foreach (Match match in ClosedIssueRefRegex().Matches(text))
        {
            if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
                num > 0 &&
                !numbers.Contains(num))
            {
                numbers.Add(num);
            }
        }

        return numbers;
    }

    private static string CleanCommitTitleForIssue(string subject) =>
        TrailingClosesParenRegex().Replace(subject, string.Empty).Trim();

    private static string ResolveWorkspaceIdForRepo(
        string repo,
        string? candidateWorkspaceId,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces)
    {
        var byRepo = workspaces.FirstOrDefault(w => string.Equals(w.GitHubRepository, repo, StringComparison.OrdinalIgnoreCase));
        if (byRepo is not null)
        {
            return byRepo.WorkspaceId;
        }

        if (!string.IsNullOrWhiteSpace(candidateWorkspaceId))
        {
            return WorkspaceIdAliases.Normalize(candidateWorkspaceId);
        }

        return SwarmBusConstants.DefaultWorkspaceId;
    }

    private static readonly JsonSerializerOptions LedgerJsonReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex(@"^Review-Finding\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitReviewFindingTrailerRegex();

    [GeneratedRegex(@"\b(?:Closes?|Closed|Fix(?:es|ed)?|Resolves?)\s+#(\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClosedIssueRefRegex();

    [GeneratedRegex(@"^(?:Revert(?:\s*:|\s+|""|$)|Reverts\s+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RevertCommitSubjectRegex();

    [GeneratedRegex(@"\s*\((?:[^)]*(?:Closes|Fixes|Resolves)\s+#\d+[^)]*|v\d+\.\d+\.\d+[^)]*)\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingClosesParenRegex();
}
