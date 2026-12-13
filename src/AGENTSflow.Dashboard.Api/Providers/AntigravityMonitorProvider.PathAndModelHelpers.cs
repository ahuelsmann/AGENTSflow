using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private const long MaxContainedTranscriptBytes = 512L * 1024 * 1024;

    private static string? ReadFileSliceText(
        string filePath,
        string antigravityHomePath,
        bool fromTail,
        int maxBytes)
    {
        if (maxBytes <= 0 ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(filePath, antigravityHomePath, MaxContainedTranscriptBytes))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, antigravityHomePath))
            {
                return null;
            }

            var length = stream.Length;
            var offset = fromTail ? Math.Max(0, length - maxBytes) : 0;
            var toRead = fromTail
                ? (int)(length - offset)
                : (int)Math.Min(maxBytes, length);
            if (toRead <= 0)
            {
                return null;
            }

            if (offset > 0)
            {
                stream.Seek(offset, SeekOrigin.Begin);
            }

            var buffer = new byte[toRead];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool TryBuildContainedTranscriptPath(
        string antigravityHomePath,
        string? conversationId,
        string fileName,
        out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || !IsValidConversationIdSegment(conversationId))
        {
            return false;
        }

        var candidate = Path.Combine(
            antigravityHomePath,
            "brain",
            conversationId!.Trim(),
            ".system_generated",
            "logs",
            fileName);
        if (!PathWhitelistGuard.IsAllowedContainedFilePath(candidate, antigravityHomePath, MaxContainedTranscriptBytes))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static bool TryBuildContainedConversationDbPath(
        string antigravityHomePath,
        string? conversationId,
        out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || !IsValidConversationIdSegment(conversationId))
        {
            return false;
        }

        var candidate = Path.Combine(antigravityHomePath, "conversations", $"{conversationId!.Trim()}.db");
        if (!IsContainedSqliteDbWithSidecars(candidate, antigravityHomePath))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    internal static bool IsContainedSqliteDbWithSidecars(string dbPath, string allowedRootPath)
    {
        var dbDir = Path.GetDirectoryName(dbPath);
        var dbFileName = Path.GetFileName(dbPath);
        if (string.IsNullOrEmpty(dbDir) ||
            string.IsNullOrEmpty(dbFileName) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(dbDir, allowedRootPath) ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(dbPath, allowedRootPath, MaxContainedTranscriptBytes))
        {
            return false;
        }

        try
        {
            var sidecarNames = new HashSet<string>(
                new[] { $"{dbFileName}-wal", $"{dbFileName}-shm", $"{dbFileName}-journal" },
                StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Directory.EnumerateFileSystemEntries(dbDir, $"{dbFileName}-*"))
            {
                if (sidecarNames.Contains(Path.GetFileName(entry)) &&
                    !PathWhitelistGuard.IsAllowedContainedFilePath(entry, allowedRootPath, MaxContainedTranscriptBytes))
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }

        return true;
    }

    internal static bool IsValidConversationIdSegment(string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || Path.IsPathRooted(conversationId))
        {
            return false;
        }

        if (conversationId.Any(char.IsWhiteSpace) ||
            conversationId.StartsWith('.') ||
            conversationId.EndsWith('.'))
        {
            return false;
        }

        if (conversationId.Contains('/', StringComparison.Ordinal) ||
            conversationId.Contains('\\', StringComparison.Ordinal) ||
            conversationId.Contains("..", StringComparison.Ordinal) ||
            conversationId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return true;
    }

    internal static bool IsRecognizedClaudeModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return false;
        }

        return RecognizedClaudeModelRegex().IsMatch(model.Trim().ToLowerInvariant());
    }

    internal static bool IsRecognizedGeminiOrOssModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return false;
        }

        return RecognizedGeminiOrOssModelRegex().IsMatch(model.Trim().ToLowerInvariant());
    }

    internal static string FormatAntigravityModel(string rawModel, string fallbackModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return fallbackModel;
        }

        var normalized = rawModel.Trim().ToLowerInvariant();
        if (RecognizedGptOssRegex().IsMatch(normalized))
        {
            return "GPT-OSS 120B";
        }

        if (RecognizedOpusRegex().IsMatch(normalized))
        {
            return "Claude Opus 5.5";
        }

        if (RecognizedSonnetRegex().IsMatch(normalized))
        {
            return "Claude Sonnet 5.5";
        }

        if (RecognizedHaikuRegex().IsMatch(normalized))
        {
            return "Claude Haiku 4.5";
        }

        if (ExactClaudePrefixRegex().IsMatch(normalized))
        {
            return "Claude Opus 5.5";
        }

        if (RecognizedCarbonRegex().IsMatch(normalized))
        {
            return "Gemini 4 Carbon";
        }

        if (RecognizedArgonRegex().IsMatch(normalized))
        {
            return "Gemini 4 Argon";
        }

        if (RecognizedHydrogenRegex().IsMatch(normalized))
        {
            return "Gemini 4 Hydrogen";
        }

        if (RecognizedNeonRegex().IsMatch(normalized))
        {
            return "Gemini 4 Neon";
        }

        return rawModel;
    }

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:opus|sonnet|haiku|fable)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))|(?:^|[/(])claude(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedClaudeModelRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:gemini|carbon|argon|hydrogen|neon|gpt-oss)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedGeminiOrOssModelRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])gpt-oss(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))|^120b$", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedGptOssRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])carbon(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedCarbonRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])argon(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedArgonRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])hydrogen(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedHydrogenRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])neon(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedNeonRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])opus(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedOpusRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:sonnet|fable)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedSonnetRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])haiku(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex RecognizedHaikuRegex();

    [GeneratedRegex(@"(?:^|[/(])claude(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex ExactClaudePrefixRegex();
}
