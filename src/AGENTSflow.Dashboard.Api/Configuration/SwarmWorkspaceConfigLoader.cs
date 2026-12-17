using System.Text.Json;
using System.Text.RegularExpressions;
using AgentsFlowEnvironment = AGENTSflow.SwarmBus.Core.Contracts.AgentsFlowEnvironment;

namespace AGENTSflow.Dashboard.Api.Configuration;

/// <summary>
/// Loads, expands, and validates <see cref="SwarmConfig"/> documents against the AGENTSflow workspace contract.
/// </summary>
public static partial class SwarmWorkspaceConfigLoader
{
    private const string SupportedSchemaVersion = "1.0";
    private const int DefaultCodeWipLimit = 3;
    private const int MinCodeWipLimit = 1;
    private const int MaxCodeWipLimit = 10;
    private const int MinLockTtlMinutes = 5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    /// <summary>
    /// Loads and validates a <see cref="SwarmConfig"/> from <paramref name="filePath"/>.
    /// </summary>
    /// <param name="filePath">Path to the JSON configuration file.</param>
    /// <param name="environmentVariables">
    /// Optional environment variable map used exclusively for <c>${VAR_NAME}</c> placeholder expansion.
    /// When <c>null</c>, <see cref="Environment.GetEnvironmentVariable(string)"/> is used.
    /// </param>
    /// <param name="baseDirectory">
    /// Optional root directory for resolving relative paths. When <c>null</c>, preset files located under a
    /// <c>presets/</c> directory inside a AGENTSflow root (containing <c>schemas/</c> or <c>manifest.md</c>)
    /// resolve relative paths against that parent root; all other config files use the file's directory.
    /// </param>
    public static SwarmConfig LoadFromFile(
        string filePath,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Configuration file path must not be empty.", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Swarm configuration file not found: '{fullPath}'.", fullPath);
        }

        var json = File.ReadAllText(fullPath);
        var effectiveBaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? ResolveDefaultBaseDirectory(Path.GetDirectoryName(fullPath)!)
            : Path.GetFullPath(baseDirectory);

        return Parse(json, effectiveBaseDirectory, environmentVariables);
    }

    /// <summary>
    /// Parses, expands <c>${VAR_NAME}</c> placeholders in, and validates a <see cref="SwarmConfig"/> JSON payload.
    /// </summary>
    /// <param name="json">Raw JSON configuration string.</param>
    /// <param name="baseDirectory">
    /// Optional base directory used to resolve relative filesystem paths when no unexpanded placeholders remain.
    /// </param>
    /// <param name="environmentVariables">
    /// Optional environment variable map used exclusively for <c>${VAR_NAME}</c> placeholder expansion.
    /// When <c>null</c>, <see cref="Environment.GetEnvironmentVariable(string)"/> is used.
    /// </param>
    /// <remarks>
    /// Only fields that support machine-local configuration (<c>repoPath</c>, <c>githubProjectOwner</c>,
    /// <c>scripts.*</c>, <c>wakeAdapter.*</c>, <c>bus.dbPath</c>, <c>dashboard.bindUrl</c>,
    /// <c>dashboard.staticWebRootPath</c>) undergo <c>${VAR_NAME}</c> expansion, in a single pass prior to
    /// path normalization and validation. Unresolved tokens are preserved for optional machine-local fields;
    /// unresolved tokens or non-loopback values in <c>dashboard.bindUrl</c> (or non-loopback literal
    /// <c>antigravity-http</c> endpoints) fail validation with <see cref="SwarmConfigValidationException"/>.
    /// </remarks>
    public static SwarmConfig Parse(
        string json,
        string? baseDirectory = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new SwarmConfigValidationException("Swarm configuration JSON must not be empty.");
        }

        SwarmConfigDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SwarmConfigDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new SwarmConfigValidationException($"Invalid swarm configuration JSON: {ex.Message}", ex);
        }

        if (dto is null)
        {
            throw new SwarmConfigValidationException("Swarm configuration JSON deserialized to null.");
        }

        var normalizedBaseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? null
            : Path.GetFullPath(baseDirectory);

        var envLookup = CreateEnvLookup(environmentVariables);

        if (!string.Equals(dto.SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
        {
            throw new SwarmConfigValidationException(
                $"Unsupported schemaVersion '{dto.SchemaVersion}'. Expected '{SupportedSchemaVersion}'.");
        }

        var swarmName = RequireNonEmptyLiteral(dto.SwarmName, "swarmName");
        var defaultWorkspaceId = RequireSlug(dto.DefaultWorkspaceId, "defaultWorkspaceId");

        var workspaces = ParseWorkspaces(dto.Workspaces, normalizedBaseDir, envLookup);
        if (!workspaces.Any(w => string.Equals(w.Id, defaultWorkspaceId, StringComparison.Ordinal)))
        {
            throw new SwarmConfigValidationException(
                $"defaultWorkspaceId '{defaultWorkspaceId}' does not match any configured workspace.");
        }

        var capabilityProfiles = ParseCapabilityProfiles(dto.CapabilityProfiles, json);
        var standingAgents = ParseStandingAgents(dto.StandingAgents, capabilityProfiles, envLookup);
        var bus = ParseBus(dto.Bus, normalizedBaseDir, envLookup);
        var dashboard = ParseDashboard(dto.Dashboard, normalizedBaseDir, envLookup);

        return new SwarmConfig(
            dto.SchemaVersion!,
            swarmName,
            defaultWorkspaceId,
            workspaces,
            capabilityProfiles,
            standingAgents,
            bus,
            dashboard,
            normalizedBaseDir);
    }

    internal static bool ContainsUnexpandedPlaceholder(string? value)
    {
        return !string.IsNullOrEmpty(value) && PlaceholderRegex().IsMatch(value);
    }

    private static string ResolveDefaultBaseDirectory(string configDirectory)
    {
        var dirInfo = new DirectoryInfo(configDirectory);
        if (string.Equals(dirInfo.Name, "presets", StringComparison.OrdinalIgnoreCase) &&
            dirInfo.Parent is { } parent &&
            (File.Exists(Path.Combine(parent.FullName, "schemas", "swarm.config.schema.json")) ||
             File.Exists(Path.Combine(parent.FullName, "manifest.md"))))
        {
            return parent.FullName;
        }

        return dirInfo.FullName;
    }

    private static Func<string, string?> CreateEnvLookup(IReadOnlyDictionary<string, string?>? environmentVariables)
    {
        Func<string, string?> baseLookup;
        if (environmentVariables is null)
        {
            baseLookup = Environment.GetEnvironmentVariable;
        }
        else
        {
            var caseInsensitive = new Dictionary<string, string?>(environmentVariables, StringComparer.OrdinalIgnoreCase);
            baseLookup = name => caseInsensitive.TryGetValue(name, out var value) ? value : null;
        }

        // AGENTSFLOW_* placeholders fall back to their deprecated MOBADEV_* counterparts and, symmetrically,
        // legacy ${MOBADEV_*} placeholders fall back to the current AGENTSFLOW_* variables (AGENTSflow #69).
        return name =>
        {
            if (IsPrefixedVariableName(name, AgentsFlowEnvironment.VariablePrefix))
            {
                return AgentsFlowEnvironment.GetVariable(name, baseLookup);
            }

            if (IsPrefixedVariableName(name, AgentsFlowEnvironment.LegacyVariablePrefix))
            {
                var legacyValue = baseLookup(name);
                if (!string.IsNullOrWhiteSpace(legacyValue))
                {
                    return legacyValue.Trim();
                }

                var currentValue = baseLookup(
                    AgentsFlowEnvironment.VariablePrefix + name[AgentsFlowEnvironment.LegacyVariablePrefix.Length..]);
                return string.IsNullOrWhiteSpace(currentValue) ? null : currentValue.Trim();
            }

            return baseLookup(name);
        };
    }

    private static bool IsPrefixedVariableName(string name, string prefix) =>
        name.Length > prefix.Length &&
        name.StartsWith(prefix, StringComparison.Ordinal);

    private static string ExpandPlaceholders(string value, Func<string, string?> envLookup)
    {
        return PlaceholderRegex().Replace(value, match =>
        {
            var varName = match.Groups[1].Value;
            var replacement = envLookup(varName);
            return replacement is null ? match.Value : replacement;
        });
    }

    private static string ExpandRequiredString(string? raw, string fieldName, Func<string, string?> envLookup)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new SwarmConfigValidationException($"Field '{fieldName}' is required and must not be empty.");
        }

        var expanded = ExpandPlaceholders(raw, envLookup).Trim();
        if (string.IsNullOrWhiteSpace(expanded))
        {
            throw new SwarmConfigValidationException($"Field '{fieldName}' must not expand to an empty string.");
        }

        return expanded;
    }

    private static string? ExpandOptionalString(string? raw, Func<string, string?> envLookup)
    {
        if (raw is null)
        {
            return null;
        }

        var expanded = ExpandPlaceholders(raw, envLookup).Trim();
        return string.IsNullOrEmpty(expanded) ? null : expanded;
    }

    private static string? ResolveOptionalConfiguredPath(
        string? raw,
        string fieldName,
        string? baseDirectory,
        bool confineRelativeToBaseDirectory,
        Func<string, string?> envLookup)
    {
        if (raw is null)
        {
            return null;
        }

        EnsureNoParentTraversal(raw, fieldName);
        var expanded = ExpandPlaceholders(raw, envLookup).Trim();
        if (string.IsNullOrEmpty(expanded))
        {
            return null;
        }

        EnsureNoParentTraversal(expanded, fieldName);
        return NormalizeConfiguredPath(expanded, fieldName, baseDirectory, confineRelativeToBaseDirectory);
    }

    private static string ResolveConfiguredPath(
        string? raw,
        string fieldName,
        bool allowEmpty,
        string? baseDirectory,
        bool confineRelativeToBaseDirectory,
        Func<string, string?> envLookup)
    {
        if (raw is null)
        {
            throw new SwarmConfigValidationException($"Field '{fieldName}' is required.");
        }

        EnsureNoParentTraversal(raw, fieldName);
        var expanded = ExpandPlaceholders(raw, envLookup).Trim();
        if (string.IsNullOrWhiteSpace(expanded))
        {
            if (allowEmpty)
            {
                return string.Empty;
            }

            throw new SwarmConfigValidationException($"Field '{fieldName}' must not be empty.");
        }

        EnsureNoParentTraversal(expanded, fieldName);
        return NormalizeConfiguredPath(expanded, fieldName, baseDirectory, confineRelativeToBaseDirectory);
    }

    private static string NormalizeConfiguredPath(
        string expandedPath,
        string fieldName,
        string? baseDirectory,
        bool confineRelativeToBaseDirectory)
    {
        if (ContainsUnexpandedPlaceholder(expandedPath))
        {
            return expandedPath;
        }

        if (Path.IsPathRooted(expandedPath))
        {
            return Path.GetFullPath(expandedPath);
        }

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return expandedPath;
        }

        var fullBase = Path.GetFullPath(baseDirectory);
        var resolved = Path.GetFullPath(Path.Combine(fullBase, expandedPath));
        if (confineRelativeToBaseDirectory && !IsWithinBaseDirectory(resolved, fullBase))
        {
            throw new SwarmConfigValidationException(
                $"Relative path '{expandedPath}' in '{fieldName}' must remain within '{fullBase}'.");
        }

        return resolved;
    }

    private static void EnsureNoParentTraversal(string path, string fieldName)
    {
        var segments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => string.Equals(segment, "..", StringComparison.Ordinal)))
        {
            throw new SwarmConfigValidationException(
                $"Field '{fieldName}' value '{path}' must not contain parent directory traversal ('..').");
        }
    }

    private static bool IsWithinBaseDirectory(string candidateFullPath, string baseFullPath)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var trimmedBase = baseFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = trimmedBase + Path.DirectorySeparatorChar;
        return string.Equals(candidateFullPath, trimmedBase, comparison) ||
               candidateFullPath.StartsWith(prefix, comparison);
    }

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex PlaceholderRegex();
}
