using System.Globalization;
using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    internal static int InferRound(string text, int defaultRound = 1)
    {
        var match = RoundNumberRegex().Match(text);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var round))
        {
            return Math.Clamp(round, 1, 99);
        }

        if (text.Contains("re-review", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("delta2", StringComparison.OrdinalIgnoreCase))
        {
            return Math.Max(2, defaultRound);
        }

        return defaultRound;
    }

    internal static bool IsPassVerdict(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (ChangesRequiredRegex().IsMatch(text))
        {
            return false;
        }

        foreach (var rawLine in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) ||
                NonVerdictPassLineRegex().IsMatch(line) ||
                MultiModelTallyLineRegex().IsMatch(line))
            {
                continue;
            }

            if (ExplicitPassVerdictLineRegex().IsMatch(line) ||
                ZeroFindingsPassSummaryRegex().IsMatch(line))
            {
                return true;
            }
        }

        return false;
    }

    internal static List<(string Severity, string Summary, string Status)> ExtractStructuredFindingsFromText(
        string text,
        string defaultStatus = "open")
    {
        var extracted = new List<(string Severity, string Summary, string Status)>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return extracted;
        }

        string? currentHeadingSeverity = null;
        var inResolvedSection = false;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (HeadingLineRegex().Match(line) is { Success: true } heading)
            {
                var hText = heading.Groups[1].Value.Trim();
                if (hText.Contains("Resolved", StringComparison.OrdinalIgnoreCase) ||
                    hText.Contains("Verified", StringComparison.OrdinalIgnoreCase) ||
                    hText.Contains("Not run", StringComparison.OrdinalIgnoreCase))
                {
                    currentHeadingSeverity = null;
                    inResolvedSection = true;
                    continue;
                }

                inResolvedSection = false;
                currentHeadingSeverity = TryExtractHeadingSeverity(hText, out var hSev) ? hSev : null;
                continue;
            }

            if (line.StartsWith("**Resolved", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("**Verified", StringComparison.OrdinalIgnoreCase))
            {
                inResolvedSection = true;
                currentHeadingSeverity = null;
                continue;
            }

            if (inResolvedSection)
            {
                continue;
            }

            if (MarkdownTableRowRegex().Match(line) is { Success: true } tableRow)
            {
                var sev = NormalizeSeverity(tableRow.Groups[1].Value);
                var loc = SanitizeSummary(tableRow.Groups[2].Value);
                var body = SanitizeSummary(tableRow.Groups[3].Value);
                var combined = string.IsNullOrWhiteSpace(loc) ? body : $"{loc}: {body}";
                if (combined.Length >= 12)
                {
                    extracted.Add((sev, SanitizeSummary(combined), defaultStatus));
                }

                continue;
            }

            if (BulletSeverityRegex().Match(line) is { Success: true } bulletSev)
            {
                var sev = NormalizeSeverity(bulletSev.Groups[1].Value);
                var summary = SanitizeSummary(bulletSev.Groups[2].Value);
                if (IsValidFindingSummary(summary))
                {
                    var status = line.Contains("fixed", StringComparison.OrdinalIgnoreCase) &&
                                 !line.Contains("not fixed", StringComparison.OrdinalIgnoreCase)
                        ? "fixed"
                        : defaultStatus;
                    extracted.Add((sev, summary, status));
                }

                continue;
            }

            if (CodedSeverityRegex().Match(line) is { Success: true } coded)
            {
                var code = coded.Groups[1].Value.ToUpperInvariant();
                var sev = code[0] switch
                {
                    'H' or 'B' => "high",
                    'M' => "medium",
                    'L' => "low",
                    'N' => "nit",
                    _ => "medium"
                };
                var summary = SanitizeSummary(coded.Groups[2].Value);
                if (IsValidFindingSummary(summary))
                {
                    extracted.Add((sev, summary, defaultStatus));
                }

                continue;
            }

            if (currentHeadingSeverity is not null &&
                (line.StartsWith("- ", StringComparison.Ordinal) ||
                 line.StartsWith("* ", StringComparison.Ordinal) ||
                 NumberedLinePrefixRegex().IsMatch(line)))
            {
                if (line.StartsWith("- **Fix:**", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("- **Unchanged rule", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("- **New text", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("- **Consequence", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var stripped = NumberedLinePrefixRegex().Replace(line, string.Empty);
                var summary = SanitizeSummary(stripped);
                if (IsValidFindingSummary(summary))
                {
                    extracted.Add((currentHeadingSeverity, summary, defaultStatus));
                }

                continue;
            }

            if (InlineMultiFindingRegex().IsMatch(line))
            {
                ExtractInlineMultiFindings(line, defaultStatus, extracted);
            }
        }

        return extracted;
    }

    private static void ExtractInlineMultiFindings(
        string line,
        string defaultStatus,
        List<(string Severity, string Summary, string Status)> output)
    {
        foreach (Match match in InlineSeverityClauseRegex().Matches(line))
        {
            var sev = NormalizeSeverity(match.Groups[1].Value);
            var body = SanitizeSummary(match.Groups[2].Value);
            if (IsValidFindingSummary(body))
            {
                output.Add((sev, body, defaultStatus));
            }
        }
    }

    private static bool TryExtractHeadingSeverity(string headingText, out string severity)
    {
        if (headingText.Equals("High", StringComparison.OrdinalIgnoreCase) ||
            headingText.Equals("Blocker", StringComparison.OrdinalIgnoreCase) ||
            headingText.Equals("Blockers", StringComparison.OrdinalIgnoreCase))
        {
            severity = "high";
            return true;
        }

        if (headingText.Equals("Medium", StringComparison.OrdinalIgnoreCase))
        {
            severity = "medium";
            return true;
        }

        if (headingText.StartsWith("Low", StringComparison.OrdinalIgnoreCase))
        {
            severity = "low";
            return true;
        }

        if (headingText.StartsWith("Nit", StringComparison.OrdinalIgnoreCase))
        {
            severity = "nit";
            return true;
        }

        severity = "medium";
        return false;
    }

    private static bool IsValidFindingSummary(string summary) =>
        summary.Length >= 15 &&
        !summary.StartsWith("No High", StringComparison.OrdinalIgnoreCase) &&
        !summary.StartsWith("None", StringComparison.OrdinalIgnoreCase) &&
        !AllPriorFixedSummaryRegex().IsMatch(summary) &&
        !summary.StartsWith("Severity |", StringComparison.OrdinalIgnoreCase) &&
        !summary.StartsWith("---", StringComparison.Ordinal);

    [GeneratedRegex(@"^All\s+(?:\d+\s+|prior\s+|previous\s+)?(?:findings|items|issues)\s+(?:fixed|resolved|pass)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AllPriorFixedSummaryRegex();

    [GeneratedRegex(@"\b(?:Round|R)\s*(\d{1,2})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RoundNumberRegex();

    [GeneratedRegex(@"^(?:\*\*|##\s*)?(?:(?:VERDICT|Verdict)\s*:\s*PASS\b|(?:Architect|Systems|Creative|P[123]|Round\s*\d+|#?\d+\s+(?:Architect|Systems|Creative|P[123]))[^:\n]{0,60}:\s*PASS\b|PASS(?:\*\*|[.!:—–-]|\s|$))", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitPassVerdictLineRegex();

    [GeneratedRegex(@"(?:Previous\s+verdict|prior\s+verdict|build|tests?|checks?|gate|CI|lint)\s*[:\-]?\s*PASS|^\s*PASS\s+\d+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonVerdictPassLineRegex();

    [GeneratedRegex(@"\b(?:Sol|Opus|Gemini|Neon|Carbon)\s*:\s*PASS\b.*,\s*(?:Sol|Opus|Gemini|Neon|Carbon)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiModelTallyLineRegex();

    [GeneratedRegex(@"\bno\s+High\s+or\s+Medium\s+(?:issues|findings)\s*(?:found|remain(?:ing)?|detected|reported|left)?(?:\s*[.,;!]|$)|\b0\s+Blocker\s*/\s*High\s*/\s*Medium\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZeroFindingsPassSummaryRegex();

    [GeneratedRegex(@"\b(?:CHANGES\s+REQUIRED|not\s+a\s+full\s+PASS|FINDINGS\s*\(not\s+PASS\)|P[0-3]\s+FAIL|Changes\s+required)\b|(?:VERDICT|Verdict)\s*:\s*(?:FAIL|REJECT(?:ED)?|BLOCK(?:ED)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangesRequiredRegex();

    [GeneratedRegex(@"^#{1,4}\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLineRegex();

    [GeneratedRegex(@"^\|\s*(High|Medium|Low|Nit|Blocker|Major|Minor)\s*\|\s*([^|]+)\|\s*([^|]+)\|", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownTableRowRegex();

    [GeneratedRegex(@"^(?:[-*•]|\d+\.)\s*(?:\*\*|\[)?\s*(High|Medium|Low-Medium|Low|Nit|Blocker|Major|Minor|P[0-3])\b(?:\*\*|\])?\s*[:\-–—\.]?\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BulletSeverityRegex();

    [GeneratedRegex(@"^(?:[-*•]\s*)?\*\*([HMLNB]\d+)\.?\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CodedSeverityRegex();

    [GeneratedRegex(@"^(?:[-*•]|\d+\.)\s+", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedLinePrefixRegex();

    [GeneratedRegex(@"\b(?:Blocker|Major|Medium|High|Low|Nit|Minor)\b\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineMultiFindingRegex();

    [GeneratedRegex(@"\b(Blocker|Major|High|Medium|Low|Nit|Minor)\b\s*:\s*([^.;\n]+(?:[.;](?!\s*(?:Blocker|Major|High|Medium|Low|Nit|Minor)\b)[^.\n]{0,120})?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineSeverityClauseRegex();
}
