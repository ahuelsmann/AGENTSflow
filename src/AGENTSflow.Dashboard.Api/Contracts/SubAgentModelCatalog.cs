using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Contracts;

/// <summary>
/// Canonical sub-agent model catalog and normalization helpers (AGENTSflow #96).
/// <list type="bullet">
/// <item><description><c>Gemini 4 Carbon</c> (<c>Creative</c> affinity): active Frontier Gemini model (<c>orchestrator</c>, <c>cross-family-reviewer</c>, <c>system-auditor</c>, On-Demand specialists).</description></item>
/// <item><description><c>Gemini 4 Neon</c> (<c>Creative</c> Orchestrator alias): permitted/active Frontier Orchestrator variant/alias normalized onto <c>Gemini 4 Carbon</c> (<c>Creative</c>) — never forbidden.</description></item>
/// <item><description><c>Gemini 4 Hydrogen</c> (<c>Builder</c> tier): active fast-delivery <c>slice-builder</c> model (never gives final sign-off on Class M/H gates).</description></item>
/// <item><description>ONLY <c>Claude Fable 5.2</c> is strictly prohibited everywhere (normalized onto <c>Claude Sonnet 5.5</c> in telemetry counts).</description></item>
/// </list>
/// </summary>
public static partial class SubAgentModelCatalog
{
    public static readonly IReadOnlyList<(string Model, string Profile)> CanonicalModels =
    [
        ("GPT-6.2-sol", SwarmRoleCatalog.Systems),
        ("GPT-6.3-astra", SwarmRoleCatalog.Builder),
        ("Claude Opus 5.5", SwarmRoleCatalog.Architect),
        ("Gemini 4 Carbon", SwarmRoleCatalog.Creative),
        ("Gemini 4 Hydrogen", SwarmRoleCatalog.Builder),
        ("Claude Sonnet 5.5", SwarmRoleCatalog.Builder),
        ("Claude Haiku 4.5", SwarmRoleCatalog.Builder),
        ("GPT-OSS 120B", SwarmRoleCatalog.Systems)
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
            return ("Claude Opus 5.5", SwarmRoleCatalog.Architect);
        }

        if (TokenSonnetRegex().IsMatch(lower))
        {
            return ("Claude Sonnet 5.5", SwarmRoleCatalog.Builder);
        }

        if (TokenHaikuRegex().IsMatch(lower))
        {
            return ("Claude Haiku 4.5", SwarmRoleCatalog.Builder);
        }

        if (ExactClaudeTokenRegex().IsMatch(lower))
        {
            return ("Claude Opus 5.5", SwarmRoleCatalog.Architect);
        }

        if (TokenHydrogenRegex().IsMatch(lower))
        {
            return ("Gemini 4 Hydrogen", SwarmRoleCatalog.Builder);
        }

        if (TokenGeminiCarbonAliasRegex().IsMatch(lower))
        {
            return ("Gemini 4 Carbon", SwarmRoleCatalog.Creative);
        }

        if (TokenGptOssRegex().IsMatch(lower))
        {
            return ("GPT-OSS 120B", SwarmRoleCatalog.Systems);
        }

        if (TokenAstraRegex().IsMatch(lower))
        {
            return ("GPT-6.3-astra", SwarmRoleCatalog.Builder);
        }

        if (TokenGptOrCodexRegex().IsMatch(lower) ||
            TokenSolRegex().IsMatch(lower))
        {
            return ("GPT-6.2-sol", SwarmRoleCatalog.Systems);
        }

        if (TokenGeminiFallbackRegex().IsMatch(lower))
        {
            return ("Gemini 4 Carbon", SwarmRoleCatalog.Creative);
        }

        return (candidate, SwarmRoleCatalog.Creative);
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

            result.Add(new SubAgentModelCount(kvp.Key, profiles.GetValueOrDefault(kvp.Key, SwarmRoleCatalog.Creative), kvp.Value));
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

    [GeneratedRegex(@"(?:^|[\s\-_./()])hydrogen(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenHydrogenRegex();

    // Permitted P3 Orchestrator alias "Gemini 4 Neon" ("Orchestrator (Neon)") and legacy "Argon" normalize onto Gemini 4 Carbon (P3).
    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:argon|carbon|neon)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGeminiCarbonAliasRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:gemini|antigravity)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGeminiFallbackRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])gpt-oss(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))|^120b$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGptOssRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])astra(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenAstraRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./()])(?:gpt|codex)(?:$|[\s\-_./()]|\d+(?:$|[\s\-_./()]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenGptOrCodexRegex();

    [GeneratedRegex(@"(?:^|[\s\-_./])sol(?:$|[\s\-_./]|\d+(?:$|[\s\-_./]))", RegexOptions.CultureInvariant)]
    private static partial Regex TokenSolRegex();
}
