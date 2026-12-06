using System.Text;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Strictly allow-listed, read-only provider for AGENTSflow and configured workspace Markdown documentation.
/// Every catalog entry and read is confined to the repository root via <see cref="PathWhitelistGuard"/>
/// (no symlink/junction segments, handle-verified open, and bounded streaming size cap).
/// </summary>
public sealed class ConfigDocsProvider
{
    private const int MaxContentCharacters = 512 * 1024;
    private static readonly UTF8Encoding Utf8NoBomLenient = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public Task<ConfigDocsCatalogResponse> GetCatalogAsync(
        ResolvedDashboardPaths paths, string scope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (normalizedScope, repository, repoRoot, availableScopes) = ResolveScope(paths, scope);
        var entries = DiscoverAllowListedFiles(normalizedScope, repository, repoRoot);

        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
        {
            var unavailable = new SourceHealth("unavailable", now, $"Repository path for '{repository}' not found.");
            return Task.FromResult(new ConfigDocsCatalogResponse(now, normalizedScope, repository, [], unavailable, availableScopes));
        }

        var items = entries.Select(static e => e.Item).ToList();
        return Task.FromResult(new ConfigDocsCatalogResponse(
            now, normalizedScope, repository, items, new SourceHealth("ok", now), availableScopes));
    }

    public Task<ConfigDocContentResponse?> GetDocumentContentAsync(
        ResolvedDashboardPaths paths, string scope, string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (normalizedScope, repository, repoRoot, _) = ResolveScope(paths, scope);

        if (string.IsNullOrWhiteSpace(relativePath) ||
            relativePath.Contains("..", StringComparison.Ordinal) ||
            relativePath.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid relative document path.", nameof(relativePath));
        }

        var normalizedRelative = relativePath.Trim().Replace('\\', '/').TrimStart('/');
        var entries = DiscoverAllowListedFiles(normalizedScope, repository, repoRoot);
        var match = entries.FirstOrDefault(e =>
            string.Equals(e.Item.RelativePath, normalizedRelative, StringComparison.OrdinalIgnoreCase));

        if (match is null || !PathWhitelistGuard.IsAllowedContainedFilePath(match.FullPath, repoRoot))
        {
            return Task.FromResult<ConfigDocContentResponse?>(null);
        }

        var raw = ReadBoundedUtf8(match.FullPath, repoRoot, PathWhitelistGuard.DefaultMaxContainedFileBytes);
        if (raw is null)
        {
            return Task.FromResult<ConfigDocContentResponse?>(null);
        }

        var truncated = raw.Length > MaxContentCharacters;
        var content = (truncated ? raw[..MaxContentCharacters] : raw).Replace("\r\n", "\n", StringComparison.Ordinal);
        var lineCount = string.IsNullOrEmpty(content) ? 0 : content.Split('\n').Length;

        return Task.FromResult<ConfigDocContentResponse?>(new ConfigDocContentResponse(
            normalizedScope, match.Item.RelativePath, match.Item.FileName, match.Item.Group,
            match.Item.Repository, match.Item.SizeBytes, lineCount, match.Item.LastModifiedUtc, truncated, content));
    }

    private static string? ReadBoundedUtf8(string fullPath, string repoRoot, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, repoRoot)
                ? ReadBoundedUtf8(stream, maxBytes)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string? ReadBoundedUtf8(Stream stream, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxBytes < 0 || maxBytes >= Array.MaxLength)
        {
            return null;
        }

        var buffer = new byte[(int)Math.Min(81_920, maxBytes + 1)];
        using var bounded = new MemoryStream();
        long total = 0;
        while (true)
        {
            var request = (int)Math.Min(buffer.Length, maxBytes + 1 - total);
            var read = stream.Read(buffer, 0, request);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            bounded.Write(buffer, 0, read);
        }

        var bytes = bounded.GetBuffer().AsSpan(0, (int)bounded.Length);
        ReadOnlySpan<byte> utf8Bom = [0xEF, 0xBB, 0xBF];
        if (bytes.StartsWith(utf8Bom))
        {
            bytes = bytes[utf8Bom.Length..];
        }

