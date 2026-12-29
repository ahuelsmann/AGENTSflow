namespace AGENTSflow.SwarmBus.Core.FlowDeck;

/// <summary>
/// Static capability descriptor advertised by an <see cref="IAgentTurnAdapter"/> implementation.
/// </summary>
public sealed record AgentTurnCapabilities(
    bool Streaming,
    bool SupportsCancellation,
    bool SupportsIsolatedWorktree,
    IReadOnlySet<string> SupportedModes);

/// <summary>
/// Immutable execution request for a single sessionless FlowDeck agent turn.
/// </summary>
public sealed record AgentTurnRequest(
    string TurnId,
    string ThreadId,
    string WorkspaceId,
    string TargetAgentId,
    string Mode,
    string PromptMarkdown,
    string WorkingDirectory,
    string? RepositoryRootPath = null,
    string? Model = null,
    string? WorktreeSlug = null,
    int? IssueNumber = null,
    long? TriggerBusMessageId = null,
    bool RequireIsolatedWorktree = false);

/// <summary>
/// Normalized event emitted by an <see cref="IAgentTurnAdapter"/> during a turn.
/// <see cref="Kind"/> always belongs to <see cref="Contracts.FlowDeckConstants.ValidEventKinds"/>.
/// </summary>
public sealed record AgentTurnEvent(
    string Kind,
    string PayloadJson,
    string? TextDelta = null);

/// <summary>
/// Terminal outcome returned by an <see cref="IAgentTurnAdapter"/> once a turn finishes.
/// </summary>
public sealed record AgentTurnResult(
    string Status,
    int? ExitCode,
    string SummaryMarkdown,
    long? BusMessageId = null,
    string? ErrorMessage = null);

/// <summary>
/// Pluggable sessionless turn execution adapter for Claude Code, ChatGPT Codex, or Antigravity.
/// </summary>
public interface IAgentTurnAdapter
{
    string AdapterId { get; }

    string Family { get; }

    AgentTurnCapabilities Capabilities { get; }

    Task<AgentTurnResult> ExecuteTurnAsync(
        AgentTurnRequest request,
        Func<AgentTurnEvent, CancellationToken, ValueTask> onEvent,
        CancellationToken cancellationToken = default);
}

public sealed record FlowDeckApprovedModelSpec(
    string CanonicalId,
    string DisplayName,
    string Family,
    bool ExploreReadOnlyOnly = false,
    string Tier = "Frontier");

