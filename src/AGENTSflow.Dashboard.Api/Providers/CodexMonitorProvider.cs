using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads standing AGENTSflow ChatGPT Codex (formerly MOBAi ChatGPT Codex / GPT Head / Codex Monitor) metadata read-only from
/// ~/.codex/state_5.sqlite, automation.toml, and session rollout tail telemetry (usage/rate-limit signals only).
/// </summary>
public sealed partial class CodexMonitorProvider
{
    private const int TailReadBytes = 64 * 1024;
    private const string MonitorId = "codex-monitor";
    private const string DisplayName = "GPT-6.2 Sol";
    private const string BrandedAGENTSflowDisplayName = "AGENTSflow ChatGPT Codex";
    private const string LegacyAiSwarmXDisplayName = "AiSwarmX ChatGPT Codex";
    private const string LegacyHeadDisplayName = "GPT Head";
    private const string LegacyMonitorDisplayName = "Codex Monitor";
    private const string AGENTSflowNamespacePrefix = "AGENTSflow ";
    private const string LegacyAiSwarmXNamespacePrefix = "AiSwarmX ";
    private const string MobaNamespacePrefix = "MOBAi ";
    private const string MobaAltPrefix = "MOBA ";
    private const string Role = "Systems · Build-Graph, Specs & Integration";
    private const string Profile = SwarmRoleCatalog.Systems;
    private const string Tool = "ChatGPT Codex";
    private static readonly TimeSpan BusyThreshold = TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes);
    private static readonly TimeSpan SubAgentActiveWindow = TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes);
    private static readonly TimeSpan RolloutLookbackWindow = TimeSpan.FromHours(12);

    public Task<MonitorInfo> GetMonitorAsync(ResolvedDashboardPaths paths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;

        var dbPath = Path.Combine(paths.CodexHomePath, "state_5.sqlite");
        var automationStatus = ReadAutomationStatus(paths.CodexHomePath);

        if (!Directory.Exists(paths.CodexHomePath))
        {
            return Task.FromResult(Unavailable(now, "unavailable", "Codex home directory not found.", automationStatus));
        }

        if (!File.Exists(dbPath))
        {
            return Task.FromResult(Ready(now, automationStatus));
        }

        try
        {
            using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id, name, model, updated_at
                FROM threads
                WHERE archived = 0
                ORDER BY updated_at DESC
                """;

            var mobaThreads = new List<CodexThreadRecord>();
            var standingThreads = new List<CodexThreadRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var name = reader.IsDBNull(1) ? null : reader.GetString(1);
                var model = reader.IsDBNull(2) ? null : reader.GetString(2);
                var updatedAtSeconds = reader.IsDBNull(3) ? 0L : reader.GetInt64(3);

                if (IsForeignProjectNamedThread(name) || HumanMonitorSessions.IsHumanMonitorName(name))
                {
                    continue;
                }

                var record = new CodexThreadRecord(id, name ?? string.Empty, model, updatedAtSeconds);
                mobaThreads.Add(record);
                if (IsMobaStandingThread(name))
                {
                    standingThreads.Add(record);
                }
            }

            var subAgentCutoffSeconds = now.Subtract(SubAgentActiveWindow).ToUnixTimeSeconds();

            if (standingThreads.Count == 0)
            {
                var fallbackThreads = mobaThreads
                    .Where(t => t.UpdatedAtSeconds >= subAgentCutoffSeconds)
                    .ToList();
                var fallbackByModel = CountThreadsByModel(fallbackThreads, "gpt-6.2-sol");
                var fallbackSubAgents = BuildActiveSubAgents(fallbackThreads, "gpt-6.2-sol", now);
                if (fallbackThreads.Count == 0)
                {
                    return Task.FromResult(Ready(now, automationStatus, 0, fallbackByModel));
                }

                var latestFallbackSeconds = fallbackThreads.Max(t => t.UpdatedAtSeconds);
                var latestFallbackUtc = latestFallbackSeconds > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(latestFallbackSeconds)
                    : now;
                var latestFallbackModel = fallbackThreads
                    .OrderByDescending(t => t.UpdatedAtSeconds)
                    .Select(t => t.Model)
                    .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? "gpt-6.2-sol";

                return Task.FromResult(new MonitorInfo(
                    Id: MonitorId,
                    DisplayName: DisplayName,
                    Role: Role,
                    Profile: Profile,
                    Tool: Tool,
                    State: "busy",
                    Model: latestFallbackModel,
                    LastActivityUtc: latestFallbackUtc,
                    RateLimitResetLabel: null,
                    ActiveSessionCount: fallbackThreads.Count,
                    AutomationStatus: automationStatus,
                    Source: new SourceHealth("ok", now, null),
                    ActiveSubAgentCount: fallbackThreads.Count,
                    ActiveSubAgentsByModel: fallbackByModel,
                    ActiveSubAgents: fallbackSubAgents));
            }

            var selected = standingThreads
                .OrderByDescending(t => GetStandingPriorityRank(t.Name))
                .ThenByDescending(t => t.UpdatedAtSeconds)
                .First();

            var lastActivityUtc = selected.UpdatedAtSeconds > 0
                ? DateTimeOffset.FromUnixTimeSeconds(selected.UpdatedAtSeconds)
                : (DateTimeOffset?)null;

            var rateLimitResetLabel = DetectRateLimit(paths.CodexHomePath, selected.Id, lastActivityUtc, now);
            var isBusy = lastActivityUtc.HasValue && (now - lastActivityUtc.Value) <= BusyThreshold;
            var state = !string.IsNullOrEmpty(rateLimitResetLabel)
                ? "rate_limited"
                : isBusy
                    ? "busy"
                    : "standby";

            var activeSubThreads = mobaThreads
                .Where(t =>
                    !string.Equals(t.Id, selected.Id, StringComparison.Ordinal) &&
                    t.UpdatedAtSeconds >= subAgentCutoffSeconds)
                .ToList();
            var activeSubAgentCount = activeSubThreads.Count;
            var activeSubAgentsByModel = CountThreadsByModel(activeSubThreads, selected.Model ?? "gpt-6.2-sol");
            var activeSubAgents = BuildActiveSubAgents(activeSubThreads, selected.Model ?? "gpt-6.2-sol", now);

            var notice = standingThreads.Count > 1
                ? $"{standingThreads.Count} non-archived Codex council threads active (target: 1)."
                : null;
            if (!string.IsNullOrEmpty(rateLimitResetLabel))
            {
                const string quotaNotice = "Quota pause detected from local Codex session telemetry.";
                notice = string.IsNullOrEmpty(notice) ? quotaNotice : $"{notice} {quotaNotice}";
            }

            return Task.FromResult(new MonitorInfo(
                Id: MonitorId,
                DisplayName: DisplayName,
                Role: Role,
                Profile: Profile,
                Tool: Tool,
                State: state,
                Model: selected.Model,
                LastActivityUtc: lastActivityUtc,
                RateLimitResetLabel: rateLimitResetLabel,
                ActiveSessionCount: standingThreads.Count,
                AutomationStatus: automationStatus,
                Source: new SourceHealth("ok", now, notice),
                ActiveSubAgentCount: activeSubAgentCount,
                ActiveSubAgentsByModel: activeSubAgentsByModel,
                ActiveSubAgents: activeSubAgents));
        }
        catch (SqliteException ex) when (SqliteReadOnlyHelper.IsBusyOrLocked(ex))
        {
            return Task.FromResult(Unavailable(
                now,
                "degraded",
                "Database momentarily locked — retrying on next refresh.",
                automationStatus));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Unavailable(
                now,
                "unavailable",
                $"Codex state unreadable: {ex.Message}",
                automationStatus));
        }
    }

    private static bool IsMobaStandingThread(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, "Guardian review", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Issue-scoped threads (e.g. "AGENTSflow #91 Declutter Review") are worker sub-threads,
        // never standing council monitors.
        var (_, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(trimmed, null);
        if (issueNumber is not null)
        {
            return false;
        }

        return string.Equals(trimmed, DisplayName, StringComparison.OrdinalIgnoreCase) ||
               (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
               trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyHeadDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyMonitorDisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsForeignProjectNamedThread(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, "Guardian review", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IsMobaStandingThread(trimmed) && !IsTrackedSwarmWorkerThread(trimmed);
    }

    private static bool IsTrackedSwarmWorkerThread(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        var (workspaceId, _) = AntigravityMonitorProvider.ParseSubagentIssueContext(trimmed, null);
        return workspaceId is not null;
    }

    private static int GetStandingPriorityRank(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return 0;
        }

        if (string.Equals(trimmed, DisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 7;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("GPT", StringComparison.OrdinalIgnoreCase)
                ? 6
                : 5;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("GPT", StringComparison.OrdinalIgnoreCase)
                ? 4
                : 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (string.Equals(trimmed, LegacyHeadDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, LegacyMonitorDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return 0;
    }

    private static IReadOnlyDictionary<string, int> CountThreadsByModel(
        IReadOnlyList<CodexThreadRecord> threads,
        string fallbackModel)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var thread in threads)
        {
            var (canonicalModel, _) = SubAgentModelCatalog.Normalize(thread.Model, fallbackModel);
            counts[canonicalModel] = counts.GetValueOrDefault(canonicalModel) + 1;
        }

        return counts;
    }

    private static IReadOnlyList<ActiveSubAgentInfo> BuildActiveSubAgents(
        IReadOnlyList<CodexThreadRecord> threads,
        string fallbackModel,
        DateTimeOffset now)
    {
        if (threads.Count == 0)
        {
            return [];
        }

        var nowUnix = now.ToUnixTimeSeconds();
        var list = new List<ActiveSubAgentInfo>(threads.Count);
        foreach (var thread in threads)
        {
            var (canonicalModel, profile) = SubAgentModelCatalog.Normalize(thread.Model, fallbackModel);
            var shortId = thread.Id.Length > 8 ? thread.Id[..8] : thread.Id;
            var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(thread.Name, null);
            var role = string.IsNullOrWhiteSpace(thread.Name)
                ? "Codex Subagent"
                : AntigravityMonitorProvider.SanitizeRoleLabel(thread.Name);
            var ageSeconds = Math.Max(0, nowUnix - thread.UpdatedAtSeconds);
            var status = ageSeconds <= 120 ? "Active" : "Recent";

            list.Add(new ActiveSubAgentInfo(
                ConversationId: thread.Id,
                ShortId: shortId,
                Model: canonicalModel,
                Profile: profile,
                Role: role,
                Status: status,
                WorkspaceId: workspaceId,
                IssueNumber: issueNumber,
                EvidenceSource: "Codex"));
        }

        return list;
    }

    private static MonitorInfo Ready(
        DateTimeOffset now,
        string? automationStatus,
        int activeSubAgentCount = 0,
        IReadOnlyDictionary<string, int>? activeSubAgentsByModel = null)
    {
        return new MonitorInfo(
            Id: MonitorId,
            DisplayName: DisplayName,
            Role: Role,
            Profile: Profile,
            Tool: Tool,
            State: "idle",
            Model: "gpt-6.2-sol",
            LastActivityUtc: null,
            RateLimitResetLabel: null,
            ActiveSessionCount: 0,
            AutomationStatus: automationStatus,
            Source: new SourceHealth("ok", now, "Sessionless on-demand ready."),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel);
    }

    private static MonitorInfo Unavailable(
        DateTimeOffset now,
        string sourceStatus,
        string notice,
        string? automationStatus,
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
            AutomationStatus: automationStatus,
            Source: new SourceHealth(sourceStatus, now, notice),
            ActiveSubAgentCount: activeSubAgentCount,
            ActiveSubAgentsByModel: activeSubAgentsByModel);
    }

    private static string? ReadAutomationStatus(string codexHomePath)
    {
        var automationsDir = Path.Combine(codexHomePath, "automations");
        if (!Directory.Exists(automationsDir))
        {
            return null;
        }

        foreach (var tomlPath in Directory.EnumerateFiles(automationsDir, "automation.toml", SearchOption.AllDirectories))
        {
            if (!PathWhitelistGuard.IsAllowedFilePath(tomlPath))
            {
                continue;
            }

            try
            {
                var content = File.ReadAllText(tomlPath);
                var statusMatch = TomlStatusRegex().Match(content);
                if (!statusMatch.Success)
                {
                    continue;
                }

                var status = statusMatch.Groups[1].Value;
                var rruleMatch = TomlRruleRegex().Match(content);
                return rruleMatch.Success
                    ? $"{status} ({rruleMatch.Groups[1].Value})"
                    : status;
            }
            catch
            {
                // Ignore unreadable automation metadata.
            }
        }

        return null;
    }

    [GeneratedRegex("^status\\s*=\\s*\"([^\"]+)\"", RegexOptions.Multiline)]
    private static partial Regex TomlStatusRegex();

    [GeneratedRegex("^rrule\\s*=\\s*\"([^\"]+)\"", RegexOptions.Multiline)]
    private static partial Regex TomlRruleRegex();

    private sealed record CodexThreadRecord(string Id, string Name, string? Model, long UpdatedAtSeconds);
}
