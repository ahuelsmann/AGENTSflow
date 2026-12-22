using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads standing AGENTSflow Antigravity Root Head metadata (AGENTSflow Antigravity Gemini &amp; AGENTSflow Antigravity Opus)
/// read-only from ~/.gemini/antigravity/conversation_summaries.db and transcript tail model tags.
/// </summary>
public sealed partial class AntigravityMonitorProvider
{
    private const int TailReadBytes = 512 * 1024;
    private const string ArgonMonitorId = "antigravity-monitor";
    private const string ArgonDisplayName = "Gemini 4 Neon";
    private const string LegacyCarbonDisplayName = "Gemini 4 Carbon";
    private const string NovaHeadTitle = "Nova";
    private const string BrandedAGENTSflowGeminiDisplayName = "AGENTSflow Antigravity Gemini";
    private const string LegacyAiSwarmXGeminiDisplayName = "AiSwarmX Antigravity Gemini";
    private const string LegacyArgonHeadName = "Argon Head";
    private const string LegacyDisplayName = "Antigravity Monitor";
    private const string AGENTSflowNamespacePrefix = "AGENTSflow ";
    private const string LegacyAiSwarmXNamespacePrefix = "AiSwarmX ";
    private const string MobaNamespacePrefix = "MOBAi ";
    private const string MobaAltPrefix = "MOBA ";
    private const string ArgonRole = "Creative · UI/UX, Accessibility & Audit";
    private const string ArgonProfile = SwarmRoleCatalog.Creative;
    private const string DefaultArgonModel = "Gemini 4 Neon";
    private const string LegacyDesktopModel = "Orchestrator (Neon)";

    private const string OpusMonitorId = "antigravity-opus-head";
    private const string OpusDisplayName = "Claude Opus 5.6 (Fallback)";
    private const string BrandedAGENTSflowOpusDisplayName = "AGENTSflow Antigravity Opus";
    private const string LegacyAiSwarmXOpusDisplayName = "AiSwarmX Antigravity Opus";
    private const string LegacyMobaiOpusDisplayName = "MOBAi Antigravity Opus";
    private const string LegacyOpusHeadName = "Opus Head";
    private const string OpusRole = "Architect · Fallback COO & Reserve";
    private const string OpusProfile = SwarmRoleCatalog.Architect;
    private const string DefaultOpusModel = "Claude Opus 5.6";

    /// <summary>
    /// Why the idle reserve seat cannot be used. <c>agy models</c> listed only Opus 5.5 on 2026-12-22.
    /// Remove this together with <see cref="ReserveSeat"/> once Antigravity lists <see cref="DefaultOpusModel"/>.
    /// </summary>
    private const string OpusNotOfferedNotice = "Antigravity offers Claude Opus 5.5, not the approved 5.6.";

    private const string Tool = "Antigravity";
    private readonly TimeProvider _timeProvider;

    public AntigravityMonitorProvider()
        : this(TimeProvider.System)
    {
    }

    internal AntigravityMonitorProvider(TimeProvider timeProvider)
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

    public async Task<MonitorInfo> GetMonitorAsync(
        ResolvedDashboardPaths paths,
        TimeSpan busyIdleThreshold,
        CancellationToken cancellationToken)
    {
        var monitors = await GetMonitorsAsync(paths, busyIdleThreshold, cancellationToken).ConfigureAwait(false);
        return monitors[0];
    }

