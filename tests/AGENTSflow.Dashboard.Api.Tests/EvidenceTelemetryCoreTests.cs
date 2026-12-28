using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.SwarmBus.Core.Evidence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

[Collection(TimingSensitiveGroup.Name)]
public sealed class EvidenceTelemetryCoreTests
{
    private static readonly JsonSerializerOptions CamelCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    [Theory]
    [InlineData("desktop", "ui_capture", null)]
    [InlineData("fintech", "replay_log", null)]
    [InlineData("backend", "benchmark_report", null)]
    [InlineData("gamedev", "in_engine_render", 420)]
    [InlineData("general", "benchmark_report", null)]
    public void Validator_AcceptsValidMultiDomainManifests_AndComputesRubricSummary(
        string domain,
        string artifactKind,
        int? drawCalls)
    {
        var manifest = CreateValidManifest(domain: domain, artifactKind: artifactKind, drawCalls: drawCalls);

        Assert.Equal(4, manifest.MinScore);
        Assert.True(manifest.PassesRubric);

        var result = EvidenceManifestValidator.Validate(manifest);

        Assert.True(result.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictPass, result.EffectiveVerdict);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("ai_concept_art")]
    [InlineData("AI_CONCEPT_ART")]
    public void Validator_RejectsAiConceptArtAsAcceptanceProof(string conceptArtKind)
    {
        var manifest = CreateValidManifest(domain: "gamedev", artifactKind: conceptArtKind, drawCalls: 300);

        var result = EvidenceManifestValidator.Validate(manifest);

        Assert.False(result.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, result.EffectiveVerdict);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == "FORBIDDEN_ARTIFACT_KIND" &&
            d.Field == "artifacts[0].kind");
    }

    [Fact]
    public void Validator_RejectsDisturbedRunForPassVerdict_ButAllowsForFailVerdict()
    {
        var disturbedPass = CreateValidManifest(domain: "fintech", artifactKind: "replay_log", disturbedRun: true);
        var passResult = EvidenceManifestValidator.Validate(disturbedPass);

        Assert.False(passResult.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, passResult.EffectiveVerdict);
        Assert.Contains(passResult.Diagnostics, d =>
            d.Code == "DISTURBED_RUN_FORBIDS_PASS" &&
            d.Field == "telemetry.disturbedRun");

        var disturbedFail = disturbedPass with { Verdict = EvidenceManifestConstants.VerdictFail };
        var failResult = EvidenceManifestValidator.Validate(disturbedFail);

        Assert.True(failResult.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, failResult.EffectiveVerdict);
        Assert.Empty(failResult.Diagnostics);
    }

    [Fact]
    public void Validator_RejectsRubricScoreBelowFourForPass_AndRejectsOutOfRangeScores()
    {
        var belowThreshold = CreateValidManifest(
            domain: "desktop",
            artifactKind: "ui_capture",
            rubricScores: new Dictionary<string, int>
            {
                ["correctness"] = 5,
                ["accessibility"] = 3,
                ["performance"] = 4,
            });

        Assert.Equal(3, belowThreshold.MinScore);
        Assert.False(belowThreshold.PassesRubric);

        var belowResult = EvidenceManifestValidator.Validate(belowThreshold);
        Assert.False(belowResult.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, belowResult.EffectiveVerdict);
        Assert.Contains(belowResult.Diagnostics, d =>
            d.Code == "RUBRIC_SCORE_BELOW_THRESHOLD" &&
            d.Field == "rubricScores.accessibility");

        var outOfRange = CreateValidManifest(
            domain: "backend",
            artifactKind: "benchmark_report",
            rubricScores: new Dictionary<string, int>
            {
                ["correctness"] = 6,
                ["stability"] = 0,
            });

        var rangeResult = EvidenceManifestValidator.Validate(outOfRange);
        Assert.False(rangeResult.IsValid);
        Assert.Equal(2, rangeResult.Diagnostics.Count(d => d.Code == "RUBRIC_SCORE_OUT_OF_RANGE"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("abc123", false)]
    [InlineData("zzzzzzz", false)]
    [InlineData("0123456789abcdef0123456789abcdef012345678", false)]
    [InlineData("0a41658", true)]
    [InlineData("0123456789abcdef0123456789abcdef01234567", true)]
    public void Validator_EnforcesCommitShaFormat(string commitSha, bool expectedValid)
    {
        var manifest = CreateValidManifest(commitSha: commitSha);

        var result = EvidenceManifestValidator.Validate(manifest);

        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
        {
            Assert.Contains(result.Diagnostics, d => d.Code == "INVALID_COMMIT_SHA");
        }
    }

    [Fact]
    public void Validator_EnforcesOptionalHardwareBudgets()
    {
        var manifest = CreateValidManifest(
            domain: "gamedev",
            artifactKind: "in_engine_render",
            p95Ms: 18.4,
            memoryMb: 1280.0,
            drawCalls: 950);

        var withinBudget = EvidenceManifestValidator.Validate(
            manifest,
            new EvidenceHardwareBudget(MaxP95Ms: 20.0, MaxMemoryMb: 1500.0, MaxDrawCalls: 1000));
        Assert.True(withinBudget.IsValid);
        Assert.Empty(withinBudget.Diagnostics);

        var exceededBudget = EvidenceManifestValidator.Validate(
            manifest,
            new EvidenceHardwareBudget(MaxP95Ms: 16.6, MaxMemoryMb: 1024.0, MaxDrawCalls: 600));
        Assert.False(exceededBudget.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, exceededBudget.EffectiveVerdict);
        Assert.Contains(exceededBudget.Diagnostics, d => d.Code == "BUDGET_EXCEEDED_P95_MS");
        Assert.Contains(exceededBudget.Diagnostics, d => d.Code == "BUDGET_EXCEEDED_MEMORY_MB");
        Assert.Contains(exceededBudget.Diagnostics, d => d.Code == "BUDGET_EXCEEDED_DRAW_CALLS");
    }

    [Fact]
    public async Task EvidenceEndpoint_ReturnsEmptyListGracefully_WhenNoEvidenceDirectoryExists()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        await using var factory = CreateFactory(fx);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/evidence");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<EvidenceResponse>();
        Assert.NotNull(payload);
        Assert.Equal(0, payload.TotalCount);
        Assert.Equal(0, payload.PassedCount);
        Assert.Equal(0, payload.FailedCount);
        Assert.Equal(0, payload.PendingCount);
        Assert.Empty(payload.Manifests);
        Assert.Equal("ok", payload.Source.Status);

        using var postRes = await client.PostAsJsonAsync("/api/evidence", new { });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postRes.StatusCode);
    }

    [Fact]
    public async Task EvidenceEndpoint_ScansPopulatedWorkspaceManifests_WithDiagnosticsAndDomainFilter()
    {
        using var fx = new TempDashboardFixture();
        await File.WriteAllTextAsync(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");

        var evidenceDir = Path.Combine(fx.MobaFlowPath, ".agentsflow", "evidence");
        Directory.CreateDirectory(evidenceDir);

        var desktopManifest = CreateValidManifest(
            domain: "desktop",
            artifactKind: "ui_capture",
            commitSha: "a1b2c3d4",
            createdAtUtc: new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
        var fintechManifest = CreateValidManifest(
            domain: "fintech",
            artifactKind: "replay_log",
            commitSha: "b2c3d4e5",
            createdAtUtc: new DateTimeOffset(2026, 12, 28, 13, 0, 0, TimeSpan.Zero));
        var rejectedConceptArt = CreateValidManifest(
            domain: "gamedev",
            artifactKind: "ai_concept_art",
            commitSha: "c3d4e5f6",
            drawCalls: 250,
            createdAtUtc: new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero));

        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "01-desktop.json"),
            JsonSerializer.Serialize(desktopManifest, CamelCaseJson));
        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "02-fintech.json"),
            JsonSerializer.Serialize(fintechManifest, CamelCaseJson));
        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "03-gamedev-invalid.json"),
            JsonSerializer.Serialize(rejectedConceptArt, CamelCaseJson));
        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "04-malformed.json"),
            "{ not-valid-json");

        await using var factory = CreateFactory(fx);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/evidence");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<EvidenceResponse>();
        Assert.NotNull(payload);
        Assert.Equal(4, payload.TotalCount);
        Assert.Equal(2, payload.PassedCount);
        Assert.Equal(2, payload.FailedCount);
        Assert.Equal(0, payload.PendingCount);
        Assert.Equal("ok", payload.Source.Status);

        var invalidConceptEntry = Assert.Single(payload.Manifests, m => m.FileName == "03-gamedev-invalid.json");
        Assert.False(invalidConceptEntry.Validation.IsValid);
        Assert.Equal(EvidenceManifestConstants.VerdictFail, invalidConceptEntry.Validation.EffectiveVerdict);
        Assert.Contains(invalidConceptEntry.Validation.Diagnostics, d => d.Code == "FORBIDDEN_ARTIFACT_KIND");

        var malformedEntry = Assert.Single(payload.Manifests, m => m.FileName == "04-malformed.json");
        Assert.Null(malformedEntry.Manifest);
        Assert.False(malformedEntry.Validation.IsValid);
        Assert.Contains(malformedEntry.Validation.Diagnostics, d => d.Code == "INVALID_MANIFEST_FILE");

        var fintechOnlyRes = await client.GetAsync("/api/evidence?domain=fintech");
        Assert.Equal(HttpStatusCode.OK, fintechOnlyRes.StatusCode);
        var fintechOnly = await fintechOnlyRes.Content.ReadFromJsonAsync<EvidenceResponse>();
        Assert.NotNull(fintechOnly);
        var singleFintech = Assert.Single(fintechOnly.Manifests);
        Assert.Equal("02-fintech.json", singleFintech.FileName);
        Assert.True(singleFintech.Validation.IsValid);
    }

    [Fact]
    public void EvidenceManifestSchemaFile_ExistsAndDefinesUniversalContractWithoutConceptArt()
    {
        var repoRoot = FindWorktreeRoot();
        var schemaPath = Path.Combine(repoRoot, "docs", "schemas", "evidence-manifest.schema.json");
        Assert.True(File.Exists(schemaPath), $"Expected evidence manifest JSON schema at '{schemaPath}'.");

        var raw = File.ReadAllText(schemaPath);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        var domains = root
            .GetProperty("properties")
            .GetProperty("domain")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(static e => e.GetString() ?? string.Empty)
            .ToArray();

        Assert.Equal(["desktop", "fintech", "backend", "gamedev", "general"], domains);

        var artifactKinds = root
            .GetProperty("properties")
            .GetProperty("artifacts")
            .GetProperty("items")
            .GetProperty("properties")
            .GetProperty("kind")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(static e => e.GetString() ?? string.Empty)
            .ToArray();

        Assert.Equal(["in_engine_render", "ui_capture", "replay_log", "benchmark_report"], artifactKinds);
        Assert.DoesNotContain("ai_concept_art", artifactKinds);
    }

    private static VerificationEvidenceManifest CreateValidManifest(
        string domain = "desktop",
        string artifactKind = "ui_capture",
        string commitSha = "0a41658abcdef",
        int? issueNumber = 114,
        double p95Ms = 11.2,
        double medianMs = 6.4,
        double memoryMb = 256.0,
        int? drawCalls = null,
        bool disturbedRun = false,
        IReadOnlyDictionary<string, int>? rubricScores = null,
        DateTimeOffset? createdAtUtc = null)
    {
        return new VerificationEvidenceManifest(
            SchemaVersion: EvidenceManifestConstants.CurrentSchemaVersion,
            CommitSha: commitSha,
            IssueNumber: issueNumber,
            WorkspaceId: "sample-workspace",
            Domain: domain,
            RubricScores: rubricScores ?? new Dictionary<string, int>
            {
                ["correctness"] = 5,
                ["reliability"] = 4,
                ["observability"] = 4,
            },
            Telemetry: new EvidenceTelemetry(
                P95Ms: p95Ms,
                MedianMs: medianMs,
                MemoryMb: memoryMb,
                DrawCalls: drawCalls,
                HardwareProfile: "ci-runner-x64-16gb",
                RunsCount: 5,
                DisturbedRun: disturbedRun),
            Artifacts:
            [
                new EvidenceArtifact(
                    Kind: artifactKind,
                    Path: $"artifacts/evidence/{domain}-proof.json",
                    Label: $"Verified {domain} runtime proof"),
            ],
            Verdict: EvidenceManifestConstants.VerdictPass,
            ReviewerFamily: "cross-family-reviewer",
            CreatedAtUtc: createdAtUtc ?? new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));
    }

    private static WebApplicationFactory<Program> CreateFactory(TempDashboardFixture fx)
    {
        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((_, _) =>
            new CommandResult(0, "[]", string.Empty));

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath,
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                });
            });
    }

    private static string FindWorktreeRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AGENTSflow.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing AGENTSflow.slnx.");
    }
}
