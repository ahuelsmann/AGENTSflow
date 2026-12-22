using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.SwarmBus.Core.Contracts;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Issue #102: the dashboard names Claude Opus 5.6 and Sonnet 5.6. Records and configs that still carry the
/// superseded 5.5 names are recognized and counted under the current model.
/// </summary>
public sealed class ClaudeModelNamesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("claude-opus-5-6", "Claude Opus 5.6", SwarmRoleCatalog.Architect)]
    [InlineData("claude-opus-5-5", "Claude Opus 5.6", SwarmRoleCatalog.Architect)]
    [InlineData("Claude Opus 5.5 (Fallback)", "Claude Opus 5.6", SwarmRoleCatalog.Architect)]
    [InlineData("claude-sonnet-5-6", "Claude Sonnet 5.6", SwarmRoleCatalog.Builder)]
    [InlineData("claude-sonnet-5-5", "Claude Sonnet 5.6", SwarmRoleCatalog.Builder)]
    public void Normalize_ReturnsCurrentClaudeModel(string rawModel, string expectedModel, string expectedProfile)
    {
        Assert.Equal((expectedModel, expectedProfile), SubAgentModelCatalog.Normalize(rawModel));
        Assert.Contains((expectedModel, expectedProfile), SubAgentModelCatalog.CanonicalModels);
    }

    [Theory]
    [InlineData("claude-opus-5-5-medium", 0, "claude-opus-5-6-medium", 80, false)]
    [InlineData("claude-opus-5-6-medium", 80, "claude-opus-5-5-medium", 0, false)]
    [InlineData("claude-opus-5-5-medium", 80, "claude-opus-5-6-medium", 0, true)]
    [InlineData("claude-opus-5-6-medium", 0, "claude-opus-5-5-medium", 80, true)]
    public void AntigravityQuota_OfCurrentModel_WinsOverSupersededModel(
        string firstModel, int firstPercent, string secondModel, int secondPercent, bool expectExhausted)
    {
        using var fixture = new TempDashboardFixture();

        var label = DetectRateLimit(fixture, QuotaEntry(firstModel, firstPercent) + "," + QuotaEntry(secondModel, secondPercent));

        Assert.Equal(expectExhausted, label is not null);
    }

    [Fact]
    public void AntigravityQuota_OnlySupersededModelListed_IsStillUsed()
    {
        using var fixture = new TempDashboardFixture();

        Assert.NotNull(DetectRateLimit(fixture, QuotaEntry("claude-opus-5-5-medium", 0)));
    }

    private static string QuotaEntry(string model, int percent) =>
        "\\\"" + model + "\\\":{\\\"quota_remaining\\\":\\\"" + percent + "%\\\",\\\"quota_resets\\\":\\\"2026-12-22T15:00:00Z\\\"}";

    private static string? DetectRateLimit(TempDashboardFixture fixture, string entries)
    {
        var logs = Path.Combine(fixture.AntigravityHomePath, "brain", "opus-root", ".system_generated", "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "transcript_full.jsonl"), "{\"step\":1,\"content\":\"{" + entries + "}\"}\n");
        return AntigravityMonitorProvider.DetectAntigravityRateLimit(
            fixture.AntigravityHomePath, "opus-root", "Claude Opus 5.6", Now, ["opus-root"], Now);
    }
}
