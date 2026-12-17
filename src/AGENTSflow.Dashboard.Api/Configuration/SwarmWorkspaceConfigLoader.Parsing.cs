using System.Text.Json.Serialization;
using AGENTSflow.Dashboard.Api.Security;
using AgentsFlowEnvironment = AGENTSflow.SwarmBus.Core.Contracts.AgentsFlowEnvironment;

namespace AGENTSflow.Dashboard.Api.Configuration;

public static partial class SwarmWorkspaceConfigLoader
{
    private static IReadOnlyList<WorkspaceDefinition> ParseWorkspaces(
        IReadOnlyList<WorkspaceDto?>? dtos,
        string? baseDirectory,
        Func<string, string?> envLookup)
    {
        if (dtos is null || dtos.Count == 0)
        {
            throw new SwarmConfigValidationException("At least one workspace must be configured in 'workspaces'.");
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WorkspaceDefinition>(dtos.Count);

        for (var i = 0; i < dtos.Count; i++)
        {
            var dto = dtos[i] ?? throw new SwarmConfigValidationException($"workspaces[{i}] must not be null.");
            var id = RequireSlug(dto.Id, $"workspaces[{i}].id");
            if (!seenIds.Add(id))
            {
                throw new SwarmConfigValidationException($"Duplicate workspace id '{id}' in 'workspaces'.");
            }

            var displayName = RequireNonEmptyLiteral(dto.DisplayName, $"workspaces[{i}].displayName");
            var repoPath = ResolveConfiguredPath(
                dto.RepoPath,
                $"workspaces[{i}].repoPath",
                allowEmpty: false,
                baseDirectory,
                confineRelativeToBaseDirectory: false,
                envLookup);

            var githubRepo = RequireNonEmptyLiteral(dto.GitHubRepository, $"workspaces[{i}].githubRepository");
            if (!GitHubRepoRegex().IsMatch(githubRepo))
            {
                throw new SwarmConfigValidationException(
                    $"Field 'workspaces[{i}].githubRepository' value '{githubRepo}' must be in 'owner/repo' format.");
            }

            var projectOwner = ExpandRequiredString(dto.GitHubProjectOwner, $"workspaces[{i}].githubProjectOwner", envLookup);
            if (dto.GitHubProjectNumber is null || dto.GitHubProjectNumber.Value < 0)
            {
                throw new SwarmConfigValidationException(
                    $"Field 'workspaces[{i}].githubProjectNumber' is required and must be an integer >= 0.");
            }
            var projectNumber = dto.GitHubProjectNumber.Value;

            var wipLimit = dto.CodeWipLimit ?? DefaultCodeWipLimit;
            if (wipLimit < MinCodeWipLimit || wipLimit > MaxCodeWipLimit)
            {
                throw new SwarmConfigValidationException(
                    $"Field 'workspaces[{i}].codeWipLimit' value {wipLimit} must be between {MinCodeWipLimit} and {MaxCodeWipLimit}.");
            }

            var docPrefixes = ParseLiteralStringArray(dto.LowRiskDocPrefixes, $"workspaces[{i}].lowRiskDocPrefixes", allowMissing: true);
            WorkspaceScriptsConfig? scripts = null;
            if (dto.Scripts is not null)
            {
                scripts = new WorkspaceScriptsConfig(
                    ResolveOptionalConfiguredPath(
                        dto.Scripts.Hygiene,
                        $"workspaces[{i}].scripts.hygiene",
                        baseDirectory,
                        confineRelativeToBaseDirectory: true,
                        envLookup),
                    ResolveOptionalConfiguredPath(
                        dto.Scripts.Watchdog,
                        $"workspaces[{i}].scripts.watchdog",
                        baseDirectory,
                        confineRelativeToBaseDirectory: true,
                        envLookup),
                    ResolveOptionalConfiguredPath(
                        dto.Scripts.QualityGates,
                        $"workspaces[{i}].scripts.qualityGates",
                        baseDirectory,
                        confineRelativeToBaseDirectory: true,
                        envLookup));
            }

            result.Add(new WorkspaceDefinition(
                id,
                displayName,
                repoPath,
                githubRepo,
                projectOwner,
                projectNumber,
                wipLimit,
                docPrefixes,
                scripts));
        }

        return result;
    }

    private static SwarmBusConfig ParseBus(
        SwarmBusDto? dto,
        string? baseDirectory,
        Func<string, string?> envLookup)
    {
        if (dto is null)
        {
            throw new SwarmConfigValidationException("Section 'bus' is required.");
        }

        var dbPath = ResolveConfiguredPath(
            dto.DbPath,
            "bus.dbPath",
            allowEmpty: false,
            baseDirectory,
            confineRelativeToBaseDirectory: false,
            envLookup);

        if (dto.LockTtlMinutes is null || dto.LockTtlMinutes.Value < MinLockTtlMinutes)
        {
            throw new SwarmConfigValidationException(
                $"Field 'bus.lockTtlMinutes' must be an integer >= {MinLockTtlMinutes}.");
        }

        return new SwarmBusConfig(ApplyLegacyAppDataFallback(dbPath), dto.LockTtlMinutes.Value);
    }

    /// <summary>
    /// When <paramref name="dbPath"/> points into an <c>AGENTSflow</c> data folder that does not contain the file yet,
    /// but the sibling deprecated <c>MOBAdev</c> folder does, keeps using the existing legacy file (AGENTSflow #69).
    /// </summary>
    private static string ApplyLegacyAppDataFallback(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || File.Exists(dbPath))
        {
            return dbPath;
        }

        var directory = Path.GetDirectoryName(dbPath);
        var parent = string.IsNullOrEmpty(directory) ? null : Path.GetDirectoryName(directory);
        if (string.IsNullOrEmpty(parent) ||
            !string.Equals(Path.GetFileName(directory), AgentsFlowEnvironment.AppDataFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return dbPath;
        }

        var legacyPath = Path.Combine(parent, AgentsFlowEnvironment.LegacyAppDataFolderName, Path.GetFileName(dbPath));
        return File.Exists(legacyPath) ? legacyPath : dbPath;
    }

    private static DashboardEndpointConfig ParseDashboard(
        DashboardEndpointDto? dto,
        string? baseDirectory,
        Func<string, string?> envLookup)
    {
        if (dto is null)
        {
            throw new SwarmConfigValidationException("Section 'dashboard' is required.");
        }

        var expandedBindUrl = ExpandRequiredString(dto.BindUrl, "dashboard.bindUrl", envLookup);
        string validatedBindUrl;
        try
        {
            validatedBindUrl = LoopbackBindingGuard.EnsureLoopbackUrl(expandedBindUrl);
        }
        catch (InvalidOperationException ex)
        {
            throw new SwarmConfigValidationException(ex.Message, ex);
        }

        var staticWebRootPath = ResolveConfiguredPath(
            dto.StaticWebRootPath,
            "dashboard.staticWebRootPath",
            allowEmpty: true,
            baseDirectory,
            confineRelativeToBaseDirectory: true,
            envLookup);

        if (dto.LocalCacheTtlSeconds is null || dto.LocalCacheTtlSeconds.Value < 1)
        {
            throw new SwarmConfigValidationException("Field 'dashboard.localCacheTtlSeconds' must be an integer >= 1.");
        }

        if (dto.GitHubCacheTtlSeconds is null || dto.GitHubCacheTtlSeconds.Value < 1)
        {
            throw new SwarmConfigValidationException("Field 'dashboard.githubCacheTtlSeconds' must be an integer >= 1.");
        }

        return new DashboardEndpointConfig(
            validatedBindUrl,
            staticWebRootPath,
            dto.LocalCacheTtlSeconds.Value,
            dto.GitHubCacheTtlSeconds.Value);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class SwarmConfigDto
    {
        [JsonPropertyName("$schema")]
        public string? Schema { get; set; }

        [JsonPropertyName("schemaVersion")]
        public string? SchemaVersion { get; set; }

        [JsonPropertyName("swarmName")]
        public string? SwarmName { get; set; }

        [JsonPropertyName("defaultWorkspaceId")]
        public string? DefaultWorkspaceId { get; set; }

        [JsonPropertyName("workspaces")]
        public List<WorkspaceDto?>? Workspaces { get; set; }

        [JsonPropertyName("capabilityProfiles")]
        public CapabilityProfilesDto? CapabilityProfiles { get; set; }

        [JsonPropertyName("standingAgents")]
        public List<StandingAgentDto?>? StandingAgents { get; set; }

        [JsonPropertyName("bus")]
        public SwarmBusDto? Bus { get; set; }

        [JsonPropertyName("dashboard")]
        public DashboardEndpointDto? Dashboard { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class WorkspaceDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("repoPath")]
        public string? RepoPath { get; set; }

        [JsonPropertyName("githubRepository")]
        public string? GitHubRepository { get; set; }

        [JsonPropertyName("githubProjectOwner")]
        public string? GitHubProjectOwner { get; set; }

        [JsonPropertyName("githubProjectNumber")]
        public int? GitHubProjectNumber { get; set; }

        [JsonPropertyName("codeWipLimit")]
        public int? CodeWipLimit { get; set; }

        [JsonPropertyName("lowRiskDocPrefixes")]
        public List<string?>? LowRiskDocPrefixes { get; set; }

        [JsonPropertyName("scripts")]
        public WorkspaceScriptsDto? Scripts { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class WorkspaceScriptsDto
    {
        [JsonPropertyName("hygiene")]
        public string? Hygiene { get; set; }

        [JsonPropertyName("watchdog")]
        public string? Watchdog { get; set; }

        [JsonPropertyName("qualityGates")]
        public string? QualityGates { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class CapabilityProfilesDto
    {
        [JsonPropertyName("Architect")]
        public CapabilityProfileDto? Architect { get; set; }

        [JsonPropertyName("Systems")]
        public CapabilityProfileDto? Systems { get; set; }

        [JsonPropertyName("Creative")]
        public CapabilityProfileDto? Creative { get; set; }

        [JsonPropertyName("Builder")]
        public CapabilityProfileDto? Builder { get; set; }

        // Legacy P1-P4 aliases accepted on read for backward compatibility.
        [JsonPropertyName("P1")]
        public CapabilityProfileDto? P1 { get; set; }

        [JsonPropertyName("P2")]
        public CapabilityProfileDto? P2 { get; set; }

        [JsonPropertyName("P3")]
        public CapabilityProfileDto? P3 { get; set; }

        [JsonPropertyName("P4")]
        public CapabilityProfileDto? P4 { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class CapabilityProfileDto
    {
        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("allowedModels")]
        public List<string?>? AllowedModels { get; set; }

        [JsonPropertyName("prohibitedModels")]
        public List<string?>? ProhibitedModels { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class StandingAgentDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("family")]
        public string? Family { get; set; }

        [JsonPropertyName("profile")]
        public string? Profile { get; set; }

        [JsonPropertyName("role")]
        public string? Role { get; set; }

        [JsonPropertyName("wakeAdapter")]
        public WakeAdapterDto? WakeAdapter { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class WakeAdapterDto
    {
        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("threadIdOrEnv")]
        public string? ThreadIdOrEnv { get; set; }

        [JsonPropertyName("executableOrEnv")]
        public string? ExecutableOrEnv { get; set; }

        [JsonPropertyName("endpointOrEnv")]
        public string? EndpointOrEnv { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class SwarmBusDto
    {
        [JsonPropertyName("dbPath")]
        public string? DbPath { get; set; }

        [JsonPropertyName("lockTtlMinutes")]
        public int? LockTtlMinutes { get; set; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class DashboardEndpointDto
    {
        [JsonPropertyName("bindUrl")]
        public string? BindUrl { get; set; }

        [JsonPropertyName("staticWebRootPath")]
        public string? StaticWebRootPath { get; set; }

        [JsonPropertyName("localCacheTtlSeconds")]
        public int? LocalCacheTtlSeconds { get; set; }

        [JsonPropertyName("githubCacheTtlSeconds")]
        public int? GitHubCacheTtlSeconds { get; set; }
    }
}
