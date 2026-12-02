using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed partial class FlowDeckTurnCoordinator
{
    public async Task<FlowDeckTurnCancelResult> CancelTurnAsync(
        string turnId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(turnId) || turnId.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("CancelTurnAsync requires a non-empty turnId.", nameof(turnId));
        }

        var cleanTurnId = turnId.Trim();
        var store = _storeFactory();

        if (_activeTurns.TryGetValue(cleanTurnId, out var active))
        {
            try
            {
                await active.Cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Turn completed and disposed its CTS concurrently in finally; await completion / read terminal row below.
            }

            try
            {
                var finalized = await active.Completion.Task
                    .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken)
                    .ConfigureAwait(false);
                if (finalized is not null)
                {
                    return new FlowDeckTurnCancelResult(Found: true, AlreadyTerminal: false, finalized);
                }
            }
            catch (TimeoutException)
            {
                // Cancellation signaled; read latest row below.
            }

            var latest = await store.GetFlowDeckTurnAsync(cleanTurnId, cancellationToken).ConfigureAwait(false);
            return new FlowDeckTurnCancelResult(Found: latest is not null, AlreadyTerminal: false, latest);
        }

        var existing = await store.GetFlowDeckTurnAsync(cleanTurnId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return new FlowDeckTurnCancelResult(Found: false, AlreadyTerminal: false, null);
        }

        if (FlowDeckConstants.ValidTerminalTurnStatuses.Contains(existing.Status))
        {
            return new FlowDeckTurnCancelResult(Found: true, AlreadyTerminal: true, existing);
        }

        var completed = await store.CompleteFlowDeckTurnAsync(
            new FlowDeckTurnCompleteRequest(
                TurnId: cleanTurnId,
                Status: "cancelled",
                SummaryMd: string.IsNullOrWhiteSpace(existing.SummaryMd) ? "Turn cancelled by operator." : existing.SummaryMd),
            cancellationToken).ConfigureAwait(false);

        await NotifySafeAsync("turn-cancelled", existing.WorkspaceId, existing.ThreadId, cleanTurnId).ConfigureAwait(false);
        return new FlowDeckTurnCancelResult(Found: true, AlreadyTerminal: false, completed.Turn ?? existing);
    }

    public async Task<FlowDeckTurnRecord?> WaitForTurnAsync(
        string turnId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (_activeTurns.TryGetValue(turnId, out var active))
        {
            return await active.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }

        return await _storeFactory().GetFlowDeckTurnAsync(turnId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _shutdownCts.CancelAsync().ConfigureAwait(false);

        var pendingTasks = _activeTurns.Values.Select(static e => (Task)e.Completion.Task).ToArray();
        if (pendingTasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(pendingTasks).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch
            {
                // Individual turns finalize in their own finally blocks.
            }
        }

        _shutdownCts.Dispose();
        _globalGate.Dispose();
        foreach (var gate in _familyGates.Values)
        {
            gate.Dispose();
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private void StartBackgroundExecution(
        SwarmBusStore store,
        IAgentTurnAdapter adapter,
        AgentTurnRequest request)
    {
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        var entry = new InFlightTurnEntry(request.TurnId, request.ThreadId, request.WorkspaceId, linkedCts);
        _activeTurns[request.TurnId] = entry;

        _ = Task.Run(() => RunTurnLifecycleAsync(store, adapter, request, entry), CancellationToken.None);
    }

    private async Task RunTurnLifecycleAsync(
        SwarmBusStore store,
        IAgentTurnAdapter adapter,
        AgentTurnRequest request,
        InFlightTurnEntry entry)
    {
        var token = entry.Cts.Token;
        var familyKey = string.IsNullOrWhiteSpace(adapter.Family) ? adapter.AdapterId : adapter.Family.Trim().ToLowerInvariant();
        var perFamilyLimit = Math.Max(1, _options.MaxConcurrentTurnsPerFamily);
        var familyGate = _familyGates.GetOrAdd(familyKey, _ => new SemaphoreSlim(perFamilyLimit, perFamilyLimit));

        var globalAcquired = false;
        var familyAcquired = false;
        var finalStatus = "failed";
        int? exitCode = null;
        string? finalSummary = null;
        long? finalBusMsgId = request.TriggerBusMessageId;
        var flushBuffer = new CoalescingEventFlusher(
            store,
            request.ThreadId,
            request.TurnId,
            request.WorkspaceId,
            _options.EventFlushInterval,
            _options.EventFlushByteThreshold,
            NotifySafeAsync);

        try
        {
            await _globalGate.WaitAsync(token).ConfigureAwait(false);
            globalAcquired = true;

            await familyGate.WaitAsync(token).ConfigureAwait(false);
            familyAcquired = true;

            flushBuffer.StartPeriodicTimer(token);

            var result = await adapter.ExecuteTurnAsync(
                request,
                flushBuffer.EnqueueEventAsync,
                token).ConfigureAwait(false);

            finalStatus = FlowDeckConstants.ValidTerminalTurnStatuses.Contains(result.Status)
                ? result.Status.ToLowerInvariant()
                : "completed";
            exitCode = result.ExitCode;
            finalSummary = result.SummaryMarkdown;
            finalBusMsgId = result.BusMessageId ?? request.TriggerBusMessageId;
        }
        catch (OperationCanceledException)
        {
            finalStatus = "cancelled";
            finalSummary = flushBuffer.GetAccumulatedTextOrFallback("Turn cancelled.");
        }
        catch (AggregateException aex)
        {
            var flattened = aex.Flatten();
            if (token.IsCancellationRequested &&
                flattened.InnerExceptions.All(static inner => inner is OperationCanceledException))
            {
                finalStatus = "cancelled";
                finalSummary = flushBuffer.GetAccumulatedTextOrFallback("Turn cancelled.");
            }
            else
            {
                finalStatus = "failed";
                var msg = string.Join(" | ", flattened.InnerExceptions.Select(static e => e.Message));
                finalSummary = flushBuffer.GetAccumulatedTextOrFallback($"Turn failed: {msg}");
                await flushBuffer.EnqueueFailureSafeAsync(msg).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            finalStatus = token.IsCancellationRequested ? "cancelled" : "failed";
            finalSummary = token.IsCancellationRequested
                ? flushBuffer.GetAccumulatedTextOrFallback("Turn cancelled.")
                : flushBuffer.GetAccumulatedTextOrFallback($"Turn failed: {ex.Message}");
            if (!token.IsCancellationRequested)
            {
                await flushBuffer.EnqueueFailureSafeAsync(ex.Message).ConfigureAwait(false);
            }
        }
        finally
        {
            FlowDeckTurnRecord? finalizedRecord = null;
            try
            {
                await flushBuffer.StopAndFlushRemainingSafeAsync().ConfigureAwait(false);
            }
            finally
            {
                if (familyAcquired)
                {
                    familyGate.Release();
                }

                if (globalAcquired)
                {
                    _globalGate.Release();
                }

                try
                {
                    var completed = await store.CompleteFlowDeckTurnAsync(
                        new FlowDeckTurnCompleteRequest(
                            TurnId: request.TurnId,
                            Status: finalStatus,
                            ExitCode: exitCode,
                            SummaryMd: finalSummary,
                            BusMessageId: finalBusMsgId,
                            WorktreeSlug: request.WorktreeSlug),
                        CancellationToken.None).ConfigureAwait(false);
                    finalizedRecord = completed.Turn;
                }
                catch
                {
                    // Store disposal or disk I/O failure during shutdown; never fault unobserved background task.
                }

                _activeTurns.TryRemove(request.TurnId, out _);
                entry.Completion.TrySetResult(finalizedRecord);
                entry.Cts.Dispose();

                await NotifySafeAsync($"turn-{finalStatus}", request.WorkspaceId, request.ThreadId, request.TurnId)
                    .ConfigureAwait(false);
            }
        }
    }

    private async ValueTask NotifySafeAsync(string reason, string workspaceId, string threadId, string? turnId)
    {
        if (_options.OnTurnNotificationAsync is null)
        {
            return;
        }

        try
        {
            await _options.OnTurnNotificationAsync(reason, workspaceId, threadId, turnId, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Live notification errors must never affect turn persistence.
        }
    }
}
