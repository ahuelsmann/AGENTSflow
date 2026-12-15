using System.Collections.Concurrent;

namespace ChatGptMcpGateway.Infrastructure;

internal sealed class FixedWindowRateLimiter
{
    private readonly int _maxRequests;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _buckets = new(StringComparer.Ordinal);

    public FixedWindowRateLimiter(int maxRequests, TimeSpan window, TimeProvider? timeProvider = null)
    {
        if (maxRequests <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRequests), "Rate limit max requests must be positive.");
        }

        if (window <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(window), "Rate limit window must be positive.");
        }

        _maxRequests = maxRequests;
        _window = window;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryAcquire(string actorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);

        var now = _timeProvider.GetUtcNow();
        var queue = _buckets.GetOrAdd(actorId, static _ => new Queue<DateTimeOffset>());

        lock (queue)
        {
            var cutoff = now - _window;
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= _maxRequests)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }
}
