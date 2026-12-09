using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    private static readonly EnumerationOptions SafeSessionEnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true
    };

    private static List<string> EnumerateRecentJsonlFiles(string rootDir, DateTime cutoffUtc, int maxFiles)
    {
        try
        {
            return Directory.EnumerateFiles(rootDir, "*.jsonl", SafeSessionEnumerationOptions)
                .Select(static path => new FileInfo(path))
                .Where(info => info.LastWriteTimeUtc >= cutoffUtc)
                .OrderByDescending(static info => info.LastWriteTimeUtc)
                .Take(maxFiles)
                .Select(static info => info.FullName)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void TryExtractCodexSessionMeta(string line, ref string? cwd, ref string? model, ref string? provider)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("payload", out var pl) ||
                pl.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (TryGetStringProperty(pl, "cwd", out var parsedCwd))
            {
                cwd = parsedCwd;
            }

            if (TryGetStringProperty(pl, "model", out var parsedModel) && !IsPlaceholderModel(parsedModel))
            {
                model = parsedModel;
            }

            if (TryGetStringProperty(pl, "model_provider", out var parsedProvider))
            {
                provider = parsedProvider;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed line.
        }
    }

    private static void TryExtractCodexTurnContext(
        string line,
        Dictionary<string, (string? Model, bool? IsReadOnly)> turnMetadata,
        ref string? latestTurnId,
        ref string? latestTurnModel,
        ref bool? latestTurnReadOnly)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("payload", out var pl) ||
                pl.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            string? turnModel = null;
            if (TryGetStringProperty(pl, "model", out var parsedModel) && !IsPlaceholderModel(parsedModel))
            {
                turnModel = parsedModel;
            }

            bool? isReadOnly = null;
            if (pl.TryGetProperty("sandbox_policy", out var policyEl) &&
                policyEl.ValueKind == JsonValueKind.Object &&
                TryGetStringProperty(policyEl, "type", out var policyType))
            {
                isReadOnly = string.Equals(policyType, "read-only", StringComparison.OrdinalIgnoreCase);
            }

            if (TryGetStringProperty(pl, "turn_id", out var turnId))
            {
                turnMetadata[turnId] = (turnModel, isReadOnly);
                latestTurnId = turnId;
            }

            if (turnModel is not null)
            {
                latestTurnModel = turnModel;
            }

            if (isReadOnly.HasValue)
            {
                latestTurnReadOnly = isReadOnly;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed line.
        }
    }

    private static void TryExtractCodexTaskComplete(
        string line,
        Dictionary<string, (string? Model, bool? IsReadOnly)> turnMetadata,
        string? latestTurnId,
        string? latestTurnModel,
        bool? latestTurnReadOnly,
        string? sessionModel,
        string? modelProvider,
        DateTimeOffset fallbackTimestamp,
        ref (string ModelFamily, string VerdictText, DateTimeOffset TimestampUtc)? matchedVerdict)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("payload", out var pl) ||
                pl.ValueKind != JsonValueKind.Object ||
                !TryGetStringProperty(pl, "type", out var typeStr) ||
                !string.Equals(typeStr, "task_complete", StringComparison.Ordinal) ||
                !TryGetStringProperty(pl, "last_agent_message", out var msg))
            {
                return;
            }

            var hasTurnIdProperty = pl.TryGetProperty("turn_id", out var explicitTurnProp);
            string? turnModel = null;
            bool? turnReadOnly = null;
            if (hasTurnIdProperty)
            {
                if (explicitTurnProp.ValueKind != JsonValueKind.String)
                {
                    return;
                }

                var explicitTurnId = explicitTurnProp.GetString();
                if (string.IsNullOrWhiteSpace(explicitTurnId) ||
                    !turnMetadata.TryGetValue(explicitTurnId, out var meta))
                {
                    // Explicit turn_id is blank or has no metadata match: fail closed without borrowing another turn's identity.
                    return;
                }

                turnModel = meta.Model;
                turnReadOnly = meta.IsReadOnly;
            }
            else if (!string.IsNullOrEmpty(latestTurnId) && turnMetadata.TryGetValue(latestTurnId, out var latestMeta))
            {
                turnModel = latestMeta.Model;
                turnReadOnly = latestMeta.IsReadOnly;
            }
            else
            {
                turnModel = latestTurnModel;
                turnReadOnly = latestTurnReadOnly;
            }

            // Exclude write-capable Codex writer sessions (only read-only sandbox or unspecified legacy reviews count).
            if (turnReadOnly == false || !LooksLikeReviewVerdictText(msg))
            {
                return;
            }

            var modelFamily = SanitizeModelName(turnModel ?? sessionModel, modelProvider);
            if (string.Equals(modelFamily, "Unknown Model", StringComparison.Ordinal))
            {
                return;
            }

            var timestamp = fallbackTimestamp;
            if (TryGetStringProperty(root, "timestamp", out var tsRaw) &&
                DateTimeOffset.TryParse(
                    tsRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                timestamp = parsed;
            }

            matchedVerdict = (modelFamily, msg, timestamp);
        }
        catch (JsonException)
        {
            // Ignore malformed line.
        }
    }

    private static void TryExtractClaudeCwd(string line, ref string? cwd)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                TryGetStringProperty(doc.RootElement, "cwd", out var parsedCwd))
            {
                cwd = parsedCwd;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed line.
        }
    }

    private static void TryExtractClaudeAssistantVerdict(
        string line,
        DateTimeOffset fallbackTimestamp,
        ref (string ModelFamily, string VerdictText, DateTimeOffset TimestampUtc)? matchedVerdict)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetStringProperty(root, "type", out var typeStr) ||
                !string.Equals(typeStr, "assistant", StringComparison.Ordinal) ||
                !root.TryGetProperty("message", out var msgEl) ||
                msgEl.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!TryGetStringProperty(msgEl, "model", out var rawModel) || IsPlaceholderModel(rawModel))
            {
                return;
            }

            var modelFamily = SanitizeModelName(rawModel);
            if (string.Equals(modelFamily, "Unknown Model", StringComparison.Ordinal))
            {
                return;
            }

            var turnTimestamp = fallbackTimestamp;
            if (TryGetStringProperty(root, "timestamp", out var tsRaw) &&
                DateTimeOffset.TryParse(
                    tsRaw,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                turnTimestamp = parsed;
            }

            if (!msgEl.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in contentEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetStringProperty(item, "type", out var itemType) ||
                    !string.Equals(itemType, "text", StringComparison.Ordinal) ||
                    !TryGetStringProperty(item, "text", out var text))
                {
                    continue;
                }

                if (LooksLikeReviewVerdictText(text))
                {
                    matchedVerdict = (modelFamily, text, turnTimestamp);
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed line.
        }
    }

    private static bool TryGetStringProperty(JsonElement obj, string propertyName, out string value)
    {
        value = string.Empty;
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            var raw = prop.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                value = raw;
                return true;
            }
        }

        return false;
    }

    internal static bool TryMapWorktreeContext(
        string cwd,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces,
        out MultiWorkspaceProvider.ResolvedWorkspace workspace,
        out int issueNumber)
    {
        workspace = null!;
        issueNumber = 0;

        var wtMatch = WorktreeIssueCwdRegex().Match(cwd);
        if (!wtMatch.Success ||
            !int.TryParse(wtMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out issueNumber) ||
            issueNumber <= 0)
        {
            return false;
        }

        var normalizedCwd = cwd.Replace('\\', '/');
        foreach (var ws in workspaces)
        {
            if (string.IsNullOrWhiteSpace(ws.GitHubRepository))
            {
                continue;
            }

            var repoName = ws.GitHubRepository.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            var localFolderName = string.IsNullOrWhiteSpace(ws.RepoPath)
                ? null
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(ws.RepoPath));

            if ((!string.IsNullOrWhiteSpace(localFolderName) && MatchesRepoSegment(normalizedCwd, localFolderName)) ||
                (!string.IsNullOrWhiteSpace(repoName) && MatchesRepoSegment(normalizedCwd, repoName)) ||
                MatchesRepoSegment(normalizedCwd, ws.WorkspaceId))
            {
                workspace = ws;
                return true;
            }
        }

        return false;
    }

    private static bool MatchesRepoSegment(string normalizedCwd, string name) =>
        normalizedCwd.Contains($"/{name}/", StringComparison.OrdinalIgnoreCase) ||
        normalizedCwd.Contains($"/{name}-wt/", StringComparison.OrdinalIgnoreCase) ||
        normalizedCwd.EndsWith($"/{name}", StringComparison.OrdinalIgnoreCase);

    internal static bool LooksLikeReviewVerdictText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 24 || WriterHandoffPrefixRegex().IsMatch(text))
        {
            return false;
        }

        return text.Contains("verdict", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Concrete Findings", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("## Findings", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("### High", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("### Medium", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("**High", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("**Medium", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("No High findings", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("No High or Medium", StringComparison.OrdinalIgnoreCase) ||
               IsPassVerdict(text);
    }

    [GeneratedRegex(@"^\s*(?:\*\*)?(?:Committed|Pushed|Fixed\s+[MHL]\d|Applied\b|Implemented\b|Ready\s+for\s+review|All\s+fixes\b|Build\s+and\s+test)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WriterHandoffPrefixRegex();

    [GeneratedRegex(@"(?:issue-|feat[/\\]|worktrees[/\\])(\d{1,6})(?:[-/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorktreeIssueCwdRegex();
}
