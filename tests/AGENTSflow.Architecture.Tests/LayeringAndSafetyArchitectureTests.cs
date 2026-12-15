using System.Reflection;
using System.Xml.Linq;
using AGENTSflow.Scheduler.Core.Engine;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Bridge;
using AGENTSflow.SwarmBus.Mcp;
using Xunit;

namespace AGENTSflow.Architecture.Tests;

/// <summary>
/// Structural architecture fitness tests enforcing RF-01 layering boundaries across
/// <c>AGENTSflow.SwarmBus.Core</c>, <c>AGENTSflow.SwarmBus.Mcp</c>, and <c>AGENTSflow.Dashboard.Api</c>.
/// </summary>
public sealed class LayeringAndSafetyArchitectureTests
{
    private static readonly string[] CoreForbiddenPrefixes =
    [
        "Microsoft.AspNetCore",
        "AGENTSflow.Dashboard",
        "AGENTSflow.SwarmBus.Mcp",
        "AGENTSflow.SwarmBus.Federation",
        "MQTTnet",
    ];

    private static readonly string[] McpForbiddenPrefixes =
    [
        "Microsoft.AspNetCore",
        "AGENTSflow.Dashboard",
    ];

    private static readonly string[] FederationForbiddenPrefixes =
    [
        "Microsoft.AspNetCore",
        "AGENTSflow.Dashboard",
        "AGENTSflow.SwarmBus.Mcp",
    ];

    [Fact]
    public void SwarmBusCore_HasZeroAssemblyReferencesToAspNetCoreDashboardOrMcp()
    {
        var coreAssembly = typeof(WorkspaceIdAliases).Assembly;
        var referencedNames = coreAssembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name ?? string.Empty)
            .ToList();

