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
    bool ExploreReadOnlyOnly = false);

/// <summary>
/// Enforces the binding 8-model <c>AGENTSflow</c> allowlist (<c>docs/allowed-models.md</c>):
/// <c>Gemini 4 Carbon</c> (<c>P3</c>) and its permitted <c>P3</c> Orchestrator alias <c>Gemini 4 Neon</c>
/// resolve to <c>gemini-4-carbon-medium</c>, <c>Gemini 4 Hydrogen</c> (<c>P4</c>) resolves to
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
        new("gpt-6.2-sol", "GPT-6.2 Sol", "openai"),
        new("gpt-6.3-astra", "GPT-6.3 Astra", "openai"),
        new("claude-opus-5-5", "Opus 5.5", "claude"),
        new("claude-sonnet-5-5", "Sonnet 5.5", "claude"),
        new("claude-haiku-4-5", "Claude Haiku 4.5", "claude", ExploreReadOnlyOnly: true),
        new("gemini-4-carbon-medium", "Gemini 4 Carbon", "gemini"),
        new("gemini-4-hydrogen-xhigh", "Gemini 4 Hydrogen", "gemini"),
        new("gpt-oss-120b", "GPT-OSS 120B", "openai"),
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
                return Lookup["claude-opus-5-5"];
            }

            return Lookup["gemini-4-carbon-medium"];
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
            ? Lookup["claude-opus-5-5"]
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

    private static Dictionary<string, FlowDeckApprovedModelSpec> BuildLookup()
    {
        var map = new Dictionary<string, FlowDeckApprovedModelSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Catalog)
        {
            map[spec.CanonicalId] = spec;
            map[spec.DisplayName] = spec;
        }

        map["Claude Opus 5.5"] = map["claude-opus-5-5"];
        map["Claude Sonnet 5.5"] = map["claude-sonnet-5-5"];
        map["Haiku 4.5"] = map["claude-haiku-4-5"];
        // Gemini 4 Neon is a permitted/active P3 Frontier Orchestrator alias normalized onto Gemini 4 Carbon (NOT forbidden).
        map["Gemini 4 Neon"] = map["gemini-4-carbon-medium"];
        map["gemini-4-neon"] = map["gemini-4-carbon-medium"];
        map["gemini-pro-orchestrator-neon"] = map["gemini-4-carbon-medium"];
        map["Orchestrator (Neon)"] = map["gemini-4-carbon-medium"];
        // Legacy GPT-6.2 Astra identifiers normalize onto canonical GPT-6.3 Astra for historical telemetry safety.
        map["GPT-6.2 Astra"] = map["gpt-6.3-astra"];
        map["gpt-6.2-astra"] = map["gpt-6.3-astra"];
        return map;
    }
}
