using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class GovernanceProvider
{
    private static IReadOnlyList<(string Tool, string Kind, string RepoDir, string LocalDir)> GetSyncTargets(
        ResolvedDashboardPaths paths) =>
    [
        (
            "Claude Code",
            "agent",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "claude", "agents"),
            Path.Combine(paths.ClaudeHomePath, "agents")
        ),
        (
            "Antigravity",
            "agent",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "antigravity", "agents"),
            Path.Combine(paths.GeminiConfigPath, "agents")
        ),
        (
            "Antigravity",
            "rule",
            Path.Combine(paths.AgentsFlowRepoPath, "agents", "antigravity", "rules"),
            Path.Combine(paths.GeminiConfigPath, "rules")
        )
    ];

    private static List<AgentSyncItem> ScanAgentSyncItems(ResolvedDashboardPaths paths)
    {
        var targets = GetSyncTargets(paths);
        var items = new List<AgentSyncItem>();

        foreach (var (tool, kind, repoDir, localDir) in targets)
        {
            var repoFiles = ListMarkdownFiles(repoDir);
            var localFiles = ListMarkdownFiles(localDir);

            var allFileNames = repoFiles.Keys
                .Union(localFiles.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var fileName in allFileNames)
            {
                repoFiles.TryGetValue(fileName, out var repoPath);
                localFiles.TryGetValue(fileName, out var localPath);

                var repoContent = repoPath is not null ? File.ReadAllText(repoPath, Encoding.UTF8) : null;
                var localContent = localPath is not null ? File.ReadAllText(localPath, Encoding.UTF8) : null;

                var repoHash = repoContent is not null ? ComputeNormalizedHash(repoContent, paths.MobaFlowRepoPath) : null;
                var localHash = localContent is not null ? ComputeNormalizedHash(localContent, paths.MobaFlowRepoPath) : null;

                var (syncStatus, driftSummary) = (repoHash, localHash) switch
                {
                    (not null, not null) when repoHash == localHash => ("synced", (string?)null),
                    (not null, not null) => ("drift", DescribeDrift(repoContent!, localContent!, paths.MobaFlowRepoPath)),
                    (not null, null) => ("missing_local", "Not installed locally"),
                    (null, not null) => ("missing_repo", "Missing in AGENTSflow backup"),
                    _ => ("missing_local", "Source missing")
                };

                var primaryText = repoContent ?? localContent ?? string.Empty;
                var (frontmatterName, description) = ParseFrontmatter(primaryText);
                var displayName = !string.IsNullOrWhiteSpace(frontmatterName)
                    ? frontmatterName
                    : Path.GetFileNameWithoutExtension(fileName);

                var profileHint = InferProfileHint(fileName, primaryText);

                items.Add(new AgentSyncItem(
                    Tool: tool,
                    Kind: kind,
                    Name: displayName,
                    FileName: fileName,
                    Description: description,
                    ProfileHint: profileHint,
                    SyncStatus: syncStatus,
                    RepoHash: repoHash,
                    LocalHash: localHash,
                    DriftSummary: driftSummary));
            }
        }

        return items;
    }

    private static List<SkillInfo> ScanSkills(string agentsFlowRepoPath)
    {
        var skillsDir = Path.Combine(agentsFlowRepoPath, "skills");
        if (!Directory.Exists(skillsDir))
        {
            return [];
        }

        var skills = new List<SkillInfo>();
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

            skills.Add(new SkillInfo(
                Name: !string.IsNullOrWhiteSpace(name) ? name : dirName,
                Description: description ?? string.Empty,
                SourceRepo: "AGENTSflow",
                RelativePath: $"skills/{dirName}/SKILL.md"));
        }

        return skills;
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

    internal static string ComputeNormalizedHash(string content, string mobaFlowRepoPath)
    {
        var normalized = NormalizeContentForComparison(content, mobaFlowRepoPath);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(bytes)[..12];
    }

    private static string NormalizeContentForComparison(string content, string mobaFlowRepoPath)
    {
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (!string.IsNullOrWhiteSpace(mobaFlowRepoPath))
        {
            var cleanPath = mobaFlowRepoPath.TrimEnd('\\', '/');
            var backslashVariant = cleanPath.Replace('/', '\\');
            var slashVariant = cleanPath.Replace('\\', '/');

            normalized = normalized
                .Replace(backslashVariant, "<repo-root>/MOBAflow", StringComparison.OrdinalIgnoreCase)
                .Replace(slashVariant, "<repo-root>/MOBAflow", StringComparison.OrdinalIgnoreCase);
        }

        return normalized;
    }

    private static string DescribeDrift(string repoContent, string localContent, string mobaFlowRepoPath)
    {
        var repoLines = NormalizeContentForComparison(repoContent, mobaFlowRepoPath).Split('\n');
        var localLines = NormalizeContentForComparison(localContent, mobaFlowRepoPath).Split('\n');

        var repoOnly = repoLines.Except(localLines).Count();
        var localOnly = localLines.Except(repoLines).Count();
        return $"Content differs (+{localOnly}/-{repoOnly} lines)";
    }

    private static (string? Name, string? Description) ParseFrontmatter(string markdown)
    {
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (null, null);
        }

        var endIdx = normalized.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (endIdx < 0)
        {
            return (null, null);
        }

        string? name = null;
        string? description = null;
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
        }

        return (name, description);
    }

    private static string? InferProfileHint(string fileName, string content)
    {
        if (fileName.StartsWith("p1-", StringComparison.OrdinalIgnoreCase)) return "P1";
        if (fileName.StartsWith("p2-", StringComparison.OrdinalIgnoreCase)) return "P2";
        if (fileName.StartsWith("p4-", StringComparison.OrdinalIgnoreCase)) return "P4";
        if (fileName.StartsWith("head-of-", StringComparison.OrdinalIgnoreCase)) return "P3";

        var match = ProfileRegex().Match(content);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"\b(P[1-4])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileRegex();
}
