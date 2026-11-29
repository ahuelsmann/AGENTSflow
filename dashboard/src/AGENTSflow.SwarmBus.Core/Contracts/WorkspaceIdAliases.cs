namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Canonical workspace identifiers and their legacy aliases from the AGENTSflow (#69) and MONEYflow
/// (MONEYflow #2) renames. Legacy IDs (<c>mobadev</c>, <c>aiswarmx</c>, <c>sentix</c>) are mapped to the
/// canonical IDs (<c>agentsflow</c>, <c>moneyflow</c>) so that messages, locks and project state never
/// split across aliases.
/// </summary>
public static class WorkspaceIdAliases
{
    /// <summary>Maximum number of legacy aliases per canonical workspace ID.</summary>
    public const int MaxLegacyAliasCount = 2;

    private static readonly Dictionary<string, string> LegacyToCanonical = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mobadev"] = "agentsflow",
        ["aiswarmx"] = "agentsflow",
        ["sentix"] = "moneyflow",
    };

    private static readonly Dictionary<string, string[]> CanonicalToLegacy = LegacyToCanonical
        .GroupBy(pair => pair.Value, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

    /// <summary>
    /// Returns the canonical lower-case workspace ID for a trimmed, lower-cased identifier; unknown IDs are returned unchanged.
    /// </summary>
    public static string Canonicalize(string normalizedWorkspaceId)
    {
        ArgumentNullException.ThrowIfNull(normalizedWorkspaceId);
        return LegacyToCanonical.TryGetValue(normalizedWorkspaceId, out var canonical) ? canonical : normalizedWorkspaceId;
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
}
