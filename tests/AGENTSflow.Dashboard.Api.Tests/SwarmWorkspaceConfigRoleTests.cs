using AGENTSflow.Dashboard.Api.Configuration;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class SwarmWorkspaceConfigRoleTests
{
    [Fact]
    public void Parse_MapsLegacyP1ToP4CapabilityProfilesAndStandingAgentProfilesToCanonicalNames()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "starter.swarm.json"));

        var legacyJson = presetJson
            .Replace("\"Architect\": {", "\"P1\": {", StringComparison.Ordinal)
            .Replace("\"Systems\": {", "\"P2\": {", StringComparison.Ordinal)
            .Replace("\"Creative\": {", "\"P3\": {", StringComparison.Ordinal)
            .Replace("\"Builder\": {", "\"P4\": {", StringComparison.Ordinal)
            .Replace("\"profile\": \"Architect\"", "\"profile\": \"P1\"", StringComparison.Ordinal)
            .Replace("\"profile\": \"Systems\"", "\"profile\": \"P2\"", StringComparison.Ordinal)
            .Replace("\"profile\": \"Creative\"", "\"profile\": \"P3\"", StringComparison.Ordinal);

        Assert.NotEqual(presetJson, legacyJson);

        var config = SwarmWorkspaceConfigLoader.Parse(
            legacyJson,
            repoRoot,
            new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() });

        Assert.Equal(["Architect", "Systems", "Creative", "Builder"], config.CapabilityProfiles.Keys.ToArray());
        Assert.Contains(config.StandingAgents, a => a.Id == "claude-opus" && a.Profile == "Architect");
        Assert.Contains(config.StandingAgents, a => a.Id == "codex" && a.Profile == "Systems");
        Assert.Contains(config.StandingAgents, a => a.Id == "antigravity-gemini" && a.Profile == "Creative");
    }

    [Fact]
    public void Parse_ThrowsWhenBothCanonicalAndLegacyProfileKeysAreProvided()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "starter.swarm.json"));

        var dualKeyJson = presetJson.Replace(
            "\"Architect\": {",
            "\"P1\": { \"description\": \"Legacy\", \"allowedModels\": [\"Opus 5.5\"], \"prohibitedModels\": [\"Claude Fable 5.2\", \"claude-fable-5-2\"] },\n    \"Architect\": {",
            StringComparison.Ordinal);

        Assert.NotEqual(presetJson, dualKeyJson);
        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(
                dualKeyJson,
                repoRoot,
                new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() }));
    }

    [Fact]
    public void Parse_RejectsBuilderTierModelsInCanonicalFrontierProfiles_WhileAllowingLegacyHistoricalP2()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "starter.swarm.json"));

        // Canonical Frontier profile (Architect/Systems/Creative) MUST reject Gemini 4 Hydrogen or GPT-6.3 Astra.
        var badSystems = presetJson.Replace(
            "\"Systems\": {\r\n      \"description\":",
            "\"Systems\": {\r\n      \"description\":")
            .Replace("\"gpt-6.2-sol\",", "\"gpt-6.2-sol\",\n        \"Gemini 4 Hydrogen\",");
        if (badSystems == presetJson)
        {
            badSystems = presetJson.Replace("\"gpt-6.2-sol\",", "\"gpt-6.2-sol\", \"Gemini 4 Hydrogen\",");
        }

        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(
                badSystems,
                repoRoot,
                new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() }));

        // Historical legacy P2 containing GPT-6.3 Astra stays readable for backward compat.
        var legacyP2WithAstra = presetJson
            .Replace("\"Architect\": {", "\"P1\": {", StringComparison.Ordinal)
            .Replace("\"Systems\": {", "\"P2\": {", StringComparison.Ordinal)
            .Replace("\"Creative\": {", "\"P3\": {", StringComparison.Ordinal)
            .Replace("\"Builder\": {", "\"P4\": {", StringComparison.Ordinal)
            .Replace("\"gpt-6.2-sol\"", "\"GPT-6.3 Astra\"", StringComparison.Ordinal)
            .Replace("\"profile\": \"Architect\"", "\"profile\": \"P1\"", StringComparison.Ordinal)
            .Replace("\"profile\": \"Systems\"", "\"profile\": \"P2\"", StringComparison.Ordinal)
            .Replace("\"profile\": \"Creative\"", "\"profile\": \"P3\"", StringComparison.Ordinal);

        var loadedLegacy = SwarmWorkspaceConfigLoader.Parse(
            legacyP2WithAstra,
            repoRoot,
            new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() });
        Assert.Contains("GPT-6.3 Astra", loadedLegacy.CapabilityProfiles["Systems"].AllowedModels);
    }

    [Fact]
    public void Schema_AcceptsLegacyP1ToP4KeysUnderCapabilityProfilesOneOfContract()
    {
        var repoRoot = FindWorktreeRoot();
        using var schemaDoc = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(repoRoot, "schemas", "swarm.config.schema.json")));
        var capProfiles = schemaDoc.RootElement.GetProperty("properties").GetProperty("capabilityProfiles");
        var props = capProfiles.GetProperty("properties");

        foreach (var expectedKey in new[] { "Architect", "Systems", "Creative", "Builder", "P1", "P2", "P3", "P4" })
        {
            Assert.True(props.TryGetProperty(expectedKey, out _), $"Schema missing '{expectedKey}'.");
        }

        Assert.Equal(4, capProfiles.GetProperty("allOf").GetArrayLength());
    }

    [Fact]
    public void Parse_RejectsUnapprovedModelsInCanonicalFrontierProfilesAndNullConcurrentAliasKeys()
    {
        var repoRoot = FindWorktreeRoot();
        var presetJson = File.ReadAllText(Path.Combine(repoRoot, "presets", "starter.swarm.json"));

        var unapprovedFrontierJson = presetJson.Replace(
            "\"gpt-6.2-sol\",",
            "\"gpt-6.2-sol\",\n        \"unapproved-frontier-model\",",
            StringComparison.Ordinal);
        if (unapprovedFrontierJson == presetJson)
        {
            unapprovedFrontierJson = presetJson.Replace("\"gpt-6.2-sol\",", "\"gpt-6.2-sol\", \"unapproved-frontier-model\",");
        }

        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(
                unapprovedFrontierJson,
                repoRoot,
                new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() }));

        var nullAliasJson = presetJson.Replace(
            "\"Architect\": {",
            "\"P1\": null,\n    \"Architect\": {",
            StringComparison.Ordinal);
        Assert.NotEqual(presetJson, nullAliasJson);
        Assert.Throws<SwarmConfigValidationException>(() =>
            SwarmWorkspaceConfigLoader.Parse(
                nullAliasJson,
                repoRoot,
                new Dictionary<string, string?> { ["SWARM_REPOS_ROOT"] = Path.GetTempPath() }));
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")) &&
                Directory.Exists(Path.Combine(current.FullName, "presets")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate worktree root.");
    }
}
