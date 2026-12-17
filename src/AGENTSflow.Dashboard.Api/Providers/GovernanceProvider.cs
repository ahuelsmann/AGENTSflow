using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Reads capability profiles, roles, risk classes, skills, and local-vs-AGENTSflow drift status
/// strictly from repository and allowed user config Markdown files.
/// </summary>
public sealed partial class GovernanceProvider
{
    public Task<GovernanceResponse> GetGovernanceAsync(ResolvedDashboardPaths paths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;

        var profiles = ParseProfiles(paths.MobaFlowRepoPath);
        var matrixRoles = ParseAgentsFlowRoleMatrix(paths.AgentsFlowRepoPath);
        var (legacyRoles, riskClasses) = ParseMasterCoordination(paths.MobaFlowRepoPath);
        var roles = matrixRoles.Count > 0 ? matrixRoles : legacyRoles;
        var agents = ScanAgentSyncItems(paths);
        var skills = ScanSkills(paths);

        var syncedCount = agents.Count(static a => a.SyncStatus == "synced");
        var driftCount = agents.Count(static a => a.SyncStatus == "drift");
        var missingCount = agents.Count(static a => a.SyncStatus is "missing_local" or "missing_repo");

        string? notice = null;
        var sourceStatus = "ok";
        var hasWorkspaceGovernanceDocs = profiles.Count > 0 || legacyRoles.Count > 0 || riskClasses.Count > 0;
        if (!hasWorkspaceGovernanceDocs)
        {
            sourceStatus = "degraded";
            var workspaceLabel = WorktreeProvider.ResolvePrimaryWorkspaceLabel(paths);
            notice = $"{workspaceLabel} governance documents not found; showing AGENTSflow inventory only.";
        }

        return Task.FromResult(new GovernanceResponse(
            GeneratedAtUtc: now,
            Profiles: profiles,
            Roles: roles,
            RiskClasses: riskClasses,
            Agents: agents,
            Skills: skills,
            SyncedCount: syncedCount,
            DriftCount: driftCount,
            MissingCount: missingCount,
            Source: new SourceHealth(sourceStatus, now, notice)));
    }

    private static List<CapabilityProfileInfo> ParseProfiles(string mobaFlowRepoPath)
    {
        var filePath = ResolveAiDevelopmentDocPath(mobaFlowRepoPath);
        if (filePath is null)
        {
            return [];
        }

        var lines = File.ReadAllLines(filePath);
        var rows = ExtractMarkdownTable(lines, "## Capability profiles and models", "| Profile");
        var result = new List<CapabilityProfileInfo>();

        foreach (var row in rows)
        {
            if (row.Count < 3)
            {
                continue;
            }

            var rawProfile = CleanMarkdown(row[0]);
            var rawProfileCode = rawProfile.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? rawProfile;
            var profileCode = SwarmRoleCatalog.NormalizeRoleOrSelf(rawProfileCode);
            var profileName = rawProfile.Length > rawProfileCode.Length
                ? rawProfile[rawProfileCode.Length..].Trim()
                : profileCode;

            result.Add(new CapabilityProfileInfo(
                Profile: profileCode,
                Name: profileName,
                Models: GovernanceModelSanitizer.SanitizeDeprecatedModels(CleanMarkdown(row[1])),
                Strengths: CleanMarkdown(row[2])));
        }

        return result;
    }

    private static string? ResolveAiDevelopmentDocPath(string mobaFlowRepoPath)
    {
        if (string.IsNullOrWhiteSpace(mobaFlowRepoPath))
        {
            return null;
        }

        var candidates = new[]
        {
            Path.Combine(mobaFlowRepoPath, "docs", "developer", "AI-DEVELOPMENT.md"),
            Path.Combine(mobaFlowRepoPath, "docs", "AI-DEVELOPMENT.md")
        };

        return candidates.FirstOrDefault(static path =>
            File.Exists(path) && PathWhitelistGuard.IsAllowedFilePath(path));
    }

