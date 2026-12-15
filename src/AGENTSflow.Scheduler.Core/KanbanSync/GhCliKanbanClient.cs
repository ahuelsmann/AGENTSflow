using System.Text.Json;
using AGENTSflow.Scheduler.Core.Abstractions;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// <see cref="IGitHubKanbanClient"/> implementation backed by the local authenticated <c>gh api graphql</c> CLI.
/// Requires zero extra secrets or API tokens beyond the existing local <c>gh</c> session.
/// </summary>
public sealed partial class GhCliKanbanClient : IGitHubKanbanClient
{
    private const int MaxItemPages = 5;
    private static readonly TimeSpan GhTimeout = TimeSpan.FromSeconds(15);

    private const string BoardQueryTemplate =
        "query($owner:String!,$num:Int!,$cursor:String){__OWNER_ROOT__(login:$owner){projectV2(number:$num){id fields(first:30){nodes{... on ProjectV2Field{id name dataType}... on ProjectV2SingleSelectField{id name dataType options{id name}}}}items(first:100,after:$cursor,query:\"-status:Done\"){pageInfo{hasNextPage endCursor}nodes{id updatedAt fieldValues(first:15){nodes{... on ProjectV2ItemFieldSingleSelectValue{name field{... on ProjectV2SingleSelectField{name}}}... on ProjectV2ItemFieldTextValue{text field{... on ProjectV2Field{name}}}}}content{__typename ... on Issue{id number title state updatedAt repository{nameWithOwner}}}}}}}}";

    private const string IssueLookupQuery =
        "query($owner:String!,$name:String!,$num:Int!){repository(owner:$owner,name:$name){issue(number:$num){id number title state updatedAt projectItems(first:100){pageInfo{hasNextPage}nodes{id updatedAt project{id number}statusValue:fieldValueByName(name:\"Status\"){... on ProjectV2ItemFieldSingleSelectValue{name}}fieldValues(first:30){nodes{... on ProjectV2ItemFieldSingleSelectValue{name field{... on ProjectV2SingleSelectField{name}}}... on ProjectV2ItemFieldTextValue{text field{... on ProjectV2Field{name}}}}}}}}}}";

    private const string AddItemMutation =
        "mutation($projectId:ID!,$contentId:ID!){addProjectV2ItemById(input:{projectId:$projectId,contentId:$contentId}){item{id}}}";

    private const string UpdateSingleSelectMutation =
        "mutation($projectId:ID!,$itemId:ID!,$fieldId:ID!,$optionId:String!){updateProjectV2ItemFieldValue(input:{projectId:$projectId,itemId:$itemId,fieldId:$fieldId,value:{singleSelectOptionId:$optionId}}){projectV2Item{id}}}";

    private const string UpdateTextMutation =
        "mutation($projectId:ID!,$itemId:ID!,$fieldId:ID!,$text:String!){updateProjectV2ItemFieldValue(input:{projectId:$projectId,itemId:$itemId,fieldId:$fieldId,value:{text:$text}}){projectV2Item{id}}}";

    private const string ClearFieldMutation =
        "mutation($projectId:ID!,$itemId:ID!,$fieldId:ID!){clearProjectV2ItemFieldValue(input:{projectId:$projectId,itemId:$itemId,fieldId:$fieldId}){projectV2Item{id}}}";

    private const string PrToIssueQuery =
        "query($owner:String!,$name:String!){repository(owner:$owner,name:$name){pullRequests(first:40,orderBy:{field:UPDATED_AT,direction:DESC}){nodes{number headRefName closingIssuesReferences(first:5){nodes{number repository{nameWithOwner}}}}}}}";

    private readonly IProcessRunner _processRunner;

    public GhCliKanbanClient(IProcessRunner? processRunner = null)
    {
        _processRunner = processRunner ?? SystemProcessRunner.Shared;
    }