        return Utf8NoBomLenient.GetString(bytes);
    }

    private static (string Scope, string Repository, string RepoRoot, IReadOnlyList<string> AvailableScopes) ResolveScope(
        ResolvedDashboardPaths paths,
        string scope)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(scope) ||
            scope.Contains('/', StringComparison.Ordinal) ||
            scope.Contains('\\', StringComparison.Ordinal) ||
            scope.Contains("..", StringComparison.Ordinal) ||
            scope.Contains('\0', StringComparison.Ordinal) ||
            scope.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid config docs scope.", nameof(scope));
        }

        var normalizedScope = WorkspaceIdAliases.Normalize(scope);
        var targets = BuildScopeTargets(paths);
        var availableScopes = targets.Select(static t => t.Scope).ToList();

        var match = targets.FirstOrDefault(t =>
            string.Equals(t.Scope, normalizedScope, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new ArgumentException(
                $"Unsupported config docs scope '{scope}'. Expected one of: {string.Join(", ", availableScopes)}.",
                nameof(scope));
        }

        return (match.Scope, match.Repository, match.RepoRoot, availableScopes);
    }

    private static List<ScopeTarget> BuildScopeTargets(ResolvedDashboardPaths paths)
    {
        var targets = new List<ScopeTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (paths.Workspaces is { Count: > 0 })
        {
            foreach (var ws in paths.Workspaces)
            {
                var wsScope = WorkspaceIdAliases.Normalize(ws.WorkspaceId);
                if (string.IsNullOrEmpty(wsScope) || !seen.Add(wsScope))
                {
                    continue;
                }

                var repoRoot = !string.IsNullOrWhiteSpace(ws.RepoPath)
                    ? ws.RepoPath
                    : GetFallbackRepoRoot(wsScope, paths);
                var repository = ResolveRepositoryLabel(wsScope, ws.GitHubRepository, ws.DisplayName, repoRoot);
                targets.Add(new ScopeTarget(wsScope, repository, repoRoot));
            }
        }

        if (seen.Add(WorkspaceIdAliases.AgentsFlow))
        {
            targets.Add(new ScopeTarget(
                WorkspaceIdAliases.AgentsFlow,
                ResolveRepositoryLabel(WorkspaceIdAliases.AgentsFlow, null, "AGENTSflow", paths.AgentsFlowRepoPath),
                paths.AgentsFlowRepoPath));
        }

        if (CanFallbackToMobaFlowRepoPath(paths))
        {
            var fallbackLeaf = ExtractFolderLeaf(paths.MobaFlowRepoPath);
            var fallbackScope = !string.IsNullOrWhiteSpace(fallbackLeaf)
                ? WorkspaceIdAliases.Normalize(fallbackLeaf)
                : WorkspaceIdAliases.MobaFlow;
            if (!string.IsNullOrEmpty(fallbackScope) && seen.Add(fallbackScope))
            {
                targets.Add(new ScopeTarget(
                    fallbackScope,
                    ResolveRepositoryLabel(fallbackScope, null, fallbackLeaf, paths.MobaFlowRepoPath),
                    paths.MobaFlowRepoPath));
            }
        }

        return targets;
    }

    private static bool CanFallbackToMobaFlowRepoPath(ResolvedDashboardPaths paths)
    {
        if (paths.Workspaces is null or { Count: 0 })
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath))
        {
            return false;
        }

        var trimmedMoba = paths.MobaFlowRepoPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var mobaLeaf = Path.GetFileName(trimmedMoba);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var ws in paths.Workspaces)
        {
            if (!string.IsNullOrWhiteSpace(ws.RepoPath))
            {
                var trimmedWs = ws.RepoPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(trimmedWs, trimmedMoba, pathComparison))
                {
                    return false;
                }
            }

            var repoSlugLeaf = ws.GitHubRepository?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(mobaLeaf) &&
                (string.Equals(mobaLeaf, ws.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(mobaLeaf, repoSlugLeaf, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(WorkspaceIdAliases.Normalize(mobaLeaf), WorkspaceIdAliases.Normalize(ws.WorkspaceId), StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static string ResolveRepositoryLabel(
        string canonicalScope,
        string? gitHubRepository,
        string? displayName,
        string? repoRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(gitHubRepository))
        {
            return WorkspaceIdAliases.MapGitHubRepository(gitHubRepository.Trim());
        }

        if (WorkspaceIdAliases.IsAgentsFlow(canonicalScope))
        {
            return "AGENTSflow";
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            return displayName.Trim();
        }

        var folderLeaf = ExtractFolderLeaf(repoRoot);
        if (!string.IsNullOrWhiteSpace(folderLeaf))
        {
            return folderLeaf;
        }

        return canonicalScope;
    }

    private static string? ExtractFolderLeaf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(leaf) ? null : leaf;
    }

    private static string GetFallbackRepoRoot(string canonicalScope, ResolvedDashboardPaths paths) =>
        WorkspaceIdAliases.IsAgentsFlow(canonicalScope)
            ? paths.AgentsFlowRepoPath
            : string.Equals(canonicalScope, WorkspaceIdAliases.MobaFlow, StringComparison.OrdinalIgnoreCase)
                ? paths.MobaFlowRepoPath
                : string.Empty;

    private static List<CatalogEntry> DiscoverAllowListedFiles(string scope, string repo, string root)
    {
        var entries = new List<CatalogEntry>();
        if (string.IsNullOrWhiteSpace(root) ||
            !Directory.Exists(root) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(root, root))
        {
            return entries;
        }

        AddSingleIfAllowed(entries, scope, repo, root, "AGENTS.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "manifest.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "README.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "CONTRIBUTING.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "CHANGELOG.md", "Core");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine(".github", "instructions"), "Instructions");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "claude", "agents"), "Claude Agents");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "antigravity", "agents"), "Antigravity Agents");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "antigravity", "rules"), "Antigravity Rules");
        AddSkillsMarkdown(entries, scope, repo, root);
        AddDirectoryMarkdown(entries, scope, repo, root, "docs", "Docs");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("docs", "adr"), "ADRs");
        AddSingleIfAllowed(entries, scope, repo, root, "dashboard/DESIGN.md", "Dashboard");

        return entries;
    }

    private static void AddSingleIfAllowed(
        List<CatalogEntry> entries, string scope, string repo, string repoRoot, string relativePath, string group)
    {
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        TryAddResolvedFile(entries, scope, repo, repoRoot, relativePath, fullPath, group);
    }

    private static void AddDirectoryMarkdown(
        List<CatalogEntry> entries, string scope, string repo, string repoRoot, string relativeDir, string group)
    {
        var dir = Path.Combine(repoRoot, relativeDir);
        if (!Directory.Exists(dir) || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(dir, repoRoot))
        {
            return;
        }

        var normalizedDir = relativeDir.Replace('\\', '/').TrimEnd('/');
        foreach (var file in Directory
                     .EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly)
                     .OrderBy(static f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(file);
            if (!fileName.StartsWith('.'))
            {
                TryAddResolvedFile(entries, scope, repo, repoRoot, $"{normalizedDir}/{fileName}", file, group);
            }
        }
    }

    private static void AddSkillsMarkdown(List<CatalogEntry> entries, string scope, string repo, string repoRoot)
    {
        var skillsDir = Path.Combine(repoRoot, "skills");
        if (!Directory.Exists(skillsDir) || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(skillsDir, repoRoot))
        {
            return;
        }

        foreach (var subDir in Directory
                     .EnumerateDirectories(skillsDir)
                     .OrderBy(static d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
        {
            var skillName = Path.GetFileName(subDir);
            if (!skillName.StartsWith('.') && PathWhitelistGuard.IsAllowedContainedDirectoryPath(subDir, repoRoot))
            {
                TryAddResolvedFile(
                    entries,
                    scope,
                    repo,
                    repoRoot,
                    $"skills/{skillName}/SKILL.md",
                    Path.Combine(subDir, "SKILL.md"),
                    "Skills",
                    displayFileName: $"{skillName}/SKILL.md");
            }
        }
    }

    private static void TryAddResolvedFile(
        List<CatalogEntry> entries,
        string scope,
        string repo,
        string repoRoot,
        string relativePath,
        string fullPath,
        string group,
        string? displayFileName = null)
    {
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(fullPath, repoRoot))
        {
            return;
        }

        var info = new FileInfo(fullPath);
        var modifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var item = new ConfigDocItem(
            scope,
            relativePath.Replace('\\', '/'),
            displayFileName ?? info.Name,
            group,
            repo,
            info.Length,
            modifiedUtc);
        entries.Add(new CatalogEntry(item, fullPath));
    }

    private sealed record ScopeTarget(string Scope, string Repository, string RepoRoot);
    private sealed record CatalogEntry(ConfigDocItem Item, string FullPath);
}
