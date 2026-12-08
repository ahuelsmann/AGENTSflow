using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads standing AGENTSflow Antigravity Root Head metadata (AGENTSflow Antigravity Gemini &amp; AGENTSflow Antigravity Opus)
/// read-only from ~/.gemini/antigravity/conversation_summaries.db and transcript tail model tags.
/// </summary>
public sealed partial class AntigravityMonitorProvider
{
    private const int TailReadBytes = 512 * 1024;
    private const string ArgonMonitorId = "antigravity-monitor";
    private const string ArgonDisplayName = "Gemini 4 Carbon";
    private const string BrandedAGENTSflowGeminiDisplayName = "AGENTSflow Antigravity Gemini";
    private const string LegacyAiSwarmXGeminiDisplayName = "AiSwarmX Antigravity Gemini";
    private const string LegacyArgonHeadName = "Argon Head";
    private const string LegacyDisplayName = "Antigravity Monitor";
    private const string AGENTSflowNamespacePrefix = "AGENTSflow ";
    private const string LegacyAiSwarmXNamespacePrefix = "AiSwarmX ";
    private const string MobaNamespacePrefix = "MOBAi ";
    private const string MobaAltPrefix = "MOBA ";
    private const string ArgonRole = "System Context, UI/UX & Orchestration";
    private const string ArgonProfile = "P3";
    private const string DefaultArgonModel = "Gemini 4 Carbon";
    private const string LegacyDesktopModel = "Orchestrator (Neon)";

