namespace AGENTSflow.SwarmBus.Core.Store;

/// <summary>
/// Read-only snapshot used for the startup banner. Counts fall back to 0 when the store is empty or unreadable.
/// </summary>
public sealed record SwarmBusStartupSummary(
    string DbPath,
    int Projects,
    int ActiveSubTasks,
    int ActiveLocks,
    int UnreadMessages);

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Returns a cheap read-only overview across all workspaces. Never throws; any failing query counts as 0.
    /// Unread messages are capped by the inbox limit (max page size).
    /// </summary>
    public SwarmBusStartupSummary GetStartupSummary()
    {
        var projects = SafeCount(() => ListProjectStates("*").Projects.Count);
        var activeSubTasks = SafeCount(() => ListSubTasks("*").SubTasks
            .Count(t => !string.Equals(t.Status, "done", StringComparison.OrdinalIgnoreCase)));
        var activeLocks = SafeCount(() => ListLocks("*").Count);
        var unread = SafeCount(() => GetInbox(workspaceId: "*", unreadOnly: true, limit: 100).Count);
        return new SwarmBusStartupSummary(DatabasePath, projects, activeSubTasks, activeLocks, unread);
    }

    private static int SafeCount(Func<int> query)
    {
        try
        {
            return query();
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
