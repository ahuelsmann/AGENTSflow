namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Abstraction over GitHub Projects v2 GraphQL reads and mutations for testability and offline dry-runs.
/// </summary>
public interface IGitHubKanbanClient
{
    Task<KanbanBoardSnapshot?> GetBoardSnapshotAsync(
        string projectOwner,
        int projectNumber,
        CancellationToken cancellationToken = default);

    Task<KanbanGitHubIssueInfo?> GetIssueAsync(
        string gitHubRepository,
        int issueNumber,
        int projectNumber,
        string? projectId = null,
        CancellationToken cancellationToken = default);

    Task<string?> AddIssueToBoardAsync(
        string projectId,
        string issueNodeId,
        CancellationToken cancellationToken = default);

    Task UpdateItemFieldsAsync(
        string projectId,
        string itemId,
        KanbanBoardFieldSchema schema,
        KanbanPlannedChange change,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<int, int>> GetPrToIssueMapAsync(
        string gitHubRepository,
        CancellationToken cancellationToken = default);
}
