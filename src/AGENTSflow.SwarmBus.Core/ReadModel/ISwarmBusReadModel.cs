namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Strictly read-only projection over the cross-tool AGENTSflow Swarm Bus SQLite database.
/// </summary>
public interface ISwarmBusReadModel
{
    Task<SwarmBusReadSnapshot> ReadSnapshotAsync(string? databasePath, CancellationToken cancellationToken = default);

    FlowDeckReadSnapshot GetFlowDeckSnapshot(
        string? workspaceFilter = null,
        int threadLimit = 25,
        int recentTurnLimit = 60);

    Task<FlowDeckReadSnapshot> GetFlowDeckSnapshotAsync(
        string? databasePath,
        string? workspaceFilter = null,
        int threadLimit = 25,
        int recentTurnLimit = 60,
        CancellationToken cancellationToken = default);

    FlowDeckThreadEventsSnapshot GetFlowDeckThreadEvents(
        string threadId,
        long afterSeq = 0,
        int limit = 200);

    Task<FlowDeckThreadEventsSnapshot> GetFlowDeckThreadEventsAsync(
        string? databasePath,
        string threadId,
        long afterSeq = 0,
        int limit = 200,
        CancellationToken cancellationToken = default);
}
