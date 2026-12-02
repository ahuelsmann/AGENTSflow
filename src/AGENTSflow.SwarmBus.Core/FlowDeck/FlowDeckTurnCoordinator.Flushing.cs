using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed partial class FlowDeckTurnCoordinator
{
    private sealed class CoalescingEventFlusher(
        SwarmBusStore store,
        string threadId,
        string turnId,
        string workspaceId,
        TimeSpan flushInterval,
        int byteThreshold,
        Func<string, string, string, string?, ValueTask> notifyAsync)
    {
        private readonly SemaphoreSlim _flushGate = new(1, 1);
        private readonly StringBuilder _coalescedTextDelta = new();
        private readonly StringBuilder _allText = new();
        private readonly List<AgentTurnEvent> _pendingEvents = [];
        private int _bufferedBytes;
        private long _bufferStartedTimestamp;
        private Task? _timerTask;
        private CancellationTokenSource? _timerCts;

        public void StartPeriodicTimer(CancellationToken turnToken)
        {
            var interval = flushInterval <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(250) : flushInterval;
            _timerCts = CancellationTokenSource.CreateLinkedTokenSource(turnToken);
            var ct = _timerCts.Token;
            _timerTask = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(interval);
                try
                {
                    while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                    {
                        await FlushPendingAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal stop.
                }
            }, CancellationToken.None);
        }

        public async ValueTask EnqueueEventAsync(AgentTurnEvent ev, CancellationToken cancellationToken)
        {
            var shouldFlushImmediately = false;
            var threshold = Math.Max(256, byteThreshold);

            await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_pendingEvents.Count == 0 && _coalescedTextDelta.Length == 0)
                {
                    _bufferStartedTimestamp = Stopwatch.GetTimestamp();
                }

                if (string.Equals(ev.Kind, "text_delta", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(ev.TextDelta))
                {
                    _coalescedTextDelta.Append(ev.TextDelta);
                    _allText.Append(ev.TextDelta);
                    _bufferedBytes += Encoding.UTF8.GetByteCount(ev.TextDelta);
                }
                else
                {
                    SealCoalescedTextIntoQueueLocked();
                    _pendingEvents.Add(ev);
                    _bufferedBytes += Encoding.UTF8.GetByteCount(ev.PayloadJson);
                }

                var elapsed = Stopwatch.GetElapsedTime(_bufferStartedTimestamp);
                shouldFlushImmediately = _bufferedBytes >= threshold || elapsed >= flushInterval;
            }
            finally
            {
                _flushGate.Release();
            }

            if (shouldFlushImmediately)
            {
                await FlushPendingAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        public async Task EnqueueFailureSafeAsync(string errorMessage)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { error = errorMessage });
                await EnqueueEventAsync(new AgentTurnEvent("error", payload), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort diagnostic append.
            }
        }

        public string GetAccumulatedTextOrFallback(string fallback) =>
            _allText.Length > 0 ? _allText.ToString() : fallback;

        public async Task StopAndFlushRemainingSafeAsync()
        {
            if (_timerCts is not null)
            {
                await _timerCts.CancelAsync().ConfigureAwait(false);
            }

            if (_timerTask is not null)
            {
                try
                {
                    await _timerTask.ConfigureAwait(false);
                }
                catch
                {
                    // Ignore timer cancellation.
                }
            }

            _timerCts?.Dispose();
            try
            {
                await FlushPendingAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Ignore final flush I/O failure so turn completion still runs.
            }
            finally
            {
                _flushGate.Dispose();
            }
        }

        private async Task FlushPendingAsync(CancellationToken ct)
        {
            List<AgentTurnEvent>? batch = null;
            await _flushGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                SealCoalescedTextIntoQueueLocked();
                if (_pendingEvents.Count > 0)
                {
                    batch = [.. _pendingEvents];
                    _pendingEvents.Clear();
                    _bufferedBytes = 0;
                }
            }
            finally
            {
                _flushGate.Release();
            }

            if (batch is null || batch.Count == 0)
            {
                return;
            }

            foreach (var item in batch)
            {
                var kind = FlowDeckConstants.ValidEventKinds.Contains(item.Kind) ? item.Kind : "status";
                await store.AppendFlowDeckEventAsync(
                    new FlowDeckEventAppendRequest(threadId, turnId, kind, item.PayloadJson),
                    ct).ConfigureAwait(false);
            }

            await notifyAsync("turn-events", workspaceId, threadId, turnId).ConfigureAwait(false);
        }

        private void SealCoalescedTextIntoQueueLocked()
        {
            if (_coalescedTextDelta.Length == 0)
            {
                return;
            }

            var text = _coalescedTextDelta.ToString();
            _coalescedTextDelta.Clear();
            var payload = JsonSerializer.Serialize(new { type = "text_delta", text });
            _pendingEvents.Add(new AgentTurnEvent("text_delta", payload, text));
        }
    }
}
