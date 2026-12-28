using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private static MonitorInfo BuildArgonHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? argonSelected,
        int extraSessionCount,
        IReadOnlyDictionary<string, int> argonSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> argonSubAgents,
        bool hasAffirmativeGeminiSubAgent,
        string? extraNotice)
    {
        var argonSubAgentCount = argonSubAgentsByModel.Values.Sum();
        var argonRecentSubAgentCount = Math.Max(0, argonSubAgents.Count - argonSubAgentCount);
        var anyActiveArgonSubAgent = argonSubAgents.Any(static s =>
            string.Equals(s.Status, "Active", StringComparison.OrdinalIgnoreCase));
        var subAgentBusy = anyActiveArgonSubAgent &&
            !(context.HostState.HostFallbackRunning && !hasAffirmativeGeminiSubAgent);
        if (argonSelected is null)
        {
            return BuildSessionlessHeadMonitor(
                context,
                ArgonMonitorId,
                ArgonDisplayName,
                ArgonRole,
                ArgonProfile,
                DefaultArgonModel,
                quotaConversationId: string.Empty,
                hostRunning: false,
                hostActivityUtc: null,
                subAgentRunning: subAgentBusy,
                argonSubAgentCount,
                argonSubAgentsByModel,
                argonSubAgents,
                argonRecentSubAgentCount);
        }

        var argonOwnIsActive = IsActiveRootSession(argonSelected, context.Now);
        var legacyMatched = string.Equals(argonSelected.Title.Trim(), LegacyDisplayName, StringComparison.OrdinalIgnoreCase);
        var fallbackModel = legacyMatched ? LegacyDesktopModel : DefaultArgonModel;
        var detectedModel = context.HostState.ArgonDetectedModel;
        var isFallbackClaude = IsRecognizedClaudeModel(detectedModel);
        var isAffirmativeGemini = IsRecognizedGeminiOrOssModel(detectedModel);
        var model = isFallbackClaude || string.IsNullOrWhiteSpace(detectedModel)
            ? fallbackModel
            : detectedModel;
        var quotaLookupModel = isAffirmativeGemini ? model : fallbackModel;
        var quotaConversationId = isFallbackClaude ? string.Empty : argonSelected.Id;
        var rawArgonActivityUtc = ParseLastActivityUtc(argonSelected.LastModifiedRaw);
        var lastActivityUtc = argonOwnIsActive ? rawArgonActivityUtc : null;
        var effectiveQuotaConversationId = argonOwnIsActive ? quotaConversationId : string.Empty;
        if (!argonOwnIsActive && !subAgentBusy && argonSubAgentCount == 0)
        {
            return BuildSessionlessHeadMonitor(
                context,
                ArgonMonitorId,
                ArgonDisplayName,
                ArgonRole,
                ArgonProfile,
                model,
                quotaConversationId: string.Empty,
                hostRunning: false,
                hostActivityUtc: null,
                subAgentRunning: false,
                argonSubAgentCount,
                argonSubAgentsByModel,
                argonSubAgents,
                argonRecentSubAgentCount);
        }

        var rateLimitResetLabel = argonOwnIsActive || subAgentBusy
            ? DetectAntigravityRateLimit(
                context.AntigravityHomePath,
                effectiveQuotaConversationId,
                quotaLookupModel,
                rawArgonActivityUtc,
                context.CandidateIds,
                context.Now)
            : null;
        if (!argonOwnIsActive && !subAgentBusy && argonSubAgentCount == 0 && string.IsNullOrEmpty(rateLimitResetLabel))
        {
            return BuildSessionlessHeadMonitor(
                context,
                ArgonMonitorId,
                ArgonDisplayName,
                ArgonRole,
                ArgonProfile,
                model,
                quotaConversationId: string.Empty,
                hostRunning: false,
                hostActivityUtc: null,
                subAgentRunning: false,
                argonSubAgentCount,
                argonSubAgentsByModel,
                argonSubAgents,
                argonRecentSubAgentCount);
        }

        var suppressedByActiveFallback = context.HostState.HostFallbackRunning && !isAffirmativeGemini;
        var argonHostActive = IsHostConversationRunning(argonSelected) ||
                              IsFreshRootHeartbeat(argonSelected, context.Now) ||
                              (!argonSelected.Killed &&
                               argonSelected.NotFullyIdle &&
                               IsWithinRecentWindow(argonSelected.LastModifiedRaw, context.Now, context.BusyIdleThreshold));
        var isRunning = (!isFallbackClaude && !suppressedByActiveFallback && argonHostActive)
            || subAgentBusy;
        var activityForState = subAgentBusy ? context.Now : lastActivityUtc;
        return BuildResolvedMonitorInfo(
            ArgonMonitorId,
            ArgonDisplayName,
            ArgonRole,
            ArgonProfile,
            model,
            isRunning,
            rateLimitResetLabel,
            lastActivityUtc,
            activityForState,
            activeSessionCount: (argonOwnIsActive ? 1 : 0) + extraSessionCount,
            activeSubAgentCount: argonSubAgentCount,
            activeSubAgentsByModel: argonSubAgentsByModel,
            activeSubAgents: argonSubAgents,
            context.Now,
            context.BusyIdleThreshold,
            extraNotice,
            recentSubAgentCount: argonRecentSubAgentCount);
    }

    private static MonitorInfo BuildOpusHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? opusSelected,
        IReadOnlyDictionary<string, int> opusSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> opusSubAgents)
    {
        var opusSubAgentCount = opusSubAgentsByModel.Values.Sum();
        var opusRecentSubAgentCount = Math.Max(0, opusSubAgents.Count - opusSubAgentCount);
        var anyActiveOpusSubAgent = opusSubAgents.Any(static s =>
            string.Equals(s.Status, "Active", StringComparison.OrdinalIgnoreCase));
        var hostFallbackRunning = context.HostState.HostFallbackRunning;
        var hostFallbackActivityUtc = context.HostState.HostFallbackActivityUtc;
        var hostFallbackModel = context.HostState.HostFallbackModel;

        if (opusSelected is null)
        {
            var effectiveModel = !string.IsNullOrWhiteSpace(hostFallbackModel) ? hostFallbackModel : DefaultOpusModel;
            return BuildSessionlessHeadMonitor(
                context,
                OpusMonitorId,
                OpusDisplayName,
                OpusRole,
                OpusProfile,
                effectiveModel,
                quotaConversationId: context.HostState.HostFallbackConversationId ?? string.Empty,
                hostRunning: hostFallbackRunning,
                hostActivityUtc: hostFallbackActivityUtc,
                subAgentRunning: anyActiveOpusSubAgent,
                opusSubAgentCount,
                opusSubAgentsByModel,
                opusSubAgents,
                opusRecentSubAgentCount);
        }

        var opusOwnRunning = IsHostConversationRunning(opusSelected);
        var opusOwnIsActive = IsActiveRootSession(opusSelected, context.Now);
        var opusOwnFreshRunning = IsFreshRunningHost(opusSelected, context.Now, context.BusyIdleThreshold, out var opusOwnActivityUtc);
        var opusOwnModel = InspectConversationModel(
            context.AntigravityHomePath,
            opusSelected.Id,
            DefaultOpusModel,
            claudeFamilyOnly: true);
        var preferHostFallback = hostFallbackRunning &&
            (!opusOwnFreshRunning ||
             (hostFallbackActivityUtc.HasValue &&
              (!opusOwnActivityUtc.HasValue || hostFallbackActivityUtc.Value > opusOwnActivityUtc.Value)));
        var model = preferHostFallback && !string.IsNullOrWhiteSpace(hostFallbackModel)
            ? hostFallbackModel
            : opusOwnModel;
        var rawOpusActivityUtc = preferHostFallback
            ? hostFallbackActivityUtc
            : ParseLastActivityUtc(opusSelected.LastModifiedRaw);
        var effectiveLastActivityUtc = preferHostFallback
            ? hostFallbackActivityUtc
            : (opusOwnIsActive ? opusOwnActivityUtc : null);
        var quotaConversationId = preferHostFallback
            ? (context.HostState.HostFallbackConversationId ?? opusSelected.Id)
            : (opusOwnIsActive ? opusSelected.Id : string.Empty);
        var rateLimitResetLabel = opusOwnIsActive || hostFallbackRunning || anyActiveOpusSubAgent
            ? DetectAntigravityRateLimit(
                context.AntigravityHomePath,
                quotaConversationId,
                model,
                rawOpusActivityUtc,
                context.CandidateIds,
                context.Now)
            : null;
        if (!opusOwnIsActive && !hostFallbackRunning && !anyActiveOpusSubAgent && string.IsNullOrEmpty(rateLimitResetLabel))
        {
            return BuildSessionlessHeadMonitor(
                context,
                OpusMonitorId,
                OpusDisplayName,
                OpusRole,
                OpusProfile,
                model,
                quotaConversationId: string.Empty,
                hostRunning: false,
                hostActivityUtc: null,
                subAgentRunning: false,
                opusSubAgentCount,
                opusSubAgentsByModel,
                opusSubAgents,
                opusRecentSubAgentCount);
        }

        var isBusy = opusOwnRunning || anyActiveOpusSubAgent || hostFallbackRunning;
        var activityForState = anyActiveOpusSubAgent
            ? context.Now
            : effectiveLastActivityUtc;
        return BuildResolvedMonitorInfo(
            OpusMonitorId,
            OpusDisplayName,
            OpusRole,
            OpusProfile,
            model,
            isBusy,
            rateLimitResetLabel,
            effectiveLastActivityUtc,
            activityForState,
            activeSessionCount: (opusOwnIsActive || hostFallbackRunning) ? 1 : 0,
            activeSubAgentCount: opusSubAgentCount,
            activeSubAgentsByModel: opusSubAgentsByModel,
            activeSubAgents: opusSubAgents,
            context.Now,
            context.BusyIdleThreshold,
            notice: null,
            recentSubAgentCount: opusRecentSubAgentCount);
    }

    private static MonitorInfo BuildSessionlessHeadMonitor(
        HeadBuildContext context,
        string id,
        string displayName,
        string role,
        string profile,
        string model,
        string quotaConversationId,
        bool hostRunning,
        DateTimeOffset? hostActivityUtc,
        bool subAgentRunning,
        int subAgentCount,
        IReadOnlyDictionary<string, int> subAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> subAgents,
        int recentSubAgentCount = 0)
    {
        var isBusy = subAgentRunning || hostRunning;
        var activityForState = subAgentRunning ? context.Now : hostActivityUtc;
        var rateLimitResetLabel = context.CandidateIds.Count > 0
            ? DetectAntigravityRateLimit(
                context.AntigravityHomePath,
                quotaConversationId,
                model,
                hostActivityUtc,
                context.CandidateIds,
                context.Now)
            : null;

        if (!isBusy && string.IsNullOrEmpty(rateLimitResetLabel))
        {
            var ready = Ready(
                id,
                displayName,
                role,
                profile,
                context.Now,
                model,
                subAgentCount,
                subAgentsByModel,
                subAgents,
                isBusy: false,
                recentSubAgentCount: recentSubAgentCount);
            return id == OpusMonitorId ? ReserveSeat(ready) : ready;
        }

        return BuildResolvedMonitorInfo(
            id,
            displayName,
            role,
            profile,
            model,
            isBusy,
            rateLimitResetLabel,
            hostActivityUtc,
            activityForState,
            activeSessionCount: 0,
            subAgentCount,
            subAgentsByModel,
            subAgents,
            context.Now,
            context.BusyIdleThreshold,
            notice: null,
            recentSubAgentCount: recentSubAgentCount);
    }

    private static MonitorInfo BuildResolvedMonitorInfo(
        string id,
        string displayName,
        string role,
        string profile,
        string model,
        bool isRunning,
        string? rateLimitResetLabel,
        DateTimeOffset? lastActivityUtc,
        DateTimeOffset? activityForState,
        int activeSessionCount,
        int activeSubAgentCount,
        IReadOnlyDictionary<string, int> activeSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> activeSubAgents,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold,
        string? notice,
        int recentSubAgentCount = 0)
    {
        var (state, effectiveRateLimitResetLabel) = MonitorStateRules.ResolveState(
            isRunning,
            rateLimitResetLabel,
            activityForState,
            now,
            busyIdleThreshold);

        return new MonitorInfo(
            Id: id,
            DisplayName: displayName,
            Role: role,
            Profile: profile,
            Tool: Tool,
            State: state,
            Model: model,
            LastActivityUtc: lastActivityUtc,
            RateLimitResetLabel: effectiveRateLimitResetLabel,
            ActiveSessionCount: activeSessionCount,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, notice),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel,
            ActiveSubAgents: activeSubAgents,
            RecentSubAgentCount: recentSubAgentCount);
    }

    private sealed record HeadBuildContext(
        string AntigravityHomePath,
        IReadOnlyList<string> CandidateIds,
        DateTimeOffset Now,
        TimeSpan BusyIdleThreshold,
        HostModelRuntimeState HostState);
}
