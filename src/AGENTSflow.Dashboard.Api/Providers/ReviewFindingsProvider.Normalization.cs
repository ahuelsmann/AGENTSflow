using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    private const int MaxSummaryChars = 220;
    private const int MaxShortFieldChars = 80;
    private const int MaxRepoChars = 120;

    /// <summary>
    /// Normalizes raw model/sender names to canonical frontier model family display names
    /// while flagging deprecated names and rejecting synthetic or non-model sender labels.
    /// </summary>
    public static string SanitizeModelName(string? rawModel, string? fallbackSender = null)
    {
        var candidate = (rawModel ?? string.Empty).Trim();
        if (IsPlaceholderModel(candidate) && !string.IsNullOrWhiteSpace(fallbackSender))
        {
            candidate = fallbackSender.Trim();
        }

        if (IsPlaceholderModel(candidate))
        {
            return "Unknown Model";
        }

        var lower = candidate.ToLowerInvariant();
        if (lower.Contains("fable", StringComparison.Ordinal))
        {
            return "Claude Fable 5.2 (Deprecated)";
        }

        // Check specific model variants BEFORE generic tool/family fallbacks so e.g. "antigravity-gpt-oss-120b" -> GPT-OSS 120B.
        if (lower.Contains("gpt-oss", StringComparison.Ordinal) ||
            lower.Contains("120b", StringComparison.Ordinal))
        {
            return "GPT-OSS 120B";
        }

        if (lower.Contains("astra", StringComparison.Ordinal))
        {
            return "GPT-6.3 Astra";
        }

        if (SolTokenRegex().IsMatch(candidate))
        {
            return "GPT-6.2 Sol";
        }

        if (lower.Contains("opus", StringComparison.Ordinal))
        {
            return RecordedClaudeModel.ResolveOpus(candidate);
        }

        if (lower.Contains("sonnet", StringComparison.Ordinal))
        {
            return RecordedClaudeModel.ResolveSonnet(candidate);
        }

        if (lower.Contains("haiku", StringComparison.Ordinal))
        {
            return "Claude Haiku 4.5";
        }

        if (lower.Contains("hydrogen", StringComparison.Ordinal))
        {
            return "Gemini 4 Hydrogen";
        }

        if (lower.Contains("neon", StringComparison.Ordinal) ||
            lower.Contains("carbon", StringComparison.Ordinal) ||
            lower.Contains("argon", StringComparison.Ordinal))
        {
            return "Gemini 4 Neon";
        }

        if (lower.Contains("claude", StringComparison.Ordinal))
        {
            return "Claude";
        }

        if (lower.Contains("codex", StringComparison.Ordinal) ||
            lower.Contains("openai", StringComparison.Ordinal) ||
            lower.Contains("gpt", StringComparison.Ordinal))
        {
            return "OpenAI Codex";
        }

        if (lower.Contains("gemini", StringComparison.Ordinal) ||
            lower.Contains("antigravity", StringComparison.Ordinal))
        {
            return "Gemini";
        }

        return "Unknown Model";
    }

    internal static bool IsPlaceholderModel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, "<synthetic>", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "synthetic", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "codex-auto-review", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "not detected", StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizeSeverity(string? rawSeverity)
    {
        var lower = (rawSeverity ?? string.Empty).Trim().ToLowerInvariant();
        if (lower.Contains("high", StringComparison.Ordinal) ||
            lower.Contains("blocker", StringComparison.Ordinal) ||
            lower.Contains("critical", StringComparison.Ordinal) ||
            lower.Contains("major", StringComparison.Ordinal) ||
            lower == "p0" ||
            lower == "p1")
        {
            return "high";
        }

        if (lower.Contains("medium", StringComparison.Ordinal) ||
            lower == "med" ||
            lower == "p2")
        {
            return "medium";
        }

        if (lower.Contains("low", StringComparison.Ordinal) ||
            lower.Contains("minor", StringComparison.Ordinal) ||
            lower == "p3")
        {
            return "low";
        }

        if (lower.Contains("nit", StringComparison.Ordinal) ||
            lower.Contains("info", StringComparison.Ordinal) ||
            lower.Contains("style", StringComparison.Ordinal) ||
            lower.Contains("advisory", StringComparison.Ordinal))
        {
            return "nit";
        }

        return "medium";
    }

    internal static string NormalizeStatus(string? rawStatus, string defaultStatus = "open")
    {
        var lower = (rawStatus ?? string.Empty).Trim().ToLowerInvariant();
        return lower switch
        {
            "fixed" or "resolved" or "closed" => "fixed",
            "open" or "pending" => "open",
            _ => defaultStatus
        };
    }

    internal static string InferCategory(string? explicitCategory, string summary)
    {
        if (!string.IsNullOrWhiteSpace(explicitCategory))
        {
            return TruncateBounded(explicitCategory.Trim(), 60);
        }

        var lower = summary.ToLowerInvariant();
        if (lower.Contains("security", StringComparison.Ordinal) ||
            lower.Contains("path", StringComparison.Ordinal) ||
            lower.Contains("containment", StringComparison.Ordinal) ||
            lower.Contains("reparse", StringComparison.Ordinal) ||
            lower.Contains("token", StringComparison.Ordinal) ||
            lower.Contains("secret", StringComparison.Ordinal))
        {
            return "Security";
        }

        if (lower.Contains("race", StringComparison.Ordinal) ||
            lower.Contains("lock", StringComparison.Ordinal) ||
            lower.Contains("concurrent", StringComparison.Ordinal) ||
            lower.Contains("reentrant", StringComparison.Ordinal) ||
            lower.Contains("thread", StringComparison.Ordinal) ||
            lower.Contains("async", StringComparison.Ordinal) ||
            lower.Contains("drain", StringComparison.Ordinal))
        {
            return "Concurrency";
        }

        if (lower.Contains("save", StringComparison.Ordinal) ||
            lower.Contains("restore", StringComparison.Ordinal) ||
            lower.Contains("snapshot", StringComparison.Ordinal) ||
            lower.Contains("sqlite", StringComparison.Ordinal) ||
            lower.Contains("persisten", StringComparison.Ordinal))
        {
            return "Persistence";
        }

        if (lower.Contains("i18n", StringComparison.Ordinal) ||
            lower.Contains("language", StringComparison.Ordinal) ||
            lower.Contains("german", StringComparison.Ordinal) ||
            lower.Contains("english", StringComparison.Ordinal) ||
            lower.Contains("catalog", StringComparison.Ordinal) ||
            lower.Contains("localiz", StringComparison.Ordinal))
        {
            return "Localization";
        }

        if (UiTermRegex().IsMatch(summary) ||
            lower.Contains("tooltip", StringComparison.Ordinal) ||
            lower.Contains("hud", StringComparison.Ordinal) ||
            lower.Contains("button", StringComparison.Ordinal) ||
            lower.Contains("badge", StringComparison.Ordinal) ||
            lower.Contains("anchor", StringComparison.Ordinal) ||
            lower.Contains("focus", StringComparison.Ordinal))
        {
            return "UI/UX";
        }

        if (lower.Contains("test", StringComparison.Ordinal) ||
            lower.Contains("assert", StringComparison.Ordinal) ||
            lower.Contains("coverage", StringComparison.Ordinal))
        {
            return "Testing";
        }

        if (lower.Contains("changelog", StringComparison.Ordinal) ||
            lower.Contains("readme", StringComparison.Ordinal) ||
            lower.Contains("glossary", StringComparison.Ordinal) ||
            DocTermRegex().IsMatch(summary))
        {
            return "Docs & Rules";
        }

        if (lower.Contains("architecture", StringComparison.Ordinal) ||
            lower.Contains("layer", StringComparison.Ordinal) ||
            lower.Contains("boundary", StringComparison.Ordinal) ||
            lower.Contains("role", StringComparison.Ordinal))
        {
            return "Architecture";
        }

        return "Logic";
    }

    internal static string SanitizeSummary(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = UserHomePathRegex().Replace(raw, "<user>");
        cleaned = MarkdownBoldRegex().Replace(cleaned, "$1");
        cleaned = MarkdownLinkRegex().Replace(cleaned, "$1");
        cleaned = WhitespaceRegex().Replace(cleaned, " ").Trim();
        cleaned = cleaned.Trim('-', '•', '*', ' ', ':');

        return TruncateBounded(cleaned, MaxSummaryChars);
    }

    internal static string TruncateBounded(string value, int maxChars) =>
        value.Length <= maxChars ? value : value[..(maxChars - 1)].TrimEnd() + "…";

    internal static string BuildDeterministicId(
        string repo,
        int issueNumber,
        string modelFamily,
        int round,
        string summary)
    {
        var input = string.Create(
            CultureInfo.InvariantCulture,
            $"{repo.ToLowerInvariant()}|{issueNumber}|{modelFamily.ToLowerInvariant()}|{round}|{summary}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return "rf-" + Convert.ToHexString(hash[..6]).ToLowerInvariant();
    }

    internal static string BuildDedupKey(string repo, int issueNumber, string modelFamily, string summary)
    {
        var summaryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(summary.ToLowerInvariant()))[..8]);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{repo.ToLowerInvariant()}|{issueNumber}|{modelFamily.ToLowerInvariant()}|{summaryHash}");
    }

    [GeneratedRegex(@"(?:^|[\s\-_/])sol(?:$|[\s\-_/0-9.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SolTokenRegex();

    [GeneratedRegex(@"\b(?:ui|ux|aria)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UiTermRegex();

    [GeneratedRegex(@"\b(?:docs?|rule|rules)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocTermRegex();

    [GeneratedRegex(@"(?:[A-Za-z]:\\Users\\[^\\\/\s]+|/(?:Users|home)/[^/\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserHomePathRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