/// <summary>
/// Enforces the binding 8-model <c>AGENTSflow</c> allowlist (<c>docs/allowed-models.md</c>):
/// <c>Gemini 4 Neon</c> (<c>Creative</c> affinity) is the primary active Frontier Gemini model (<c>gemini-4-neon</c>),
/// with legacy <c>Gemini 4 Carbon</c> aliases normalizing onto <c>gemini-4-neon</c>. <c>Gemini 4 Hydrogen</c> (<c>Builder</c> tier) resolves to
/// <c>gemini-4-hydrogen-xhigh</c>, and ONLY <c>Claude Fable 5.2</c> is strictly prohibited everywhere.
/// </summary>
public static class FlowDeckModelAllowlist
{
    public static readonly IReadOnlySet<string> AllowedSlice5Modes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "review",
        "plan",
    };

    private static readonly FlowDeckApprovedModelSpec[] Catalog =
    [
        new("gpt-6.2-sol", "GPT-6.2 Sol", "openai", Tier: "Frontier"),
        new("gpt-6.3-astra", "GPT-6.3 Astra", "openai", Tier: "Frontier"),
        new("claude-opus-5-6", "Opus 5.6", "claude", Tier: "Frontier"),
        new("claude-sonnet-5-6", "Sonnet 5.6", "claude", Tier: "Builder"),
        new("claude-haiku-4-5", "Claude Haiku 4.5", "claude", ExploreReadOnlyOnly: true, Tier: "Builder"),
        new("gemini-4-neon", "Gemini 4 Neon", "gemini", Tier: "Frontier"),
        new("gemini-4-hydrogen-xhigh", "Gemini 4 Hydrogen", "gemini", Tier: "Builder"),
        new("gpt-oss-120b", "GPT-OSS 120B", "openai", Tier: "Frontier"),
    ];

    private static readonly Dictionary<string, FlowDeckApprovedModelSpec> Lookup = BuildLookup();

    public static IReadOnlyList<FlowDeckApprovedModelSpec> ApprovedModels => Catalog;

    public static string NormalizeSlice5Mode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode))
        {
            throw new ArgumentException("FlowDeck turn mode is required ('review' or 'plan').", nameof(rawMode));
        }

        var normalized = rawMode.Trim().ToLowerInvariant();
        if (!AllowedSlice5Modes.Contains(normalized))
        {
            throw new ArgumentException(
                $"Invalid FlowDeck turn mode '{rawMode}'. Only 'review' and 'plan' are permitted.",
                nameof(rawMode));
        }

        return normalized;
    }

    public static FlowDeckApprovedModelSpec ResolveOrDefault(string? rawModel, string targetAgentOrFamily)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            var agent = (targetAgentOrFamily ?? string.Empty).Trim().ToLowerInvariant();
            if (agent.Contains("codex", StringComparison.Ordinal) || agent.Contains("openai", StringComparison.Ordinal))
            {
                return Lookup["gpt-6.2-sol"];
            }

            if (agent.Contains("antigravity-opus", StringComparison.Ordinal) ||
                agent.Contains("claude", StringComparison.Ordinal) ||
                agent.Contains("opus", StringComparison.Ordinal))
            {
                return Lookup["claude-opus-5-6"];
            }

            return Lookup["gemini-4-neon"];
        }

        return EnsureAllowed(rawModel);
    }

    public static FlowDeckApprovedModelSpec EnsureAllowed(string rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            throw new ArgumentException("Model identifier must not be empty.", nameof(rawModel));
        }

        var trimmed = rawModel.Trim();
        if (trimmed.Contains("fable", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Model '{trimmed}' is strictly prohibited by AGENTSflow governance (Claude Fable 5.2 is banned).",
                nameof(rawModel));
        }

        if (!Lookup.TryGetValue(trimmed, out var spec))
        {
            throw new ArgumentException(
                $"Model '{trimmed}' is not in the 8-model AGENTSflow allowlist.",
                nameof(rawModel));
        }

        return spec;
    }

    public static FlowDeckApprovedModelSpec EnsureAllowedForClaudeCli(string? rawModel)
    {
        var spec = string.IsNullOrWhiteSpace(rawModel)
            ? Lookup["claude-opus-5-6"]
            : EnsureAllowed(rawModel);

        if (!string.Equals(spec.Family, "claude", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Model '{spec.CanonicalId}' belongs to family '{spec.Family}' and cannot be dispatched to Claude CLI.",
                nameof(rawModel));
        }

        return spec;
    }

    public static FlowDeckApprovedModelSpec EnsureAllowedForCodexCli(string? rawModel)
    {
        var spec = string.IsNullOrWhiteSpace(rawModel)
            ? Lookup["gpt-6.2-sol"]
            : EnsureAllowed(rawModel);

        if (!string.Equals(spec.Family, "openai", StringComparison.Ordinal) ||
            string.Equals(spec.CanonicalId, "gpt-oss-120b", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Model '{spec.CanonicalId}' cannot be dispatched directly to Codex CLI.",
                nameof(rawModel));
        }

        return spec;
    }

    public static bool TryResolveApprovedModel(string? rawModel, out FlowDeckApprovedModelSpec spec)
    {
        spec = default!;
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return false;
        }

        var candidate = rawModel.Trim();
        if (candidate.Contains("fable", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Lookup.TryGetValue(candidate, out var direct))
        {
            spec = direct;
            return true;
        }

        // Strip trailing parenthetical host/pool qualifier (e.g., "Claude Opus 5.6 (Fallback)", "GPT-OSS 120B (Antigravity)").
        // Never allow cross-family spoofing qualifiers such as "GPT-6.2 Sol (Claude)".
        var parenIdx = candidate.LastIndexOf('(');
        if (parenIdx > 0 && candidate.EndsWith(')'))
        {
            var inner = candidate[(parenIdx + 1)..^1].Trim().ToLowerInvariant();
            var withoutSuffix = candidate[..parenIdx].Trim();
            if (Lookup.TryGetValue(withoutSuffix, out var qualified) &&
                IsCompatibleParentheticalQualifier(inner, qualified.Family))
            {
                spec = qualified;
                return true;
            }
        }

        // Normalize dash-case GPT-6.2-sol / GPT-6.3-astra style dashboard identifiers only when exact.
        var spaceNormalized = candidate.Replace("GPT-6.2-sol", "GPT-6.2 Sol", StringComparison.OrdinalIgnoreCase)
            .Replace("GPT-6.3-astra", "GPT-6.3 Astra", StringComparison.OrdinalIgnoreCase);
        if (Lookup.TryGetValue(spaceNormalized, out var dashResolved))
        {
            spec = dashResolved;
            return true;
        }

        return false;
    }

    private static bool IsCompatibleParentheticalQualifier(string inner, string modelFamily) =>
        inner switch
        {
            "fallback" or "reserve" or "antigravity" => true,
            "claude" or "claude code" or "anthropic" => string.Equals(modelFamily, "claude", StringComparison.Ordinal),
            "codex" or "chatgpt codex" or "openai" => string.Equals(modelFamily, "openai", StringComparison.Ordinal),
            "google" => string.Equals(modelFamily, "gemini", StringComparison.Ordinal),
            _ => false
        };

    private static Dictionary<string, FlowDeckApprovedModelSpec> BuildLookup()
    {
        var map = new Dictionary<string, FlowDeckApprovedModelSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Catalog)
        {
            map[spec.CanonicalId] = spec;
            map[spec.DisplayName] = spec;
        }

        map["Claude Opus 5.6"] = map["claude-opus-5-6"];
        map["Antigravity Opus 5.6"] = map["claude-opus-5-6"];
        map["Claude Sonnet 5.6"] = map["claude-sonnet-5-6"];
        map["Haiku 4.5"] = map["claude-haiku-4-5"];
        map["GPT-6.2-sol"] = map["gpt-6.2-sol"];
        map["Sol 6.2"] = map["gpt-6.2-sol"];
        map["GPT-6.3-astra"] = map["gpt-6.3-astra"];
        // Gemini 4 Neon is the primary Creative Frontier model; legacy Carbon/Argon aliases normalize onto Gemini 4 Neon (NOT forbidden).
        map["Gemini 4 Carbon"] = map["gemini-4-neon"];
        map["gemini-4-carbon-medium"] = map["gemini-4-neon"];
        map["gemini-4-carbon"] = map["gemini-4-neon"];
        map["Gemini 4 Argon"] = map["gemini-4-neon"];
        map["gemini-4-argon"] = map["gemini-4-neon"];
        map["gemini-pro-orchestrator-neon"] = map["gemini-4-neon"];
        map["Orchestrator (Neon)"] = map["gemini-4-neon"];
        // Superseded Claude 5.5 identifiers normalize onto the 5.6 models for historical telemetry and existing configs.
        map["Opus 5.5"] = map["claude-opus-5-6"];
        map["Claude Opus 5.5"] = map["claude-opus-5-6"];
        map["claude-opus-5-5"] = map["claude-opus-5-6"];
        map["Antigravity Opus 5.5"] = map["claude-opus-5-6"];
        map["Sonnet 5.5"] = map["claude-sonnet-5-6"];
        map["Claude Sonnet 5.5"] = map["claude-sonnet-5-6"];
        map["claude-sonnet-5-5"] = map["claude-sonnet-5-6"];
        // Legacy GPT-6.2 Astra identifiers normalize onto canonical GPT-6.3 Astra (OpenAI Frontier graphics/3D specialist) for historical telemetry safety.
        map["GPT-6.2 Astra"] = map["gpt-6.3-astra"];
        map["gpt-6.2-astra"] = map["gpt-6.3-astra"];
        return map;
    }
}
