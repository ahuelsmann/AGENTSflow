namespace AGENTSflow.Dashboard.Api.Configuration;

/// <summary>
/// Canonical workspace ids, GitHub repositories and checkout folder names of the product family
/// (MOBAflow · MONEYflow · AGENTSflow · Civitas), plus the deprecated aliases from before the AGENTSflow #69 rename
/// (<c>mobadev</c>/<c>aiswarmx</c> -> <c>agentsflow</c>, <c>sentix</c> -> <c>moneyflow</c>) so existing bus rows,
/// browser storage and local checkouts keep resolving.
/// </summary>
public static class WorkspaceIdAliases
{
    public const string MobaFlow = "mobaflow";
    public const string AgentsFlow = "agentsflow";
    public const string MoneyFlow = "moneyflow";
    public const string Civitas = "civitas";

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

    /// <summary>
    /// Returns the trimmed, lower-case canonical workspace id (legacy aliases mapped), or <see cref="string.Empty"/>
    /// for a null/whitespace input.
    /// </summary>
    public static string Normalize(string? workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            return string.Empty;
        }

        // Single source of truth shared with SwarmBus storage and lock matching (AGENTSflow #69).
        return SwarmBus.Core.Contracts.WorkspaceIdAliases.Canonicalize(workspaceId.Trim().ToLowerInvariant());
    }

    /// <summary>
    /// True when both identifiers resolve to the same canonical workspace id (legacy aliases mapped, case-insensitive).
    /// </summary>
    public static bool AreEquivalent(string? a, string? b) =>
        SwarmBus.Core.Contracts.WorkspaceIdAliases.AreEquivalent(a, b);

    /// <summary>True when <paramref name="workspaceId"/> is <c>agentsflow</c> or one of its legacy aliases.</summary>
    public static bool IsAgentsFlow(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), AgentsFlow, StringComparison.Ordinal);

    /// <summary>True when <paramref name="workspaceId"/> is <c>moneyflow</c> or its legacy alias.</summary>
    public static bool IsMoneyFlow(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), MoneyFlow, StringComparison.Ordinal);

    /// <summary>True when <paramref name="workspaceId"/> is <c>civitas</c> (case-insensitive, trimmed).</summary>
    public static bool IsCivitas(string? workspaceId) =>
        string.Equals(Normalize(workspaceId), Civitas, StringComparison.Ordinal);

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

    /// <summary>All current and legacy sibling checkout folder names used to recognize a repos root.</summary>
    public static IReadOnlyList<string> KnownCheckoutFolderNames { get; } =
        ["MOBAflow", "AGENTSflow", "MONEYflow", "Civitas", "MOBAdev", "AiSwarmX", "SentiX"];
}