        Assert.NotEmpty(referencedNames);
        AssertNoMatchingPrefix(referencedNames, CoreForbiddenPrefixes, "AGENTSflow.SwarmBus.Core assembly references");
    }

    [Fact]
    public void SwarmBusCore_Csproj_HasZeroReferencesToAspNetCoreDashboardOrMcp()
    {
        var repoRoot = FindRepositoryRoot();
        var csprojPath = Path.Combine(repoRoot, "src", "AGENTSflow.SwarmBus.Core", "AGENTSflow.SwarmBus.Core.csproj");

        var (sdk, references) = ReadCsprojReferences(csprojPath);
        Assert.Equal("Microsoft.NET.Sdk", sdk);
        Assert.Contains("Microsoft.Data.Sqlite", references, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(references, CoreForbiddenPrefixes, "AGENTSflow.SwarmBus.Core.csproj references");
    }

    [Fact]
    public void SwarmBusMcp_HasZeroAssemblyAndCsprojReferencesToAspNetCoreOrDashboard()
    {
        var mcpAssembly = typeof(SwarmBusToolCatalog).Assembly;
        var referencedAssemblies = mcpAssembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name ?? string.Empty)
            .ToList();

        Assert.Contains("AGENTSflow.SwarmBus.Core", referencedAssemblies, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(referencedAssemblies, McpForbiddenPrefixes, "AGENTSflow.SwarmBus.Mcp assembly references");

        var repoRoot = FindRepositoryRoot();
        var csprojPath = Path.Combine(repoRoot, "src", "AGENTSflow.SwarmBus.Mcp", "AGENTSflow.SwarmBus.Mcp.csproj");
        var (sdk, csprojReferences) = ReadCsprojReferences(csprojPath);

        Assert.Equal("Microsoft.NET.Sdk", sdk);
        Assert.Contains("AGENTSflow.SwarmBus.Core", csprojReferences, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(csprojReferences, McpForbiddenPrefixes, "AGENTSflow.SwarmBus.Mcp.csproj references");
    }

    [Fact]
    public void SchedulerCore_HasZeroAssemblyAndCsprojReferencesToAspNetCoreDashboardOrMcp()
    {
        var schedulerAssembly = typeof(RoutineSchedulerEngine).Assembly;
        var referencedAssemblies = schedulerAssembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name ?? string.Empty)
            .ToList();

        Assert.Contains("AGENTSflow.SwarmBus.Core", referencedAssemblies, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(referencedAssemblies, CoreForbiddenPrefixes, "AGENTSflow.Scheduler.Core assembly references");

        var repoRoot = FindRepositoryRoot();
        var csprojPath = Path.Combine(repoRoot, "src", "AGENTSflow.Scheduler.Core", "AGENTSflow.Scheduler.Core.csproj");
        var (sdk, csprojReferences) = ReadCsprojReferences(csprojPath);

        Assert.Equal("Microsoft.NET.Sdk", sdk);
        Assert.Contains("AGENTSflow.SwarmBus.Core", csprojReferences, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(csprojReferences, CoreForbiddenPrefixes, "AGENTSflow.Scheduler.Core.csproj references");
    }

    [Fact]
    public void SwarmBusFederationMqtt_HasZeroAssemblyAndCsprojReferencesToAspNetCoreDashboardOrMcp()
    {
        var federationAssembly = typeof(SwarmBusMqttFederationBridge).Assembly;
        var referencedAssemblies = federationAssembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name ?? string.Empty)
            .ToList();

        Assert.Contains("AGENTSflow.SwarmBus.Core", referencedAssemblies, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(referencedAssemblies, FederationForbiddenPrefixes, "AGENTSflow.SwarmBus.Federation.Mqtt assembly references");

        var repoRoot = FindRepositoryRoot();
        var csprojPath = Path.Combine(repoRoot, "src", "AGENTSflow.SwarmBus.Federation.Mqtt", "AGENTSflow.SwarmBus.Federation.Mqtt.csproj");
        var (sdk, csprojReferences) = ReadCsprojReferences(csprojPath);

        Assert.Equal("Microsoft.NET.Sdk", sdk);
        Assert.Contains("AGENTSflow.SwarmBus.Core", csprojReferences, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("MQTTnet", csprojReferences, StringComparer.OrdinalIgnoreCase);
        AssertNoMatchingPrefix(csprojReferences, FederationForbiddenPrefixes, "AGENTSflow.SwarmBus.Federation.Mqtt.csproj references");
    }

    [Fact]
    public void WorkspaceIdAliases_IsDeclaredExclusivelyInSwarmBusCore()
    {
        Assembly[] productionAssemblies =
        [
            typeof(WorkspaceIdAliases).Assembly,
            typeof(SwarmBusToolCatalog).Assembly,
            typeof(global::Program).Assembly,
        ];

        var matchingTypes = productionAssemblies
            .SelectMany(static a => a.GetTypes())
            .Where(static t => string.Equals(t.Name, nameof(WorkspaceIdAliases), StringComparison.Ordinal))
            .ToList();

        var single = Assert.Single(matchingTypes);
        Assert.Equal(typeof(WorkspaceIdAliases), single);
        Assert.Equal("AGENTSflow.SwarmBus.Core", single.Assembly.GetName().Name);
        Assert.Equal("AGENTSflow.SwarmBus.Core.Contracts.WorkspaceIdAliases", single.FullName);
    }

    [Fact]
    public void TopLevelSolution_ReferencesAllSixProjectsAndRetiresNestedDashboardSolution()
    {
        var repoRoot = FindRepositoryRoot();
        var slnxPath = Path.Combine(repoRoot, "AGENTSflow.slnx");
        Assert.True(File.Exists(slnxPath), $"Expected root solution at '{slnxPath}'.");
        var dashboardDir = Path.Combine(repoRoot, "dashboard");
        if (Directory.Exists(dashboardDir))
        {
            Assert.Empty(Directory.EnumerateFiles(dashboardDir, "*.slnx", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(dashboardDir, "*.csproj", SearchOption.AllDirectories));
        }

        var doc = XDocument.Load(slnxPath);
        var projectPaths = doc
            .Descendants("Project")
            .Select(static p => p.Attribute("Path")?.Value ?? string.Empty)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();

        string[] expectedProjects =
        [
            "src/AGENTSflow.Cli/AGENTSflow.Cli.csproj",
            "src/AGENTSflow.Dashboard.Api/AGENTSflow.Dashboard.Api.csproj",
            "src/AGENTSflow.Scheduler.Core/AGENTSflow.Scheduler.Core.csproj",
            "src/AGENTSflow.SwarmBus.Core/AGENTSflow.SwarmBus.Core.csproj",
            "src/AGENTSflow.SwarmBus.Federation.Mqtt/AGENTSflow.SwarmBus.Federation.Mqtt.csproj",
            "src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj",
            "tests/AGENTSflow.Architecture.Tests/AGENTSflow.Architecture.Tests.csproj",
            "tests/AGENTSflow.Dashboard.Api.Tests/AGENTSflow.Dashboard.Api.Tests.csproj",
            "tests/AGENTSflow.Scheduler.Tests/AGENTSflow.Scheduler.Tests.csproj",
            "tests/AGENTSflow.SwarmBus.Federation.Tests/AGENTSflow.SwarmBus.Federation.Tests.csproj",
            "tests/AGENTSflow.SwarmBus.Tests/AGENTSflow.SwarmBus.Tests.csproj",
        ];

        Assert.Equal(expectedProjects, projectPaths);
        foreach (var relative in projectPaths)
        {
            var fullProjectPath = Path.Combine(repoRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullProjectPath), $"Solution project missing on disk: '{fullProjectPath}'.");
        }
    }

    [Fact]
    public void ProductionSourceFiles_NeverExceed500Lines_AndWebTestSuitesNeverExceed700Lines()
    {
        const int MaxProductionSourceLines = 500;
        const int MaxWebTestSuiteLines = 700;

        var repoRoot = FindRepositoryRoot();
        var srcRoot = Path.Combine(repoRoot, "src");
        Assert.True(Directory.Exists(srcRoot), $"Expected top-level src directory at '{srcRoot}'.");

        var skippedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj",
            "node_modules",
            "dist",
            ".vite",
            "coverage",
        };

        var sourceExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs",
            ".ts",
            ".tsx",
        };

        var violations = new List<string>();
        var inspectedCount = 0;
        var pending = new Stack<string>();
        pending.Push(srcRoot);

        while (pending.Count > 0)
        {
            var currentDir = pending.Pop();
            foreach (var subDir in Directory.EnumerateDirectories(currentDir))
            {
                if (!skippedDirectories.Contains(Path.GetFileName(subDir)))
                {
                    pending.Push(subDir);
                }
            }

            foreach (var file in Directory.EnumerateFiles(currentDir))
            {
                if (!sourceExtensions.Contains(Path.GetExtension(file)))
                {
                    continue;
                }

                inspectedCount++;
                var relative = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                var isWebTest = relative.StartsWith("src/AGENTSflow.Dashboard.Web/src/test/", StringComparison.OrdinalIgnoreCase) ||
                                relative.EndsWith(".test.ts", StringComparison.OrdinalIgnoreCase) ||
                                relative.EndsWith(".test.tsx", StringComparison.OrdinalIgnoreCase);

                var ceiling = isWebTest ? MaxWebTestSuiteLines : MaxProductionSourceLines;
                var lineCount = File.ReadAllLines(file).Length;
                if (lineCount > ceiling)
                {
                    violations.Add(FormattableString.Invariant($"{relative} ({lineCount} lines > {ceiling})"));
                }
            }
        }

        Assert.True(inspectedCount >= 120, $"Expected to inspect at least 120 source files under src/, found {inspectedCount}.");
        Assert.True(
            violations.Count == 0,
            "Source file(s) under src/ exceeded the RF-01 line-count ceiling:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, violations.OrderBy(static v => v, StringComparer.Ordinal)));
    }

    private static (string Sdk, List<string> References) ReadCsprojReferences(string csprojPath)
    {
        Assert.True(File.Exists(csprojPath), $"Expected project file at '{csprojPath}'.");
        var doc = XDocument.Load(csprojPath);
        var root = doc.Root ?? throw new InvalidOperationException($"Missing root <Project> in '{csprojPath}'.");
        var sdk = root.Attribute("Sdk")?.Value ?? string.Empty;

        var references = new List<string>();
        foreach (var elementName in new[] { "PackageReference", "FrameworkReference" })
        {
            foreach (var elem in root.Descendants(elementName))
            {
                var include = elem.Attribute("Include")?.Value;
                if (!string.IsNullOrWhiteSpace(include))
                {
                    references.Add(include.Trim());
                }
            }
        }

        foreach (var elem in root.Descendants("ProjectReference"))
        {
            var include = elem.Attribute("Include")?.Value;
            if (!string.IsNullOrWhiteSpace(include))
            {
                var normalized = include.Trim().Replace('\\', '/');
                references.Add(Path.GetFileNameWithoutExtension(normalized));
            }
        }

        return (sdk, references);
    }

    private static void AssertNoMatchingPrefix(List<string> actualItems, string[] forbiddenPrefixes, string context)
    {
        var violations = actualItems
            .Where(item => forbiddenPrefixes.Any(prefix => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.True(
            violations.Count == 0,
            $"Forbidden reference(s) detected in {context}: {string.Join(", ", violations)}");
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")) &&
                File.Exists(Path.Combine(current.FullName, "Directory.Build.props")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing AGENTSflow.slnx.");
    }
}
