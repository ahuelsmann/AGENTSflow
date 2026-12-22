using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private static (Dictionary<string, string> FirstUrls, List<string> OrderedRemotes, Dictionary<string, List<string>> FetchSpecs)
        ParseRemoteConfigSections(string configContent)
    {
        var firstUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        var orderedRemotes = new List<string>();
        var fetchSpecs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? currentRemote = null;

        foreach (var rawLine in configContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            if (line[0] == '[')
            {
                var sectionMatch = RemoteSectionHeaderRegex().Match(line);
                currentRemote = sectionMatch.Success && IsSafeRemoteName(sectionMatch.Groups["name"].Value)
                    ? sectionMatch.Groups["name"].Value
                    : null;
                continue;
            }

            if (currentRemote is null)
            {
                continue;
            }

            var eqIdx = line.IndexOf('=', StringComparison.Ordinal);
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = line[..eqIdx].Trim();
            var val = StripInlineConfigComment(line[(eqIdx + 1)..]).Trim().Trim('"');
            if (string.Equals(key, "url", StringComparison.OrdinalIgnoreCase))
            {
                if (firstUrls.TryAdd(currentRemote, val))
                {
                    orderedRemotes.Add(currentRemote);
                }
            }
            else if (string.Equals(key, "fetch", StringComparison.OrdinalIgnoreCase))
            {
                if (!fetchSpecs.TryGetValue(currentRemote, out var list))
                {
                    list = [];
                    fetchSpecs[currentRemote] = list;
                }

                list.Add(val);
            }
        }

        return (firstUrls, orderedRemotes, fetchSpecs);
    }

    private static string StripInlineConfigComment(string value)
    {
        var inQuotes = false;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '"' && (i == 0 || value[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && ch is '#' or ';')
            {
                return value[..i];
            }
        }

        return value;
    }

    private static bool TryResolveDirectRefOidFromHandles(
        string commonGitDir,
        string fullRefName,
        out bool verificationOk,
        out string? oid,
        out DateTimeOffset refLastWriteUtc,
        out bool isFromPackedRefs)
    {
        verificationOk = false;
        oid = null;
        refLastWriteUtc = DateTimeOffset.MinValue;
        isFromPackedRefs = false;

        var segments = fullRefName.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        try
        {
            var currentDir = commonGitDir;
            var sawLooseCaseVariant = false;
            for (var i = 0; i < segments.Length; i++)
            {
                if (!Path.Exists(currentDir))
                {
                    break;
                }

                if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(currentDir, commonGitDir))
                {
                    return false;
                }

                var seg = segments[i];
                string? exactMatch = null;
                var sawCaseVariant = false;
                foreach (var entry in Directory.EnumerateFileSystemEntries(currentDir))
                {
                    var name = Path.GetFileName(entry);
                    if (string.Equals(name, seg, StringComparison.Ordinal))
                    {
                        exactMatch = entry;
                        break;
                    }

                    if (string.Equals(name, seg, StringComparison.OrdinalIgnoreCase))
                    {
                        sawCaseVariant = true;
                    }
                }

                if (exactMatch is null)
                {
                    if (sawCaseVariant)
                    {
                        sawLooseCaseVariant = true;
                    }

                    break;
                }

                if (i == segments.Length - 1)
                {
                    if (!TryReadContainedTextFile(exactMatch, commonGitDir, 4096, out var rawLoose, out refLastWriteUtc))
                    {
                        return false;
                    }

                    var trimmed = rawLoose.Trim();
                    if (trimmed.StartsWith("ref:", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    var normalizedOid = NormalizeCommitSha(trimmed);
                    if (normalizedOid is not { Length: 40 })
                    {
                        return false;
                    }

                    verificationOk = true;
                    oid = normalizedOid;
                    return true;
                }

                currentDir = exactMatch;
            }

            var packedRefsPath = Path.Combine(commonGitDir, "packed-refs");
            if (!Path.Exists(packedRefsPath))
            {
                if (sawLooseCaseVariant)
                {
                    return false;
                }

                verificationOk = true;
                return true;
            }

            if (!TryReadContainedTextFile(packedRefsPath, commonGitDir, 4 * 1024 * 1024, out var packedContent, out refLastWriteUtc))
            {
                return false;
            }

            string? exactPackedOid = null;
            var sawPackedVariant = false;
            foreach (var rawLine in packedContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (rawLine.Length == 0 || rawLine[0] is '#' or '^')
                {
                    continue;
                }

                var spaceIdx = rawLine.IndexOf(' ', StringComparison.Ordinal);
                if (spaceIdx <= 0 || spaceIdx == rawLine.Length - 1)
                {
                    continue;
                }

                var packedSha = NormalizeCommitSha(rawLine[..spaceIdx]);
                var packedRef = rawLine[(spaceIdx + 1)..].Trim();
                if (string.Equals(packedRef, fullRefName, StringComparison.Ordinal))
                {
                    if (packedSha is not { Length: 40 })
                    {
                        return false;
                    }

                    exactPackedOid = packedSha;
                    break;
                }

                if (string.Equals(packedRef, fullRefName, StringComparison.OrdinalIgnoreCase))
                {
                    sawPackedVariant = true;
                }
            }

            if (exactPackedOid is null && (sawPackedVariant || sawLooseCaseVariant))
            {
                return false;
            }

            verificationOk = true;
            oid = exactPackedOid;
            isFromPackedRefs = exactPackedOid is not null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsSafeRemoteName(string remoteName) =>
        remoteName is not ("." or "..") &&
        !remoteName.Contains("..", StringComparison.Ordinal) &&
        SafeRemoteNameRegex().IsMatch(remoteName);

    internal static bool TryReadContainedTextFile(
        string filePath,
        string allowedRoot,
        long maxBytes,
        out string content,
        out DateTimeOffset lastWriteUtc)
    {
        content = string.Empty;
        lastWriteUtc = DateTimeOffset.MinValue;
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, allowedRoot, maxBytes))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, allowedRoot) || stream.Length > maxBytes)
            {
                return false;
            }

            lastWriteUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            content = reader.ReadToEnd();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool HasValidMainFetchRefspec(IReadOnlyList<string> specs, string remoteName)
    {
        var expectedExact = $"refs/remotes/{remoteName}/main";
        var expectedWildcard = $"refs/remotes/{remoteName}/*";
        var hasPositiveMain = false;
        foreach (var raw in specs)
        {
            var spec = raw.Trim();
            if (spec.StartsWith('^'))
            {
                if (MatchesFetchPattern(spec[1..].TrimStart('+'), "refs/heads/main"))
                {
                    return false;
                }

                continue;
            }

            var positive = spec.TrimStart('+');
            var colonIdx = positive.IndexOf(':', StringComparison.Ordinal);
            if (colonIdx <= 0 || colonIdx == positive.Length - 1)
            {
                continue;
            }

            var src = positive[..colonIdx];
            var dst = positive[(colonIdx + 1)..];
            var isExactMainMap = string.Equals(src, "refs/heads/main", StringComparison.Ordinal) &&
                                 string.Equals(dst, expectedExact, StringComparison.Ordinal);
            var isWildcardMainMap = string.Equals(src, "refs/heads/*", StringComparison.Ordinal) &&
                                    string.Equals(dst, expectedWildcard, StringComparison.Ordinal);
            if (isExactMainMap || isWildcardMainMap)
            {
                hasPositiveMain = true;
            }
            else if (MatchesFetchPattern(dst, expectedExact))
            {
                return false;
            }
        }

        return hasPositiveMain;
    }

    private static bool MatchesFetchPattern(string pattern, string target)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return false;
        }

        if (pattern.IndexOfAny(['?', '[', ']']) >= 0)
        {
            return true;
        }

        var starIdx = pattern.IndexOf('*', StringComparison.Ordinal);
        if (starIdx < 0)
        {
            return string.Equals(pattern, target, StringComparison.Ordinal);
        }

        if (pattern.IndexOf('*', starIdx + 1) >= 0)
        {
            return true;
        }

        var prefix = pattern[..starIdx];
        var suffix = pattern[(starIdx + 1)..];
        return target.Length >= prefix.Length + suffix.Length &&
               target.StartsWith(prefix, StringComparison.Ordinal) &&
               target.EndsWith(suffix, StringComparison.Ordinal);
    }

    private static bool IsCanonicalAgentsFlowRemoteUrl(string url)
    {
        var normalized = url.Trim().TrimEnd('/');
        if (normalized.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^".git".Length];
        }

        string? slug = null;
        if (normalized.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase))
        {
            slug = normalized["git@github.com:".Length..].Trim('/');
        }
        else if (normalized.StartsWith("github.com:", StringComparison.OrdinalIgnoreCase))
        {
            // Git strips the SSH user (`github.com:owner/repo`) when writing FETCH_HEAD.
            slug = normalized["github.com:".Length..].Trim('/');
        }
        else if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) &&
                 string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            slug = uri.AbsolutePath.Trim('/');
        }

        return !string.IsNullOrWhiteSpace(slug) &&
               string.Equals(WorkspaceIdAliases.MapGitHubRepository(slug), "ahuelsmann/AGENTSflow", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRemoteNameRegex();

    [GeneratedRegex("^\\[remote\\s+\"(?<name>[^\"]+)\"\\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemoteSectionHeaderRegex();
}
