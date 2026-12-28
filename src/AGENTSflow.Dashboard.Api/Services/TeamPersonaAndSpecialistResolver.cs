using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace AGENTSflow.Dashboard.Api.Services;

/// <summary>
/// Resolves optional <c>Dashboard:Personas</c> and <c>Dashboard:PausedWorkspaces</c> configuration entries
/// (strictly sanitized) and correlates parsed <c>[on-demand]</c> governance specialists against live active subagents.
/// </summary>
public static partial class TeamPersonaAndSpecialistResolver
{
    public const string PersonasSectionPath = "Dashboard:Personas";
    public const string PausedWorkspacesSectionPath = "Dashboard:PausedWorkspaces";

    private const int MaxDisplayNameLength = 80;
    private const int MaxSubtitleLength = 120;
    private const int MaxChannelLabelLength = 60;

    private static readonly HashSet<string> AllowedAccentColors = new(StringComparer.OrdinalIgnoreCase)
    {
        "crimson",
        "indigo",
        "violet",
        "teal",
        "amber",
        "emerald",
        "sky",
        "cyan",
        "orange",
        "blue"
    };

    /// <summary>
    /// Reads optional <c>Dashboard:Personas</c> entries from <paramref name="configuration"/>.
    /// Returns an empty list when unconfigured. All <c>ChannelUrl</c> values are strictly validated
    /// to <c>https://</c> only (with no embedded user info).
    /// </summary>
    public static IReadOnlyList<TeamPersonaConfig> LoadTeamPersonas(IConfiguration? configuration)
    {
        if (configuration is null)
        {
            return [];
        }

        var section = configuration.GetSection(PersonasSectionPath);
        if (!section.Exists())
        {
            return [];
        }

        var results = new List<TeamPersonaConfig>();
        foreach (var child in section.GetChildren())
        {
            var seatKey = SanitizeSingleLine(child["SeatKey"], MaxDisplayNameLength)?.ToLowerInvariant();
            var displayName = SanitizeSingleLine(child["DisplayName"], MaxDisplayNameLength);
            if (string.IsNullOrWhiteSpace(seatKey) || string.IsNullOrWhiteSpace(displayName))
            {
                continue;
            }

            var rawKind = child["Kind"]?.Trim();
            string kind;
            if (string.Equals(rawKind, "advisory", StringComparison.OrdinalIgnoreCase) ||
                (string.IsNullOrWhiteSpace(rawKind) && string.Equals(seatKey, "advisory", StringComparison.OrdinalIgnoreCase)))
            {
                kind = "advisory";
            }
            else if (string.Equals(rawKind, "specialist", StringComparison.OrdinalIgnoreCase))
            {
                kind = "specialist";
            }
            else
            {
                kind = "master";
            }

            var rawReadOnly = child["ReadOnly"];
            var readOnly = bool.TryParse(rawReadOnly, out var parsedReadOnly)
                ? parsedReadOnly
                : string.Equals(kind, "advisory", StringComparison.Ordinal);

            var subtitle = SanitizeSingleLine(child["Subtitle"], MaxSubtitleLength);
            var channelLabel = SanitizeSingleLine(child["ChannelLabel"], MaxChannelLabelLength);
            var channelUrl = SanitizeHttpsUrl(child["ChannelUrl"]);
            var accentColor = SanitizeAccentColor(child["AccentColor"]);

            results.Add(new TeamPersonaConfig(
                SeatKey: seatKey,
                DisplayName: displayName,
                Subtitle: subtitle,
                Kind: kind,
                ReadOnly: readOnly,
                ChannelLabel: channelLabel,
                ChannelUrl: channelUrl,
                AccentColor: accentColor));
        }

        return results;
    }

