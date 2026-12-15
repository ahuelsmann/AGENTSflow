namespace ChatGptMcpGateway.Auth;

internal static class AdvisoryScopes
{
    public const string AllAdvisory = "mcp:advisory";
    public const string Send = "nexus:advisory:send";
    public const string List = "nexus:advisory:list";
    public const string Ack = "nexus:advisory:ack";
}

internal sealed record CallerContext(string ActorId, IReadOnlySet<string> Scopes)
{
    public const string HttpContextItemKey = "ChatGptMcpGateway.CallerContext";

    public bool HasAnyAdvisoryScope() =>
        Scopes.Contains(AdvisoryScopes.AllAdvisory) ||
        Scopes.Contains(AdvisoryScopes.Send) ||
        Scopes.Contains(AdvisoryScopes.List) ||
        Scopes.Contains(AdvisoryScopes.Ack);

    public bool HasScope(string requiredScope) =>
        Scopes.Contains(AdvisoryScopes.AllAdvisory) ||
        Scopes.Contains(requiredScope);
}
