namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Canonical workspace identifiers, GitHub repositories, and checkout folder names for the product family
/// (MOBAflow · MONEYflow · AGENTSflow · Civitas), plus legacy aliases from the AGENTSflow (#69) and MONEYflow
/// (MONEYflow #2) renames (<c>mobadev</c>/<c>aiswarmx</c> -> <c>agentsflow</c>, <c>sentix</c> -> <c>moneyflow</c>)
/// so messages, locks, project state, browser storage, and local checkouts never split across aliases.
/// </summary>
public static class WorkspaceIdAliases
{
    public const string MobaFlow = "mobaflow";
    public const string AgentsFlow = "agentsflow";
    public const string MoneyFlow = "moneyflow";
    public const string Civitas = "civitas";
    public const string Nucleora = "nucleora";

    /// <summary>Maximum number of legacy aliases per canonical workspace ID.</summary>
    public const int MaxLegacyAliasCount = 2;

    private static readonly Dictionary<string, string> LegacyToCanonical = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mobadev"] = AgentsFlow,
        ["aiswarmx"] = AgentsFlow,
        ["sentix"] = MoneyFlow,
    };

    private static readonly Dictionary<string, string[]> CanonicalToLegacy = LegacyToCanonical
        .GroupBy(pair => pair.Value, StringComparer.Ordinal)
        .ToDictionary(
            group => group.Key,
            group => group.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

    private static readonly Dictionary<string, string> LegacyGitHubRepositories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ahuelsmann/MOBAdev"] = "ahuelsmann/AGENTSflow",
        ["ahuelsmann/AISwarmX"] = "ahuelsmann/AGENTSflow",
        ["ahuelsmann/SentiX"] = "ahuelsmann/MONEYflow",
    };

    private static readonly Dictionary<string, string[]> LegacyCheckoutFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AGENTSflow"] = ["MOBAdev", "AiSwarmX"],
        ["MONEYflow"] = ["SentiX"],
    };

    /// <summary>All current and legacy sibling checkout folder names used to recognize a repos root.</summary>
    public static IReadOnlyList<string> KnownCheckoutFolderNames { get; } =
        ["MOBAflow", "AGENTSflow", "MONEYflow", "Civitas", "Nucleora", "MOBAdev", "AiSwarmX", "SentiX"];

    /// <summary>
    /// Returns the canonical lower-case workspace ID for a trimmed, lower-cased identifier; unknown IDs are returned unchanged.
    /// </summary>
    public static string Canonicalize(string normalizedWorkspaceId)
    {
        ArgumentNullException.ThrowIfNull(normalizedWorkspaceId);
        return LegacyToCanonical.TryGetValue(normalizedWorkspaceId, out var canonical) ? canonical : normalizedWorkspaceId;
    }

    /// <summary>
    /// Returns the trimmed, lower-case canonical workspace ID (legacy aliases mapped), or <see cref="string.Empty"/>
    /// for a null or whitespace input.
    /// </summary>
    public static string Normalize(string? workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            return string.Empty;
        }

        return Canonicalize(workspaceId.Trim().ToLowerInvariant());
    }

    /// <summary>
    /// Returns the canonical ID followed by all legacy aliases that resolve to the same canonical ID.
    /// </summary>
    public static IReadOnlyList<string> GetAliasGroup(string normalizedWorkspaceId)
    {
        var canonical = Canonicalize(normalizedWorkspaceId);
        return CanonicalToLegacy.TryGetValue(canonical, out var legacy)
            ? [canonical, .. legacy]
            : [canonical];
    }

    /// <summary>
    /// Returns <c>true</c> when both identifiers resolve to the same canonical workspace ID (case-insensitive).
    /// </summary>
    public static bool AreEquivalent(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return string.Equals(
            Canonicalize(a.Trim().ToLowerInvariant()),
            Canonicalize(b.Trim().ToLowerInvariant()),
            StringComparison.Ordinal);
    }

    /// <summary>True when <paramref name="workspaceId"/> is <c>agentsflow</c> or one of its legacy aliases.</summary>
    public static bool IsAgentsFlow(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), AgentsFlow, StringComparison.Ordinal);

    /// <summary>True when <paramref name="workspaceId"/> is <c>moneyflow</c> or its legacy alias.</summary>
    public static bool IsMoneyFlow(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), MoneyFlow, StringComparison.Ordinal);

    /// <summary>True when <paramref name="workspaceId"/> is <c>civitas</c> (case-insensitive, trimmed).</summary>
    public static bool IsCivitas(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), Civitas, StringComparison.Ordinal);

    /// <summary>True when <paramref name="workspaceId"/> is <c>nucleora</c> (case-insensitive, trimmed).</summary>
    public static bool IsNucleora(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), Nucleora, StringComparison.Ordinal);

    /// <summary>Maps a legacy <c>owner/repo</c> slug to its renamed repository; other values are returned unchanged.</summary>
    public static string MapGitHubRepository(string githubRepository)
    {
        ArgumentNullException.ThrowIfNull(githubRepository);
        return LegacyGitHubRepositories.TryGetValue(githubRepository.Trim(), out var renamed)
            ? renamed
            : githubRepository;
    }

    /// <summary>
    /// Returns the legacy checkout folder names for a renamed repository folder (for example <c>AGENTSflow</c> ->
    /// <c>MOBAdev</c>, <c>AiSwarmX</c>), or an empty list.
    /// </summary>
    public static IReadOnlyList<string> GetLegacyCheckoutFolderNames(string folderName)
    {
        ArgumentNullException.ThrowIfNull(folderName);
        return LegacyCheckoutFolderNames.TryGetValue(folderName, out var legacy) ? legacy : [];
    }
}
