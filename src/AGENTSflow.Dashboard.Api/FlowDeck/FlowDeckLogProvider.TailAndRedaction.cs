using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

public sealed partial class FlowDeckLogProvider
{
    private static readonly UTF8Encoding Utf8Lenient = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: false);

    public Task<FlowDeckLogTailResponse?> GetLogTailAsync(
        ResolvedDashboardPaths paths,
        string? sourceId,
        int? maxLines,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sourceId) || !SourceIdRegex().IsMatch(sourceId.Trim()))
        {
            throw new ArgumentException("Invalid FlowDeck log source identifier.", nameof(sourceId));
        }

        var normalizedSourceId = sourceId.Trim();
        var effectiveMaxLines = Math.Clamp(maxLines ?? DefaultMaxLines, MinMaxLines, MaxAllowedLines);

        var catalog = DiscoverCatalog(paths, cancellationToken);
        var match = catalog.FirstOrDefault(e =>
            string.Equals(e.Metadata.SourceId, normalizedSourceId, StringComparison.Ordinal));
        if (match is null)
        {
            return Task.FromResult<FlowDeckLogTailResponse?>(null);
        }

        if (!PathWhitelistGuard.IsAllowedFilePath(match.FullPath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(match.AllowedRootPath, match.AllowedRootPath) ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(match.FullPath, match.AllowedRootPath, MaxLogFileBytes))
        {
            return Task.FromResult<FlowDeckLogTailResponse?>(null);
        }

        var tail = ReadContainedTail(match.FullPath, match.AllowedRootPath, effectiveMaxLines);
        if (tail is null)
        {
            return Task.FromResult<FlowDeckLogTailResponse?>(null);
        }

        var (rawLines, truncated) = tail.Value;
        var redactedLines = new string[rawLines.Length];
        for (var i = 0; i < rawLines.Length; i++)
        {
            redactedLines[i] = RedactSecrets(rawLines[i]);
        }

        return Task.FromResult<FlowDeckLogTailResponse?>(new FlowDeckLogTailResponse(
            SourceId: match.Metadata.SourceId,
            Tool: match.Metadata.Tool,
            DisplayName: match.Metadata.DisplayName,
            Lines: redactedLines,
            Truncated: truncated));
    }

    internal static string RedactSecrets(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return line;
        }

        var redacted = GitHubTokenRegex().Replace(line, "[REDACTED_GITHUB_TOKEN]");
        redacted = GitHubFineGrainedPatRegex().Replace(redacted, "[REDACTED_GITHUB_TOKEN]");
        redacted = ApiKeySkRegex().Replace(redacted, "[REDACTED_API_KEY]");
        redacted = BearerTokenRegex().Replace(redacted, "Bearer [REDACTED_TOKEN]");
        redacted = GoogleApiKeyRegex().Replace(redacted, "[REDACTED_API_KEY]");
        redacted = AwsAccessKeyRegex().Replace(redacted, "[REDACTED_AWS_KEY]");
        return redacted;
    }

    private static (string[] Lines, bool Truncated)? ReadContainedTail(
        string fullPath,
        string allowedRootPath,
        int maxLines)
    {
        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, allowedRootPath))
            {
                return null;
            }

            var length = stream.Length;
            if (length <= 0)
            {
                return ([], false);
            }

            var byteTruncated = length > MaxTailBytes;
            var readQuota = (int)Math.Min(length, MaxTailBytes);
            if (byteTruncated)
            {
                stream.Seek(length - MaxTailBytes, SeekOrigin.Begin);
            }

            var buffer = new byte[readQuota];
            var totalRead = 0;
            while (totalRead < readQuota)
            {
                var read = stream.Read(buffer, totalRead, readQuota - totalRead);
                if (read <= 0)
                {
                    break;
                }

                totalRead += read;
            }

            var span = buffer.AsSpan(0, totalRead);
            ReadOnlySpan<byte> utf8Bom = [0xEF, 0xBB, 0xBF];
            if (!byteTruncated && span.StartsWith(utf8Bom))
            {
                span = span[utf8Bom.Length..];
            }

            var text = Utf8Lenient.GetString(span)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');

            if (byteTruncated)
            {
                var firstNewline = text.IndexOf('\n', StringComparison.Ordinal);
                text = firstNewline >= 0 && firstNewline + 1 < text.Length
                    ? text[(firstNewline + 1)..]
                    : text.TrimStart('\uFFFD');
            }

            if (text.EndsWith('\n'))
            {
                text = text[..^1];
            }

            if (text.Length == 0)
            {
                return ([], byteTruncated);
            }

            var allLines = text.Split('\n');
            var lineTruncated = allLines.Length > maxLines;
            var selected = lineTruncated ? allLines[^maxLines..] : allLines;
            return (selected, byteTruncated || lineTruncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^(?:claude|codex|antigravity|workers)_[0-9a-f]{32}$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SourceIdRegex();

    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9_]{8,}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\bgithub_pat_[A-Za-z0-9_]{8,}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex GitHubFineGrainedPatRegex();

    [GeneratedRegex(@"\bsk-(?:ant-|proj-|svcacct-|admin-)?[A-Za-z0-9_-]{12,}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ApiKeySkRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_-]{20,}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"\bAKIA[0-9A-Z]{12,}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AwsAccessKeyRegex();
}
