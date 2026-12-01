namespace AGENTSflow.SwarmBus.Core.ReadModel;

/// <summary>
/// Strictly read-only projection over the cross-tool AGENTSflow Swarm Bus SQLite database.
/// </summary>
public interface ISwarmBusReadModel
{
    Task<SwarmBusReadSnapshot> ReadSnapshotAsync(string? databasePath, CancellationToken cancellationToken = default);
}
