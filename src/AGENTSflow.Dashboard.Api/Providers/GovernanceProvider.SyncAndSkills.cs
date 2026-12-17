using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class GovernanceProvider
{
    private const string GenericNetworkRuleFileName = "agentsflow-agent-network.md";
    private const string MobaFlowOverlayNetworkRuleFileName = "mobaflow-agent-network.md";

    private sealed record SyncTarget(
        string Tool,
        string Kind,
        string BaseRepoDir,
        string OverlayRepoDir,
        string LocalDir);

    private static IReadOnlyList<SyncTarget> GetSyncTargets(ResolvedDashboardPaths paths) =>
    [
        new SyncTarget(
            "Claude Code",
            "agent",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "claude", "agents"),
            Path.Combine(paths.AgentsFlowRepoPath, "examples", "mobaflow", "agents", "claude", "agents"),
            Path.Combine(paths.ClaudeHomePath, "agents")),
        new SyncTarget(
            "Antigravity",
            "agent",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "antigravity", "agents"),
            Path.Combine(paths.AgentsFlowRepoPath, "examples", "mobaflow", "agents", "antigravity", "agents"),
            Path.Combine(paths.GeminiConfigPath, "agents")),
        new SyncTarget(
            "Antigravity",
            "rule",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "antigravity", "rules"),
            Path.Combine(paths.AgentsFlowRepoPath, "examples", "mobaflow", "agents", "antigravity", "rules"),
            Path.Combine(paths.GeminiConfigPath, "rules"))
    ];

    internal static bool IsMobaFlowOverlayActive(ResolvedDashboardPaths paths)
    {
        if (string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath))
        {
            return false;
        }

        var overlayRoot = Path.Combine(paths.AgentsFlowRepoPath, "examples", "mobaflow");
        if (!Directory.Exists(overlayRoot))
        {
            return false;
        }

        if (paths.Workspaces?.Any(static w =>
                string.Equals(
                    WorkspaceIdAliases.Normalize(w.WorkspaceId),
                    WorkspaceIdAliases.MobaFlow,
                    StringComparison.OrdinalIgnoreCase)) == true)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath))
        {
            var leaf = Path.GetFileName(paths.MobaFlowRepoPath.Trim().TrimEnd('\\', '/'));
            if (string.Equals(leaf, "MOBAflow", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, string> ResolveTargetRepoFiles(
        SyncTarget target,
        bool overlayActive,
        IReadOnlyDictionary<string, string> localFiles)
    {
        var repoFiles = ListMarkdownFiles(target.BaseRepoDir);
        if (!overlayActive)
        {
            return repoFiles;
        }

        var overlayFiles = ListMarkdownFiles(target.OverlayRepoDir);
        foreach (var (fileName, overlayPath) in overlayFiles)
        {
            repoFiles[fileName] = overlayPath;
        }

        // When mobaflow-agent-network.md is synced via examples/mobaflow while generic agentsflow-agent-network.md
        // is not installed locally, suppress the generic template rule so live MOBAflow machines stay at 0 drift.
        if (string.Equals(target.Kind, "rule", StringComparison.OrdinalIgnoreCase) &&
            overlayFiles.ContainsKey(MobaFlowOverlayNetworkRuleFileName) &&
            !localFiles.ContainsKey(GenericNetworkRuleFileName))
        {
            repoFiles.Remove(GenericNetworkRuleFileName);
        }

        return repoFiles;
    }

    private static List<AgentSyncItem> ScanAgentSyncItems(ResolvedDashboardPaths paths)
    {
        var targets = GetSyncTargets(paths);
        var overlayActive = IsMobaFlowOverlayActive(paths);
        var repoPathsForNormalization = BuildNormalizationRepoPaths(paths);
        var items = new List<AgentSyncItem>();

        foreach (var target in targets)
        {
            var localFiles = ListMarkdownFiles(target.LocalDir);
            var repoFiles = ResolveTargetRepoFiles(target, overlayActive, localFiles);

            var allFileNames = repoFiles.Keys
                .Union(localFiles.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var fileName in allFileNames)
            {
                repoFiles.TryGetValue(fileName, out var repoPath);
                localFiles.TryGetValue(fileName, out var localPath);

                var repoContent = repoPath is not null ? File.ReadAllText(repoPath, Encoding.UTF8) : null;
                var localContent = localPath is not null ? File.ReadAllText(localPath, Encoding.UTF8) : null;

                var repoHash = repoContent is not null ? ComputeNormalizedHash(repoContent, repoPathsForNormalization) : null;
                var localHash = localContent is not null ? ComputeNormalizedHash(localContent, repoPathsForNormalization) : null;

                var (syncStatus, driftSummary) = (repoHash, localHash) switch
                {
                    (not null, not null) when repoHash == localHash => ("synced", (string?)null),
                    (not null, not null) => ("drift", DescribeDrift(repoContent!, localContent!, repoPathsForNormalization)),
                    (not null, null) => ("missing_local", "Not installed locally"),
                    (null, not null) => ("missing_repo", "Missing in AGENTSflow backup"),
                    _ => ("missing_local", "Source missing")
                };

                var primaryText = repoContent ?? localContent ?? string.Empty;
                var metadata = ParseAgentMetadata(primaryText);
                var displayName = !string.IsNullOrWhiteSpace(metadata.Name)
                    ? metadata.Name
                    : Path.GetFileNameWithoutExtension(fileName);

                var profileHint = InferProfileHint(fileName, primaryText);

                items.Add(new AgentSyncItem(
                    Tool: target.Tool,
                    Kind: target.Kind,
                    Name: displayName,
                    FileName: fileName,
                    Description: metadata.Description,
                    ProfileHint: profileHint,
                    SyncStatus: syncStatus,
                    RepoHash: repoHash,
                    LocalHash: localHash,
                    DriftSummary: driftSummary,
                    Tier: metadata.Tier,
                    EligibleModels: metadata.EligibleModels));
            }
        }

        return items;
    }

    private static List<SkillInfo> ScanSkills(ResolvedDashboardPaths paths)
    {
        var skills = new List<SkillInfo>();
        if (string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath))
        {
            return skills;
        }

        AppendSkillsFromDirectory(
            skills,
            Path.Combine(paths.AgentsFlowRepoPath, "skills"),
            sourceRepo: "AGENTSflow",
            relativePrefix: "skills");

        if (IsMobaFlowOverlayActive(paths))
        {
            AppendSkillsFromDirectory(
                skills,
                Path.Combine(paths.AgentsFlowRepoPath, "examples", "mobaflow", "skills"),
                sourceRepo: "AGENTSflow (examples/mobaflow)",
                relativePrefix: "examples/mobaflow/skills");
        }

        return skills;
    }

    private static void AppendSkillsFromDirectory(
        List<SkillInfo> target,
        string skillsDir,
        string sourceRepo,
        string relativePrefix)
    {
        if (!Directory.Exists(skillsDir))
        {
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(skillsDir).OrderBy(static d => d, StringComparer.OrdinalIgnoreCase))
        {
            var skillFile = Path.Combine(dir, "SKILL.md");
            if (!File.Exists(skillFile) || !PathWhitelistGuard.IsAllowedFilePath(skillFile))
            {
                continue;
            }

            var content = File.ReadAllText(skillFile, Encoding.UTF8);
            var (name, description) = ParseFrontmatter(content);
            var dirName = Path.GetFileName(dir);

            target.Add(new SkillInfo(
                Name: !string.IsNullOrWhiteSpace(name) ? name : dirName,
                Description: description ?? string.Empty,
                SourceRepo: sourceRepo,
                RelativePath: $"{relativePrefix}/{dirName}/SKILL.md"));
        }
    }

    private static Dictionary<string, string> ListMarkdownFiles(string directory)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory))
        {
            return map;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(file);
            if (!fileName.StartsWith('.') && PathWhitelistGuard.IsAllowedFilePath(file))
            {
                map[fileName] = file;
            }
        }

        return map;
    }

    internal static IReadOnlyList<string> BuildNormalizationRepoPaths(ResolvedDashboardPaths paths)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath))
        {
            candidates.Add(paths.MobaFlowRepoPath);
        }

        if (paths.Workspaces is { Count: > 0 })
        {
            foreach (var ws in paths.Workspaces)
            {
                if (!string.IsNullOrWhiteSpace(ws.RepoPath))
                {
                    candidates.Add(ws.RepoPath);
                }
            }
        }

        return candidates
            .Select(static p => p.Trim().TrimEnd('\\', '/'))
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(static p => p.Length)
            .ToList();
    }

    internal static string ComputeNormalizedHash(string content, string mobaFlowRepoPath) =>
        ComputeNormalizedHash(
            content,
            string.IsNullOrWhiteSpace(mobaFlowRepoPath) ? [] : [mobaFlowRepoPath.Trim().TrimEnd('\\', '/')]);

    internal static string ComputeNormalizedHash(string content, IReadOnlyList<string> workspaceRepoPaths)
    {
        var normalized = NormalizeContentForComparison(content, workspaceRepoPaths);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(bytes)[..12];
    }

    private static string NormalizeContentForComparison(string content, IReadOnlyList<string> workspaceRepoPaths)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("(../../../../../manifest.md)", "(../../../manifest.md)", StringComparison.Ordinal)
            .Replace("(../../../../../agents/roles/README.md", "(../../roles/README.md", StringComparison.Ordinal)
            .Trim();
        foreach (var repoPath in workspaceRepoPaths)
        {
            if (string.IsNullOrWhiteSpace(repoPath))
            {
                continue;
            }

            var cleanPath = repoPath.Trim().TrimEnd('\\', '/');
            var folderLeaf = Path.GetFileName(cleanPath);
            if (string.IsNullOrWhiteSpace(folderLeaf))
            {
                continue;
            }

            var backslashVariant = cleanPath.Replace('/', '\\');
            var slashVariant = cleanPath.Replace('\\', '/');
            var replacement = $"<repo-root>/{folderLeaf}";

            normalized = normalized
                .Replace(backslashVariant, replacement, StringComparison.OrdinalIgnoreCase)
                .Replace(slashVariant, replacement, StringComparison.OrdinalIgnoreCase);
        }

        return normalized;
    }

    private static string DescribeDrift(string repoContent, string localContent, IReadOnlyList<string> workspaceRepoPaths)
    {
        var repoLines = NormalizeContentForComparison(repoContent, workspaceRepoPaths).Split('\n');
        var localLines = NormalizeContentForComparison(localContent, workspaceRepoPaths).Split('\n');

        var repoOnly = repoLines.Except(localLines).Count();
        var localOnly = localLines.Except(repoLines).Count();
        return $"Content differs (+{localOnly}/-{repoOnly} lines)";
    }

    private sealed record AgentFrontmatterMetadata(
        string? Name,
        string? Description,
        string? Tier,
        IReadOnlyList<string>? EligibleModels);

    private static (string? Name, string? Description) ParseFrontmatter(string markdown)
    {
        var metadata = ParseAgentMetadata(markdown);
        return (metadata.Name, metadata.Description);
    }

    private static AgentFrontmatterMetadata ParseAgentMetadata(string markdown)
    {
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return new AgentFrontmatterMetadata(null, null, null, null);
        }

        var endIdx = normalized.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (endIdx < 0)
        {
            return new AgentFrontmatterMetadata(null, null, null, null);
        }

        string? name = null;
        string? description = null;
        string? tier = null;
        IReadOnlyList<string>? eligibleModels = null;
        foreach (var line in normalized[4..endIdx].Split('\n'))
        {
            if (line.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                name = line[5..].Trim().Trim('"', '\'');
            }
            else if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
            {
                description = line[12..].Trim().Trim('"', '\'');
            }
            else if (line.StartsWith("tier:", StringComparison.OrdinalIgnoreCase))
            {
                tier = NormalizeRoleTier(line[5..]);
            }
            else if (line.StartsWith("eligibleModels:", StringComparison.OrdinalIgnoreCase))
            {
                var rawList = line[15..].Trim().Trim('[', ']');
                eligibleModels = SanitizeEligibleModels(
                    rawList.Split(',', StringSplitOptions.RemoveEmptyEntries));
            }
        }

        return new AgentFrontmatterMetadata(name, description, tier, eligibleModels);
    }

    private static string? InferProfileHint(string fileName, string content)
    {
        if (fileName.StartsWith("p1-", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Architect;
        if (fileName.StartsWith("p2-", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Systems;
        if (fileName.StartsWith("p4-", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Builder;
        if (fileName.StartsWith("head-of-", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Creative;

        var match = ProfileRegex().Match(content);
        if (match.Success)
        {
            return SwarmRoleCatalog.NormalizeRoleOrSelf(match.Groups[1].Value);
        }

        if (fileName.Contains("slice-builder", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Builder;
        if (fileName.Contains("orchestrator", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("system-auditor", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Creative;
        if (fileName.Contains("security-auditor", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Systems;
        if (fileName.Contains("cross-family-reviewer", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("legal-and-licensing", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("technical-writer", StringComparison.OrdinalIgnoreCase)) return SwarmRoleCatalog.Architect;

        return null;
    }

    [GeneratedRegex(@"\b(Architect|Systems|Creative|Builder|P[1-4])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileRegex();
}
