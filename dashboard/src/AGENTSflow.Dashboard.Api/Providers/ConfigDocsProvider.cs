using System.Text;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Strictly allow-listed, read-only provider for AGENTSflow configuration files and MOBAflow instructions.
/// Never accesses files outside predefined Markdown catalogs or files blocked by <see cref="PathWhitelistGuard"/>;
/// every catalog entry and read is confined to the repository root via
/// <see cref="PathWhitelistGuard.IsAllowedContainedFilePath"/> (no symlink/junction segments, bounded size).
/// </summary>
public sealed class ConfigDocsProvider
{
    private const int MaxContentCharacters = 512 * 1024;

    public Task<ConfigDocsCatalogResponse> GetCatalogAsync(
        ResolvedDashboardPaths paths,
        string scope,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedScope = NormalizeScope(scope);
        var (repository, repoRoot, entries) = DiscoverAllowListedFiles(paths, normalizedScope);

        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
        {
            return Task.FromResult(new ConfigDocsCatalogResponse(
                GeneratedAtUtc: now,
                Scope: normalizedScope,
                Repository: repository,
                Files: [],
                Source: new SourceHealth("unavailable", now, $"Repository path for '{repository}' not found.")));
        }

        var items = entries.Select(e => e.Item).ToList();
        return Task.FromResult(new ConfigDocsCatalogResponse(
            GeneratedAtUtc: now,
            Scope: normalizedScope,
            Repository: repository,
            Files: items,
            Source: new SourceHealth("ok", now)));
    }

    public Task<ConfigDocContentResponse?> GetDocumentContentAsync(
        ResolvedDashboardPaths paths,
        string scope,
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedScope = NormalizeScope(scope);

        if (string.IsNullOrWhiteSpace(relativePath) ||
            relativePath.Contains("..", StringComparison.Ordinal) ||
            relativePath.Contains('\0'))
        {
            throw new ArgumentException("Invalid relative document path.", nameof(relativePath));
        }

        var normalizedRelative = relativePath.Trim().Replace('\\', '/').TrimStart('/');
        var (_, repoRoot, entries) = DiscoverAllowListedFiles(paths, normalizedScope);

        var match = entries.FirstOrDefault(e =>
            string.Equals(e.Item.RelativePath, normalizedRelative, StringComparison.OrdinalIgnoreCase));

        // Re-verify containment, reparse-freedom and size right before reading (the catalog snapshot may be stale).
        if (match is null || !PathWhitelistGuard.IsAllowedContainedFilePath(match.FullPath, repoRoot))
        {
            return Task.FromResult<ConfigDocContentResponse?>(null);
        }

        var raw = ReadBoundedUtf8(match.FullPath, PathWhitelistGuard.DefaultMaxContainedFileBytes);
        if (raw is null)
        {
            return Task.FromResult<ConfigDocContentResponse?>(null);
        }

        var truncated = raw.Length > MaxContentCharacters;
        var content = truncated ? raw[..MaxContentCharacters] : raw;
        var normalizedLineEndings = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lineCount = string.IsNullOrEmpty(normalizedLineEndings)
            ? 0
            : normalizedLineEndings.Split('\n').Length;

        return Task.FromResult<ConfigDocContentResponse?>(new ConfigDocContentResponse(
            Scope: normalizedScope,
            RelativePath: match.Item.RelativePath,
            FileName: match.Item.FileName,
            Group: match.Item.Group,
            Repository: match.Item.Repository,
            SizeBytes: match.Item.SizeBytes,
            LineCount: lineCount,
            LastModifiedUtc: match.Item.LastModifiedUtc,
            Truncated: truncated,
            Content: normalizedLineEndings));
    }