    private static (List<RoleDefinitionInfo> Roles, List<RiskClassInfo> RiskClasses) ParseMasterCoordination(
        string mobaFlowRepoPath)
    {
        var filePath = Path.Combine(mobaFlowRepoPath, ".github", "instructions", "master-coordination.instructions.md");
        if (!File.Exists(filePath) || !PathWhitelistGuard.IsAllowedFilePath(filePath))
        {
            return ([], []);
        }

        var lines = File.ReadAllLines(filePath);
        var roleRows = ExtractMarkdownTable(lines, "## Capability profiles and roles", "| Role");
        var roles = roleRows
            .Where(static r => r.Count >= 3)
            .Select(static r => new RoleDefinitionInfo(
                CleanMarkdown(r[0]),
                CleanMarkdown(r[1]),
                CleanMarkdown(r[2])))
            .ToList();

        var riskRows = ExtractMarkdownTable(lines, "## Risk classes and domain matrix", "| Class");
        var riskClasses = new List<RiskClassInfo>();
        foreach (var row in riskRows)
        {
            if (row.Count < 3)
            {
                continue;
            }

            var rawClass = CleanMarkdown(row[0]);
            var code = rawClass.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? rawClass;
            var name = rawClass.Length > code.Length ? rawClass[code.Length..].Trim() : code;

            riskClasses.Add(new RiskClassInfo(
                Code: code,
                Name: name,
                Areas: CleanMarkdown(row[1]),
                RequiredDiversity: CleanMarkdown(row[2])));
        }

        return (roles, riskClasses);
    }

    private static List<RoleDefinitionInfo> ParseAgentsFlowRoleMatrix(string agentsFlowRepoPath)
    {
        if (string.IsNullOrWhiteSpace(agentsFlowRepoPath))
        {
            return [];
        }

        var filePath = Path.Combine(agentsFlowRepoPath, "agents", "roles", "README.md");
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, agentsFlowRepoPath))
        {
            return [];
        }

        string[] lines;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, agentsFlowRepoPath))
            {
                return [];
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var list = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                list.Add(line);
                if (list.Count >= 500)
                {
                    break;
                }
            }

            lines = [.. list];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var rows = ExtractMarkdownTable(lines, "## Role assignments", "| Role");
        var result = new List<RoleDefinitionInfo>();

        foreach (var row in rows)
        {
            if (row.Count < 5)
            {
                continue;
            }

            var role = CleanMarkdown(row[0]);
            var tier = NormalizeRoleTier(CleanMarkdown(row[1]));
            var eligibleModels = SanitizeEligibleModels(
                CleanMarkdown(row[2]).Split(',', StringSplitOptions.RemoveEmptyEntries));
            var profiles = CleanMarkdown(row[3]);
            var responsibility = CleanMarkdown(row[4]);

            result.Add(new RoleDefinitionInfo(
                Role: role,
                Profiles: profiles,
                Responsibility: responsibility,
                Tier: tier,
                EligibleModels: eligibleModels));
        }

        return result;
    }

    internal static string? NormalizeRoleTier(string? rawTier)
    {
        var trimmed = rawTier?.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if (string.Equals(trimmed, "core", StringComparison.OrdinalIgnoreCase))
        {
            return "core";
        }

        if (string.Equals(trimmed, "on-demand", StringComparison.OrdinalIgnoreCase))
        {
            return "on-demand";
        }

        return "unknown";
    }

    /// <summary>
    /// Sanitizes role matrix eligible model lists: ONLY <c>Claude Fable 5.2</c> is strictly prohibited
    /// and rewritten outside prohibition notices; <c>Gemini 4 Carbon</c> (<c>P3</c>), its permitted
    /// <c>P3</c> Orchestrator alias <c>Gemini 4 Neon</c>, and <c>Gemini 4 Hydrogen</c> (<c>P4</c>) remain intact.
    /// </summary>
    internal static IReadOnlyList<string>? SanitizeEligibleModels(IEnumerable<string> rawModels)
    {
        var list = rawModels
            .Select(static m => m.Trim().Trim('"', '\''))
            .Where(static m => !string.IsNullOrWhiteSpace(m))
            .Select(GovernanceModelSanitizer.SanitizeDeprecatedModels)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return list.Count > 0 ? list : null;
    }

    private static List<List<string>> ExtractMarkdownTable(
        string[] lines,
        string sectionHeading,
        string headerPrefix)
    {
        var inSection = false;
        var inTable = false;
        var rows = new List<List<string>>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (!inSection)
            {
                if (line.Equals(sectionHeading, StringComparison.OrdinalIgnoreCase))
                {
                    inSection = true;
                }

                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                break;
            }

            if (!inTable)
            {
                if (line.StartsWith(headerPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    inTable = true;
                }

                continue;
            }

            if (!line.StartsWith('|'))
            {
                if (rows.Count > 0)
                {
                    break;
                }

                continue;
            }

            if (line.Contains("---", StringComparison.Ordinal))
            {
                continue;
            }

            var cells = line
                .Trim('|')
                .Split('|')
                .Select(static c => c.Trim())
                .ToList();

            rows.Add(cells);
        }

        return rows;
    }

    private static string CleanMarkdown(string value)
    {
        var withoutLinks = MarkdownLinkRegex().Replace(value, "$1");
        return withoutLinks
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Trim();
    }

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLinkRegex();
}
