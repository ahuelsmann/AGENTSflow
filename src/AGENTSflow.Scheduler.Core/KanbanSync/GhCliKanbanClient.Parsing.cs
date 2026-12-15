using System.Globalization;
using System.Text.Json;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

public sealed partial class GhCliKanbanClient
{
    private async Task<(string? OwnerRoot, JsonDocument? Document)> QueryProjectRootAsync(
        string owner,
        int projectNumber,
        CancellationToken cancellationToken)
    {
        foreach (var rootKind in new[] { "user", "organization" })
        {
            var query = BoardQueryTemplate.Replace("__OWNER_ROOT__", rootKind, StringComparison.Ordinal);
            var doc = await RunGraphQlAsync(
                [
                    "-f", $"owner={owner}",
                    "-F", $"num={projectNumber}",
                    "-f", $"query={query}",
                ],
                cancellationToken).ConfigureAwait(false);

            if (doc is not null && TryGetProjectElement(doc.RootElement, rootKind, out _))
            {
                return (rootKind, doc);
            }

            doc?.Dispose();
        }

        return (null, null);
    }

    private async Task<JsonDocument?> RunGraphQlAsync(IReadOnlyList<string> graphqlArgs, CancellationToken cancellationToken)
    {
        var fullArgs = new List<string>(2 + graphqlArgs.Count) { "api", "graphql" };
        fullArgs.AddRange(graphqlArgs);

        var result = await _processRunner.RunAsync("gh", fullArgs, workingDirectory: null, GhTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
        {
            return null;
        }

        try
        {
            var doc = JsonDocument.Parse(result.StdOut);
            if (doc.RootElement.TryGetProperty("errors", out var errorsEl) &&
                errorsEl.ValueKind == JsonValueKind.Array &&
                errorsEl.GetArrayLength() > 0 &&
                !doc.RootElement.TryGetProperty("data", out _))
            {
                doc.Dispose();
                return null;
            }

            return doc;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetProjectElement(JsonElement root, string ownerRoot, out JsonElement projectEl)
    {
        projectEl = default;
        return root.TryGetProperty("data", out var dataEl) &&
               dataEl.ValueKind == JsonValueKind.Object &&
               dataEl.TryGetProperty(ownerRoot, out var ownerEl) &&
               ownerEl.ValueKind == JsonValueKind.Object &&
               ownerEl.TryGetProperty("projectV2", out projectEl) &&
               projectEl.ValueKind == JsonValueKind.Object;
    }

    private static KanbanBoardFieldSchema? ParseSchema(JsonElement projectEl)
    {
        var projectId = GetString(projectEl, "id");
        if (string.IsNullOrWhiteSpace(projectId) ||
            !projectEl.TryGetProperty("fields", out var fieldsEl) ||
            !fieldsEl.TryGetProperty("nodes", out var nodesEl) ||
            nodesEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? statusFieldId = null;
        var statusOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? writerFieldId = null;
        string? lockedAreasFieldId = null;
        string? reviewFieldId = null;
        var reviewIsSingleSelect = false;
        Dictionary<string, string>? reviewOptions = null;

        foreach (var field in nodesEl.EnumerateArray())
        {
            var id = GetString(field, "id");
            var name = GetString(field, "name");
            var dataType = GetString(field, "dataType");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (string.Equals(name, "Status", StringComparison.OrdinalIgnoreCase))
            {
                statusFieldId = id;
                ReadOptions(field, statusOptions);
            }
            else if (string.Equals(name, "Writer", StringComparison.OrdinalIgnoreCase))
            {
                writerFieldId = id;
            }
            else if (string.Equals(name, "Locked areas", StringComparison.OrdinalIgnoreCase))
            {
                lockedAreasFieldId = id;
            }
            else if (string.Equals(name, "Review", StringComparison.OrdinalIgnoreCase))
            {
                reviewFieldId = id;
                reviewIsSingleSelect = string.Equals(dataType, "SINGLE_SELECT", StringComparison.OrdinalIgnoreCase);
                if (reviewIsSingleSelect)
                {
                    reviewOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    ReadOptions(field, reviewOptions);
                }
            }
        }

        return string.IsNullOrWhiteSpace(statusFieldId)
            ? null
            : new KanbanBoardFieldSchema(
                projectId,
                statusFieldId,
                statusOptions,
                writerFieldId,
                lockedAreasFieldId,
                reviewFieldId,
                reviewIsSingleSelect,
                reviewOptions);
    }

    private static void ReadOptions(JsonElement fieldEl, Dictionary<string, string> target)
    {
        if (!fieldEl.TryGetProperty("options", out var optionsEl) || optionsEl.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var opt in optionsEl.EnumerateArray())
        {
            var optId = GetString(opt, "id");
            var optName = GetString(opt, "name");
            if (!string.IsNullOrWhiteSpace(optId) && !string.IsNullOrWhiteSpace(optName))
            {
                target[optName.Trim()] = optId;
            }
        }
    }

    private static (bool HasNextPage, string? EndCursor) ParseItemsPage(
        JsonElement projectEl,
        List<KanbanBoardItemState> target)
    {
        if (!projectEl.TryGetProperty("items", out var itemsEl) ||
            !itemsEl.TryGetProperty("nodes", out var nodesEl) ||
            nodesEl.ValueKind != JsonValueKind.Array)
        {
            return (false, null);
        }

        foreach (var node in nodesEl.EnumerateArray())
        {
            var itemId = GetString(node, "id");
            if (string.IsNullOrWhiteSpace(itemId) ||
                !node.TryGetProperty("content", out var contentEl) ||
                contentEl.ValueKind != JsonValueKind.Object ||
                !string.Equals(GetString(contentEl, "__typename"), "Issue", StringComparison.OrdinalIgnoreCase) ||
                !contentEl.TryGetProperty("number", out var numEl) ||
                !numEl.TryGetInt32(out var issueNumber))
            {
                continue;
            }

            var fields = ReadFieldValues(node);
            string? repoNameWithOwner = null;
            if (contentEl.TryGetProperty("repository", out var repoEl) && repoEl.ValueKind == JsonValueKind.Object)
            {
                repoNameWithOwner = GetString(repoEl, "nameWithOwner");
            }

            target.Add(new KanbanBoardItemState(
                ItemId: itemId,
                IssueNumber: issueNumber,
                ContentNodeId: GetString(contentEl, "id"),
                Title: GetString(contentEl, "title") ?? $"Issue #{issueNumber}",
                GitHubState: (GetString(contentEl, "state") ?? "OPEN").Trim().ToUpperInvariant(),
                KanbanStatus: fields.GetValueOrDefault("Status"),
                Writer: fields.GetValueOrDefault("Writer"),
                LockedAreas: fields.GetValueOrDefault("Locked areas"),
                Review: fields.GetValueOrDefault("Review"),
                UpdatedAtUtc: ParseUtc(node, "updatedAt") ?? ParseUtc(contentEl, "updatedAt"),
                RepositoryNameWithOwner: repoNameWithOwner));
        }

        if (itemsEl.TryGetProperty("pageInfo", out var pageInfo))
        {
            var hasNext = pageInfo.TryGetProperty("hasNextPage", out var hn) && hn.ValueKind == JsonValueKind.True;
            return (hasNext, GetString(pageInfo, "endCursor"));
        }

        return (false, null);
    }

    private static KanbanGitHubIssueInfo? ParseIssueInfo(
        JsonElement issueEl,
        int issueNumber,
        int projectNumber,
        string? projectId,
        string gitHubRepository)
    {
        var nodeId = GetString(issueEl, "id");
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return null;
        }

        var title = GetString(issueEl, "title") ?? $"Issue #{issueNumber}";
        var state = (GetString(issueEl, "state") ?? "OPEN").Trim().ToUpperInvariant();
        KanbanBoardItemState? existingBoardItem = null;

        if (issueEl.TryGetProperty("projectItems", out var piEl) && piEl.ValueKind == JsonValueKind.Object)
        {
            if (piEl.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var node in nodesEl.EnumerateArray())
                {
                    if (!node.TryGetProperty("project", out var projEl) || projEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var nodeProjectId = GetString(projEl, "id");
                    var matchesProject = !string.IsNullOrWhiteSpace(projectId) && !string.IsNullOrWhiteSpace(nodeProjectId)
                        ? string.Equals(nodeProjectId, projectId, StringComparison.Ordinal)
                        : projEl.TryGetProperty("number", out var numEl) && numEl.TryGetInt32(out var nodeProjectNumber) && nodeProjectNumber == projectNumber;

                    if (!matchesProject)
                    {
                        continue;
                    }

                    var itemId = GetString(node, "id");
                    if (string.IsNullOrWhiteSpace(itemId))
                    {
                        continue;
                    }

                    var fields = ReadFieldValues(node);
                    var statusName = node.TryGetProperty("statusValue", out var svEl) && svEl.ValueKind == JsonValueKind.Object
                        ? GetString(svEl, "name") ?? fields.GetValueOrDefault("Status")
                        : fields.GetValueOrDefault("Status");
                    existingBoardItem = new KanbanBoardItemState(
                        ItemId: itemId,
                        IssueNumber: issueNumber,
                        ContentNodeId: nodeId,
                        Title: title,
                        GitHubState: state,
                        KanbanStatus: statusName,
                        Writer: fields.GetValueOrDefault("Writer"),
                        LockedAreas: fields.GetValueOrDefault("Locked areas"),
                        Review: fields.GetValueOrDefault("Review"),
                        UpdatedAtUtc: ParseUtc(node, "updatedAt") ?? ParseUtc(issueEl, "updatedAt"),
                        RepositoryNameWithOwner: gitHubRepository);
                    break;
                }
            }

            // Fail closed if projectItems was truncated (even if nodes is null) and target project wasn't found.
            if (existingBoardItem is null &&
                piEl.TryGetProperty("pageInfo", out var pageInfoEl) &&
                pageInfoEl.TryGetProperty("hasNextPage", out var hasNextEl) &&
                hasNextEl.ValueKind == JsonValueKind.True)
            {
                return null;
            }
        }

        return new KanbanGitHubIssueInfo(issueNumber, nodeId, title, state, existingBoardItem);
    }

    private static Dictionary<int, int> ParsePrToIssueMap(JsonElement root, string gitHubRepository)
    {
        var map = new Dictionary<int, int>();
        if (!root.TryGetProperty("data", out var dataEl) ||
            !dataEl.TryGetProperty("repository", out var repoEl) ||
            repoEl.ValueKind != JsonValueKind.Object ||
            !repoEl.TryGetProperty("pullRequests", out var prsEl) ||
            !prsEl.TryGetProperty("nodes", out var nodesEl) ||
            nodesEl.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var pr in nodesEl.EnumerateArray())
        {
            if (!pr.TryGetProperty("number", out var prNumEl) || !prNumEl.TryGetInt32(out var prNum))
            {
                continue;
            }

            int? linkedIssue = null;
            var sawAnyClosingIssue = false;
            if (pr.TryGetProperty("closingIssuesReferences", out var cirEl) &&
                cirEl.TryGetProperty("nodes", out var issueNodes) &&
                issueNodes.ValueKind == JsonValueKind.Array)
            {
                foreach (var issueNode in issueNodes.EnumerateArray())
                {
                    if (!issueNode.TryGetProperty("number", out var issueNumEl) || !issueNumEl.TryGetInt32(out var issueNum))
                    {
                        continue;
                    }

                    sawAnyClosingIssue = true;
                    string? issueRepo = null;
                    if (issueNode.TryGetProperty("repository", out var issueRepoEl) &&
                        issueRepoEl.ValueKind == JsonValueKind.Object)
                    {
                        issueRepo = GetString(issueRepoEl, "nameWithOwner");
                    }

                    if (string.IsNullOrWhiteSpace(issueRepo) ||
                        string.Equals(issueRepo, gitHubRepository, StringComparison.OrdinalIgnoreCase))
                    {
                        linkedIssue = issueNum;
                        break;
                    }
                }
            }

            if (!sawAnyClosingIssue)
            {
                linkedIssue ??= SwarmBusKanbanSignalReader.ParseIssueNumberFromRef(GetString(pr, "headRefName"));
            }

            if (linkedIssue is > 0)
            {
                map[prNum] = linkedIssue.Value;
            }
        }

        return map;
    }

    private static Dictionary<string, string> ReadFieldValues(JsonElement itemNode)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!itemNode.TryGetProperty("fieldValues", out var fvEl) ||
            !fvEl.TryGetProperty("nodes", out var nodesEl) ||
            nodesEl.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var fv in nodesEl.EnumerateArray())
        {
            if (!fv.TryGetProperty("field", out var fieldEl) || fieldEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var fieldName = GetString(fieldEl, "name");
            var val = GetString(fv, "name") ?? GetString(fv, "text");
            if (!string.IsNullOrWhiteSpace(fieldName) && !string.IsNullOrWhiteSpace(val))
            {
                map[fieldName.Trim()] = val.Trim();
            }
        }

        return map;
    }

    private static bool TrySplitRepo(string repo, out string owner, out string name)
    {
        owner = string.Empty;
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(repo))
        {
            return false;
        }

        var parts = repo.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        owner = parts[0];
        name = parts[1];
        return true;
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static DateTimeOffset? ParseUtc(JsonElement el, string prop) =>
        DateTimeOffset.TryParse(GetString(el, prop), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? dt
            : null;
}
