using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;

namespace AGENTSflow.Dashboard.Api.Hubs;

/// <summary>
/// Lightweight real-time notification pushed over <see cref="FlowDeckHub"/> whenever SQLite WAL state changes,
/// an approval resolves, or an in-flight turn flushes streaming events.
/// </summary>
public sealed record FlowDeckLiveNotification(
    string Reason,
    DateTimeOffset TimestampUtc,
    string? WorkspaceId = null,
    string? ThreadId = null,
    string? TurnId = null);

/// <summary>
/// Strictly notification-only SignalR client contract for <see cref="FlowDeckHub"/>.
/// </summary>
public interface IFlowDeckClient
{
    Task FlowDeckUpdated(FlowDeckLiveNotification notification);
}

/// <summary>
/// Read-only / notification-only SignalR hub mapped at <c>/hubs/flowdeck</c>.
/// Exposes only <see cref="SubscribeThread"/> for joining per-thread streaming groups.
/// </summary>
public sealed partial class FlowDeckHub : Hub<IFlowDeckClient>
{
    public const string ThreadGroupPrefix = "flowdeck-thread:";
    public const int MaxThreadIdLength = 128;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeThreadIdRegex();

    public static bool IsValidThreadId([NotNullWhen(true)] string? threadId) =>
        !string.IsNullOrWhiteSpace(threadId) &&
        threadId.Length <= MaxThreadIdLength &&
        SafeThreadIdRegex().IsMatch(threadId);

    public static string GetThreadGroupName(string threadId) => $"{ThreadGroupPrefix}{threadId}";

    public async Task SubscribeThread(string threadId)
    {
        if (string.IsNullOrWhiteSpace(threadId))
        {
            throw new HubException("SubscribeThread requires a non-empty threadId.");
        }

        var trimmed = threadId.Trim();
        if (!IsValidThreadId(trimmed))
        {
            throw new HubException("SubscribeThread rejected invalid threadId format or length.");
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            GetThreadGroupName(trimmed),
            Context.ConnectionAborted);
    }
}
