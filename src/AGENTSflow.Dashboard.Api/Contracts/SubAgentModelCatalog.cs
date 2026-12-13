using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Contracts;

public static partial class SubAgentModelCatalog
{
    public static readonly IReadOnlyList<(string Model, string Profile)> CanonicalModels =
    [
        ("GPT-6.2-sol", "P2"),
        ("GPT-6.2-astra", "P2"),
        ("Claude Opus 5.5", "P1"),
        ("Gemini 4 Carbon", "P3"),
        ("Gemini 4 Hydrogen", "P4"),
        ("Claude Sonnet 5.5", "P4"),
        ("Claude Haiku 4.5", "P4"),
        ("GPT-OSS 120B", "P2")
    ];

    public static (string Model, string Profile) Normalize(string? rawModel, string fallbackModel = "Gemini 4 Carbon")
    {
        var trimmed = rawModel?.Trim() ?? string.Empty;
        var candidate = string.IsNullOrWhiteSpace(trimmed) ||
                        string.Equals(trimmed, "codex-auto-review", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(trimmed, "<synthetic>", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(trimmed, "synthetic", StringComparison.OrdinalIgnoreCase)
            ? fallbackModel
            : trimmed;

        var lower = candidate.ToLowerInvariant();
        if (TokenOpusRegex().IsMatch(lower))
        {
            return ("Claude Opus 5.5", "P1");
        }

        if (TokenSonnetRegex().IsMatch(lower))
        {
            return ("Claude Sonnet 5.5", "P4");
        }

        if (TokenHaikuRegex().IsMatch(lower))
        {
            return ("Claude Haiku 4.5", "P4");
        }

        if (ExactClaudeTokenRegex().IsMatch(lower))
        {
            return ("Claude Opus 5.5", "P1");
        }

        if (TokenHydrogenRegex().IsMatch(lower))
        {
            return ("Gemini 4 Hydrogen", "P4");
        }

        if (TokenGeminiCarbonRegex().IsMatch(lower))
        {
            return ("Gemini 4 Carbon", "P3");
        }

        if (TokenGptOssRegex().IsMatch(lower))
        {
            return ("GPT-OSS 120B", "P2");
        }

        if (TokenAstraRegex().IsMatch(lower))
        {
            return ("GPT-6.2-astra", "P2");
        }

        if (TokenGptOrCodexRegex().IsMatch(lower) ||
            TokenSolRegex().IsMatch(lower))
        {
            return ("GPT-6.2-sol", "P2");
        }

        return (candidate, "P3");
    }

    public static bool IsClaudeModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return false;
        }

        var lower = model.Trim().ToLowerInvariant();
        return TokenOpusRegex().IsMatch(lower) ||
               TokenSonnetRegex().IsMatch(lower) ||
               TokenHaikuRegex().IsMatch(lower) ||
               ExactClaudeTokenRegex().IsMatch(lower);
    }

    public static IReadOnlyList<SubAgentModelCount> BuildSummaryList(IReadOnlyList<MonitorInfo> monitors)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var profiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (canonicalModel, profile) in CanonicalModels)
        {
            counts[canonicalModel] = 0;
            profiles[canonicalModel] = profile;
        }

        foreach (var monitor in monitors)
        {
            if (monitor.ActiveSubAgentsByModel is { Count: > 0 } byModel)
            {
                foreach (var kvp in byModel)
                {
                    if (kvp.Value <= 0)
                    {
                        continue;
                    }

                    var (normModel, normProfile) = Normalize(kvp.Key, monitor.Model ?? "Gemini 4 Carbon");
                    counts[normModel] = counts.GetValueOrDefault(normModel) + kvp.Value;
                    profiles.TryAdd(normModel, normProfile);
                }
            }
            else if (monitor.ActiveSubAgentCount > 0)
            {
                var fallback = monitor.Tool.Contains("Codex", StringComparison.OrdinalIgnoreCase)
                    ? "GPT-6.2-sol"
                    : monitor.Tool.Contains("Claude", StringComparison.OrdinalIgnoreCase)
                        ? "Claude Opus 5.5"
                        : "Gemini 4 Carbon";
                var (normModel, normProfile) = Normalize(monitor.Model, fallback);
                counts[normModel] = counts.GetValueOrDefault(normModel) + monitor.ActiveSubAgentCount;
                profiles.TryAdd(normModel, normProfile);
            }
        }

        var result = new List<SubAgentModelCount>(counts.Count);
        foreach (var (canonicalModel, profile) in CanonicalModels)
        {
            result.Add(new SubAgentModelCount(canonicalModel, profile, counts.GetValueOrDefault(canonicalModel)));
        }

        foreach (var kvp in counts)
        {
            if (CanonicalModels.Any(c => string.Equals(c.Model, kvp.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            result.Add(new SubAgentModelCount(kvp.Key, profiles.GetValueOrDefault(kvp.Key, "P3"), kvp.Value));
        }

        return result;
    }

    [GeneratedRegex(@"(?:^|[\s\-_./])opus(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenOpusRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])(?:sonnet|fable)(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenSonnetRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])haiku(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenHaikuRegex();

    [GeneratedRegex(@"(?:^|/)claude(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex ExactClaudeTokenRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])hydrogen(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenHydrogenRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])(?:argon|carbon|neon|gemini|antigravity)(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGeminiCarbonRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])gpt-oss(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))|^120b$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGptOssRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])astra(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenAstraRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:gpt|codex)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGptOrCodexRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])sol(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenSolRegex();
}
