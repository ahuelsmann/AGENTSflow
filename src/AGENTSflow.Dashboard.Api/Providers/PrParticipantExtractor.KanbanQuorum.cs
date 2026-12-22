using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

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

    private static TaskParticipantInfo BuildQuorumParticipant(
        string defaultTool,
        string outerText,
        string partText,
        bool isWriter)
    {
        var combined = $"{outerText} {partText}".Trim();
        var profileMatch = MatchProfileCode(partText);
        if (!profileMatch.Success)
        {
            profileMatch = MatchProfileCode(combined);
        }

        var partTool = ResolveToolName(partText);
        var tool = !string.Equals(partTool, "Unknown", StringComparison.Ordinal) ? partTool : defaultTool;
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
            ? SwarmRoleCatalog.NormalizeRoleOrSelf(profileMatch.Groups[1].Value)
            : tool switch
            {
                "ChatGPT Codex" => SwarmRoleCatalog.Systems,
                "Antigravity" => SwarmRoleCatalog.Creative,
                "External Advisory" => "EXT",
                "Maintainer" => "HUMAN",
                "Claude Code" => SwarmRoleCatalog.Architect,
                _ => "Unknown"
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
        else if (TryResolveExplicitModelIdentity(partText, defaultTool, out var explicitModel, out var resolvedModelTool) ||
                 TryResolveExplicitModelIdentity(outerText, defaultTool, out explicitModel, out resolvedModelTool))
        {
            model = explicitModel;
            tool = resolvedModelTool;
        }
        else if (profileMatch.Success && profileMatch.Groups[1].Value is ['P' or 'p', ..])
        {
            if (partText.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                model = "Gemini 4 Neon";
                tool = "Antigravity";
            }
            else
            {
                model = (tool, profile) switch
                {
                    ("ChatGPT Codex", _) => "GPT-6.2 Sol",
                    (_, SwarmRoleCatalog.Architect) => RecordedClaudeModel.Opus,
                    ("Antigravity", SwarmRoleCatalog.Builder) => "Gemini 4 Hydrogen",
                    (_, SwarmRoleCatalog.Builder) => RecordedClaudeModel.Sonnet,
                    _ => "Gemini 4 Neon"
                };
            }
        }
        else
        {
            // Model-family decoupled canonical role without explicit model token: preserve Unknown identity.
            model = "Unknown Model";
        }

        string role;
        string agent;
        if (isWriter)
        {
            role = "Writer";
            agent = ResolveDecoupledAgentName(tool, model, partText, "Writer");
        }
        else if (profile == SwarmRoleCatalog.Architect)
        {
            role = "Final Reviewer (Quorum)";
            agent = ResolveDecoupledAgentName(tool, model, partText, "Reviewer");
        }
        else if (profile == SwarmRoleCatalog.Systems)
        {
            role = "Quorum TD / Companion";
            agent = ResolveDecoupledAgentName(tool, model, partText, "Companion");
        }
        else if (profile == SwarmRoleCatalog.Builder)
        {
            role = "Builder Slice Swarm";
            agent = ResolveDecoupledAgentName(tool, model, partText, "Builder");
        }
        else
        {
            role = "Creative UI/UX & Docs Swarm";
            agent = ResolveDecoupledAgentName(tool, model, partText, "Specialist");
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
        var profileMatch = MatchProfileCode(writerText);
        var isLegacyProfileCode = profileMatch.Success && profileMatch.Groups[1].Value is ['P' or 'p', ..];
        var hintTool = ResolveWriterHostTool(writerText, branch);
        var hasExplicitModel = TryResolveExplicitModelIdentity(writerText, hintTool, out var explicitModel, out var explicitTool);

        var tool = hasExplicitModel ? explicitTool : hintTool;
        var profile = profileMatch.Success
            ? SwarmRoleCatalog.NormalizeRoleOrSelf(profileMatch.Groups[1].Value)
            : tool switch
            {
                "ChatGPT Codex" => SwarmRoleCatalog.Systems,
                "Antigravity" => SwarmRoleCatalog.Creative,
                "Claude Code" => SwarmRoleCatalog.Architect,
                _ => "Unknown"
            };

        // Preserve Unknown Model when canonical writers omit an explicit model token (even on claude/codex branches).
        var model = hasExplicitModel
            ? explicitModel
            : isLegacyProfileCode
                ? (tool, profile) switch
                {
                    ("Claude Code", SwarmRoleCatalog.Builder) => RecordedClaudeModel.Sonnet,
                    ("Claude Code", _) => RecordedClaudeModel.Opus,
                    ("ChatGPT Codex", _) => "GPT-6 Astra",
                    ("Antigravity", SwarmRoleCatalog.Builder) => "Gemini 4 Hydrogen",
                    ("Antigravity", _) => "Gemini 4 Neon",
                    _ => "Unknown Model"
                }
                : "Unknown Model";

        var agent = ResolveDecoupledAgentName(tool, model, writerText, "Writer");
        return new TaskParticipantInfo(
            Agent: agent,
            Tool: tool,
            Role: "Writer",
            Profile: profile,
            Model: model,
            Status: status,
            EvidenceSource: evidenceSource);
    }

    private static string ResolveWriterHostTool(string writerText, string branch)
    {
        if (writerText.Contains("Antigravity", StringComparison.OrdinalIgnoreCase) ||
            branch.StartsWith("antigravity/", StringComparison.OrdinalIgnoreCase))
        {
            return "Antigravity";
        }

        if (writerText.Contains("Codex", StringComparison.OrdinalIgnoreCase) ||
            writerText.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
            branch.StartsWith("codex/", StringComparison.OrdinalIgnoreCase))
        {
            return "ChatGPT Codex";
        }

        if (writerText.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
            branch.StartsWith("claude/", StringComparison.OrdinalIgnoreCase))
        {
            return "Claude Code";
        }

        var fromToken = ResolveToolName(writerText);
        return fromToken;
    }
}
