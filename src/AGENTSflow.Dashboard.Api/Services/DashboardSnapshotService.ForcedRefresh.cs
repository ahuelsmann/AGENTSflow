using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using RefreshResult = (
    AGENTSflow.Dashboard.Api.Services.DashboardSnapshotService.LocalSnapshotBundle Bundle,
    AGENTSflow.Dashboard.Api.Contracts.PipelineResponse Pipeline,
    System.DateTimeOffset PipelineExpiresAt,
    long DefaultPipelineGen,
    System.DateTimeOffset Now);

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly Lock _forcedRefreshGate = new();
    private readonly CancellationTokenSource _forcedRefreshCts = new();
    private Task<RefreshResult>? _inflightForcedRefresh;
    private string? _inflightForcedRefreshKey;

    private async Task<RefreshResult> LoadPipelineAndLocalSnapshotAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        string localCacheKey,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var pipelineTask = GetPipelineCachedAsync(
            options,
            forceRefresh,
            cancellationToken,
            allowStaleWhileRevalidate: !forceRefresh);
        var localTask = GetOrRefreshLocalSnapshotAsync(
            options,
            paths,
            localCacheKey,
            forceRefresh,
            pipelineTask,
            cancellationToken);

        // Both tasks belong to the snapshot request, including when either is cancelled.
        await Task.WhenAll(pipelineTask, localTask).ConfigureAwait(false);
        return await localTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Starts a forced refresh or joins the one that is already running for the same configuration, so several clicks
    /// or browser tabs do not queue up full refreshes. A caller that gives up only stops waiting; the shared refresh
    /// goes on for the others and is cancelled when the service is disposed.
    /// </summary>
    private Task<RefreshResult> JoinForcedRefreshAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        string localCacheKey,
        string pipelineCacheKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = $"{localCacheKey}|{pipelineCacheKey}";
        Task<RefreshResult> refresh;
        lock (_forcedRefreshGate)
        {
            if (_inflightForcedRefresh is { IsCompleted: false } running &&
                string.Equals(_inflightForcedRefreshKey, key, StringComparison.OrdinalIgnoreCase))
            {
                refresh = running;
            }
            else
            {
                var sharedToken = _forcedRefreshCts.Token;
                refresh = Task.Run(
                    () => LoadPipelineAndLocalSnapshotAsync(options, paths, localCacheKey, forceRefresh: true, sharedToken),
                    sharedToken);
                _inflightForcedRefresh = refresh;
                _inflightForcedRefreshKey = key;

                // Observe a failure even when every caller has stopped waiting.
                _ = refresh.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        return refresh.WaitAsync(cancellationToken);
    }

    private void CancelForcedRefreshOnDispose()
    {
        try
        {
            _forcedRefreshCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Dispose was called twice.
        }

        _forcedRefreshCts.Dispose();
    }
}
