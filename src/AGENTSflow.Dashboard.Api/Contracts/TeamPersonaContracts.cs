namespace AGENTSflow.Dashboard.Api.Contracts;

/// <summary>
/// Optional user-configured persona overlay for a Master seat, On-Demand Specialist, or External Advisory channel,
/// bound from <c>Dashboard:Personas</c> (for example in gitignored <c>appsettings.Local.json</c>).
/// </summary>
public sealed record TeamPersonaConfig(
    string SeatKey,
    string DisplayName,
    string? Subtitle = null,
    string Kind = "master",
    bool ReadOnly = false,
    string? ChannelLabel = null,
    string? ChannelUrl = null,
    string? AccentColor = null);

/// <summary>
/// Live status of an On-Demand Gate Specialist parsed from <c>agents/roles/README.md</c>.
/// </summary>
public sealed record OnDemandSpecialistStatus(
    string Id,
    string DisplayName,
    string Category,
    int ActiveCount,
    string Status,
    string? PersonaName = null,
    string? AccentColor = null);
