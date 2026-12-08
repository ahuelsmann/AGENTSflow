using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Cli;

/// <summary>
/// Resolves default workspace repository paths for CLI commands when <c>--workspace</c> is omitted.
/// </summary>
internal static partial class WorkspaceDiscovery
{
    [GeneratedRegex(@"\$\{(?<name>[A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex EnvPlaceholderRegex();

    public static IReadOnlyList<string> ResolveWorkspaces(IReadOnlyList<string> explicitWorkspaces, string? workingDirectory = null)
    {
        if (explicitWorkspaces.Count > 0)
        {
            return explicitWorkspaces;
        }

        var baseDir = string.IsNullOrWhiteSpace(workingDirectory) ? Directory.GetCurrentDirectory() : workingDirectory;
        var repoRoot = FindGitOrSolutionRoot(baseDir);

        var configPath = ResolveSwarmConfigPath(repoRoot);
        if (!string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath))
        {
            var fromConfig = TryReadWorkspacePathsFromConfig(configPath);
            if (fromConfig.Count > 0)
            {
                return fromConfig;
            }
        }

        return string.IsNullOrWhiteSpace(repoRoot) ? [Path.GetFullPath(baseDir)] : [repoRoot];
    }

    private static string? ResolveSwarmConfigPath(string? repoRoot)
    {
        var envConfig = AgentsFlowEnvironment.GetVariable("AGENTSFLOW_SWARM_CONFIG");
        if (!string.IsNullOrWhiteSpace(envConfig))
        {
            return Path.GetFullPath(envConfig);
        }

        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            var localConfig = Path.Combine(repoRoot, "swarm.config.json");
            if (File.Exists(localConfig))
            {
                return localConfig;
            }
        }

        return null;
    }

    private static List<string> TryReadWorkspacePathsFromConfig(string configPath)
    {
        var results = new List<string>();
        try
        {
            using var stream = File.OpenRead(configPath);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("workspaces", out var workspaces) ||
                workspaces.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var ws in workspaces.EnumerateArray())
            {
                if (ws.ValueKind != JsonValueKind.Object ||
                    !ws.TryGetProperty("repoPath", out var repoPathElem) ||
                    repoPathElem.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var raw = repoPathElem.GetString();
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var expanded = ExpandEnvPlaceholders(raw);
                if (expanded is not null && Directory.Exists(expanded))
                {
                    results.Add(Path.GetFullPath(expanded));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return results;
    }

    private static string? ExpandEnvPlaceholders(string raw)
    {
        var unresolved = false;
        var expanded = EnvPlaceholderRegex().Replace(raw, match =>
        {
            var varName = match.Groups["name"].Value;
            var value = Environment.GetEnvironmentVariable(varName);
            if (string.IsNullOrWhiteSpace(value))
            {
                unresolved = true;
                return match.Value;
            }

            return value;
        });

        return unresolved ? null : expanded;
    }

    private static string? FindGitOrSolutionRoot(string startDirectory)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            var slnx = Path.Combine(current.FullName, "AGENTSflow.slnx");
            var dotGit = Path.Combine(current.FullName, ".git");
            if (File.Exists(slnx) || Directory.Exists(dotGit) || File.Exists(dotGit))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }
}
