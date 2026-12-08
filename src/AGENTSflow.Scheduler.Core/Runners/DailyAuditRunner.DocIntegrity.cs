using System.Globalization;
using System.Text.RegularExpressions;
using AGENTSflow.Scheduler.Core.Contracts;

namespace AGENTSflow.Scheduler.Core.Runners;

public sealed partial class DailyAuditRunner
{
    [GeneratedRegex(@"!?\[[^\]]*\]\((?<target>[^)\r\n]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"`[^`]*`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCodeSpanRegex();

    private sealed record DocIntegrityResult(
        bool ReadmeExists,
        bool DocsDirectoryExists,
        IReadOnlyList<string> BrokenLinks,
        int? CommitsSinceLastDocUpdate,
        bool DocsStale);

    private async Task<DocIntegrityResult> InspectDocumentationIntegrityAsync(
        string workspacePath,
        string workspaceId,
        bool gitAvailable,
        List<AuditFinding> findings,
        List<string> recommendations,
        CancellationToken cancellationToken)
    {
        var readmeExists = _fileSystem.FileExists(Path.Combine(workspacePath, "README.md"));
        if (!readmeExists)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "docs_readme_missing",
                workspaceId,
                $"README.md is missing in '{workspaceId}'."));
            AddUniqueRecommendation(
                recommendations,
                $"Add or restore README.md in '{workspaceId}'.");
        }

        var docsDirExists = _fileSystem.DirectoryExists(Path.Combine(workspacePath, "docs"));
        if (!docsDirExists)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "docs_directory_missing",
                workspaceId,
                $"docs/ directory is missing in '{workspaceId}'."));
            AddUniqueRecommendation(
                recommendations,
                $"Create a docs/ directory with architecture/operational docs in '{workspaceId}'.");
        }

        var brokenLinks = FindBrokenMarkdownLinks(workspacePath);
        if (brokenLinks.Count > 0)
        {
            var preview = string.Join(", ", brokenLinks.Take(3));
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "docs_broken_links",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Found {brokenLinks.Count} broken local Markdown link(s) in '{workspaceId}' ({preview}).")));
            AddUniqueRecommendation(
                recommendations,
                $"Repair broken relative Markdown links in '{workspaceId}' ({preview}).");
        }

        var commitsSinceDocUpdate = gitAvailable
            ? await ReadSrcCommitsSinceLastDocUpdateAsync(workspacePath, cancellationToken).ConfigureAwait(false)
            : null;
        var docsStale = commitsSinceDocUpdate is >= DocStaleSrcCommitThreshold;
        if (docsStale)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "docs_drift_stale",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Documentation may be stale in '{workspaceId}': {commitsSinceDocUpdate} src/ commit(s) landed since the last README.md/CHANGELOG.md/docs/ update.")));
            AddUniqueRecommendation(
                recommendations,
                $"Review README.md, CHANGELOG.md, and docs/ in '{workspaceId}' for documentation drift.");
        }

        return new DocIntegrityResult(
            ReadmeExists: readmeExists,
            DocsDirectoryExists: docsDirExists,
            BrokenLinks: brokenLinks,
            CommitsSinceLastDocUpdate: commitsSinceDocUpdate,
            DocsStale: docsStale);
    }

    private List<string> FindBrokenMarkdownLinks(string workspacePath)
    {
        var broken = new List<string>();
        var mdFiles = _fileSystem.EnumerateMarkdownFiles(workspacePath, MaxMarkdownFilesPerWorkspace);

        foreach (var mdFile in mdFiles)
        {
            var sourceDir = Path.GetDirectoryName(mdFile) ?? workspacePath;
            var sourceRel = FormatRelativePath(workspacePath, mdFile);
            var lines = _fileSystem.ReadLines(mdFile, MaxMarkdownLinesPerFile);
            var inFencedCode = false;

            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.TrimStart();
                if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
                    trimmed.StartsWith("~~~", StringComparison.Ordinal))
                {
                    inFencedCode = !inFencedCode;
                    continue;
                }

                if (inFencedCode)
                {
                    continue;
                }

                var sanitizedLine = InlineCodeSpanRegex().Replace(rawLine, string.Empty);
                foreach (Match match in MarkdownLinkRegex().Matches(sanitizedLine))
                {
                    var rawTarget = match.Groups["target"].Value.Trim();
                    if (!TryExtractLocalLinkPath(rawTarget, out var relativeTarget))
                    {
                        continue;
                    }

                    if (!TryResolveContainedPath(workspacePath, sourceDir, relativeTarget, out var fullTarget) ||
                        !_fileSystem.IsSafeContainedEntry(workspacePath, fullTarget))
                    {
                        broken.Add($"{sourceRel} -> {relativeTarget}");
                    }
                }
            }
        }

        return broken;
    }

    private static bool TryExtractLocalLinkPath(string rawTarget, out string localPath)
    {
        localPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        var candidate = rawTarget;
        if (candidate.StartsWith('<') && candidate.EndsWith('>') && candidate.Length >= 2)
        {
            candidate = candidate[1..^1].Trim();
        }
        else
        {
            var spaceIdx = candidate.IndexOf(' ', StringComparison.Ordinal);
            if (spaceIdx > 0)
            {
                candidate = candidate[..spaceIdx].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate.StartsWith('#') ||
            candidate.Contains("://", StringComparison.Ordinal) ||
            candidate.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("vscode:", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            (candidate.Contains('<', StringComparison.Ordinal) && candidate.Contains('>', StringComparison.Ordinal)))
        {
            return false;
        }

        var fragmentIdx = candidate.IndexOfAny(['#', '?']);
        if (fragmentIdx >= 0)
        {
            candidate = candidate[..fragmentIdx];
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        try
        {
            localPath = Uri.UnescapeDataString(candidate);
        }
        catch (UriFormatException)
        {
            localPath = candidate;
        }

        return !string.IsNullOrWhiteSpace(localPath);
    }

    private static bool TryResolveContainedPath(
        string workspaceRoot,
        string sourceDirectory,
        string relativeTarget,
        out string resolvedPath)
    {
        resolvedPath = string.Empty;
        var cleanRel = relativeTarget.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var normalizedRoot = NormalizeSlashes(workspaceRoot).TrimEnd('/');

        if (cleanRel.StartsWith(Path.DirectorySeparatorChar))
        {
            cleanRel = cleanRel.TrimStart(Path.DirectorySeparatorChar);
            var combinedFromRoot = NormalizePathSegments(Path.Combine(workspaceRoot, cleanRel));
            if (combinedFromRoot is null)
            {
                return false;
            }

            resolvedPath = combinedFromRoot;
            return IsWithinWorkspace(combinedFromRoot, normalizedRoot);
        }

        var combined = NormalizePathSegments(Path.Combine(sourceDirectory, cleanRel));
        if (combined is null)
        {
            return false;
        }

        resolvedPath = combined;
        return IsWithinWorkspace(combined, normalizedRoot);
    }

    private static string? NormalizePathSegments(string path)
    {
        if (Path.IsPathFullyQualified(path))
        {
            return Path.GetFullPath(path);
        }

        var isLeadingSlash = path.StartsWith('/') || path.StartsWith('\\');
        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(segments.Length);

        foreach (var segment in segments)
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count == 0)
                {
                    return null;
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(segment);
        }

        var joined = string.Join('/', stack);
        return isLeadingSlash ? "/" + joined : joined;
    }

    private static bool IsWithinWorkspace(string candidatePath, string normalizedRoot)
    {
        var normalizedCandidate = NormalizeSlashes(candidatePath).TrimEnd('/');
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(normalizedCandidate, normalizedRoot, comparison) ||
               normalizedCandidate.StartsWith(normalizedRoot + "/", comparison);
    }

    private static string FormatRelativePath(string workspaceRoot, string filePath)
    {
        var normRoot = NormalizeSlashes(workspaceRoot).TrimEnd('/') + "/";
        var normFile = NormalizeSlashes(filePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return normFile.StartsWith(normRoot, comparison)
            ? normFile[normRoot.Length..]
            : Path.GetFileName(filePath);
    }

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/');
}
