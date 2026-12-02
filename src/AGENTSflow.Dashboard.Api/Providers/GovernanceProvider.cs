using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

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
        var (roles, riskClasses) = ParseMasterCoordination(paths.MobaFlowRepoPath);
        var agents = ScanAgentSyncItems(paths);
        var skills = ScanSkills(paths);

        var syncedCount = agents.Count(static a => a.SyncStatus == "synced");
        var driftCount = agents.Count(static a => a.SyncStatus == "drift");
        var missingCount = agents.Count(static a => a.SyncStatus is "missing_local" or "missing_repo");

        string? notice = null;
        var sourceStatus = "ok";
        if (profiles.Count == 0 && roles.Count == 0)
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
            var profileCode = rawProfile.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? rawProfile;
            var profileName = rawProfile.Length > profileCode.Length
                ? rawProfile[profileCode.Length..].Trim()
                : profileCode;

            result.Add(new CapabilityProfileInfo(
                Profile: profileCode,
                Name: profileName,
                Models: SanitizeDeprecatedModels(CleanMarkdown(row[1])),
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

    private static string SanitizeDeprecatedModels(string models) =>
        models
            .Replace("Claude Fable 5.2 / Sonnet-class", "Claude Sonnet 5.5", StringComparison.OrdinalIgnoreCase)
            .Replace("Claude Fable 5.2", "Claude Sonnet 5.5", StringComparison.OrdinalIgnoreCase);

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
