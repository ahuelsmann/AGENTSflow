using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class PipelineProvider
{
    private const string ActiveKanbanGraphQlQuery =
        "query($owner:String!,$num:Int!){user(login:$owner){projectV2(number:$num){items(first:100,query:\"status:\\\"In progress\\\",\\\"In review\\\",Ready\"){nodes{fieldValues(first:12){nodes{... on ProjectV2ItemFieldSingleSelectValue{name field{... on ProjectV2SingleSelectField{name}}}... on ProjectV2ItemFieldTextValue{text field{... on ProjectV2Field{name}}}}}content{__typename ... on Issue{number title url state updatedAt}... on PullRequest{number title url state isDraft updatedAt repository{nameWithOwner}}}}}}}}";

    private sealed record RawKanbanItem(
        int Number,
        string ItemKind,
        string Title,
        string Url,
        string GitHubState,
        string KanbanStatus,
        string? Priority,
        string? Area,
        string? IssueType,
        string? RiskClass,
        string? Writer,
        IReadOnlyList<string> LockedAreas,
        DateTimeOffset UpdatedAtUtc);

    private async Task<(
        bool Available,
        string? Notice,
        Dictionary<string, string> PrStatuses,
        List<RawKanbanItem> RawItems)> TryLoadActiveKanbanBoardAsync(
        DashboardOptions options,
        CancellationToken cancellationToken)
    {
        var prStatuses = new Dictionary<string, string>(StringComparer.Ordinal);
        var rawItems = new List<RawKanbanItem>();

        if (options.GitHubProjectNumber <= 0 || string.IsNullOrWhiteSpace(options.GitHubProjectOwner))
        {
            return (false, "No GitHub project configured.", prStatuses, rawItems);
        }

        var projectResult = await _commandRunner.RunAsync(
            "gh",
            [
                "api", "graphql",
                "-f", $"owner={options.GitHubProjectOwner}",
                "-F", $"num={options.GitHubProjectNumber}",
                "-f", $"query={ActiveKanbanGraphQlQuery}"
            ],
            workingDirectory: null,
            timeout: TimeSpan.FromSeconds(12),
            cancellationToken).ConfigureAwait(false);

        if (!projectResult.Succeeded || string.IsNullOrWhiteSpace(projectResult.StdOut))
        {
            return (
                false,
                "Project board data hidden: missing read:project scope or Kanban CLI unreachable.",
                prStatuses,
                rawItems);
        }

        try
        {
            using var doc = JsonDocument.Parse(projectResult.StdOut);
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errorsEl) &&
                errorsEl.ValueKind == JsonValueKind.Array &&
                errorsEl.GetArrayLength() > 0)
            {
                return (
                    false,
                    "Project board data hidden: missing read:project scope or Kanban CLI unreachable.",
                    prStatuses,
                    rawItems);
            }

            if (!root.TryGetProperty("data", out var dataEl) ||
                dataEl.ValueKind != JsonValueKind.Object ||
                !dataEl.TryGetProperty("user", out var userEl) ||
                userEl.ValueKind != JsonValueKind.Object ||
                !userEl.TryGetProperty("projectV2", out var projectEl) ||
                projectEl.ValueKind != JsonValueKind.Object ||
                !projectEl.TryGetProperty("items", out var itemsEl) ||
                itemsEl.ValueKind != JsonValueKind.Object ||
                !itemsEl.TryGetProperty("nodes", out var nodesEl) ||
                nodesEl.ValueKind != JsonValueKind.Array)
            {
                return (false, "Unable to parse GitHub project data.", prStatuses, rawItems);
            }

            foreach (var node in nodesEl.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object ||
                    !node.TryGetProperty("content", out var contentEl) ||
                    contentEl.ValueKind != JsonValueKind.Object ||
                    !contentEl.TryGetProperty("number", out var numProp) ||
                    !numProp.TryGetInt32(out var number))
                {
                    continue;
                }

                var fields = ReadKanbanFields(node);
                var status = fields.GetValueOrDefault("Status");
                var typeName = GetString(contentEl, "__typename");
                var isPr = string.Equals(typeName, "PullRequest", StringComparison.OrdinalIgnoreCase);
                var isIssue = string.Equals(typeName, "Issue", StringComparison.OrdinalIgnoreCase);

                if (isPr && !string.IsNullOrWhiteSpace(status) &&
                    BuildPrStatusKey(ReadContentRepository(contentEl), number) is { } prStatusKey)
                {
                    prStatuses[prStatusKey] = status;
                }

                if ((!isPr && !isIssue) || string.IsNullOrWhiteSpace(status) || !IsActiveKanbanColumn(status))
                {
                    continue;
                }

                var itemKind = isPr ? "PullRequest" : "Issue";
                var title = GetString(contentEl, "title")?.Trim() ?? $"{(isPr ? "PR" : "Issue")} #{number}";
                var url = GetString(contentEl, "url") ??
                          $"https://github.com/{options.GitHubRepository}/{(isPr ? "pull" : "issues")}/{number}";
                var gitHubState = (GetString(contentEl, "state") ?? "OPEN").Trim().ToUpperInvariant();
                var updatedAt = ParseDateTimeOffset(contentEl, "updatedAt") ?? DateTimeOffset.UtcNow;

                var riskClass = NormalizeKanbanRiskClass(fields.GetValueOrDefault("Risk class"));
                var lockedRaw = fields.GetValueOrDefault("Locked areas");
                var lockedAreas = string.IsNullOrWhiteSpace(lockedRaw)
                    ? (IReadOnlyList<string>)[]
                    : lockedRaw
                        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(static s => s.Trim('`', '*', ' '))
                        .Where(static s => !string.IsNullOrWhiteSpace(s))
                        .ToList();

                rawItems.Add(new RawKanbanItem(
                    Number: number,
                    ItemKind: itemKind,
                    Title: title,
                    Url: url,
                    GitHubState: gitHubState,
                    KanbanStatus: status,
                    Priority: fields.GetValueOrDefault("Priority"),
                    Area: fields.GetValueOrDefault("Area"),
                    IssueType: fields.GetValueOrDefault("Type"),
                    RiskClass: riskClass,
                    Writer: fields.GetValueOrDefault("Writer"),
                    LockedAreas: lockedAreas,
                    UpdatedAtUtc: updatedAt));
            }

            return (true, null, prStatuses, rawItems);
        }
        catch (JsonException)
        {
            return (false, "Unable to parse GitHub project data.", prStatuses, rawItems);
        }
    }

    private static Dictionary<string, string> ReadKanbanFields(JsonElement itemNode)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!itemNode.TryGetProperty("fieldValues", out var fieldValuesEl) ||
            fieldValuesEl.ValueKind != JsonValueKind.Object ||
            !fieldValuesEl.TryGetProperty("nodes", out var nodesEl) ||
            nodesEl.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var fv in nodesEl.EnumerateArray())
        {
            if (fv.ValueKind != JsonValueKind.Object ||
                !fv.TryGetProperty("field", out var fieldEl) ||
                fieldEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var fieldName = GetString(fieldEl, "name");
            var value = GetString(fv, "name") ?? GetString(fv, "text");
            if (!string.IsNullOrWhiteSpace(fieldName) && !string.IsNullOrWhiteSpace(value))
            {
                map[fieldName.Trim()] = value.Trim();
            }
        }

        return map;
    }

    private static bool IsActiveKanbanColumn(string status) =>
        string.Equals(status, "In progress", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "In review", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeKanbanRiskClass(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim().ToUpperInvariant();
        if (trimmed is "H" or "M" or "L") return trimmed;
        if (trimmed.StartsWith("HIGH", StringComparison.Ordinal)) return "H";
        if (trimmed.StartsWith("MEDIUM", StringComparison.Ordinal)) return "M";
        return trimmed.StartsWith("LOW", StringComparison.Ordinal) ? "L" : null;
    }

    private static string? ComputeBoardDriftReason(
        string gitHubState,
        string kanbanStatus,
        bool hasOpenPr,
        string? effectiveWriter,
        string? effectiveRiskClass,
        DateTimeOffset updatedAtUtc,
        DateTimeOffset now)
    {
        if (string.Equals(gitHubState, "CLOSED", StringComparison.OrdinalIgnoreCase))
        {
            return "Closed on GitHub — move to Done on Kanban";
        }

        if ((string.Equals(kanbanStatus, "In progress", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(kanbanStatus, "In review", StringComparison.OrdinalIgnoreCase)) &&
            !hasOpenPr &&
            string.IsNullOrWhiteSpace(effectiveWriter) &&
            string.IsNullOrWhiteSpace(effectiveRiskClass) &&
            (now - updatedAtUtc) >= TimeSpan.FromHours(48))
        {
            return "No active PR or Writer (stale on board)";
        }

        return null;
    }

    private static int KanbanStatusRank(string status)
    {
        if (string.Equals(status, "Ready", StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(status, "In progress", StringComparison.OrdinalIgnoreCase)) return 1;
        return string.Equals(status, "In review", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
    }

    private static string ExtractRiskClass(string body, string title)
    {
        var match = RiskClassRegex().Match($"{title}\n{body}");
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : "?";
    }

    private static List<string> ExtractLockedAreas(string body)
    {
        var match = LockedAreasRegex().Match(body);
        return !match.Success
            ? []
            : match.Groups[1].Value
                .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(static s => s.Trim('`', '*', ' '))
                .Where(static s => !string.IsNullOrWhiteSpace(s))
                .ToList();
    }

    [GeneratedRegex(@"(?:Risk\s*class(?:\s*\([^)]*\))?|Risikoklasse(?:\s*\([^)]*\))?|Class)\s*[:\-]?\s*`?([HML])`?\b", RegexOptions.IgnoreCase)]
    private static partial Regex RiskClassRegex();

    [GeneratedRegex(@"(?:Locked\s*areas?|Gesperrte\s*Bereiche?)\s*[:\-]\s*([^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LockedAreasRegex();
}
