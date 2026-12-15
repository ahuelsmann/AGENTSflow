namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Thread-safe coalescing signal allowing <see cref="SwarmLiveBroadcastService"/> to trigger
/// event-driven Kanban board synchronization in <see cref="RoutineSchedulerHostedService"/> when SwarmBus WAL changes.
/// </summary>
public sealed class KanbanSyncEventTrigger
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void SignalChanged()
    {
        try
        {
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Host shutting down.
        }
        catch (SemaphoreFullException)
        {
            // Already signaled.
        }
    }

    public Task<bool> WaitForSignalAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.WaitAsync(timeout, cancellationToken);
}
