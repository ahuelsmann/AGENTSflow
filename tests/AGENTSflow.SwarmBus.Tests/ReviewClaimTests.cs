using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class ReviewClaimTests
{
    private const string UpperSha = "ABCDEF0123456789ABCDEF0123456789ABCDEF01";
    private const string LowerSha = "abcdef0123456789abcdef0123456789abcdef01";

    [Theory]
    [InlineData("")]
    [InlineData("abc123")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("abcdef0123456789abcdef0123456789abcdef012")]
    public void RejectsInvalidHeadSha(string badSha)
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        Assert.Throws<ArgumentException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "claude-opus",
            PrNumber: 56,
            HeadSha: badSha,
            Role: "companion")));
    }

    [Fact]
    public void NormalizesShaEnforcesSingleHolderRecoversOnExpiryAndLocksOnComplete()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider();
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        var claim1 = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "claude-opus",
            PrNumber: 56,
            HeadSha: UpperSha,
            Role: "companion",
            TtlMinutes: 30));

        Assert.True(claim1.Ok);
        Assert.True(claim1.Claimed);
        Assert.False(claim1.Reclaimed);
        Assert.Equal(LowerSha, claim1.HeadSha);
        Assert.Equal("claimed", claim1.Status);

        // Concurrent second reviewer blocked while active.
        var blocked = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "antigravity-gemini",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.False(blocked.Claimed);
        Assert.Equal("already_claimed", blocked.Reason);
        Assert.False(blocked.AlreadyClaimedBySelf);
        Assert.Equal("claude-opus", blocked.Holder);

        // Same reviewer re-checking sees already_claimed_by_self = true.
        var selfCheck = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "claude-opus",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.False(selfCheck.Claimed);
        Assert.True(selfCheck.AlreadyClaimedBySelf);

        // Advance past TTL -> second reviewer can reclaim.
        clock.Advance(TimeSpan.FromMinutes(31));
        var reclaimed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "antigravity-gemini",
            PrNumber: 56,
            HeadSha: UpperSha,
            Role: "companion"));
        Assert.True(reclaimed.Claimed);
        Assert.True(reclaimed.Reclaimed);
        Assert.Equal("claude-opus", reclaimed.PreviousHolder);

        // Release by active holder and reclaim by third agent.
        var released = store.ReviewClaim(new ReviewClaimRequest(
            Action: "release",
            Agent: "antigravity-gemini",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.True(released.Released);
        Assert.Equal("released", released.Status);

        var claimedAfterRelease = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "codex",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.True(claimedAfterRelease.Claimed);
        Assert.True(claimedAfterRelease.Reclaimed);

        // Complete -> permanently locked for that (workspace, pr, head_sha, role).
        var completed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.Equal("completed", completed.Status);
        Assert.Equal("completed", completed.Claim?.Status);

        var afterComplete = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "claude-opus",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.False(afterComplete.Claimed);
        Assert.Equal("already_completed", afterComplete.Reason);

        var releaseCompleted = store.ReviewClaim(new ReviewClaimRequest(
            Action: "release",
            Agent: "codex",
            PrNumber: 56,
            HeadSha: LowerSha,
            Role: "companion"));
        Assert.False(releaseCompleted.Released);
        Assert.Equal("already_completed", releaseCompleted.Reason);

        // List with filter.
        var listed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "list",
            PrNumber: 56,
            HeadSha: UpperSha));
        Assert.Single(listed.Claims!);
    }

    [Fact]
    public void CompleteAndReleaseRejectMissingExpiredOrMismatchedHolderClaims()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider();
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        // Missing claim cannot be completed or released.
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "release",
            Agent: "codex",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));

        // Claim by claude-opus; another agent cannot complete or release it.
        store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "claude-opus",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final",
            TtlMinutes: 15));

        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "release",
            Agent: "codex",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));

        // Empty agent is rejected.
        Assert.Throws<ArgumentException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));

        // Expired lease cannot be completed or released by previous holder without reclaiming.
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "claude-opus",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "release",
            Agent: "claude-opus",
            PrNumber: 77,
            HeadSha: LowerSha,
            Role: "final")));
    }

    [Fact]
    public void ReviewClaim_MapsLegacyP3VerificationToCanonicalCreativeVerificationAndDeduplicatesSlots()
    {
        using var fx = new TempBusFixture();
        var store = fx.CreateStore();

        var legacyClaim = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "antigravity-gemini",
            PrNumber: 96,
            HeadSha: LowerSha,
            Role: "p3-verification",
            TtlMinutes: 30));

        Assert.True(legacyClaim.Ok);
        Assert.True(legacyClaim.Claimed);
        Assert.Equal("creative-verification", legacyClaim.Role);
        Assert.Equal("creative-verification", legacyClaim.Claim?.Role);

        // Second reviewer claiming canonical creative-verification sees single slot held by first reviewer.
        var canonicalConflict = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "codex",
            PrNumber: 96,
            HeadSha: LowerSha,
            Role: "creative-verification"));

        Assert.False(canonicalConflict.Claimed);
        Assert.Equal("already_claimed", canonicalConflict.Reason);
        Assert.Equal("antigravity-gemini", canonicalConflict.Holder);
        Assert.Equal("creative-verification", canonicalConflict.Role);

        var listed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "list",
            Agent: "codex",
            PrNumber: 96,
            HeadSha: LowerSha,
            Role: "creative-verification"));
        Assert.NotNull(listed.Claims);
        var claim = Assert.Single(listed.Claims);
        Assert.Equal("creative-verification", claim.Role);
        Assert.False(claim.SignOffVerified);

        // Completing a lease WITHOUT verdict/provenance stays unverified (distinguished from a valid sign-off).
        var leaseOnlyComplete = store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "antigravity-gemini",
            PrNumber: 96,
            HeadSha: LowerSha,
            Role: "creative-verification"));
        Assert.True(leaseOnlyComplete.Ok);
        Assert.Equal("completed", leaseOnlyComplete.Status);
        Assert.False(leaseOnlyComplete.SignOffVerified);
        Assert.False(leaseOnlyComplete.Claim?.SignOffVerified);
        Assert.Null(leaseOnlyComplete.Claim?.Verdict);
    }

    [Fact]
    public void ReviewClaim_ReclaimingSeededHistoricalP3RowRewritesSqliteToCanonicalAndEnforcesSignOffInvariants()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider();
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        // Initialize schema then seed a genuinely historical expired p3-verification row directly in SQLite.
        _ = store.GetProjectSync("agentsflow");
        var expiredIso = clock.GetUtcNow().AddMinutes(-30).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var claimedIso = clock.GetUtcNow().AddMinutes(-90).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc)
            VALUES ('agentsflow', 196, '{LowerSha}', 'p3-verification', 'legacy-gemini', '{claimedIso}', 'claimed', '{expiredIso}', NULL);
            """);

        // Reclaiming canonical creative-verification MUST rewrite the SQLite row role column itself.
        var reclaimed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim",
            Agent: "codex",
            PrNumber: 196,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow"));
        Assert.True(reclaimed.Claimed);
        Assert.True(reclaimed.Reclaimed);
        Assert.Equal("creative-verification", reclaimed.Role);

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fx.DbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT role FROM review_claims WHERE pr_number = 196";
            Assert.Equal("creative-verification", cmd.ExecuteScalar()?.ToString());
        }

        // Reject PASS sign-off if same family wrote the change or Builder-tier model is used.
        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 196,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow",
            WriterFamilies: ["OpenAI"],
            ReviewerFamily: "OpenAI",
            ReviewerModel: "gpt-6.2-sol",
            RiskClass: "M",
            Verdict: "pass")));

        Assert.Throws<InvalidOperationException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 196,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow",
            WriterFamilies: ["Anthropic"],
            ReviewerFamily: "Google",
            ReviewerModel: "gemini-4-hydrogen-xhigh",
            RiskClass: "M",
            Verdict: "pass")));

        // Claim stays active/uncompleted after failed sign-off attempts; succeeds once independent Frontier reviewer submits PASS.
        var validSignOff = store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 196,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow",
            WriterFamilies: ["Anthropic"],
            ReviewerFamily: "OpenAI",
            ReviewerModel: "gpt-6.2-sol",
            RiskClass: "M",
            Verdict: "pass"));
        Assert.True(validSignOff.Ok);
        Assert.True(validSignOff.SignOffVerified);
        Assert.Equal("completed", validSignOff.Status);
        Assert.Equal("pass", validSignOff.Claim?.Verdict);
        Assert.Equal("gpt-6.2-sol", validSignOff.Claim?.ReviewerModel);
        Assert.True(validSignOff.Claim?.SignOffVerified);
    }

    [Fact]
    public void ReviewClaim_CompleteWithSignOffMetadataRequiresExplicitVerdict_AndMigratesSchemaV4DatabaseCleanly()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var expiredIso = clock.GetUtcNow().AddMinutes(-30).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var claimedIso = clock.GetUtcNow().AddMinutes(-90).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

        // Create an authentic pre-#96 schema v4 DB (review_claims lacks verdict/reviewer_model/risk_class/signoff_verified).
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            CREATE TABLE schema_migrations (
              version INTEGER PRIMARY KEY,
              name TEXT NOT NULL,
              applied_at_utc TEXT NOT NULL
            );
            INSERT INTO schema_migrations (version, name, applied_at_utc) VALUES
              (1, 'core-v2-tables', '{claimedIso}'),
              (2, 'virtual-master-and-subtasks', '{claimedIso}'),
              (3, 'flowdeck-orchestration', '{claimedIso}'),
              (4, 'sealed-history-and-retention-indexes', '{claimedIso}');
            PRAGMA user_version = 4;
            CREATE TABLE review_claims (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL DEFAULT 'default',
              pr_number INTEGER NOT NULL,
              head_sha TEXT NOT NULL,
              role TEXT NOT NULL,
              agent TEXT NOT NULL,
              claimed_at_utc TEXT NOT NULL,
              status TEXT NOT NULL DEFAULT 'claimed' CHECK(status IN ('claimed','completed','released')),
              expires_at_utc TEXT,
              completed_at_utc TEXT,
              UNIQUE(workspace_id, pr_number, head_sha, role)
            );
            INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc)
            VALUES ('agentsflow', 296, '{LowerSha}', 'p3-verification', 'legacy-gemini', '{claimedIso}', 'claimed', '{expiredIso}', NULL);
            """);

        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });
        Assert.Equal(5, store.GetSchemaVersion());

        var listedBefore = store.ReviewClaim(new ReviewClaimRequest(Action: "list", WorkspaceId: "agentsflow", PrNumber: 296));
        var legacyItem = Assert.Single(listedBefore.Claims!);
        Assert.Equal("creative-verification", legacyItem.Role);

        // Reclaim expired legacy row -> canonical role written cleanly onto migrated table.
        var reclaimed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim", Agent: "codex", PrNumber: 296, HeadSha: LowerSha, Role: "creative-verification", WorkspaceId: "agentsflow"));
        Assert.True(reclaimed.Reclaimed);

        // Sign-off metadata WITHOUT explicit Verdict MUST fail instead of becoming a verified pass.
        Assert.Throws<ArgumentException>(() => store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "codex",
            PrNumber: 296,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow",
            WriterFamilies: ["Anthropic"],
            ReviewerFamily: "OpenAI",
            ReviewerModel: "gpt-6.2-sol",
            RiskClass: "M")));
    }

    [Fact]
    public void ReviewClaim_CoexistingReleasedCanonicalRowNeverShadowsActiveLegacyClaim()
    {
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });
        _ = store.GetProjectSync("agentsflow");

        var futureIso = clock.GetUtcNow().AddMinutes(45).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var pastIso = clock.GetUtcNow().AddMinutes(-45).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc)
            VALUES
              ('agentsflow', 396, '{LowerSha}', 'creative-verification', 'old-agent', '{pastIso}', 'released', NULL),
              ('agentsflow', 396, '{LowerSha}', 'p3-verification', 'active-gemini', '{pastIso}', 'claimed', '{futureIso}');
            """);

        // Another reviewer MUST see already_claimed held by active-gemini, not reclaim the released canonical row.
        var blocked = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim", Agent: "codex", PrNumber: 396, HeadSha: LowerSha, Role: "creative-verification", WorkspaceId: "agentsflow"));
        Assert.False(blocked.Claimed);
        Assert.Equal("already_claimed", blocked.Reason);
        Assert.Equal("active-gemini", blocked.Holder);

        // Active holder MUST be able to complete its legacy claim even when released canonical row coexists (no UNIQUE crash).
        var completed = store.ReviewClaim(new ReviewClaimRequest(
            Action: "complete",
            Agent: "active-gemini",
            PrNumber: 396,
            HeadSha: LowerSha,
            Role: "creative-verification",
            WorkspaceId: "agentsflow",
            WriterFamilies: ["OpenAI"],
            ReviewerFamily: "Google",
            ReviewerModel: "gemini-4-carbon-medium",
            RiskClass: "M",
            Verdict: "pass"));
        Assert.True(completed.Ok);
        Assert.Equal("completed", completed.Status);
        Assert.Equal("creative-verification", completed.Role);
        Assert.True(completed.SignOffVerified);

        // Cross-workspace alias protection: released 'mobadev' row MUST NOT shadow or delete active 'agentsflow' alias claim.
        TempBusFixture.ExecuteRawSql(fx.DbPath, $"""
            INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc)
            VALUES
              ('mobadev', 496, '{LowerSha}', 'creative-verification', 'old-agent', '{pastIso}', 'released', NULL),
              ('agentsflow', 496, '{LowerSha}', 'p3-verification', 'active-opus', '{pastIso}', 'claimed', '{futureIso}');
            """);
        var aliasBlocked = store.ReviewClaim(new ReviewClaimRequest(
            Action: "claim", Agent: "codex", PrNumber: 496, HeadSha: LowerSha, Role: "creative-verification", WorkspaceId: "mobadev"));
        Assert.False(aliasBlocked.Claimed);
        Assert.Equal("already_claimed", aliasBlocked.Reason);
        Assert.Equal("active-opus", aliasBlocked.Holder);
    }
}