    public async Task<KanbanBoardSnapshot?> GetBoardSnapshotAsync(
        string projectOwner,
        int projectNumber,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectOwner) || projectNumber <= 0)
        {
            return null;
        }

        var (ownerRoot, firstDoc) = await QueryProjectRootAsync(projectOwner.Trim(), projectNumber, cancellationToken)
            .ConfigureAwait(false);
        if (firstDoc is null || ownerRoot is null)
        {
            return null;
        }

        using (firstDoc)
        {
            var projectEl = firstDoc.RootElement.GetProperty("data").GetProperty(ownerRoot).GetProperty("projectV2");
            var schema = ParseSchema(projectEl);
            if (schema is null)
            {
                return null;
            }

            var items = new List<KanbanBoardItemState>();
            var (hasNext, cursor) = ParseItemsPage(projectEl, items);

            for (var page = 1; page < MaxItemPages && hasNext && !string.IsNullOrWhiteSpace(cursor); page++)
            {
                var query = BoardQueryTemplate.Replace("__OWNER_ROOT__", ownerRoot, StringComparison.Ordinal);
                var nextDoc = await RunGraphQlAsync(
                    [
                        "-f", $"owner={projectOwner.Trim()}",
                        "-F", $"num={projectNumber}",
                        "-f", $"cursor={cursor}",
                        "-f", $"query={query}",
                    ],
                    cancellationToken).ConfigureAwait(false);
                if (nextDoc is null)
                {
                    return null;
                }

                using (nextDoc)
                {
                    if (!TryGetProjectElement(nextDoc.RootElement, ownerRoot, out var nextProjectEl))
                    {
                        return null;
                    }

                    (hasNext, cursor) = ParseItemsPage(nextProjectEl, items);
                }
            }

            if (hasNext)
            {
                return null;
            }

            return new KanbanBoardSnapshot(schema, items);
        }
    }

    public async Task<KanbanGitHubIssueInfo?> GetIssueAsync(
        string gitHubRepository,
        int issueNumber,
        int projectNumber,
        string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        if (!TrySplitRepo(gitHubRepository, out var owner, out var name) || issueNumber <= 0)
        {
            return null;
        }

        using var doc = await RunGraphQlAsync(
            [
                "-f", $"owner={owner}",
                "-f", $"name={name}",
                "-F", $"num={issueNumber}",
                "-f", $"query={IssueLookupQuery}",
            ],
            cancellationToken).ConfigureAwait(false);
        if (doc is null ||
            !doc.RootElement.TryGetProperty("data", out var dataEl) ||
            !dataEl.TryGetProperty("repository", out var repoEl) ||
            repoEl.ValueKind != JsonValueKind.Object ||
            !repoEl.TryGetProperty("issue", out var issueEl) ||
            issueEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ParseIssueInfo(issueEl, issueNumber, projectNumber, projectId, gitHubRepository);
    }

    public async Task<string?> AddIssueToBoardAsync(
        string projectId,
        string issueNodeId,
        CancellationToken cancellationToken = default)
    {
        using var doc = await RunGraphQlAsync(
            [
                "-f", $"projectId={projectId}",
                "-f", $"contentId={issueNodeId}",
                "-f", $"query={AddItemMutation}",
            ],
            cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
            dataEl.TryGetProperty("addProjectV2ItemById", out var addEl) &&
            addEl.TryGetProperty("item", out var itemEl))
        {
            return GetString(itemEl, "id");
        }

        return null;
    }

    public async Task UpdateItemFieldsAsync(
        string projectId,
        string itemId,
        KanbanBoardFieldSchema schema,
        KanbanPlannedChange change,
        CancellationToken cancellationToken = default)
    {
        // Write Status immediately after the GetIssueAsync concurrency check except for Done, where Locked areas
        // must be cleared before Done so -status:Done reconciliation never strands stale metadata on failure.
        var statusFirst = change.StatusChanged &&
                          !string.Equals(change.TargetStatus, KanbanSyncConstants.StatusDone, StringComparison.OrdinalIgnoreCase);

        if (statusFirst)
        {
            await MutateStatusIfChangedAsync(projectId, itemId, schema, change, cancellationToken).ConfigureAwait(false);
        }

        if (change.WriterChanged && !string.IsNullOrWhiteSpace(schema.WriterFieldId))
        {
            await MutateTextAsync(projectId, itemId, schema.WriterFieldId, change.TargetWriter, cancellationToken)
                .ConfigureAwait(false);
        }

        if (change.LockedAreasChanged && !string.IsNullOrWhiteSpace(schema.LockedAreasFieldId))
        {
            await MutateTextAsync(projectId, itemId, schema.LockedAreasFieldId, change.TargetLockedAreas, cancellationToken)
                .ConfigureAwait(false);
        }

        if (change.ReviewChanged &&
            !string.IsNullOrWhiteSpace(schema.ReviewFieldId) &&
            !string.IsNullOrWhiteSpace(change.TargetReview))
        {
            if (schema.ReviewIsSingleSelect &&
                schema.ReviewOptionIdsByName is not null &&
                schema.ReviewOptionIdsByName.TryGetValue(change.TargetReview, out var revOptId))
            {
                await MutateSingleSelectAsync(projectId, itemId, schema.ReviewFieldId, revOptId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (!schema.ReviewIsSingleSelect)
            {
                await MutateTextAsync(projectId, itemId, schema.ReviewFieldId, change.TargetReview, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (!statusFirst)
        {
            await MutateStatusIfChangedAsync(projectId, itemId, schema, change, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task MutateStatusIfChangedAsync(
        string projectId,
        string itemId,
        KanbanBoardFieldSchema schema,
        KanbanPlannedChange change,
        CancellationToken cancellationToken)
    {
        if (change.StatusChanged &&
            !string.IsNullOrWhiteSpace(change.TargetStatus) &&
            schema.StatusOptionIdsByName.TryGetValue(change.TargetStatus, out var statusOptionId))
        {
            await MutateSingleSelectAsync(projectId, itemId, schema.StatusFieldId, statusOptionId, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyDictionary<int, int>> GetPrToIssueMapAsync(
        string gitHubRepository,
        CancellationToken cancellationToken = default)
    {
        if (!TrySplitRepo(gitHubRepository, out var owner, out var name))
        {
            return new Dictionary<int, int>();
        }

        using var doc = await RunGraphQlAsync(
            [
                "-f", $"owner={owner}",
                "-f", $"name={name}",
                "-f", $"query={PrToIssueQuery}",
            ],
            cancellationToken).ConfigureAwait(false);

        return doc is null ? new Dictionary<int, int>() : ParsePrToIssueMap(doc.RootElement, gitHubRepository);
    }

    private async Task MutateSingleSelectAsync(
        string projectId,
        string itemId,
        string fieldId,
        string optionId,
        CancellationToken cancellationToken)
    {
        using var doc = await RunGraphQlAsync(
            [
                "-f", $"projectId={projectId}",
                "-f", $"itemId={itemId}",
                "-f", $"fieldId={fieldId}",
                "-f", $"optionId={optionId}",
                "-f", $"query={UpdateSingleSelectMutation}",
            ],
            cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            throw new InvalidOperationException($"GitHub GraphQL single-select update failed for item '{itemId}'.");
        }
    }

    private async Task MutateTextAsync(
        string projectId,
        string itemId,
        string fieldId,
        string? text,
        CancellationToken cancellationToken)
    {
        string[] args = string.IsNullOrEmpty(text)
            ? [
                "-f", $"projectId={projectId}",
                "-f", $"itemId={itemId}",
                "-f", $"fieldId={fieldId}",
                "-f", $"query={ClearFieldMutation}",
              ]
            : [
                "-f", $"projectId={projectId}",
                "-f", $"itemId={itemId}",
                "-f", $"fieldId={fieldId}",
                "-f", $"text={text}",
                "-f", $"query={UpdateTextMutation}",
              ];

        using var doc = await RunGraphQlAsync(args, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            throw new InvalidOperationException($"GitHub GraphQL text field update failed for item '{itemId}'.");
        }
    }
}