    public Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(ResolvedDashboardPaths paths, CancellationToken cancellationToken)
    {
        return GetMonitorsAsync(
            paths,
            TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes),
            cancellationToken);
    }

    public Task<IReadOnlyList<MonitorInfo>> GetMonitorsAsync(
        ResolvedDashboardPaths paths,
        TimeSpan busyIdleThreshold,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveThreshold = MonitorStateRules.NormalizeThreshold(busyIdleThreshold);
        var now = _timeProvider.GetUtcNow();

        var dbPath = Path.Combine(paths.AntigravityHomePath, "conversation_summaries.db");
        if (!Directory.Exists(paths.AntigravityHomePath))
        {
            IReadOnlyList<MonitorInfo> missing =
            [
                Unavailable(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, "unavailable", "Antigravity home directory not found.", defaultModel: null),
                Unavailable(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, "unavailable", "Antigravity home directory not found.", defaultModel: DefaultOpusModel)
            ];
            return Task.FromResult(missing);
        }

        if (!File.Exists(dbPath))
        {
            IReadOnlyList<MonitorInfo> ready =
            [
                Ready(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, DefaultArgonModel),
                ReserveSeat(Ready(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, DefaultOpusModel))
            ];
            return Task.FromResult(ready);
        }

        try
        {
            var summaryData = LoadConversations(dbPath, paths, now, effectiveThreshold);
            var (argonSelected, opusSelected) = SelectRootHeads(summaryData.MobaDesktopConversations, now);
            var rootIds = BuildRootIdSet(summaryData.ForeignRootIds, summaryData.MobaDesktopConversations);
            var inScopeRootIds = BuildInScopeRootIdSet(summaryData.MobaDesktopConversations, summaryData.HumanMonitorIds, summaryData.ExtraInScopeRoots);

            var subAgentIds = summaryData.ActiveConversationIds
                .Where(id => IsValidConversationIdSegment(id) &&
                             !rootIds.Contains(id) &&
                             !IsExcludedSubAgent(id, summaryData.ParentById, summaryData.KnownConversationIds, summaryData.ForeignRootIds, inScopeRootIds))
                .ToList();
            var (argonSubAgentsByModel, opusSubAgentsByModel, argonSubAgents, opusSubAgents, hasAffirmativeGeminiSubAgent) =
                ClassifyAntigravitySubAgentsWithDetails(
                    paths.AntigravityHomePath,
                    subAgentIds,
                    summaryData.TitleById,
                    summaryData.SubAgentStatusById);

            var activeMobaDesktopCount = summaryData.MobaDesktopConversations.Count(c => IsActiveRootSession(c, now));
            var selectedActiveCount = (argonSelected is not null && IsActiveRootSession(argonSelected, now) ? 1 : 0) +
                                      (opusSelected is not null && IsActiveRootSession(opusSelected, now) ? 1 : 0);
            var extraSessionCount = Math.Max(0, activeMobaDesktopCount - selectedActiveCount);
            var extraNotice = activeMobaDesktopCount > 2
                ? $"{activeMobaDesktopCount} Antigravity sessions found in summaries (target: 2: {ArgonDisplayName} + {OpusDisplayName})."
                : null;

            var candidateIds = BuildCandidateRootIds(
                argonSelected is not null && IsActiveRootSession(argonSelected, now) ? argonSelected.Id : null,
                opusSelected is not null && IsActiveRootSession(opusSelected, now) ? opusSelected.Id : null,
                summaryData.HumanMonitorConversations
                    .Where(h => IsActiveRootSession(h, now))
                    .Select(static h => h.Id));
            var hostState = ResolveHostModelRuntimeState(
                paths.AntigravityHomePath,
                argonSelected,
                summaryData.HumanMonitorConversations,
                now,
                effectiveThreshold);
            var buildContext = new HeadBuildContext(paths.AntigravityHomePath, candidateIds, now, effectiveThreshold, hostState);
            var argonInfo = BuildArgonHeadMonitor(
                buildContext,
                argonSelected,
                extraSessionCount,
                argonSubAgentsByModel,
                argonSubAgents,
                hasAffirmativeGeminiSubAgent,
                extraNotice);
            var opusInfo = BuildOpusHeadMonitor(
                buildContext,
                opusSelected,
                opusSubAgentsByModel,
                opusSubAgents);

            IReadOnlyList<MonitorInfo> result = [argonInfo, opusInfo];
            return Task.FromResult(result);
        }
        catch (SqliteException ex) when (SqliteReadOnlyHelper.IsBusyOrLocked(ex))
        {
            IReadOnlyList<MonitorInfo> locked =
            [
                Unavailable(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, "degraded", "Database temporarily locked — retrying on next poll."),
                Unavailable(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, "degraded", "Database temporarily locked — retrying on next poll.", defaultModel: DefaultOpusModel)
            ];
            return Task.FromResult(locked);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            IReadOnlyList<MonitorInfo> failed =
            [
                Unavailable(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, "unavailable", $"Unable to read Antigravity status: {ex.Message}"),
                Unavailable(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, "unavailable", $"Unable to read Antigravity status: {ex.Message}", defaultModel: DefaultOpusModel)
            ];
            return Task.FromResult(failed);
        }
    }

    private static DateTimeOffset? ParseLastActivityUtc(string? lastModifiedRaw)
    {
        return DateTimeOffset.TryParse(
            lastModifiedRaw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedTime) && parsedTime.Year > 1
            ? parsedTime
            : null;
    }

    private static IReadOnlyList<string> BuildCandidateRootIds(
        string? argonId,
        string? opusId,
        IEnumerable<string> humanMonitorIds)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in new[] { argonId, opusId }.Concat(humanMonitorIds))
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
            {
                list.Add(id);
            }
        }

        return list;
    }

    /// <summary>
    /// Shows the Opus reserve seat as unavailable instead of ready. Seats with observed activity or a quota
    /// pause never come through here, so real evidence always wins over this fixed statement.
    /// </summary>
    private static MonitorInfo ReserveSeat(MonitorInfo ready) =>
        ready with { State = "unavailable", Source = ready.Source with { Notice = OpusNotOfferedNotice } };

    private static MonitorInfo Ready(
        string id,
        string displayName,
        string role,
        string profile,
        DateTimeOffset now,
        string defaultModel,
        int activeSubAgentCount = 0,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null,
        IReadOnlyList<ActiveSubAgentInfo>? activeSubAgents = null,
        bool? isBusy = null,
        int recentSubAgentCount = 0)
    {
        var effectiveBusy = isBusy ?? activeSubAgentCount > 0;
        return new MonitorInfo(
            Id: id,
            DisplayName: displayName,
            Role: role,
            Profile: profile,
            Tool: Tool,
            State: effectiveBusy ? "busy" : "idle",
            Model: defaultModel,
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, effectiveBusy ? null : "Sessionless on-demand ready."),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel,
            ActiveSubAgents: activeSubAgents,
            RecentSubAgentCount: recentSubAgentCount);
    }

    private static MonitorInfo Unavailable(
        string id,
        string displayName,
        string role,
        string profile,
        DateTimeOffset now,
        string sourceStatus,
        string notice,
        int activeSubAgentCount = 0,
        string? defaultModel = null,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null)
    {
        return new MonitorInfo(
            Id: id,
            DisplayName: displayName,
            Role: role,
            Profile: profile,
            Tool: Tool,
            State: "offline",
            Model: defaultModel,
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: null,
            Source: new SourceHealth(sourceStatus, now, notice),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel);
    }
}
