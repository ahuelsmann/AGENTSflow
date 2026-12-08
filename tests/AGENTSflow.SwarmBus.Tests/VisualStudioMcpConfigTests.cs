using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Mcp;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed partial class VisualStudioMcpConfigTests
{
    private const string ExpectedMcpSchemaUrl = "https://json.schemastore.org/mcp.json";

    [GeneratedRegex(@"[A-Za-z]:[\\/]Users[\\/]|/(?:Users|home)/|[A-Za-z]:[\\/]Repo\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex PersonalOrCheckoutPathRegex();

    [Fact]
    public void ExampleVisualStudioMcpJson_ConformsToStdioSchema_AndHasNoHardcodedUserPaths()
    {
        var repoRoot = FindRepositoryRoot();
        var mcpJsonPath = Path.Combine(repoRoot, "examples", "visual-studio", ".mcp.json");
        Assert.True(File.Exists(mcpJsonPath), $"Expected template at '{mcpJsonPath}'.");

        var bytes = File.ReadAllBytes(mcpJsonPath);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "examples/visual-studio/.mcp.json must be UTF-8 without BOM.");

        var rawJson = Encoding.UTF8.GetString(bytes);
        Assert.False(
            PersonalOrCheckoutPathRegex().IsMatch(rawJson),
            "examples/visual-studio/.mcp.json must not contain hardcoded user or checkout paths.");

        using var doc = JsonDocument.Parse(rawJson);
        AssertValidVisualStudioStdioConfig(doc.RootElement, out var command, out var args);

        Assert.Equal("dotnet", command);
        Assert.Equal(
            [
                "run",
                "--project",
                "${workspaceFolder}/src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj",
                "-c",
                "Release",
                "--no-build"
            ],
            args);

        var projectArg = args[2];
        var relativeCsproj = projectArg["${workspaceFolder}/".Length..].Replace('/', Path.DirectorySeparatorChar);
        var csprojPath = Path.Combine(repoRoot, relativeCsproj);
        Assert.True(File.Exists(csprojPath), $"Referenced project in .mcp.json does not exist: '{csprojPath}'.");
    }

    [Fact]
    public void SwarmBusToolCatalog_ExposesValidMcpToolSchemas_ForVisualStudioTools()
    {
        var tools = SwarmBusToolCatalog.BuildToolDefinitions();
        Assert.NotEmpty(tools);

        var toolsByName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var node in tools)
        {
            var toolObj = Assert.IsType<JsonObject>(node);
            var name = toolObj["name"]?.GetValue<string>();
            var description = toolObj["description"]?.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(name), "Every MCP tool must have a non-empty name.");
            Assert.False(string.IsNullOrWhiteSpace(description), $"Tool '{name}' must have a non-empty description.");
            Assert.True(toolsByName.TryAdd(name!, toolObj), $"Duplicate MCP tool definition '{name}'.");

            var inputSchema = Assert.IsType<JsonObject>(toolObj["inputSchema"]);
            Assert.Equal("object", inputSchema["type"]?.GetValue<string>());

            var properties = Assert.IsType<JsonObject>(inputSchema["properties"]);
            Assert.NotEmpty(properties);

            var required = Assert.IsType<JsonArray>(inputSchema["required"]);
            foreach (var reqItem in required)
            {
                var reqName = reqItem?.GetValue<string>();
                Assert.False(string.IsNullOrWhiteSpace(reqName));
                Assert.True(
                    properties.ContainsKey(reqName!),
                    $"Tool '{name}' declares required property '{reqName}' that is missing from properties.");
            }
        }

        VerifyToolSchema(toolsByName, "bus_project_sync", ["action"], ["workspace_id", "agent", "active_goal", "current_slice"]);
        VerifyToolSchema(toolsByName, "bus_locks", ["action"], ["workspace_id", "agent", "paths"]);
        VerifyToolSchema(toolsByName, "bus_status", [], ["workspace_id", "limit"]);
        VerifyToolSchema(toolsByName, "bus_inbox", ["agent"], ["workspace_id", "unread_only", "limit"]);
    }

    [Fact]
    public void ExportVisualStudioMcpConfigScript_GeneratesValidJson_ResolvesRelativePaths_AndProtectsExistingFiles()
    {
        var pwsh = ResolvePwshPath();
        Assert.False(string.IsNullOrWhiteSpace(pwsh), "pwsh is required to verify scripts/Export-VisualStudioMcpConfig.ps1.");

        var repoRoot = FindRepositoryRoot();
        var scriptPath = Path.Combine(repoRoot, "scripts", "Export-VisualStudioMcpConfig.ps1");
        Assert.True(File.Exists(scriptPath), $"Expected script at '{scriptPath}'.");

        var mcpDll = Path.Combine(AppContext.BaseDirectory, "AGENTSflow.SwarmBus.Mcp.dll");
        Assert.True(File.Exists(mcpDll), $"Expected compiled MCP assembly at '{mcpDll}'.");

        var tempDir = Path.Combine(Path.GetTempPath(), "agentsflow-vs-mcp-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var linkedParent = Path.Combine(tempDir, "linked-vs");
        try
        {
            var targetPath = Path.Combine(tempDir, "nested", ".mcp.json");

            var initialRun = RunPwshScript(
                pwsh!,
                scriptPath,
                "-TargetPath", targetPath,
                "-WorkspaceId", "sample-ws",
                "-BinaryPath", mcpDll);
            Assert.True(initialRun.ExitCode == 0, $"Export script failed: {initialRun.StdErr}\n{initialRun.StdOut}");
            Assert.True(File.Exists(targetPath), "Export script did not create the target .mcp.json file.");

            var bytes = File.ReadAllBytes(targetPath);
            Assert.False(
                bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "Generated .mcp.json must be UTF-8 without BOM.");

            using (var doc = JsonDocument.Parse(bytes))
            {
                AssertValidVisualStudioStdioConfig(doc.RootElement, out var command, out var args);
                Assert.Equal("dotnet", command);
                Assert.Equal([Path.GetFullPath(mcpDll)], args);

                var env = doc.RootElement
                    .GetProperty("servers")
                    .GetProperty("mobai-swarm-bus")
                    .GetProperty("env");
                Assert.Equal("sample-ws", env.GetProperty("AGENTSFLOW_SWARM_WORKSPACE").GetString());
            }

            // Without -Force, overwriting must fail and preserve original content.
            var refuseOverwrite = RunPwshScript(
                pwsh!,
                scriptPath,
                "-TargetPath", targetPath,
                "-WorkspaceId", "other-ws",
                "-BinaryPath", mcpDll);
            Assert.NotEqual(0, refuseOverwrite.ExitCode);
            Assert.Contains("sample-ws", File.ReadAllText(targetPath, Encoding.UTF8), StringComparison.Ordinal);

            // With -Force and an executable binary path, command points directly to the binary and args is empty.
            var dummyExe = Path.Combine(tempDir, "bin", "AGENTSflow.SwarmBus.Mcp.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(dummyExe)!);
            File.WriteAllText(dummyExe, string.Empty, Encoding.UTF8);

            var relativeTargetResult = RunPwshCommand(
                pwsh!,
                tempDir,
                $"& '{scriptPath.Replace("'", "''", StringComparison.Ordinal)}' -TargetPath 'nested/.mcp.json' -WorkspaceId 'updated-ws' -BinaryPath 'bin/AGENTSflow.SwarmBus.Mcp.exe' -Force");
            Assert.True(relativeTargetResult.ExitCode == 0, $"Forced relative export failed: {relativeTargetResult.StdErr}");

            using (var exeDoc = JsonDocument.Parse(File.ReadAllBytes(targetPath)))
            {
                AssertValidVisualStudioStdioConfig(exeDoc.RootElement, out var exeCommand, out var exeArgs);
                Assert.Equal(Path.GetFullPath(dummyExe), exeCommand);
                Assert.Empty(exeArgs);

                var env = exeDoc.RootElement
                    .GetProperty("servers")
                    .GetProperty("mobai-swarm-bus")
                    .GetProperty("env");
                Assert.Equal("updated-ws", env.GetProperty("AGENTSFLOW_SWARM_WORKSPACE").GetString());
            }

            // Junction/symlink in a parent directory must be rejected both without and with -Force.
            var redirectedTargetDir = Path.Combine(tempDir, "redirected-target");
            Directory.CreateDirectory(redirectedTargetDir);
            var existingInRedirected = Path.Combine(redirectedTargetDir, ".mcp.json");
            File.WriteAllText(existingInRedirected, "{\"sentinel\":true}", Encoding.UTF8);

            Assert.True(
                TryCreateDirectoryLinkOrJunction(linkedParent, redirectedTargetDir),
                "Failed to create directory junction/symlink for safety regression test.");

            var linkChildTarget = Path.Combine(linkedParent, ".mcp.json");
            var linkNewTarget = Path.Combine(linkedParent, "sub", "new.mcp.json");

            var noForceNew = RunPwshScript(pwsh!, scriptPath, "-TargetPath", linkNewTarget, "-BinaryPath", mcpDll);
            Assert.NotEqual(0, noForceNew.ExitCode);
            Assert.False(Directory.Exists(Path.Combine(redirectedTargetDir, "sub")));

            var withForceExisting = RunPwshScript(pwsh!, scriptPath, "-TargetPath", linkChildTarget, "-BinaryPath", mcpDll, "-Force");
            Assert.NotEqual(0, withForceExisting.ExitCode);
            Assert.Equal("{\"sentinel\":true}", File.ReadAllText(existingInRedirected, Encoding.UTF8));
        }
        finally
        {
            if (Directory.Exists(linkedParent))
            {
                Directory.Delete(linkedParent, recursive: false);
            }

            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void AssertValidVisualStudioStdioConfig(
        JsonElement root,
        out string command,
        out string[] args)
    {
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.True(root.TryGetProperty("$schema", out var schemaElem));
        Assert.Equal(ExpectedMcpSchemaUrl, schemaElem.GetString());

        Assert.True(root.TryGetProperty("servers", out var serversElem));
        Assert.Equal(JsonValueKind.Object, serversElem.ValueKind);
        Assert.True(serversElem.TryGetProperty("mobai-swarm-bus", out var serverElem));
        Assert.Equal(JsonValueKind.Object, serverElem.ValueKind);

        Assert.Equal("stdio", serverElem.GetProperty("type").GetString());
        command = serverElem.GetProperty("command").GetString() ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(command));

        var argsElem = serverElem.GetProperty("args");
        Assert.Equal(JsonValueKind.Array, argsElem.ValueKind);
        args = argsElem.EnumerateArray()
            .Select(static item =>
            {
                Assert.Equal(JsonValueKind.String, item.ValueKind);
                var value = item.GetString();
                Assert.False(string.IsNullOrWhiteSpace(value));
                return value!;
            })
            .ToArray();
    }

    private static void VerifyToolSchema(
        Dictionary<string, JsonObject> toolsByName,
        string toolName,
        string[] expectedRequired,
        string[] expectedProperties)
    {
        Assert.True(toolsByName.TryGetValue(toolName, out var toolObj), $"Missing MCP tool '{toolName}'.");
        var inputSchema = Assert.IsType<JsonObject>(toolObj["inputSchema"]);
        var properties = Assert.IsType<JsonObject>(inputSchema["properties"]);
        var required = Assert.IsType<JsonArray>(inputSchema["required"])
            .Select(static item => item?.GetValue<string>() ?? string.Empty)
            .ToArray();

        Assert.Equal(expectedRequired, required);
        foreach (var propName in expectedProperties)
        {
            Assert.True(
                properties.ContainsKey(propName),
                $"Tool '{toolName}' inputSchema.properties is missing '{propName}'.");
            var propObj = Assert.IsType<JsonObject>(properties[propName]);
            Assert.False(string.IsNullOrWhiteSpace(propObj["type"]?.GetValue<string>()));
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPwshScript(
        string pwshPath,
        string scriptPath,
        params string[] scriptArgs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pwshPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var arg in scriptArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start pwsh process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(15_000), "pwsh script timed out.");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPwshCommand(
        string pwshPath,
        string workingDirectory,
        string commandText)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pwshPath,
            WorkingDirectory = Path.GetTempPath(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add($"Set-Location -LiteralPath '{workingDirectory.Replace("'", "''", StringComparison.Ordinal)}'; {commandText}");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start pwsh process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(15_000), "pwsh command timed out.");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static bool TryCreateDirectoryLinkOrJunction(string linkPath, string targetPath)
    {
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetPath);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            _ = proc.StandardOutput.ReadToEnd();
            _ = proc.StandardError.ReadToEnd();
            return proc.WaitForExit(5_000) && proc.ExitCode == 0;
        }

        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ResolvePwshPath()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "pwsh.exe", "pwsh" }
            : new[] { "pwsh" };

        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in pathDirs)
        {
            foreach (var exe in candidates)
            {
                var full = Path.Combine(dir, exe);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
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
