namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Central naming contract for AGENTSflow environment variables and the per-user data directory,
/// including the backwards-compatible transition from the former <c>MOBADEV_*</c> variables and the
/// <c>%LOCALAPPDATA%\MOBAdev</c> data directory (AGENTSflow #69).
/// </summary>
public static class AgentsFlowEnvironment
{
    /// <summary>Prefix of all current AGENTSflow environment variables.</summary>
    public const string VariablePrefix = "AGENTSFLOW_";

    /// <summary>Prefix of the deprecated environment variables, still honored as a fallback.</summary>
    public const string LegacyVariablePrefix = "MOBADEV_";

    /// <summary>Current per-user data directory name below <c>%LOCALAPPDATA%</c>.</summary>
    public const string AppDataFolderName = "AGENTSflow";

    /// <summary>Deprecated per-user data directory name below <c>%LOCALAPPDATA%</c>, still honored for existing files.</summary>
    public const string LegacyAppDataFolderName = "MOBAdev";

    /// <summary>
    /// Returns the deprecated <c>MOBADEV_*</c> name for a current <c>AGENTSFLOW_*</c> variable name.
    /// </summary>
    /// <exception cref="ArgumentException">When <paramref name="variableName"/> is empty or not an <c>AGENTSFLOW_*</c> name.</exception>
    public static string GetLegacyVariableName(string variableName)
    {
        if (string.IsNullOrWhiteSpace(variableName) ||
            !variableName.StartsWith(VariablePrefix, StringComparison.Ordinal) ||
            variableName.Length == VariablePrefix.Length)
        {
            throw new ArgumentException(
                $"Environment variable name must start with '{VariablePrefix}' and have a suffix.",
                nameof(variableName));
        }

        return LegacyVariablePrefix + variableName[VariablePrefix.Length..];
    }

    /// <summary>
    /// Reads an <c>AGENTSFLOW_*</c> variable, falling back to its deprecated <c>MOBADEV_*</c> counterpart.
    /// Returns the trimmed value, or <c>null</c> when neither variable carries a non-whitespace value.
    /// </summary>
    /// <param name="variableName">Current <c>AGENTSFLOW_*</c> variable name.</param>
    /// <param name="lookup">Optional lookup (defaults to <see cref="Environment.GetEnvironmentVariable(string)"/>).</param>
    public static string? GetVariable(string variableName, Func<string, string?>? lookup = null)
    {
        var legacyName = GetLegacyVariableName(variableName);
        lookup ??= Environment.GetEnvironmentVariable;

        var current = lookup(variableName);
        if (!string.IsNullOrWhiteSpace(current))
        {
            return current.Trim();
        }

        var legacy = lookup(legacyName);
        return string.IsNullOrWhiteSpace(legacy) ? null : legacy.Trim();
    }

    /// <summary>
    /// Resolves a per-user data file below <paramref name="localAppDataRoot"/>: <c>AGENTSflow\&lt;file&gt;</c>
    /// unless only the deprecated <c>MOBAdev\&lt;file&gt;</c> exists, so existing installations keep their live data
    /// until it is migrated.
    /// </summary>
    /// <exception cref="ArgumentException">When an argument is empty or <paramref name="fileName"/> is not a bare file name.</exception>
    public static string ResolveAppDataFilePath(string localAppDataRoot, string fileName)
    {
        if (string.IsNullOrWhiteSpace(localAppDataRoot))
        {
            throw new ArgumentException("Local application data root must not be empty.", nameof(localAppDataRoot));
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.IndexOfAny(['/', '\\', ':', '\0']) >= 0 ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName is "." or "..")
        {
            throw new ArgumentException("File name must be a bare file name without directory segments.", nameof(fileName));
        }

        var current = Path.Combine(localAppDataRoot, AppDataFolderName, fileName);
        var legacy = Path.Combine(localAppDataRoot, LegacyAppDataFolderName, fileName);
        return File.Exists(current) || !File.Exists(legacy) ? current : legacy;
    }

    /// <summary>
    /// Returns both candidate locations (current first, then deprecated) of a per-user data file.
    /// </summary>
    public static IReadOnlyList<string> GetAppDataFileCandidates(string localAppDataRoot, string fileName)
    {
        _ = ResolveAppDataFilePath(localAppDataRoot, fileName);
        return
        [
            Path.Combine(localAppDataRoot, AppDataFolderName, fileName),
            Path.Combine(localAppDataRoot, LegacyAppDataFolderName, fileName),
        ];
    }
}
