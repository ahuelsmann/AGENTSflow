using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

/// <summary>
/// Backwards-compatible AGENTSflow #69 transition: <c>AGENTSFLOW_*</c> wins, <c>MOBADEV_*</c> remains a fallback,
/// and <c>%LOCALAPPDATA%\AGENTSflow</c> only falls back to an existing <c>%LOCALAPPDATA%\MOBAdev</c> file.
/// </summary>
[Collection("EnvVarTests")]
public sealed class AgentsFlowEnvironmentTests
{
    [Fact]
    public void GetVariable_PrefersCurrentNameAndFallsBackToLegacyName()
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["MOBADEV_CODEX_EXE"] = "  legacy.exe ",
        };

        Assert.Equal("legacy.exe", AgentsFlowEnvironment.GetVariable("AGENTSFLOW_CODEX_EXE", Lookup));

        env["AGENTSFLOW_CODEX_EXE"] = " current.exe";
        Assert.Equal("current.exe", AgentsFlowEnvironment.GetVariable("AGENTSFLOW_CODEX_EXE", Lookup));

        env["AGENTSFLOW_CODEX_EXE"] = "   ";
        Assert.Equal("legacy.exe", AgentsFlowEnvironment.GetVariable("AGENTSFLOW_CODEX_EXE", Lookup));

        env.Clear();
        Assert.Null(AgentsFlowEnvironment.GetVariable("AGENTSFLOW_CODEX_EXE", Lookup));

        string? Lookup(string name) => env.TryGetValue(name, out var value) ? value : null;
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("AGENTSFLOW_")]
    [InlineData("MOBADEV_CODEX_EXE")]
    [InlineData("agentsflow_codex_exe")]
    public void GetLegacyVariableName_RejectsNonAgentsFlowNames(string name)
    {
        Assert.Throws<ArgumentException>(() => AgentsFlowEnvironment.GetLegacyVariableName(name));
    }

    [Fact]
    public void GetLegacyVariableName_MapsPrefix()
    {
        Assert.Equal("MOBADEV_SWARM_BUS_V2_DB", AgentsFlowEnvironment.GetLegacyVariableName("AGENTSFLOW_SWARM_BUS_V2_DB"));
    }

    [Fact]
    public void ResolveAppDataFilePath_UsesAgentsFlowUnlessOnlyLegacyFileExists()
    {
        using var fx = new TempBusFixture();
        var root = Path.Combine(fx.RootPath, "localappdata");
        var current = Path.Combine(root, "AGENTSflow", "swarm-bus-v2.db");
        var legacy = Path.Combine(root, "MOBAdev", "swarm-bus-v2.db");

        // Fresh install: neither exists -> new AGENTSflow folder.
        Assert.Equal(current, AgentsFlowEnvironment.ResolveAppDataFilePath(root, "swarm-bus-v2.db"));

        // Existing installation: only the legacy file exists -> keep using it.
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, string.Empty);
        Assert.Equal(legacy, AgentsFlowEnvironment.ResolveAppDataFilePath(root, "swarm-bus-v2.db"));

        // Migrated installation: the new file wins.
        Directory.CreateDirectory(Path.GetDirectoryName(current)!);
        File.WriteAllText(current, string.Empty);
        Assert.Equal(current, AgentsFlowEnvironment.ResolveAppDataFilePath(root, "swarm-bus-v2.db"));

        Assert.Equal([current, legacy], AgentsFlowEnvironment.GetAppDataFileCandidates(root, "swarm-bus-v2.db"));
    }

    [Theory]
    [InlineData("", "swarm-bus.db")]
    [InlineData("C:\\root", "")]
    [InlineData("C:\\root", "..")]
    [InlineData("C:\\root", "sub\\swarm-bus.db")]
    [InlineData("C:\\root", "sub/swarm-bus.db")]
    [InlineData("C:\\root", "C:swarm-bus.db")]
    public void ResolveAppDataFilePath_FailsClosedOnInvalidInput(string root, string fileName)
    {
        Assert.Throws<ArgumentException>(() => AgentsFlowEnvironment.ResolveAppDataFilePath(root, fileName));
    }

    [Fact]
    public void SwarmBusStore_HonorsDeprecatedMobaDevVariables()
    {
        using var fx = new TempBusFixture();
        string[] names = ["AGENTSFLOW_SWARM_BUS_DB", "AGENTSFLOW_SWARM_BUS_V2_DB", "MOBADEV_SWARM_BUS_DB", "MOBADEV_SWARM_BUS_V2_DB"];
        var originals = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            var legacyV2 = Path.Combine(fx.RootPath, "legacy-env", "swarm-bus-v2.db");
            var legacyNodeDb = Path.Combine(fx.RootPath, "legacy-node", "swarm-bus.db");
            Environment.SetEnvironmentVariable("MOBADEV_SWARM_BUS_V2_DB", legacyV2);
            Environment.SetEnvironmentVariable("MOBADEV_SWARM_BUS_DB", legacyNodeDb);

            // Deprecated v2 override still resolves while AGENTSFLOW_SWARM_BUS_V2_DB is unset.
            Assert.Equal(Path.GetFullPath(legacyV2), SwarmBusStore.ResolveDefaultDbPath());

            // The new name wins once set.
            var currentV2 = Path.Combine(fx.RootPath, "current-env", "swarm-bus-v2.db");
            Environment.SetEnvironmentVariable("AGENTSFLOW_SWARM_BUS_V2_DB", currentV2);
            Assert.Equal(Path.GetFullPath(currentV2), SwarmBusStore.ResolveDefaultDbPath());

            // The live Node DB stays protected under its deprecated name, even when the new name points elsewhere.
            Environment.SetEnvironmentVariable("AGENTSFLOW_SWARM_BUS_DB", Path.Combine(fx.RootPath, "other", "swarm-bus.db"));
            Assert.Throws<InvalidOperationException>(() => new SwarmBusStore(legacyNodeDb));
        }
        finally
        {
            foreach (var (name, value) in originals)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}
