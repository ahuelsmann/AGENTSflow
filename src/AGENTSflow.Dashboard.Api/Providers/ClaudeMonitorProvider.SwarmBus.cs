using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ClaudeMonitorProvider
{
    private static List<SwarmBusSessionInfo> CollectFreshClaudeSwarmBusSessions(
        IReadOnlyList<SwarmBusSessionInfo>? swarmBusSessions,
        DateTimeOffset now,
        TimeSpan effectiveThreshold)
    {
        if (swarmBusSessions is null || swarmBusSessions.Count == 0)
        {
            return [];
        }

        var list = new List<SwarmBusSessionInfo>();
        foreach (var session in swarmBusSessions)
        {
            if (HumanMonitorSessions.IsHumanMonitorName(session.Agent) ||
                !IsClaudeSwarmBusSession(session))
            {
                continue;
            }

            if (string.Equals(session.EffectiveState, "idle", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(session.State, "idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!session.ActivityExpiresUtc.HasValue || session.ActivityExpiresUtc.Value <= now)
            {
                continue;
            }

            var age = now - session.UpdatedAtUtc;
            if (age >= TimeSpan.FromMinutes(-1) && age <= effectiveThreshold)
            {
                list.Add(session);
            }
        }

        return list;
    }

    private static bool IsClaudeSwarmBusSession(SwarmBusSessionInfo session)
    {
        var tool = session.Tool?.Trim() ?? string.Empty;
        var agent = session.Agent?.Trim() ?? string.Empty;
        var model = session.Model?.Trim() ?? string.Empty;

        if (!string.IsNullOrEmpty(tool))
        {
            return tool.Contains("claude", StringComparison.OrdinalIgnoreCase);
        }

        if (agent.Contains("antigravity", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("codex", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("gemini", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("argon", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("nova", StringComparison.OrdinalIgnoreCase) ||
            agent.Contains("atlas", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return agent.Contains("claude", StringComparison.OrdinalIgnoreCase) ||
               agent.Contains("opus", StringComparison.OrdinalIgnoreCase) ||
               agent.Contains("lotse", StringComparison.OrdinalIgnoreCase) ||
               model.Contains("claude", StringComparison.OrdinalIgnoreCase);
    }

    private static MonitorInfo BuildHeartbeatBusyMonitor(
        List<SwarmBusSessionInfo> heartbeats,
        DateTimeOffset now,
        TimeSpan effectiveThreshold,
        int externalSubAgentCount,
        IReadOnlyDictionary<string, int> externalByModel)
    {
        var latest = heartbeats.OrderByDescending(static s => s.UpdatedAtUtc).First();
        var (state, _) = MonitorStateRules.ResolveState(true, null, latest.UpdatedAtUtc, now, effectiveThreshold);
        var model = SubAgentModelCatalog.Normalize(latest.Model, "Claude Opus 5.5").Model;
        var sessionCount = Math.Max(1, heartbeats
            .Select(static s => string.IsNullOrWhiteSpace(s.SessionId) ? s.Agent : s.SessionId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count());
        return new MonitorInfo(
            Id: MonitorId,
            DisplayName: DisplayName,
            Role: Role,
            Profile: Profile,
            Tool: Tool,
            State: state,
            Model: model,
            LastActivityUtc: latest.UpdatedAtUtc,
            RateLimitResetLabel: null,
            ActiveSessionCount: sessionCount,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, null),
            ActiveSubAgentCount: externalSubAgentCount,
            ActiveSubAgentsByModel: externalByModel);
    }
}
