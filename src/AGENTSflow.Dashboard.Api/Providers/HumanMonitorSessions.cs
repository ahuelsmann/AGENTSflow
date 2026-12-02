namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Recognizes <c>Level Human</c> interactive entry consoles (Andreas's <c>AGENTSflow Monitor</c>, formerly <c>AiSwarmX Monitor</c>, sessions in
/// Codex, Claude and Antigravity). They are independent of the 4 sessionless Core Agents, so they are
/// never counted as Core Council sessions or flagged as <c>Extra Session</c> hygiene warnings.
/// </summary>
internal static class HumanMonitorSessions
{
    private static readonly string[] MonitorNames =
    [
        "AGENTSflow Monitor",
        "AiSwarmX Monitor",
        "AiSmarmX Monitor",
        "Monitor"
    ];

    public static bool IsHumanMonitorName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        foreach (var candidate in MonitorNames)
        {
            if (string.Equals(trimmed, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
