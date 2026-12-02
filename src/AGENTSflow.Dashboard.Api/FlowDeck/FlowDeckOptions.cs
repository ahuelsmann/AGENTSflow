namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Opt-in configuration for FlowDeck operator actions (<c>ADR-0004</c>).
/// Actions remain disabled by default so <c>/api/flowdeck/commands/*</c> is unmapped unless explicitly enabled.
/// </summary>
public sealed class FlowDeckOptions
{
    public const string SectionKey = "FlowDeck";
    public const string EnableActionsConfigKey = "FlowDeck:EnableActions";
    public const string EnableActionsEnvironmentVariable = "AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS";

    public bool EnableActions { get; set; }

    public static bool ParseEnableActionsEnvironmentValue(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        var trimmed = rawValue.Trim();
        return string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "1", StringComparison.Ordinal);
    }
}
