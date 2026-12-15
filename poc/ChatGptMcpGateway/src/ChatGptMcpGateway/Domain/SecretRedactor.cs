using System.Text.RegularExpressions;

namespace ChatGptMcpGateway.Domain;

internal static partial class SecretRedactor
{
    private static readonly RedactionRule[] Rules =
    [
        new("PRIVATE_KEY_BLOCK", PrivateKeyBlockRegex()),
        new("PRIVATE_KEY", PrivateKeyHeaderRegex()),
        new("GITHUB_PAT", GitHubFineGrainedPatRegex()),
        new("GITHUB_TOKEN", GitHubTokenRegex()),
        new("ANTHROPIC_KEY", AnthropicApiKeyRegex()),
        new("OPENAI_KEY", OpenAiSecretKeyRegex()),
        new("GOOGLE_API_KEY", GoogleApiKeyRegex()),
        new("AWS_ACCESS_KEY", AwsAccessKeyIdRegex()),
        new("SLACK_TOKEN", SlackTokenRegex()),
        new("BEARER_TOKEN", BearerTokenRegex()),
        new("KEY_VALUE_SECRET", KeyValueSecretRegex()),
    ];

    public static (string RedactedText, int RedactionCount) Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return (string.Empty, 0);
        }

        var current = input;
        var totalRedactions = 0;

        foreach (var rule in Rules)
        {
            var ruleCount = 0;
            current = rule.Pattern.Replace(
                current,
                _ =>
                {
                    ruleCount++;
                    return $"[REDACTED:{rule.Label}]";
                });
            totalRedactions += ruleCount;
        }

        return (current, totalRedactions);
    }

    [GeneratedRegex(@"-----BEGIN ([A-Z0-9 ]*PRIVATE KEY)-----[\s\S]*?-----END \1-----", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PrivateKeyHeaderRegex();

    [GeneratedRegex(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitHubFineGrainedPatRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"sk-ant-[A-Za-z0-9_\-]{20,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex AnthropicApiKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_\-])sk-(?:proj-[A-Za-z0-9_\-]{20,}|svcacct-[A-Za-z0-9_\-]{20,}|admin-[A-Za-z0-9_\-]{20,}|[A-Za-z0-9]{24,})", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex OpenAiSecretKeyRegex();

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{35}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex AwsAccessKeyIdRegex();

    [GeneratedRegex(@"xox[baprs]-[0-9A-Za-z-]{10,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]{8,}=*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)(?<=(?:^|[\s,{])[""']?(?:api[_-]?key|secret|password|passwd|access[_-]?token)[""']?\s*[:=]\s*)(?!\[REDACTED:)(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|\S+)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex KeyValueSecretRegex();

    private sealed record RedactionRule(string Label, Regex Pattern);
}
