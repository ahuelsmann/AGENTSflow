using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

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
            var summaryData = LoadConversations(dbPath);
            if (summaryData.MobaDesktopConversations.Count == 0)
            {
                return Task.FromResult(BuildEmptyMonitorsResponse(
                    paths.AntigravityHomePath,
                    summaryData.RunningConversationIds,
                    summaryData.ForeignRootIds,
                    now));
            }

            var (argonSelected, opusSelected) = SelectRootHeads(summaryData.MobaDesktopConversations);
            var rootIds = BuildRootIdSet(summaryData.ForeignRootIds, argonSelected?.Id, opusSelected?.Id);

            var argonSpawnedIds = ExtractSpawnedSubAgentIds(paths.AntigravityHomePath, argonSelected?.Id);
            var opusSpawnedIds = ExtractSpawnedSubAgentIds(paths.AntigravityHomePath, opusSelected?.Id);
            var subAgentIds = summaryData.RunningConversationIds.Where(id => !rootIds.Contains(id)).ToList();
            var (argonSubAgentsByModel, opusSubAgentsByModel) = ClassifyAntigravitySubAgents(
                paths.AntigravityHomePath,
                subAgentIds,
                hasArgonHead: argonSelected is not null,
                hasOpusHead: opusSelected is not null,
                argonSpawnedIds,
                opusSpawnedIds);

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
                extraNotice);
            var opusInfo = BuildOpusHeadMonitor(
                buildContext,
                opusSelected,
                opusSubAgentsByModel);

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

    private static ConversationSummarySnapshot LoadConversations(string dbPath)
    {
        using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT conversation_id, title, status, last_modified_time, source
            FROM conversation_summaries
            ORDER BY last_modified_time DESC
            """;

        var runningConversationIds = new List<string>();
        var foreignRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mobaDesktopConversations = new List<AntigravityConversationRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            AddConversationRow(reader, runningConversationIds, foreignRootIds, mobaDesktopConversations);
        }

        return new ConversationSummarySnapshot(runningConversationIds, foreignRootIds, mobaDesktopConversations);
    }

    private static void AddConversationRow(
        SqliteDataReader reader,
        List<string> runningConversationIds,
        HashSet<string> foreignRootIds,
        List<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var id = ReadOptionalString(reader, 0);
        var title = ReadOptionalString(reader, 1);
        var status = ReadOptionalString(reader, 2);
        var lastModifiedRaw = ReadOptionalString(reader, 3);
        var source = ReadOptionalString(reader, 4);

        if (HumanMonitorSessions.IsHumanMonitorName(title))
        {
            return;
        }

        var isCliSource = string.Equals(source, "CORTEX_TRAJECTORY_SOURCE_CLI", StringComparison.OrdinalIgnoreCase);
        if (!isCliSource && !string.IsNullOrWhiteSpace(title) && !IsMobaAntigravityTitle(title))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                foreignRootIds.Add(id);
            }

            return;
        }

        if (string.Equals(status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(id))
        {
            runningConversationIds.Add(id);
        }

        if (!isCliSource && !string.IsNullOrWhiteSpace(title))
        {
            mobaDesktopConversations.Add(new AntigravityConversationRecord(id, title, status, lastModifiedRaw));
        }
    }

    private static string ReadOptionalString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? string.Empty : reader.GetString(ordinal);
    }

    private static IReadOnlyList<MonitorInfo> BuildEmptyMonitorsResponse(
        string antigravityHomePath,
        IReadOnlyList<string> runningConversationIds,
        IReadOnlySet<string> foreignRootIds,
        DateTimeOffset now)
    {
        var scopedRunning = runningConversationIds.Where(id => !foreignRootIds.Contains(id)).ToList();
        var emptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (emptyArgonByModel, _) = ClassifyAntigravitySubAgents(
            antigravityHomePath,
            scopedRunning,
            hasArgonHead: true,
            hasOpusHead: false,
            emptySet,
            emptySet);
        return
        [
            Ready(ArgonMonitorId, ArgonDisplayName, ArgonRole, ArgonProfile, now, DefaultArgonModel, scopedRunning.Count, emptyArgonByModel),
            Ready(OpusMonitorId, OpusDisplayName, OpusRole, OpusProfile, now, DefaultOpusModel)
        ];
    }

    private static (AntigravityConversationRecord? ArgonSelected, AntigravityConversationRecord? OpusSelected) SelectRootHeads(
        IReadOnlyList<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var opusSelected = mobaDesktopConversations
            .Where(c => IsOpusCandidateTitle(c.Title))
            .OrderByDescending(c => GetOpusPriorityRank(c.Title))
            .FirstOrDefault();

        var argonSelected = mobaDesktopConversations
            .Where(c => opusSelected is null || !string.Equals(c.Id, opusSelected.Id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => GetGeminiPriorityRank(c.Title))
            .FirstOrDefault();

        return (argonSelected, opusSelected);
    }

    private static HashSet<string> BuildRootIdSet(
        IEnumerable<string> foreignRootIds,
        string? argonId,
        string? opusId)
    {
        var rootIds = new HashSet<string>(foreignRootIds, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(argonId))
        {
            rootIds.Add(argonId);
        }

        if (!string.IsNullOrWhiteSpace(opusId))
        {
            rootIds.Add(opusId);
        }

        return rootIds;
    }

    private static MonitorInfo BuildArgonHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? argonSelected,
        int extraSessionCount,
        IReadOnlyDictionary<string, int> argonSubAgentsByModel,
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
                DefaultArgonModel);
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
            context.Now,
            context.BusyIdleThreshold,
            extraNotice);
    }

    private static MonitorInfo BuildOpusHeadMonitor(
        HeadBuildContext context,
        AntigravityConversationRecord? opusSelected,
        IReadOnlyDictionary<string, int> opusSubAgentsByModel)
    {
        if (opusSelected is null)
        {
            return Ready(
                OpusMonitorId,
                OpusDisplayName,
                OpusRole,
                OpusProfile,
                context.Now,
                DefaultOpusModel);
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
            context.Now,
            context.BusyIdleThreshold,
            notice: null);
    }

    private sealed record HeadBuildContext(
        string AntigravityHomePath,
        IReadOnlyList<string> CandidateIds,
        DateTimeOffset Now,
        TimeSpan BusyIdleThreshold);

    private sealed record ConversationSummarySnapshot(
        List<string> RunningConversationIds,
        HashSet<string> ForeignRootIds,
        List<AntigravityConversationRecord> MobaDesktopConversations);

    private static (IReadOnlyDictionary<string, int> ArgonByModel, IReadOnlyDictionary<string, int> OpusByModel) ClassifyAntigravitySubAgents(
        string antigravityHomePath,
        IReadOnlyList<string> subAgentIds,
        bool hasArgonHead,
        bool hasOpusHead,
        IReadOnlySet<string> argonSpawnedIds,
        IReadOnlySet<string> opusSpawnedIds)
    {
        var argonCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var opusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var subId in subAgentIds)
        {
            var rawModel = InspectConversationModel(antigravityHomePath, subId, DefaultArgonModel);
            var (canonicalModel, _) = SubAgentModelCatalog.Normalize(rawModel, DefaultArgonModel);

            bool assignToOpus;
            if (opusSpawnedIds.Contains(subId) && !argonSpawnedIds.Contains(subId))
            {
                assignToOpus = true;
            }
            else if (argonSpawnedIds.Contains(subId))
            {
                assignToOpus = false;
            }
            else
            {
                assignToOpus = hasOpusHead && (SubAgentModelCatalog.IsClaudeModel(canonicalModel) || !hasArgonHead);
            }

            var target = assignToOpus ? opusCounts : argonCounts;
            target[canonicalModel] = target.GetValueOrDefault(canonicalModel) + 1;
        }

        return (argonCounts, opusCounts);
    }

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
        DateTimeOffset now,
        TimeSpan busyIdleThreshold,
        string? notice)
    {
        var isRunning = string.Equals(selected.Status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase);
        var (state, effectiveRateLimitResetLabel) = MonitorStateRules.ResolveState(
            isRunning,
            rateLimitResetLabel,
            lastActivityUtc,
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
            ActiveSubAgentsByModel: activeSubAgentsByModel);
    }

    private static DateTimeOffset? ParseLastActivityUtc(string? lastModifiedRaw)
    {
        return DateTimeOffset.TryParse(
            lastModifiedRaw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsedTime)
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

    internal static string? DetectAntigravityRateLimit(
        string antigravityHomePath,
        string conversationId,
        string monitorModel,
        DateTimeOffset? lastActivityUtc,
        IReadOnlyList<string> transcriptCandidateIds,
        DateTimeOffset now)
    {
        var quotaPrefix = GetModelQuotaKeyPrefix(monitorModel);
        var hasPositiveQuotaSnapshot = false;
        DateTimeOffset? positiveSnapshotUtc = null;
        DateTimeOffset? latestExpiredResetUtc = null;

        if (!string.IsNullOrWhiteSpace(quotaPrefix) && transcriptCandidateIds.Count > 0)
        {
            var snapshots = new List<(DateTimeOffset LastWriteUtc, string Text)>();
            foreach (var candidateId in transcriptCandidateIds)
            {
                var (text, lastWriteUtc) = ReadBestTranscriptTailText(antigravityHomePath, candidateId);
                if (!string.IsNullOrEmpty(text))
                {
                    snapshots.Add((lastWriteUtc ?? DateTimeOffset.MinValue, text));
                }
            }

            foreach (var (lastWriteUtc, text) in snapshots.OrderByDescending(s => s.LastWriteUtc))
            {
                Match? lastMatchingEntry = null;
                foreach (Match match in AntigravityQuotaEntryRegex().Matches(text))
                {
                    var entryModel = match.Groups["model"].Value;
                    if (entryModel.StartsWith(quotaPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        lastMatchingEntry = match;
                    }
                }

                if (lastMatchingEntry is null)
                {
                    continue;
                }

                var remainingRaw = lastMatchingEntry.Groups["rem"].Value;
                var resetRaw = lastMatchingEntry.Groups["reset"].Value;
                if (int.TryParse(remainingRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remainingPct) &&
                    remainingPct > 0)
                {
                    hasPositiveQuotaSnapshot = true;
                    positiveSnapshotUtc = lastWriteUtc;
                    break;
                }

                if (remainingPct == 0 &&
                    DateTimeOffset.TryParse(resetRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var resetUtc))
                {
                    if (resetUtc > now)
                    {
                        return FormatAntigravityResetLabel(resetUtc, now);
                    }

                    latestExpiredResetUtc = resetUtc;
                }

                break;
            }
        }

        var positiveBeatsActivity = hasPositiveQuotaSnapshot &&
            (!lastActivityUtc.HasValue || !positiveSnapshotUtc.HasValue || lastActivityUtc.Value <= positiveSnapshotUtc.Value);
        if (positiveBeatsActivity)
        {
            return null;
        }

        if (latestExpiredResetUtc.HasValue &&
            (!lastActivityUtc.HasValue || lastActivityUtc.Value <= latestExpiredResetUtc.Value))
        {
            return null;
        }

        if (lastActivityUtc.HasValue && (now - lastActivityUtc.Value) > TimeSpan.FromDays(7))
        {
            return null;
        }

        return InspectConversationDbRateLimit(antigravityHomePath, conversationId);
    }

    private static string? InspectConversationDbRateLimit(string antigravityHomePath, string conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        var convDbPath = Path.Combine(antigravityHomePath, "conversations", $"{conversationId}.db");
        if (!File.Exists(convDbPath) || !PathWhitelistGuard.IsAllowedFilePath(convDbPath))
        {
            return null;
        }

        try
        {
            using var connection = SqliteReadOnlyHelper.OpenReadOnly(convDbPath);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT step_type, step_payload FROM steps WHERE step_type IN (15, 17) ORDER BY idx DESC LIMIT 1";
            using var reader = command.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0))
            {
                return null;
            }

            var stepType = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (stepType != 17 || reader.IsDBNull(1))
            {
                return null;
            }

            var payloadText = reader.GetValue(1) switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => string.Empty
            };

            if (payloadText.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
                payloadText.Contains("INSUFFICIENT_G1_CREDITS_BALANCE", StringComparison.OrdinalIgnoreCase) ||
                payloadText.Contains("credits balance is too low", StringComparison.OrdinalIgnoreCase))
            {
                return "Quota exhausted (HTTP 429)";
            }

            return null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string FormatAntigravityResetLabel(DateTimeOffset resetUtc, DateTimeOffset nowUtc)
    {
        var resetLocal = resetUtc.ToLocalTime();
        var nowLocal = nowUtc.ToLocalTime();
        return resetLocal.Date == nowLocal.Date
            ? $"{resetLocal.ToString("HH:mm", CultureInfo.InvariantCulture)} · quota exhausted"
            : $"{resetLocal.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture)} · quota exhausted";
    }

    private static string? GetModelQuotaKeyPrefix(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        if (model.Contains("Opus", StringComparison.OrdinalIgnoreCase))
        {
            return "claude-opus-5-5";
        }

        if (model.Contains("Sonnet", StringComparison.OrdinalIgnoreCase))
        {
            return "claude-sonnet-5-5";
        }

        if (model.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("120B", StringComparison.OrdinalIgnoreCase))
        {
            return "gpt-oss-120b";
        }

        if (model.Contains("Carbon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-carbon";
        }

        if (model.Contains("Argon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-argon";
        }

        if (model.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-hydrogen";
        }

        if (model.Contains("Neon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-neon";
        }

        return null;
    }

    private static HashSet<string> ExtractSpawnedSubAgentIds(string antigravityHomePath, string? rootConversationId)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tail = ReadTranscriptTailText(antigravityHomePath, rootConversationId);
        if (string.IsNullOrEmpty(tail))
        {
            return ids;
        }

        foreach (Match match in SpawnedConversationIdRegex().Matches(tail))
        {
            var id = match.Groups["id"].Value;
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    internal static string InspectConversationModel(
        string antigravityHomePath,
        string conversationId,
        string fallbackModel,
        bool claudeFamilyOnly = false)
    {
        var tail = ReadTranscriptTailText(antigravityHomePath, conversationId);
        if (string.IsNullOrEmpty(tail))
        {
            return fallbackModel;
        }

        string? primaryModel = null;
        string? lastAnyModel = null;
        foreach (Match match in ModelFieldRegex().Matches(tail))
        {
            var candidate = match.Groups["m"].Value;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (claudeFamilyOnly &&
                !candidate.Contains("opus", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Contains("sonnet", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Contains("claude", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            lastAnyModel = candidate;
            // Prefer the primary Head model over inner Gemini Hydrogen execution helper turns.
            if (!candidate.Contains("hydrogen", StringComparison.OrdinalIgnoreCase))
            {
                primaryModel = candidate;
            }
        }

        var selectedModel = primaryModel ?? lastAnyModel;
        return string.IsNullOrWhiteSpace(selectedModel)
            ? fallbackModel
            : FormatAntigravityModel(selectedModel, fallbackModel);
    }

    private static string? ReadTranscriptTailText(string antigravityHomePath, string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        var transcriptPath = Path.Combine(
            antigravityHomePath,
            "brain",
            conversationId,
            ".system_generated",
            "logs",
            "transcript.jsonl");

        return ReadFileTailText(transcriptPath);
    }

    private static (string? Text, DateTimeOffset? LastWriteUtc) ReadBestTranscriptTailText(
        string antigravityHomePath,
        string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return (null, null);
        }

        var logsDir = Path.Combine(antigravityHomePath, "brain", conversationId, ".system_generated", "logs");
        var fullPath = Path.Combine(logsDir, "transcript_full.jsonl");
        var compactPath = Path.Combine(logsDir, "transcript.jsonl");

        var chosenPath = File.Exists(fullPath) && PathWhitelistGuard.IsAllowedFilePath(fullPath)
            ? fullPath
            : File.Exists(compactPath) && PathWhitelistGuard.IsAllowedFilePath(compactPath)
                ? compactPath
                : null;

        if (chosenPath is null)
        {
            return (null, null);
        }

        DateTimeOffset? lastWriteUtc = null;
        try
        {
            lastWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(chosenPath), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Continue with null timestamp if file metadata is transiently inaccessible.
        }

        return (ReadFileTailText(chosenPath), lastWriteUtc);
    }

    private static string? ReadFileTailText(string filePath)
    {
        if (!File.Exists(filePath) || !PathWhitelistGuard.IsAllowedFilePath(filePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var offset = Math.Max(0, length - TailReadBytes);
            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[(int)(length - offset)];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string FormatAntigravityModel(string rawModel, string fallbackModel)
    {
        var normalized = rawModel.Trim().ToLowerInvariant();
        if (normalized.Contains("gpt-oss", StringComparison.Ordinal) ||
            normalized.Contains("120b", StringComparison.Ordinal))
        {
            return "GPT-OSS 120B";
        }

        if (normalized.Contains("opus", StringComparison.Ordinal))
        {
            return "Claude Opus 5.5";
        }

        if (normalized.Contains("sonnet", StringComparison.Ordinal))
        {
            return "Claude Sonnet 5.5";
        }

        if (normalized.Contains("carbon", StringComparison.Ordinal))
        {
            return "Gemini 4 Carbon";
        }

        if (normalized.Contains("argon", StringComparison.Ordinal))
        {
            return "Gemini 4 Argon";
        }

        if (normalized.Contains("hydrogen", StringComparison.Ordinal))
        {
            return "Gemini 4 Hydrogen";
        }

        if (normalized.Contains("neon", StringComparison.Ordinal))
        {
            return "Gemini 4 Neon";
        }

        return string.IsNullOrWhiteSpace(rawModel) ? fallbackModel : rawModel;
    }

    private static bool IsMobaAntigravityTitle(string? title)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return string.Equals(trimmed, ArgonDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
               (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
               trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyArgonHeadName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOpusCandidateTitle(string title)
    {
        var trimmed = title.Trim();
        return string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase) ||
               (((trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
                 trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
                 trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase)) &&
                trimmed.Contains("Opus", StringComparison.OrdinalIgnoreCase));
    }

    private static int GetOpusPriorityRank(string title)
    {
        var trimmed = title.Trim();
        if (string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowOpusDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXOpusDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 6;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 5;
        }

        if (string.Equals(trimmed, LegacyMobaiOpusDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static int GetGeminiPriorityRank(string title)
    {
        var trimmed = title.Trim();
        if (string.Equals(trimmed, ArgonDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowGeminiDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXGeminiDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 7;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Neon", StringComparison.OrdinalIgnoreCase)
                ? 6
                : 5;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Neon", StringComparison.OrdinalIgnoreCase)
                ? 4
                : 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return string.Equals(trimmed, LegacyArgonHeadName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyDisplayName, StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
    }

    private static MonitorInfo Ready(
        string id,
        string displayName,
        string role,
        string profile,
        DateTimeOffset now,
        string defaultModel,
        int activeSubAgentCount = 0,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null)
    {
        return new MonitorInfo(
            Id: id,
            DisplayName: displayName,
            Role: role,
            Profile: profile,
            Tool: Tool,
            State: "idle",
            Model: defaultModel,
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: null,
            Source: new SourceHealth("ok", now, "Sessionless on-demand ready."),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel);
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

    [GeneratedRegex("\"model\"\\s*:\\s*\"(?<m>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ModelFieldRegex();

    [GeneratedRegex(@"\\?""conversationId\\?""\s*:\s*\\?""(?<id>[A-Za-z0-9\-_]+)\\?""", RegexOptions.CultureInvariant)]
    private static partial Regex SpawnedConversationIdRegex();

    [GeneratedRegex(@"(?:\\)*""(?<model>[a-z0-9.\-]+)(?:\\)*""\s*:\s*\{\s*(?:\\)*""quota_remaining(?:\\)*""\s*:\s*(?:\\)*""(?<rem>\d+)%(?:\\)*""\s*,\s*(?:\\)*""quota_resets(?:\\)*""\s*:\s*(?:\\)*""(?<reset>[^""\\]+)(?:\\)*""\s*\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AntigravityQuotaEntryRegex();

    private sealed record AntigravityConversationRecord(
        string Id,
        string Title,
        string Status,
        string LastModifiedRaw);
}
