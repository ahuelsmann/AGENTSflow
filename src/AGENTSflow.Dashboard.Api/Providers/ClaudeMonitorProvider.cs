using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads standing AGENTSflow Claude Opus (formerly MOBAi Claude Opus / Claude Head / Claude Monitor) metadata from ~/.claude/sessions/*.json
/// and only model/rate-limit metadata from the tail of the active session transcript without ever exposing chat text.
/// </summary>
public sealed partial class ClaudeMonitorProvider
{
    private const int TailReadBytes = 64 * 1024;
    private static readonly TimeSpan SubAgentActiveWindow = TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes);
    private const string MonitorId = "claude-monitor";
    private const string DisplayName = "Claude Opus 5.6";
    private const string BrandedAGENTSflowDisplayName = "AGENTSflow Claude Opus";
    private const string LegacyAiSwarmXDisplayName = "AiSwarmX Claude Opus";
    private const string LegacyHeadDisplayName = "Claude Head";
    private const string LegacyMonitorDisplayName = "Claude Monitor";
    private const string AGENTSflowNamespacePrefix = "AGENTSflow ";
    private const string LegacyAiSwarmXNamespacePrefix = "AiSwarmX ";
    private const string MobaNamespacePrefix = "MOBAi ";
    private const string MobaAltPrefix = "MOBA ";
    private const string Role = "Architect · Architecture, Security & Synthesis";
    private const string Profile = SwarmRoleCatalog.Architect;
    private const string Tool = "Claude Code";

    private readonly TimeProvider _timeProvider;

    public ClaudeMonitorProvider()
        : this(TimeProvider.System)
    {
    }

    internal ClaudeMonitorProvider(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<MonitorInfo> GetMonitorAsync(ResolvedDashboardPaths paths, CancellationToken cancellationToken)
    {
        return GetMonitorAsync(
            paths,
            TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes),
            cancellationToken);
    }

    public Task<MonitorInfo> GetMonitorAsync(
        ResolvedDashboardPaths paths,
        TimeSpan busyIdleThreshold,
        CancellationToken cancellationToken)
    {
        return GetMonitorAsync(paths, busyIdleThreshold, swarmBusSessions: null, cancellationToken);
    }

    public Task<MonitorInfo> GetMonitorAsync(
        ResolvedDashboardPaths paths,
        TimeSpan busyIdleThreshold,
        IReadOnlyList<SwarmBusSessionInfo>? swarmBusSessions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveThreshold = MonitorStateRules.NormalizeThreshold(busyIdleThreshold);
        var now = _timeProvider.GetUtcNow();

        var activeSubagentModels = CollectActiveSubagentFileModels(paths.ClaudeHomePath, now);
        var sessionsDir = Path.Combine(paths.ClaudeHomePath, "sessions");
        var rawSessions = Directory.Exists(sessionsDir)
            ? LoadSessionRecords(sessionsDir)
            : [];
        var interactiveSessionIds = rawSessions
            .Select(static s => s.SessionId)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var headless = CollectActiveHeadlessProjectTranscripts(paths, now, interactiveSessionIds);
        var combinedExternalModels = new List<string?>(activeSubagentModels.Count + headless.AllSwarmModels.Count);
        combinedExternalModels.AddRange(activeSubagentModels);
        combinedExternalModels.AddRange(headless.AllSwarmModels);
        var sessions = FilterMobaSessions(rawSessions, paths)
            .Where(static s => !HumanMonitorSessions.IsHumanMonitorName(s.Name))
            .ToList();

        var freshBusHeartbeats = CollectFreshClaudeSwarmBusSessions(swarmBusSessions, now, effectiveThreshold);

        if (sessions.Count == 0)
        {
            var offlineByModel = GroupModels(combinedExternalModels, "claude-opus-5-6");
            if (TryCreateClosedQuotaPauseMonitor(paths.ClaudeHomePath, now, out var pausedMonitor))
            {
                return Task.FromResult(pausedMonitor);
            }

            if (headless.AllSwarmModels.Count > 0)
            {
                var (headlessState, _) = MonitorStateRules.ResolveState(
                    true,
                    null,
                    headless.LatestWriteUtc,
                    now,
                    effectiveThreshold);
                var headlessDisplayModel = SubAgentModelCatalog.Normalize(headless.LatestModel, "Claude Opus 5.6").Model;
                var headlessNotice = headless.AllSwarmModels.Count == 1
                    ? "Headless Claude CLI session active across swarm."
                    : $"{headless.AllSwarmModels.Count} headless Claude CLI sessions active across swarm.";
                return Task.FromResult(new MonitorInfo(
                    Id: MonitorId,
                    DisplayName: DisplayName,
                    Role: Role,
                    Profile: Profile,
                    Tool: Tool,
                    State: headlessState,
                    Model: headlessDisplayModel,
                    LastActivityUtc: headless.LatestWriteUtc,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: headless.AllSwarmModels.Count,
                    AutomationStatus: null,
                    Source: new SourceHealth("ok", now, headlessNotice),
                    ActiveSubAgentCount: combinedExternalModels.Count,
                    ActiveSubAgentsByModel: offlineByModel));
            }

            if (freshBusHeartbeats.Count > 0)
            {
                return Task.FromResult(BuildHeartbeatBusyMonitor(
                    freshBusHeartbeats, now, effectiveThreshold, combinedExternalModels.Count, offlineByModel));
            }

            if (Directory.Exists(paths.ClaudeHomePath))
            {
                return Task.FromResult(new MonitorInfo(
                    Id: MonitorId,
                    DisplayName: DisplayName,
                    Role: Role,
                    Profile: Profile,
                    Tool: Tool,
                    State: "idle",
                    Model: SubAgentModelCatalog.Normalize("claude-opus-5-6", "Claude Opus 5.6").Model,
                    LastActivityUtc: null,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: 0,
                    AutomationStatus: null,
                    Source: new SourceHealth("ok", now, "Sessionless on-demand ready."),
                    ActiveSubAgentCount: combinedExternalModels.Count,
                    ActiveSubAgentsByModel: offlineByModel));
            }

            return Task.FromResult(Offline(now, "Claude home directory not found.", combinedExternalModels.Count, offlineByModel));
        }

        var selected = sessions
            .OrderByDescending(s => GetStandingPriorityRank(s.Name))
            .ThenByDescending(s => s.UpdatedAtMs)
            .First();

        var transcriptInspection = InspectTranscriptTail(paths.ClaudeHomePath, selected);
        var model = SubAgentModelCatalog.Normalize(transcriptInspection.Model, "Claude Opus 5.6").Model;
        var fallbackClaudeModel = model;

        var busyExtraSessionRecords = sessions
            .Where(s =>
                !string.Equals(s.SessionId, selected.SessionId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(s.Status, "busy", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var allSubModels = new List<string?>(combinedExternalModels.Count + busyExtraSessionRecords.Count);
        allSubModels.AddRange(combinedExternalModels);
        foreach (var extraSession in busyExtraSessionRecords)
        {
            var extraInspection = InspectTranscriptTail(paths.ClaudeHomePath, extraSession);
            allSubModels.Add(extraInspection.Model ?? fallbackClaudeModel);
        }

        var activeSubAgentCount = allSubModels.Count;
        var activeSubAgentsByModel = GroupModels(allSubModels, fallbackClaudeModel);

        var lastActivityUtc = selected.UpdatedAtMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(selected.UpdatedAtMs)
            : (DateTimeOffset?)null;

        var isBusy = string.Equals(selected.Status, "busy", StringComparison.OrdinalIgnoreCase);
        if (headless.AgentsFlowModels.Count > 0)
        {
            isBusy = true;
            if (headless.LatestAgentsFlowWriteUtc is { } headlessUtc &&
                (!lastActivityUtc.HasValue || headlessUtc > lastActivityUtc.Value))
            {
                lastActivityUtc = headlessUtc;
            }
        }
        if (freshBusHeartbeats.Count > 0)
        {
            isBusy = true;
            var latestHeartbeatUtc = freshBusHeartbeats.Max(static s => s.UpdatedAtUtc);
            if (!lastActivityUtc.HasValue || latestHeartbeatUtc > lastActivityUtc.Value)
            {
                lastActivityUtc = latestHeartbeatUtc;
            }
        }
        var isStaleBusy = isBusy &&
            (!lastActivityUtc.HasValue || (now - lastActivityUtc.Value) > effectiveThreshold);
        var activeRateLimitResetLabel = FilterActiveRateLimitResetLabel(
            transcriptInspection.RateLimitResetLabel,
            transcriptInspection.RateLimitEventTimestampUtc,
            now,
            requireVerifiableFutureDeadline: isStaleBusy);
        var (state, effectiveRateLimitResetLabel) = MonitorStateRules.ResolveState(
            isBusy,
            activeRateLimitResetLabel,
            lastActivityUtc,
            now,
            effectiveThreshold);

        if (string.Equals(state, "rate_limited", StringComparison.OrdinalIgnoreCase))
        {
            activeSubAgentCount = 0;
            activeSubAgentsByModel = new Dictionary<string, int>();
        }

        var notice = sessions.Count > 1
            ? $"{sessions.Count} active Claude Opus sessions detected (target: 1)."
            : null;

        return Task.FromResult(new MonitorInfo(
            Id: MonitorId,
            DisplayName: DisplayName,
            Role: Role,
            Profile: Profile,
            Tool: Tool,
            State: state,
            Model: model,
            LastActivityUtc: lastActivityUtc,
            RateLimitResetLabel: effectiveRateLimitResetLabel,
            ActiveSessionCount: sessions.Count,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, notice),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel));
    }

    private static IReadOnlyDictionary<string, int> GroupModels(IReadOnlyList<string?> rawModels, string fallbackModel)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawModels)
        {
            var (canonicalModel, _) = SubAgentModelCatalog.Normalize(raw, fallbackModel);
            counts[canonicalModel] = counts.GetValueOrDefault(canonicalModel) + 1;
        }

        return counts;
    }

    private static MonitorInfo Offline(
        DateTimeOffset now,
        string notice,
        int activeSubAgentCount = 0,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null)
    {
        return new MonitorInfo(
            Id: MonitorId,
            DisplayName: DisplayName,
            Role: Role,
            Profile: Profile,
            Tool: Tool,
            State: "offline",
            Model: null,
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: null,
            Source: new SourceHealth("unavailable", now, notice),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel);
    }

    private static bool TryCreateClosedQuotaPauseMonitor(
        string claudeHomePath,
        DateTimeOffset now,
        out MonitorInfo monitor)
    {
        var latestTranscript = ResolveLatestProjectTranscript(claudeHomePath);
        if (latestTranscript is not null)
        {
            var inspection = InspectTranscriptTailFromFile(latestTranscript);
            DateTimeOffset? lastActivityUtc = null;
            try
            {
                lastActivityUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(latestTranscript), TimeSpan.Zero);
            }
            catch
            {
                // Ignore timestamp lookup failure on transient transcript files.
            }

            var activeRateLimitResetLabel = FilterActiveRateLimitResetLabel(
                inspection.RateLimitResetLabel,
                inspection.RateLimitEventTimestampUtc,
                now,
                requireVerifiableFutureDeadline: false);
            if (!string.IsNullOrEmpty(activeRateLimitResetLabel))
            {
                monitor = new MonitorInfo(
                    Id: MonitorId,
                    DisplayName: DisplayName,
                    Role: Role,
                    Profile: Profile,
                    Tool: Tool,
                    State: "rate_limited",
                    Model: SubAgentModelCatalog.Normalize(inspection.Model, "Claude Opus 5.6").Model,
                    LastActivityUtc: lastActivityUtc,
                    RateLimitResetLabel: activeRateLimitResetLabel,
                    ActiveSessionCount: 0,
                    AutomationStatus: null,
                    Source: new SourceHealth("ok", now, "Claude session closed during active quota pause."),
                    ActiveSubAgentCount: 0,
                    ActiveSubAgentsByModel: new Dictionary<string, int>());
                return true;
            }
        }

        monitor = default!;
        return false;
    }

    private static string? ResolveLatestProjectTranscript(string claudeHomePath)
    {
        var projectsDir = Path.Combine(claudeHomePath, "projects");
        if (!Directory.Exists(projectsDir))
        {
            return null;
        }

        string? latestFile = null;
        var latestWriteUtc = DateTime.MinValue;

        try
        {
            foreach (var projectSubDir in Directory.EnumerateDirectories(projectsDir))
            {
                foreach (var jsonlFile in Directory.EnumerateFiles(projectSubDir, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    if (!PathWhitelistGuard.IsAllowedFilePath(jsonlFile))
                    {
                        continue;
                    }

                    try
                    {
                        var writeUtc = File.GetLastWriteTimeUtc(jsonlFile);
                        if (writeUtc > latestWriteUtc)
                        {
                            latestWriteUtc = writeUtc;
                            latestFile = jsonlFile;
                        }
                    }
                    catch
                    {
                        // Ignore unreadable transcript metadata.
                    }
                }
            }
        }
        catch
        {
            return null;
        }

        return latestFile;
    }
}