    /// <summary>
    /// Reads optional <c>Dashboard:PausedWorkspaces</c> entries from <paramref name="configuration"/>
    /// (supporting JSON arrays or comma/semicolon-separated environment values) and optional
    /// <paramref name="optionsPausedWorkspaces"/>, returning deduplicated canonical lowercase workspace IDs.
    /// Defaults to an empty list when unconfigured.
    /// </summary>
    public static IReadOnlyList<string> LoadPausedWorkspaces(
        IConfiguration? configuration,
        IReadOnlyList<string>? optionsPausedWorkspaces = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<string>();

        void AddTokens(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            foreach (var part in raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var cleaned = SanitizeSingleLine(part, MaxDisplayNameLength);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    continue;
                }

                var canonical = WorkspaceIdAliases.Normalize(cleaned).Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(canonical) &&
                    !string.Equals(canonical, "all", StringComparison.OrdinalIgnoreCase) &&
                    seen.Add(canonical))
                {
                    results.Add(canonical);
                }
            }
        }

        if (configuration is not null)
        {
            var section = configuration.GetSection(PausedWorkspacesSectionPath);
            if (section.Exists())
            {
                AddTokens(section.Value);
                foreach (var child in section.GetChildren())
                {
                    AddTokens(child.Value);
                }
            }
        }

        if (optionsPausedWorkspaces is { Count: > 0 })
        {
            foreach (var entry in optionsPausedWorkspaces)
            {
                AddTokens(entry);
            }
        }

        return results;
    }

    /// <summary>
    /// Builds the live status list for all parsed <c>on-demand</c> specialists from
    /// <paramref name="governance"/>, correlating <see cref="OnDemandSpecialistStatus.ActiveCount"/>
    /// against running (non-recent) subagents in <paramref name="monitors"/> and optionally overlaying
    /// matching <c>specialist</c> persona names and accent colors from <paramref name="teamPersonas"/>.
    /// </summary>
    public static IReadOnlyList<OnDemandSpecialistStatus> BuildOnDemandSpecialists(
        GovernanceResponse? governance,
        MonitorsResponse? monitors,
        IReadOnlyList<TeamPersonaConfig>? teamPersonas = null)
    {
        if (governance?.Roles is null || governance.Roles.Count == 0)
        {
            return [];
        }

        var specialistPersonas = BuildSpecialistPersonaLookup(teamPersonas);
        var activeSubAgents = CollectActiveSubAgents(monitors);
        var results = new List<OnDemandSpecialistStatus>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var role in governance.Roles)
        {
            if (!string.Equals(role.Tier, "on-demand", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var (id, displayName) = ParseSpecialistIdentity(role.Role);
            if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id))
            {
                continue;
            }

            var category = ClassifyCategory(id);
            var activeCount = CountMatchingActiveSubAgents(activeSubAgents, id, displayName);
            var status = activeCount > 0 ? "Active" : "Standby";
            specialistPersonas.TryGetValue(id, out var matchedPersona);

            results.Add(new OnDemandSpecialistStatus(
                Id: id,
                DisplayName: displayName,
                Category: category,
                ActiveCount: activeCount,
                Status: status,
                PersonaName: matchedPersona?.DisplayName,
                AccentColor: matchedPersona?.AccentColor));
        }

        return results;
    }

    internal static string? SanitizeAccentColor(string? rawAccentColor)
    {
        if (string.IsNullOrWhiteSpace(rawAccentColor))
        {
            return null;
        }

        var trimmed = rawAccentColor.Trim();
        return AllowedAccentColors.Contains(trimmed)
            ? trimmed.ToLowerInvariant()
            : null;
    }

    private static Dictionary<string, TeamPersonaConfig> BuildSpecialistPersonaLookup(
        IReadOnlyList<TeamPersonaConfig>? teamPersonas)
    {
        var lookup = new Dictionary<string, TeamPersonaConfig>(StringComparer.OrdinalIgnoreCase);
        if (teamPersonas is null || teamPersonas.Count == 0)
        {
            return lookup;
        }

        foreach (var persona in teamPersonas)
        {
            if (!string.Equals(persona.Kind?.Trim(), "specialist", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(persona.SeatKey))
            {
                continue;
            }

            lookup.TryAdd(persona.SeatKey.Trim(), persona);
        }

        return lookup;
    }

    internal static string? SanitizeHttpsUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    private static string? SanitizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var ch in value.Trim())
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            sb.Append(ch);
            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        var cleaned = sb.ToString().Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    private static (string Id, string DisplayName) ParseSpecialistIdentity(string rawRole)
    {
        var trimmed = rawRole?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        var match = ParenthesizedIdRegex().Match(trimmed);
        if (match.Success)
        {
            var id = match.Groups["id"].Value.Trim().ToLowerInvariant();
            var display = match.Groups["display"].Value.Trim();
            return (id, string.IsNullOrWhiteSpace(display) ? id : display);
        }

        var slug = Slugify(trimmed);
        return (slug, trimmed);
    }

    private static string ClassifyCategory(string specialistId) =>
        specialistId.ToLowerInvariant() switch
        {
            "game-art-director" or "game-mechanics-designer" => "Game Design",
            "graphics-performance-engineer" or "head-of-ui-ux" => "Engineering",
            _ => "Governance"
        };

    private static List<ActiveSubAgentInfo> CollectActiveSubAgents(MonitorsResponse? monitors)
    {
        if (monitors?.Monitors is null || monitors.Monitors.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = new List<ActiveSubAgentInfo>();

        foreach (var monitor in monitors.Monitors)
        {
            if (monitor.ActiveSubAgents is null)
            {
                continue;
            }

            foreach (var sub in monitor.ActiveSubAgents)
            {
                if (string.Equals(sub.Status?.Trim(), "Recent", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = !string.IsNullOrWhiteSpace(sub.ConversationId)
                    ? sub.ConversationId
                    : $"{monitor.Id}|{sub.ShortId}|{sub.Role}";
                if (seen.Add(key))
                {
                    active.Add(sub);
                }
            }
        }

        return active;
    }

    private static int CountMatchingActiveSubAgents(
        IReadOnlyList<ActiveSubAgentInfo> activeSubAgents,
        string specialistId,
        string displayName)
    {
        if (activeSubAgents.Count == 0)
        {
            return 0;
        }

        var idWithSpaces = specialistId.Replace('-', ' ');
        var count = 0;
        foreach (var sub in activeSubAgents)
        {
            if (MatchesSpecialist(sub, specialistId, idWithSpaces, displayName))
            {
                count++;
            }
        }

        return count;
    }

    private static bool MatchesSpecialist(
        ActiveSubAgentInfo sub,
        string specialistId,
        string idWithSpaces,
        string displayName)
    {
        return ContainsIdentifier(sub.Role, specialistId) ||
               ContainsIdentifier(sub.Role, idWithSpaces) ||
               ContainsIdentifier(sub.Role, displayName) ||
               ContainsIdentifier(sub.ConversationId, specialistId) ||
               ContainsIdentifier(sub.ShortId, specialistId);
    }

    private static bool ContainsIdentifier(string? haystack, string needle)
    {
        if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(needle))
        {
            return false;
        }

        return haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    private static string Slugify(string value)
    {
        var lower = value.Trim().ToLowerInvariant();
        var slug = NonAlphaNumRegex().Replace(lower, "-").Trim('-');
        return slug;
    }

    [GeneratedRegex(@"^(?<display>.+?)\s*\((?<id>[A-Za-z0-9][A-Za-z0-9\-_]*)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex ParenthesizedIdRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphaNumRegex();
}