    private const string OpusMonitorId = "antigravity-opus-head";
    private const string OpusDisplayName = "Claude Opus 5.5 (Fallback)";
    private const string BrandedAGENTSflowOpusDisplayName = "AGENTSflow Antigravity Opus";
    private const string LegacyAiSwarmXOpusDisplayName = "AiSwarmX Antigravity Opus";
    private const string LegacyMobaiOpusDisplayName = "MOBAi Antigravity Opus";
    private const string LegacyOpusHeadName = "Opus Head";
    private const string OpusRole = "Fallback COO · Quota Reserve";
    private const string OpusProfile = "P1";
    private const string DefaultOpusModel = "Claude Opus 5.5";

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
                Ready(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, DefaultOpusModel)
            ];
            return Task.FromResult(ready);
        }

        try
        {
            var summaryData = LoadConversations(dbPath, now);
            if (summaryData.MobaDesktopConversations.Count == 0)
            {
                return Task.FromResult(BuildEmptyMonitorsResponse(paths.AntigravityHomePath, summaryData, now));
            }

            var (argonSelected, opusSelected) = SelectRootHeads(summaryData.MobaDesktopConversations);
            var rootIds = BuildRootIdSet(summaryData.ForeignRootIds, summaryData.MobaDesktopConversations);
            var inScopeRootIds = BuildInScopeRootIdSet(summaryData.MobaDesktopConversations, summaryData.HumanMonitorIds, summaryData.ExtraInScopeRoots);

            var argonSpawnedIds = ExtractSpawnedSubAgentIds(paths.AntigravityHomePath, argonSelected?.Id);
            var opusSpawnedIds = ExtractSpawnedSubAgentIds(paths.AntigravityHomePath, opusSelected?.Id);
            var subAgentIds = summaryData.ActiveConversationIds
                .Where(id => !rootIds.Contains(id) && !IsExcludedSubAgent(id, summaryData.ParentById, summaryData.KnownConversationIds, summaryData.ForeignRootIds, inScopeRootIds))
                .ToList();
            AttributeSubAgentsByLineage(
                subAgentIds,
                summaryData.ParentById,
                summaryData.KnownConversationIds,
                summaryData.MobaDesktopConversations,
                summaryData.HumanMonitorIds,
                summaryData.ExtraInScopeRoots,
                argonSpawnedIds,
                opusSpawnedIds);
            var (argonSubAgentsByModel, opusSubAgentsByModel, argonSubAgents, opusSubAgents) =
                ClassifyAntigravitySubAgentsWithDetails(
                    paths.AntigravityHomePath,
                    subAgentIds,
                    hasOpusHead: opusSelected is not null,
                    argonSpawnedIds,
                    opusSpawnedIds,
                    summaryData.TitleById);

            var extraSessionCount = Math.Max(0, summaryData.MobaDesktopConversations.Count - (argonSelected is not null ? 1 : 0) - (opusSelected is not null ? 1 : 0));
            var extraNotice = summaryData.MobaDesktopConversations.Count > 2
                ? $"{summaryData.MobaDesktopConversations.Count} Antigravity sessions found in summaries (target: 2: {ArgonDisplayName} + {OpusDisplayName})."
                : null;

            var candidateIds = BuildCandidateRootIds(argonSelected?.Id, opusSelected?.Id);
            var buildContext = new HeadBuildContext(paths.AntigravityHomePath, candidateIds, now, effectiveThreshold);
            var argonInfo = BuildArgonHeadMonitor(
                buildContext,
                argonSelected,
                extraSessionCount,
                argonSubAgentsByModel,
                argonSubAgents,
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

    private static IReadOnlyList<MonitorInfo> BuildEmptyMonitorsResponse(
        string antigravityHomePath,
        ConversationSummarySnapshot summaryData,
        DateTimeOffset now)
    {
        var inScopeRootIds = BuildInScopeRootIdSet([], summaryData.HumanMonitorIds, summaryData.ExtraInScopeRoots);
        var scopedActive = summaryData.ActiveConversationIds
            .Where(id => !summaryData.ForeignRootIds.Contains(id) && !IsExcludedSubAgent(id, summaryData.ParentById, summaryData.KnownConversationIds, summaryData.ForeignRootIds, inScopeRootIds))
            .ToList();
        var argonSpawnedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opusSpawnedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AttributeSubAgentsByLineage(scopedActive, summaryData.ParentById, summaryData.KnownConversationIds, [], summaryData.HumanMonitorIds, summaryData.ExtraInScopeRoots, argonSpawnedIds, opusSpawnedIds);
        var (argonByModel, opusByModel, argonSubAgents, opusSubAgents) =
            ClassifyAntigravitySubAgentsWithDetails(
                antigravityHomePath,
                scopedActive,
                hasOpusHead: false,
                argonSpawnedIds,
                opusSpawnedIds,
                summaryData.TitleById);
        return
        [
            Ready(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, DefaultArgonModel, argonByModel.Values.Sum(), argonByModel, argonSubAgents),
            Ready(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, DefaultOpusModel, opusByModel.Values.Sum(), opusByModel, opusSubAgents)
        ];
    }

    private static MonitorInfo BuildArgonHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? argonSelected,
        int extraSessionCount,
        IReadOnlyDictionary<string, int> argonSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> argonSubAgents,
        string? extraNotice)
    {
        if (argonSelected is null)
        {
            return Ready(
                ArgonMonitorId,
                ArgonDisplayName,
                ArgonRole,
                ArgonProfile,
                context.Now,
                DefaultArgonModel,
                argonSubAgentsByModel.Values.Sum(),
                argonSubAgentsByModel,
                argonSubAgents);
        }

        var legacyMatched = string.Equals(argonSelected.Title.Trim(), LegacyDisplayName, StringComparison.OrdinalIgnoreCase);
        var fallbackModel = legacyMatched ? LegacyDesktopModel : DefaultArgonModel;
        var model = InspectConversationModel(context.AntigravityHomePath, argonSelected.Id, fallbackModel);
        var lastActivityUtc = ParseLastActivityUtc(argonSelected.LastModifiedRaw);
        var rateLimitResetLabel = DetectAntigravityRateLimit(
            context.AntigravityHomePath,
            argonSelected.Id,
            model,
            lastActivityUtc,
            context.CandidateIds,
            context.Now);
        return BuildMonitorInfo(
            ArgonMonitorId,
            ArgonDisplayName,
            ArgonRole,
            ArgonProfile,
            argonSelected,
            model,
            lastActivityUtc,
            rateLimitResetLabel,
            activeSessionCount: 1 + extraSessionCount,
            activeSubAgentCount: argonSubAgentsByModel.Values.Sum(),
            activeSubAgentsByModel: argonSubAgentsByModel,
            activeSubAgents: argonSubAgents,
            context.Now,
            context.BusyIdleThreshold,
            extraNotice);
    }

    private static MonitorInfo BuildOpusHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? opusSelected,
        IReadOnlyDictionary<string, int> opusSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> opusSubAgents)
    {
        if (opusSelected is null)
        {
            return Ready(
                OpusMonitorId,
                OpusDisplayName,
                OpusRole,
                OpusProfile,
                context.Now,
                DefaultOpusModel,
                opusSubAgentsByModel.Values.Sum(),
                opusSubAgentsByModel,
                opusSubAgents);
        }

        var model = InspectConversationModel(
            context.AntigravityHomePath,
            opusSelected.Id,
            DefaultOpusModel,
            claudeFamilyOnly: true);
        var lastActivityUtc = ParseLastActivityUtc(opusSelected.LastModifiedRaw);
        var rateLimitResetLabel = DetectAntigravityRateLimit(
            context.AntigravityHomePath,
            opusSelected.Id,
            model,
            lastActivityUtc,
            context.CandidateIds,
            context.Now);
        return BuildMonitorInfo(
            OpusMonitorId,
            OpusDisplayName,
            OpusRole,
            OpusProfile,
            opusSelected,
            model,
            lastActivityUtc,
            rateLimitResetLabel,
            activeSessionCount: 1,
            activeSubAgentCount: opusSubAgentsByModel.Values.Sum(),
            activeSubAgentsByModel: opusSubAgentsByModel,
            activeSubAgents: opusSubAgents,
            context.Now,
            context.BusyIdleThreshold,
            notice: null);
    }

    private sealed record HeadBuildContext(
        string AntigravityHomePath,
        IReadOnlyList<string> CandidateIds,
        DateTimeOffset Now,
        TimeSpan BusyIdleThreshold);

    private static MonitorInfo BuildMonitorInfo(
        string id,
        string displayName,
        string role,
        string profile,
        AntigravityConversationRecord selected,
        string model,
        DateTimeOffset? lastActivityUtc,
        string? rateLimitResetLabel,
        int activeSessionCount,
        int activeSubAgentCount,
        IReadOnlyDictionary<string, int> activeSubAgentsByModel,
        IReadOnlyList<ActiveSubAgentInfo> activeSubAgents,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold,
        string? notice)
    {
        var isRunning = (!selected.Killed &&
                         string.Equals(selected.Status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase))
            || activeSubAgentCount > 0;
        var activityForState = activeSubAgentCount > 0 ? now : lastActivityUtc;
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
            ActiveSubAgents: activeSubAgents);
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

    private static IReadOnlyList<string> BuildCandidateRootIds(params string?[] ids)
    {
        var list = new List<string>(ids.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
            {
                list.Add(id);
            }
        }

        return list;
    }

    private static MonitorInfo Ready(
        string id,
        string displayName,
        string role,
        string profile,
        DateTimeOffset now,
        string defaultModel,
        int activeSubAgentCount = 0,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null,
        IReadOnlyList<ActiveSubAgentInfo>? activeSubAgents = null)
    {
        return new MonitorInfo(
            Id: id,
            DisplayName: displayName,
            Role: role,
            Profile: profile,
            Tool: Tool,
            State: activeSubAgentCount > 0 ? "busy" : "idle",
            Model: defaultModel,
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, activeSubAgentCount > 0 ? null : "Sessionless on-demand ready."),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel,
            ActiveSubAgents: activeSubAgents);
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
