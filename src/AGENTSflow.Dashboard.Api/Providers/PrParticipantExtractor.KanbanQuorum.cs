using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public static partial class PrParticipantExtractor
{
    public static TaskParticipantInfo? TryParseKanbanWriter(string? writerField) =>
        ParseKanbanParticipants(writerField).FirstOrDefault();

    public static IReadOnlyList<TaskParticipantInfo> ParseKanbanParticipants(string? writerField)
    {
        if (string.IsNullOrWhiteSpace(writerField))
        {
            return [];
        }

        var trimmed = writerField.Trim();
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("-", StringComparison.Ordinal) ||
            trimmed.Equals("—", StringComparison.Ordinal) ||
            trimmed.Equals("n/a", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("tbd", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        if (trimmed.StartsWith("Quorum:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["Quorum:".Length..].Trim();
        }

        var segments = SplitTopLevelPlus(trimmed);
        if (segments.Count == 1 && !trimmed.Contains('+'))
        {
            return
            [
                BuildWriterParticipant(
                    trimmed,
                    branch: string.Empty,
                    status: "Assigned",
                    evidenceSource: "Kanban Writer")
            ];
        }

        var results = new List<TaskParticipantInfo>();
        for (var i = 0; i < segments.Count; i++)
        {
            foreach (var item in ExpandQuorumSegment(segments[i], isPrimarySegment: i == 0))
            {
                if (!results.Any(r => r.Tool == item.Tool && r.Profile == item.Profile && r.Model == item.Model))
                {
                    results.Add(item);
                }
            }
        }

        return results.Count > 0
            ? results
            :
            [
                BuildWriterParticipant(
                    trimmed,
                    branch: string.Empty,
                    status: "Assigned",
                    evidenceSource: "Kanban Writer")
            ];
    }

    private static List<string> SplitTopLevelPlus(string text)
    {
        var list = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')' && depth > 0)
            {
                depth--;
            }
            else if (ch == '+' && depth == 0)
            {
                var part = text[start..i].Trim();
                if (!string.IsNullOrWhiteSpace(part))
                {
                    list.Add(part);
                }

                start = i + 1;
            }
        }

        var tail = text[start..].Trim();
        if (!string.IsNullOrWhiteSpace(tail))
        {
            list.Add(tail);
        }

        return list;
    }

    private static IEnumerable<TaskParticipantInfo> ExpandQuorumSegment(string segment, bool isPrimarySegment)
    {
        var openIdx = segment.IndexOf('(');
        var closeIdx = segment.LastIndexOf(')');
        string outerToolText;
        List<string> innerParts;

        if (openIdx >= 0 && closeIdx > openIdx)
        {
            outerToolText = segment[..openIdx].Trim();
            var inner = segment[(openIdx + 1)..closeIdx].Trim();
            innerParts = inner
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }
        else
        {
            outerToolText = segment;
            innerParts = [segment];
        }

        var defaultTool = ResolveToolName(outerToolText);
        for (var i = 0; i < innerParts.Count; i++)
        {
            var part = innerParts[i];
            var isWriter = isPrimarySegment && i == 0;
            yield return BuildQuorumParticipant(defaultTool, outerToolText, part, isWriter);
        }
    }

    private static string ResolveToolName(string text)
    {
        if (text.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("GPT-6", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sol", StringComparison.OrdinalIgnoreCase))
        {
            return "ChatGPT Codex";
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

        if (text.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Opus", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sonnet", StringComparison.OrdinalIgnoreCase))
        {
            return "Claude Code";
        }

        return "Antigravity";
    }

    private static TaskParticipantInfo BuildQuorumParticipant(
        string defaultTool,
        string outerText,
        string partText,
        bool isWriter)
    {
        var combined = $"{outerText} {partText}".Trim();
        var profileMatch = ProfileCodeRegex().Match(partText);
        if (!profileMatch.Success)
        {
            profileMatch = ProfileCodeRegex().Match(combined);
        }

        var tool = defaultTool;
        if (partText.Contains("Miko", StringComparison.OrdinalIgnoreCase) ||
            partText.Contains("External Advisory", StringComparison.OrdinalIgnoreCase))
        {
            tool = "External Advisory";
        }
        else if (partText.Contains("Maintainer", StringComparison.OrdinalIgnoreCase) ||
                 partText.Contains("Human", StringComparison.OrdinalIgnoreCase))
        {
            tool = "Maintainer";
        }

        var profile = profileMatch.Success
            ? profileMatch.Groups[1].Value.ToUpperInvariant()
            : tool switch
            {
                "ChatGPT Codex" => "P2",
                "Antigravity" => "P3",
                "External Advisory" => "EXT",
                "Maintainer" => "HUMAN",
                _ => "P1"
            };

        string model;
        if (tool == "External Advisory")
        {
            model = "Miko (External Advisory)";
        }
        else if (tool == "Maintainer")
        {
            model = "Maintainer";
        }
        else if (partText.Contains("Opus 5.5", StringComparison.OrdinalIgnoreCase) ||
                 (profile == "P1" && partText.Contains("Opus", StringComparison.OrdinalIgnoreCase)))
        {
            model = "Claude Opus 5.5";
        }
        else if (partText.Contains("Sonnet 5.5", StringComparison.OrdinalIgnoreCase) ||
                 partText.Contains("Sonnet", StringComparison.OrdinalIgnoreCase))
        {
            model = "Claude Sonnet 5.5";
        }
        else if (partText.Contains("GPT-6.2 Sol", StringComparison.OrdinalIgnoreCase) ||
                 partText.Contains("Sol 6.2", StringComparison.OrdinalIgnoreCase) ||
                 partText.Contains("Sol", StringComparison.OrdinalIgnoreCase))
        {
            model = "GPT-6.2 Sol";
        }
        else if (partText.Contains("Astra", StringComparison.OrdinalIgnoreCase))
        {
            model = "GPT-6 Astra";
        }
        else if (partText.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase))
        {
            model = "GPT-OSS 120B";
        }
        else if (partText.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Hydrogen";
        }
        else if (partText.Contains("Neon", StringComparison.OrdinalIgnoreCase))
        {
            model = "Orchestrator (Neon)";
        }
        else if (partText.Contains("Argon", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Argon";
        }
        else if (partText.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
                 partText.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
        {
            model = "Gemini 4 Carbon";
        }
        else
        {
            model = (tool, profile) switch
            {
                ("ChatGPT Codex", _) => "GPT-6.2 Sol",
                (_, "P1") => "Claude Opus 5.5",
                ("Antigravity", "P4") => "Gemini 4 Hydrogen",
                (_, "P4") => "Claude Sonnet 5.5",
                _ => "Gemini 4 Carbon"
            };
        }

        string role;
        string agent;
        if (isWriter)
        {
            role = "Writer";
            agent = tool switch
            {
                "ChatGPT Codex" => "Codex Writer",
                "Antigravity" => partText.Contains("Head of UI/UX", StringComparison.OrdinalIgnoreCase)
                    ? "Head of UI/UX"
                    : partText.Contains("Head of MOBAnews", StringComparison.OrdinalIgnoreCase)
                        ? "Head of MOBAnews"
                        : "Antigravity Writer",
                _ => "Claude Writer"
            };
        }
        else if (profile == "P1")
        {
            role = "Final Reviewer (Quorum)";
            agent = tool == "Antigravity" ? "Opus 5.5 (Antigravity)" : "Fresh Claude Reviewer";
        }
        else if (profile == "P2")
        {
            role = "Quorum TD / Companion";
            agent = "Codex (GPT-6.2 Sol)";
        }
        else if (profile == "P4")
        {
            role = "Fast Slice Swarm";
            agent = tool == "Antigravity" ? "Sonnet 5.5 (Antigravity)" : "Fast Slice Builder";
        }
        else
        {
            role = "UI/UX & Docs Swarm";
            agent = partText.Contains("Head of UI/UX", StringComparison.OrdinalIgnoreCase)
                ? "Head of UI/UX"
                : "Antigravity Specialist";
        }

        return new TaskParticipantInfo(
            Agent: agent,
            Tool: tool,
            Role: role,
            Profile: profile,
            Model: model,
            Status: "Assigned",
            EvidenceSource: "Kanban Quorum");
    }

    private static TaskParticipantInfo BuildWriterParticipant(
        string writerText,
        string branch,
        string status,
        string evidenceSource)
    {
        var profileMatch = ProfileCodeRegex().Match(writerText);

        string tool;
        string agent;
        if (writerText.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
            writerText.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
            writerText.Contains("Sol", StringComparison.OrdinalIgnoreCase) ||
            branch.StartsWith("codex/", StringComparison.OrdinalIgnoreCase))
        {
            tool = "ChatGPT Codex";
            agent = "Codex Writer";
        }
        else if (writerText.Contains("Antigravity", StringComparison.OrdinalIgnoreCase) ||
                 writerText.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
                 writerText.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase) ||
                 writerText.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
                 writerText.Contains("Neon", StringComparison.OrdinalIgnoreCase) ||
                 branch.StartsWith("antigravity/", StringComparison.OrdinalIgnoreCase))
        {
            tool = "Antigravity";
            agent = "Antigravity Writer";
        }
        else
        {
            tool = "Claude Code";
            agent = "Claude Writer";
        }

        var profile = profileMatch.Success
            ? profileMatch.Groups[1].Value.ToUpperInvariant()
            : tool switch
            {
                "ChatGPT Codex" => "P2",
                "Antigravity" => "P3",
                _ => "P1"
            };

        var model = (tool, profile) switch
        {
            ("Claude Code", "P4") => "Claude Sonnet 5.5",
            ("Claude Code", _) => "Claude Opus 5.5",
            ("ChatGPT Codex", _) => "GPT-6 Astra",
            ("Antigravity", "P4") => "Gemini 4 Hydrogen",
            _ => "Gemini 4 Argon"
        };

        return new TaskParticipantInfo(
            Agent: agent,
            Tool: tool,
            Role: "Writer",
            Profile: profile,
            Model: model,
            Status: status,
            EvidenceSource: evidenceSource);
    }

    [GeneratedRegex(@"\b(P[1-4])\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileCodeRegex();
}
