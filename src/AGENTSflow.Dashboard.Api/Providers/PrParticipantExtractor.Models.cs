using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

public static partial class PrParticipantExtractor
{
    private static string ResolveToolName(string text)
    {
        if (text.Contains("Opus", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sonnet", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Haiku", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Claude", StringComparison.OrdinalIgnoreCase))
        {
            return text.Contains("Antigravity", StringComparison.OrdinalIgnoreCase) ? "Antigravity" : "Claude Code";
        }

        if (text.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Astra", StringComparison.OrdinalIgnoreCase) ||
            SolTokenRegex().IsMatch(text))
        {
            return text.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase) ? "Antigravity" : "ChatGPT Codex";
        }

        if (text.Contains("Miko", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("External Advisory", StringComparison.OrdinalIgnoreCase))
        {
            return "External Advisory";
        }

        if (text.Contains("Maintainer", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Human", StringComparison.OrdinalIgnoreCase))
        {
            return "Maintainer";
        }

        if (text.Contains("Antigravity", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Neon", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase))
        {
            return "Antigravity";
        }

        return "Unknown";
    }

    private static bool TryResolveExplicitModelIdentity(
        string text, string fallbackTool, out string model, out string tool)
    {
        var hostedAntigravity = text.Contains("Antigravity", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(fallbackTool, "Antigravity", StringComparison.Ordinal);

        if (text.Contains("Opus", StringComparison.OrdinalIgnoreCase))
        {
            model = "Claude Opus 5.5";
            tool = hostedAntigravity ? "Antigravity" : "Claude Code";
            return true;
        }

        if (text.Contains("Sonnet", StringComparison.OrdinalIgnoreCase))
        {
            model = "Claude Sonnet 5.5";
            tool = hostedAntigravity ? "Antigravity" : "Claude Code";
            return true;
        }

        if (text.Contains("Haiku", StringComparison.OrdinalIgnoreCase))
        {
            model = "Claude Haiku 4.5";
            tool = "Claude Code";
            return true;
        }

        if (text.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase))
        {
            model = "GPT-OSS 120B";
            tool = "Antigravity";
            return true;
        }

        if (text.Contains("GPT-6.2 Sol", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sol 6.2", StringComparison.OrdinalIgnoreCase) ||
            SolTokenRegex().IsMatch(text))
        {
            model = "GPT-6.2 Sol";
            tool = "ChatGPT Codex";
            return true;
        }

        if (text.Contains("Astra", StringComparison.OrdinalIgnoreCase))
        {
            model = text.Contains("6.3", StringComparison.OrdinalIgnoreCase) ? "GPT-6.3 Astra" : "GPT-6 Astra";
            tool = "ChatGPT Codex";
            return true;
        }

        if (text.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Hydrogen";
            tool = "Antigravity";
            return true;
        }

        if (text.Contains("Neon", StringComparison.OrdinalIgnoreCase))
        {
            model = "Orchestrator (Neon)";
            tool = "Antigravity";
            return true;
        }

        if (text.Contains("Argon", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Argon";
            tool = "Antigravity";
            return true;
        }

        if (text.Contains("Carbon", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Carbon";
            tool = "Antigravity";
            return true;
        }

        model = string.Empty;
        tool = fallbackTool;
        return false;
    }

    private static Match MatchProfileCode(string text)
    {
        var sanitized = PriorityQualifierRegex().Replace(text, " ");
        return ProfileCodeRegex().Match(sanitized);
    }

    private static string ResolveDecoupledAgentName(string tool, string model, string partText, string fallbackKind)
    {
        if (partText.Contains("Head of UI/UX", StringComparison.OrdinalIgnoreCase)) return "Head of UI/UX";
        if (partText.Contains("Head of MOBAnews", StringComparison.OrdinalIgnoreCase)) return "Head of MOBAnews";
        if (model.Contains("Opus", StringComparison.OrdinalIgnoreCase))
            return tool == "Antigravity" ? "Opus 5.5 (Antigravity)" : fallbackKind == "Writer" ? "Claude Writer" : "Fresh Claude Reviewer";
        if (model.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase)) return "OpenAI Failover (GPT-OSS 120B)";
        if (model.Contains("GPT", StringComparison.OrdinalIgnoreCase) || tool == "ChatGPT Codex")
            return fallbackKind == "Writer" ? "Codex Writer" : "Codex (GPT-6.2 Sol)";
        if (tool == "Antigravity")
            return fallbackKind == "Writer" ? "Antigravity Writer" : "Antigravity Specialist";
        if (tool == "Claude Code")
            return fallbackKind == "Writer" ? "Claude Writer" : fallbackKind == "Builder" ? "Builder Slice Agent" : "Fresh Claude Reviewer";
        return $"Independent {fallbackKind}";
    }

    [GeneratedRegex(@"\b(?:Priority|Prio)\b\s*[:=]?\s*(?:[*_`~\[\(]+\s*)*\bP[0-4]\b(?:\s*[*_`~\]\)]+)*", RegexOptions.IgnoreCase)]
    private static partial Regex PriorityQualifierRegex();

    [GeneratedRegex(@"\bSol\b", RegexOptions.IgnoreCase)]
    private static partial Regex SolTokenRegex();

    [GeneratedRegex(@"\b(Architect|Systems|Creative|Builder|P[1-4])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileCodeRegex();
}
