using System.Text.RegularExpressions;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Names the Claude model that a review or delivery record states (#102). The recorded version is kept, so an
/// older review never appears as work of the current model. Without one clear version, only the family is named.
/// </summary>
internal static partial class RecordedClaudeModel
{
    internal const string Opus = "Claude Opus";
    internal const string Sonnet = "Claude Sonnet";

    internal static string ResolveOpus(string text) => Resolve(text, Opus, OpusVersionRegex());

    internal static string ResolveSonnet(string text) => Resolve(text, Sonnet, SonnetVersionRegex());

    private static string Resolve(string text, string family, Regex versionRegex)
    {
        string? version = null;
        foreach (Match match in versionRegex.Matches(text))
        {
            var found = $"{match.Groups["major"].Value}.{match.Groups["minor"].Value}";
            if (version is not null && !string.Equals(version, found, StringComparison.Ordinal))
            {
                return family;
            }

            version = found;
        }

        return version is null ? family : $"{family} {version}";
    }

    [GeneratedRegex(@"\bopus(?:\s+(?<major>\d)\.(?<minor>\d{1,2})|-(?<major>\d)[-.](?<minor>\d{1,2}))(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpusVersionRegex();

    [GeneratedRegex(@"\bsonnet(?:\s+(?<major>\d)\.(?<minor>\d{1,2})|-(?<major>\d)[-.](?<minor>\d{1,2}))(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SonnetVersionRegex();
}
