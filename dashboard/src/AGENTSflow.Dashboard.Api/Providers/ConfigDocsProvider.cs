using System.Text;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Strictly allow-listed, read-only provider for AGENTSflow configuration files and MOBAflow instructions.
/// Never accesses files outside predefined Markdown catalogs or files blocked by <see cref="PathWhitelistGuard"/>;
/// every catalog entry and read is confined to the repository root via
/// <see cref="PathWhitelistGuard.IsAllowedContainedFilePath"/> (no symlink/junction segments, bounded size),
/// catalog directories are verified with <see cref="PathWhitelistGuard.IsAllowedContainedDirectoryPath"/> before
/// enumeration, and reads verify the opened handle and enforce a streaming byte cap.
/// </summary>
public sealed class ConfigDocsProvider
{
    private const int MaxContentCharacters = 512 * 1024;
    private static readonly UTF8Encoding Utf8NoBomLenient = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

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

        var raw = ReadBoundedUtf8(match.FullPath, repoRoot, PathWhitelistGuard.DefaultMaxContainedFileBytes);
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
    /// Opens the file, verifies the OPENED handle (canonical final path inside <paramref name="repoRoot"/>, regular
    /// single-link non-reparse file) to close the check-to-open swap window, then reads at most
    /// <paramref name="maxBytes"/> bytes. Returns <see langword="null"/> on any verification failure, I/O error, or
    /// when the file holds more than <paramref name="maxBytes"/> bytes at read time (post-open growth included).
    /// </summary>
    private static string? ReadBoundedUtf8(string fullPath, string repoRoot, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, repoRoot))
            {
                return null;
            }

            return ReadBoundedUtf8(stream, maxBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads from <paramref name="stream"/> in chunks with a hard cap of <paramref name="maxBytes"/> + 1 bytes and
    /// decodes the bounded buffer as UTF-8 (a leading UTF-8 BOM is dropped). Never trusts the stream's reported length,
    /// so a stream that keeps growing is cut off as soon as it exceeds the cap and <see langword="null"/> is returned.
    /// </summary>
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
        if (string.IsNullOrWhiteSpace(root) ||
            !Directory.Exists(root) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(root, root))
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
        // Containment + reparse-free ancestry is verified BEFORE enumeration, so a junctioned catalog directory is
        // never even listed.
        if (!Directory.Exists(dir) || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(dir, repoRoot))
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
        if (!Directory.Exists(skillsDir) || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(skillsDir, repoRoot))
        {
            return;
        }

        foreach (var subDir in Directory
                     .EnumerateDirectories(skillsDir)
                     .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
        {
            var skillName = Path.GetFileName(subDir);
            if (skillName.StartsWith('.') || !PathWhitelistGuard.IsAllowedContainedDirectoryPath(subDir, repoRoot))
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