    /// <summary>
    /// Reads a UTF-8 file but returns <see langword="null"/> when the opened handle exceeds <paramref name="maxBytes"/>,
    /// so a file grown between validation and read is never served unbounded.
    /// </summary>
    private static string? ReadBoundedUtf8(string fullPath, long maxBytes)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > maxBytes)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string NormalizeScope(string scope)
    {
        if (WorkspaceIdAliases.IsAgentsFlow(scope))
        {
            return WorkspaceIdAliases.AgentsFlow;
        }

        throw new ArgumentException("Unsupported config docs scope. Expected 'agentsflow' (or legacy 'aiswarmx' / 'mobadev').", nameof(scope));
    }

    private static (string Repository, string RepoRoot, List<CatalogEntry> Entries) DiscoverAllowListedFiles(
        ResolvedDashboardPaths paths,
        string scope)
    {
        var repo = "ahuelsmann/AGENTSflow";
        var root = paths.AgentsFlowRepoPath;
        var entries = new List<CatalogEntry>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return (repo, root, entries);
        }

        AddSingleIfAllowed(entries, scope, repo, root, "manifest.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "README.md", "Core");
        AddSingleIfAllowed(entries, scope, repo, root, "CHANGELOG.md", "Core");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "claude", "agents"), "Claude Agents");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "antigravity", "agents"), "Antigravity Agents");
        AddDirectoryMarkdown(entries, scope, repo, root, Path.Combine("agents", "antigravity", "rules"), "Antigravity Rules");
        AddSkillsMarkdown(entries, scope, repo, root);
        AddDirectoryMarkdown(entries, scope, repo, root, "docs", "Docs");
        AddSingleIfAllowed(entries, scope, repo, root, "dashboard/DESIGN.md", "Dashboard");

        return (repo, root, entries);
    }

    private static void AddSingleIfAllowed(
        List<CatalogEntry> entries,
        string scope,
        string repo,
        string repoRoot,
        string relativePath,
        string group)
    {
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        TryAddResolvedFile(entries, scope, repo, repoRoot, relativePath, fullPath, group);
    }

    private static void AddDirectoryMarkdown(
        List<CatalogEntry> entries,
        string scope,
        string repo,
        string repoRoot,
        string relativeDir,
        string group)
    {
        var dir = Path.Combine(repoRoot, relativeDir);
        if (!Directory.Exists(dir))
        {
            return;
        }

        var normalizedDir = relativeDir.Replace('\\', '/').TrimEnd('/');
        foreach (var file in Directory
                     .EnumerateFiles(dir, "*.md", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.StartsWith('.'))
            {
                continue;
            }

            TryAddResolvedFile(entries, scope, repo, repoRoot, $"{normalizedDir}/{fileName}", file, group);
        }
    }

    private static void AddSkillsMarkdown(
        List<CatalogEntry> entries,
        string scope,
        string repo,
        string repoRoot)
    {
        var skillsDir = Path.Combine(repoRoot, "skills");
        if (!Directory.Exists(skillsDir))
        {
            return;
        }

        foreach (var subDir in Directory
                     .EnumerateDirectories(skillsDir)
                     .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
        {
            var skillName = Path.GetFileName(subDir);
            if (skillName.StartsWith('.'))
            {
                continue;
            }

            var skillFile = Path.Combine(subDir, "SKILL.md");
            TryAddResolvedFile(entries, scope, repo, repoRoot, $"skills/{skillName}/SKILL.md", skillFile, "Skills");
        }
    }

    private static void TryAddResolvedFile(
        List<CatalogEntry> entries,
        string scope,
        string repo,
        string repoRoot,
        string relativePath,
        string fullPath,
        string group)
    {
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(fullPath, repoRoot))
        {
            return;
        }

        var info = new FileInfo(fullPath);
        entries.Add(new CatalogEntry(
            Item: new ConfigDocItem(
                Scope: scope,
                RelativePath: relativePath.Replace('\\', '/'),
                FileName: info.Name,
                Group: group,
                Repository: repo,
                SizeBytes: info.Length,
                LastModifiedUtc: new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)),
            FullPath: fullPath));
    }

    private sealed record CatalogEntry(ConfigDocItem Item, string FullPath);
}
