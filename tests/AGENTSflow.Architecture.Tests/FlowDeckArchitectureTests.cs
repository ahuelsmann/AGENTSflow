using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Mcp;
using Xunit;

namespace AGENTSflow.Architecture.Tests;

/// <summary>
/// Structural architecture fitness tests for FlowDeck (#70 Slices 4 &amp; 5):
/// 1. <c>AGENTSflow.SwarmBus.Mcp</c> has zero binary/source references to <c>ResolveFlowDeckApproval*</c>,
///    and every C# source file under <c>src/</c> stays within the 450-line budget.
/// 2. Only files inside <c>src/AGENTSflow.Dashboard.Api/FlowDeck/</c> map <c>MapPost</c> in <c>AGENTSflow.Dashboard.Api</c>.
/// </summary>
public sealed partial class FlowDeckArchitectureTests
{
    private const int MaxCSharpSourceLines = 450;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        "node_modules",
        "dist",
    };

    [GeneratedRegex(@"\bMap(Post|Put|Delete|Patch)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex MutatingRouteMapRegex();

    [Fact]
    public void SwarmBusMcp_HasZeroReferencesToResolveFlowDeckApproval_AndCSharpFilesStayWithin450Lines()
    {
        var mcpAssemblyPath = typeof(SwarmBusToolCatalog).Assembly.Location;
        Assert.True(File.Exists(mcpAssemblyPath), $"Expected compiled MCP assembly at '{mcpAssemblyPath}'.");

        var memberRefNames = new List<string>();
        var methodDefNames = new List<string>();

        using (var stream = File.OpenRead(mcpAssemblyPath))
        using (var peReader = new PEReader(stream))
        {
            var metadata = peReader.GetMetadataReader();
            foreach (var handle in metadata.MemberReferences)
            {
                var memberRef = metadata.GetMemberReference(handle);
                memberRefNames.Add(metadata.GetString(memberRef.Name));
            }

            foreach (var handle in metadata.MethodDefinitions)
            {
                var methodDef = metadata.GetMethodDefinition(handle);
                methodDefNames.Add(metadata.GetString(methodDef.Name));
            }
        }

        Assert.Contains("RequestFlowDeckApprovalAsync", memberRefNames, StringComparer.Ordinal);
        Assert.Contains("AppendFlowDeckEventAsync", memberRefNames, StringComparer.Ordinal);

        Assert.DoesNotContain(
            memberRefNames,
            static name => name.StartsWith("ResolveFlowDeckApproval", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            methodDefNames,
            static name => name.StartsWith("ResolveFlowDeckApproval", StringComparison.OrdinalIgnoreCase));

        var repoRoot = FindRepositoryRoot();
        var mcpSrcDir = Path.Combine(repoRoot, "src", "AGENTSflow.SwarmBus.Mcp");
        foreach (var file in EnumerateCSharpFiles(mcpSrcDir))
        {
            var source = File.ReadAllText(file, Encoding.UTF8);
            Assert.DoesNotContain("ResolveFlowDeckApproval", source, StringComparison.OrdinalIgnoreCase);
        }

        var srcRoot = Path.Combine(repoRoot, "src");
        var oversized = new List<string>();
        var inspectedCSharpFiles = 0;

        foreach (var csFile in EnumerateCSharpFiles(srcRoot))
        {
            inspectedCSharpFiles++;
            var lineCount = File.ReadAllLines(csFile).Length;
            if (lineCount > MaxCSharpSourceLines)
            {
                var rel = Path.GetRelativePath(repoRoot, csFile).Replace('\\', '/');
                oversized.Add($"{rel} ({lineCount} lines > {MaxCSharpSourceLines})");
            }
        }

        Assert.True(inspectedCSharpFiles >= 70, $"Expected at least 70 C# files under src/, found {inspectedCSharpFiles}.");
        Assert.True(
            oversized.Count == 0,
            "C# file(s) under src/ exceeded the 450-line Slice 4-5 architecture gate:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, oversized));
    }

    [Fact]
    public void DashboardApi_MapsPostEndpointsExclusivelyInsideFlowDeckDirectory()
    {
        var repoRoot = FindRepositoryRoot();
        var apiRoot = Path.Combine(repoRoot, "src", "AGENTSflow.Dashboard.Api");
        Assert.True(Directory.Exists(apiRoot), $"Expected Dashboard.Api directory at '{apiRoot}'.");

        var flowDeckMatches = new List<string>();
        var outsideViolations = new List<string>();

        foreach (var csFile in EnumerateCSharpFiles(apiRoot))
        {
            var relative = Path.GetRelativePath(apiRoot, csFile).Replace('\\', '/');
            var stripped = StripCommentsAndStrings(File.ReadAllText(csFile, Encoding.UTF8));

            if (!MutatingRouteMapRegex().IsMatch(stripped))
            {
                continue;
            }

            if (relative.StartsWith("FlowDeck/", StringComparison.Ordinal))
            {
                flowDeckMatches.Add(relative);
            }
            else
            {
                outsideViolations.Add(relative);
            }
        }

        Assert.NotEmpty(flowDeckMatches);
        Assert.True(
            outsideViolations.Count == 0,
            "Mutating endpoint mapping (MapPost/MapPut/MapDelete/MapPatch) found outside src/AGENTSflow.Dashboard.Api/FlowDeck/:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, outsideViolations));
    }

    private static List<string> EnumerateCSharpFiles(string rootDir)
    {
        var files = new List<string>();
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(sub)))
                {
                    stack.Push(sub);
                }
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
            {
                files.Add(file);
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static string StripCommentsAndStrings(string source)
    {
        var sb = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }

                continue;
            }

            if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    i++;
                }

                i += 2;
                continue;
            }

            if (source[i] == '"')
            {
                sb.Append("\"\"");
                i++;
                while (i < source.Length && source[i] != '"')
                {
                    if (source[i] == '\\' && i + 1 < source.Length)
                    {
                        i += 2;
                        continue;
                    }

                    i++;
                }

                i++;
                continue;
            }

            sb.Append(source[i]);
            i++;
        }

        return sb.ToString();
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
