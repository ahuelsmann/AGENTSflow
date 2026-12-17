using System.Globalization;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    private const int SwarmBusReviewMessageLimit = 600;
    private const long MaxSwarmBusDbBytes = 256L * 1024 * 1024;

    private async Task<(List<ParsedFindingCandidate> Findings, List<ReviewPassMarker> Passes)> ReadSwarmBusFindingsAsync(
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        List<string> notices,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();

        var findings = new List<ParsedFindingCandidate>();
        var passes = new List<ReviewPassMarker>();

        var rawMessages = await ReadRawReviewMessagesAsync(paths, swarmBus, notices, cancellationToken).ConfigureAwait(false);
        foreach (var msg in rawMessages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(msg.Body))
            {
                continue;
            }

            if (!IsReviewRelatedTopic(msg.Topic) && !LooksLikeReviewPayload(msg.Body))
            {
                continue;
            }

            var (workspaceId, repo) = ResolveMessageRepo(msg.WorkspaceId, msg.Body, workspaces);
            if (string.IsNullOrWhiteSpace(repo))
            {
                continue;
            }

            var issueNumber = msg.IssueNumber ?? ExtractIssueNumberFromHeader(msg.Body);
            if (!issueNumber.HasValue || issueNumber.Value <= 0)
            {
                continue;
            }

            var modelFamily = ResolveModelFromSwarmBusSender(msg.Sender, msg.Body);
            if (string.Equals(modelFamily, "Unknown Model", StringComparison.Ordinal))
            {
                continue;
            }

            var role = ResolveRoleFromSwarmBusMessage(msg.Sender, msg.Topic, msg.Body);
            var round = InferRound(msg.Body, 1);

            if (!ChangesRequiredRegex().IsMatch(msg.Body) &&
                (IsSwarmBusPassTopic(msg.Topic) || IsPassVerdict(msg.Body)))
            {
                passes.Add(new ReviewPassMarker(repo, issueNumber.Value, modelFamily, msg.CreatedAtUtc, round));
            }

            var extracted = ExtractStructuredFindingsFromText(msg.Body, defaultStatus: "open");
            foreach (var (severity, summary, status) in extracted)
            {
                var category = InferCategory(null, summary);
                findings.Add(new ParsedFindingCandidate(
                    Repo: repo,
                    WorkspaceId: workspaceId,
                    IssueNumber: issueNumber.Value,
                    ModelFamily: modelFamily,
                    Role: role,
                    Severity: severity,
                    Category: category,
                    Summary: summary,
                    Status: status,
                    Round: round,
                    TimestampUtc: msg.CreatedAtUtc,
                    Source: "swarmbus"));
            }
        }

        return (findings, passes);
    }

    private async Task<List<SwarmBusMessageInfo>> ReadRawReviewMessagesAsync(
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        List<string> notices,
        CancellationToken cancellationToken)
    {
        var dbPath = paths.SwarmBusDbPath;
        if (!string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath))
        {
            try
            {
                PathWhitelistGuard.ThrowIfForbidden(dbPath);
                var dbDir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
                if (string.IsNullOrEmpty(dbDir) ||
                    !PathWhitelistGuard.IsAllowedContainedFilePath(dbPath, dbDir, MaxSwarmBusDbBytes))
                {
                    AddNoticeThreadSafe(notices, "SwarmBus DB failed physical containment check.");
                    return [];
                }

                using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
                var hasWorkspaceColumn = HasMessagesWorkspaceColumn(connection);
                var selectSql = hasWorkspaceColumn
                    ? """
                      SELECT id, created_at_utc, sender, recipient, topic, body,
                             pr_number, issue_number, priority, reply_to_id, status, acked_by, workspace_id
                      FROM messages
                      WHERE topic LIKE '%review%' OR topic LIKE '%finding%' OR topic LIKE '%audit%'
                         OR body LIKE '%Findings%' OR body LIKE '%[Medium]%' OR body LIKE '%[High]%'
                      ORDER BY id DESC
                      LIMIT @limit
                      """
                    : """
                      SELECT id, created_at_utc, sender, recipient, topic, body,
                             pr_number, issue_number, priority, reply_to_id, status, acked_by
                      FROM messages
                      WHERE topic LIKE '%review%' OR topic LIKE '%finding%' OR topic LIKE '%audit%'
                         OR body LIKE '%Findings%' OR body LIKE '%[Medium]%' OR body LIKE '%[High]%'
                      ORDER BY id DESC
                      LIMIT @limit
                      """;

                using var cmd = connection.CreateCommand();
                cmd.CommandText = selectSql;
                cmd.Parameters.AddWithValue("@limit", SwarmBusReviewMessageLimit);

                var fallbackUtc = _timeProvider.GetUtcNow();
                var rows = new List<SwarmBusMessageInfo>();
                using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var createdRaw = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    var createdAt = DateTimeOffset.TryParse(
                        createdRaw,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var parsed)
                        ? parsed
                        : fallbackUtc;

                    rows.Add(new SwarmBusMessageInfo(
                        Id: reader.GetInt64(0),
                        CreatedAtUtc: createdAt,
                        Sender: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        Recipient: reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                        Topic: reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                        Body: reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                        PrNumber: ReadNullablePositiveInt(reader, 6),
                        IssueNumber: ReadNullablePositiveInt(reader, 7),
                        Priority: reader.IsDBNull(8) ? "normal" : reader.GetString(8),
                        ReplyToId: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                        Status: reader.IsDBNull(10) ? "unread" : reader.GetString(10),
                        AckedBy: reader.IsDBNull(11) ? null : reader.GetString(11),
                        WorkspaceId: hasWorkspaceColumn && !reader.IsDBNull(12) ? reader.GetString(12) : null));
                }

                return rows;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SqliteException or IOException or InvalidCastException or OverflowException or FormatException)
            {
                AddNoticeThreadSafe(notices, $"SwarmBus review scan degraded: {ex.Message}");
                return [];
            }
        }

        return swarmBus?.RecentMessages.ToList() ?? [];
    }

    private static int? ReadNullablePositiveInt(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = reader.GetInt64(ordinal);
        return value is > 0 and <= int.MaxValue ? (int)value : null;
    }

    private static bool HasMessagesWorkspaceColumn(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(messages);";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "workspace_id", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReviewRelatedTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return false;
        }

        var lower = topic.Trim().ToLowerInvariant();
        return lower.Contains("review", StringComparison.Ordinal) ||
               lower.Contains("finding", StringComparison.Ordinal) ||
               lower.Contains("audit", StringComparison.Ordinal);
    }

    private static bool IsSwarmBusPassTopic(string? topic)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return false;
        }

        var trimmed = topic.Trim();
        return trimmed.Equals("pass", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("-pass", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeReviewPayload(string body) =>
        body.Contains("Findings:", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("Concrete Findings:", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("Architect final", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("Systems review", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("Creative review", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("P1 final", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("P2 review", StringComparison.OrdinalIgnoreCase);

    private static (string WorkspaceId, string Repo) ResolveMessageRepo(
        string? rawWorkspaceId,
        string body,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces)
    {
        var isExplicitWorkspace = !string.IsNullOrWhiteSpace(rawWorkspaceId) &&
                                  !string.Equals(rawWorkspaceId.Trim(), SwarmBusConstants.DefaultWorkspaceId, StringComparison.OrdinalIgnoreCase);

        if (isExplicitWorkspace)
        {
            var normalizedWs = WorkspaceIdAliases.Normalize(rawWorkspaceId!);
            var matched = workspaces.FirstOrDefault(w => WorkspaceIdAliases.AreEquivalent(w.WorkspaceId, normalizedWs));
            return matched is null
                ? (string.Empty, string.Empty)
                : (matched.WorkspaceId, matched.GitHubRepository);
        }

        foreach (var ws in workspaces)
        {
            var shortRepo = ws.GitHubRepository.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(shortRepo) &&
                body.Contains(shortRepo, StringComparison.OrdinalIgnoreCase))
            {
                return (ws.WorkspaceId, ws.GitHubRepository);
            }

            if (!string.IsNullOrWhiteSpace(ws.DisplayName) &&
                body.Contains(ws.DisplayName, StringComparison.OrdinalIgnoreCase))
            {
                return (ws.WorkspaceId, ws.GitHubRepository);
            }
        }

        if (workspaces.Count == 1)
        {
            return (workspaces[0].WorkspaceId, workspaces[0].GitHubRepository);
        }

        return (string.Empty, string.Empty);
    }

    private static int? ExtractIssueNumberFromHeader(string text)
    {
        var firstLine = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', 2)[0];
        var match = IssueMentionRegex().Match(firstLine);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) && num > 0
            ? num
            : null;
    }

    private static string ResolveModelFromSwarmBusSender(string? sender, string body)
    {
        var senderModel = SanitizeModelName(sender);
        if (!string.Equals(senderModel, "Unknown Model", StringComparison.Ordinal))
        {
            return senderModel;
        }

        var headerMatch = ExplicitReviewedByHeaderRegex().Match(body);
        if (headerMatch.Success)
        {
            var rawHeader = headerMatch.Groups[1].Success
                ? headerMatch.Groups[1].Value
                : headerMatch.Groups[2].Value;
            var headerModel = SanitizeModelName(rawHeader);
            if (!string.Equals(headerModel, "Unknown Model", StringComparison.Ordinal))
            {
                return headerModel;
            }
        }

        return "Unknown Model";
    }

    private static string ResolveRoleFromSwarmBusMessage(string? sender, string? topic, string body)
    {
        var lower = $"{sender} {topic} {body}".ToLowerInvariant();
        if ((lower.Contains("architect", StringComparison.Ordinal) || lower.Contains("p1", StringComparison.Ordinal)) &&
            lower.Contains("final", StringComparison.Ordinal))
        {
            return "Architect Final Reviewer";
        }

        if (lower.Contains("systems", StringComparison.Ordinal) ||
            lower.Contains("p2", StringComparison.Ordinal) ||
            lower.Contains("architecture", StringComparison.Ordinal))
        {
            return "Systems Reviewer";
        }

        if (lower.Contains("creative", StringComparison.Ordinal) ||
            lower.Contains("p3", StringComparison.Ordinal) ||
            lower.Contains("ui/ux", StringComparison.Ordinal))
        {
            return "Creative UI/UX & Docs Reviewer";
        }

        return "Cross-Family Reviewer";
    }

    [GeneratedRegex(@"(?:Issue\s*#?|#)(\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IssueMentionRegex();

    [GeneratedRegex(@"^(?:Reviewed-By|Verdict)\s*(?:\(([^)]+)\)|:\s*([^\r\n]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitReviewedByHeaderRegex();
}
