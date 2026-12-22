using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Bridge;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;
using Xunit;

namespace AGENTSflow.SwarmBus.Federation.Tests;

public sealed class HomeAuthorityLockCoordinatorTests
{
    [Fact]
    public async Task RemoteLockClaim_ConflictRejection_OwnerEnforcement_AndLeaseExpiry_WorkEndToEnd()
    {
        var time = new MutableTestTimeProvider();
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        using var peerFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(time);
        var peerStore = peerFixture.CreateStore(time);
        var hub = new InMemoryMqttFederationHub();

        await using var homeBridge = new SwarmBusMqttFederationBridge(
            homeStore,
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true),
            time);
        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerStore,
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false),
            time);

        await homeBridge.StartAsync();
        await peerBridge.StartAsync();

        // Peer claims lock on src/auth/** with 5-minute TTL
        var claim1 = await peerBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("collaborator-b", ["src/auth/**"], PrNumber: 72, TtlMinutes: 5, WorkspaceId: "agentsflow"));

        Assert.True(claim1.Ok, claim1.ErrorMessage);
        Assert.Equal("home-01", claim1.AuthorityNodeId);
        Assert.True(claim1.LeaseEpoch >= 1);
        Assert.Single(claim1.ClaimedPaths!);

        // Peer attempting to claim/release as maintainer-home is rejected fail-closed (owner_mismatch)
        var spoofedOwnerClaim = await peerBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("maintainer-home", ["src/other.cs"], PrNumber: 72, TtlMinutes: 5, WorkspaceId: "agentsflow"));
        Assert.False(spoofedOwnerClaim.Ok);
        Assert.Equal("owner_mismatch", spoofedOwnerClaim.ErrorCode);

        var emptyOwnerRelease = await peerBridge.LockCoordinator.ReleaseLocksRemoteAsync(
            new LockReleaseRequest(Agent: null, Paths: ["src/auth/**"], WorkspaceId: "agentsflow"));
        Assert.False(emptyOwnerRelease.Ok);
        Assert.Equal("owner_mismatch", emptyOwnerRelease.ErrorCode);

        // Stale ExpectedLeaseEpoch is fenced fail-closed
        var staleEpochRelease = await peerBridge.LockCoordinator.ReleaseLocksRemoteAsync(
            new LockReleaseRequest(Agent: "collaborator-b", Paths: ["src/auth/**"], WorkspaceId: "agentsflow"),
            expectedLeaseEpoch: claim1.LeaseEpoch - 1);
        Assert.False(staleEpochRelease.Ok);
        Assert.Equal("stale_lease_epoch", staleEpochRelease.ErrorCode);

        // Home node sees mirrored snapshot and conflicting claim fails
        var mirror = peerBridge.LockCoordinator.GetMirroredLocks("agentsflow");
        Assert.NotNull(mirror);
        Assert.Single(mirror!.Locks);
        Assert.Equal("collaborator-b", mirror.Locks[0].Agent);

        var conflict = await homeBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("maintainer-home", ["src/auth/token.cs"], PrNumber: 73, TtlMinutes: 5, WorkspaceId: "agentsflow"));
        Assert.False(conflict.Ok);
        Assert.Equal("lock_conflict", conflict.ErrorCode);
        Assert.NotEmpty(conflict.Conflicts!);

        // Advance time past 5-minute TTL -> Home Authority expires old lease and grants new claim
        time.Advance(TimeSpan.FromMinutes(6));
        var afterExpiry = await homeBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("maintainer-home", ["src/auth/token.cs"], PrNumber: 73, TtlMinutes: 10, WorkspaceId: "agentsflow"));

        Assert.True(afterExpiry.Ok, afterExpiry.ErrorMessage);
        Assert.True(afterExpiry.LeaseEpoch > claim1.LeaseEpoch);
    }

    [Fact]
    public async Task RemoteLockClaim_OnSlowMachine_IsNotCutOffByRealTimeWhileTheInjectedClockStandsStill()
    {
        var time = new MutableTestTimeProvider();
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        using var peerFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore();
        var hub = new InMemoryMqttFederationHub();

        await using var homeBridge = new SwarmBusMqttFederationBridge(
            homeStore,
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true),
            time);
        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerFixture.CreateStore(),
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false, rpcTimeoutMs: 40),
            time);

        await homeBridge.StartAsync();
        await peerBridge.StartAsync();

        // Every clock read now takes longer than the whole RPC timeout.
        time.RealDelayPerRead = TimeSpan.FromMilliseconds(60);
        var claim = await peerBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("collaborator-b", ["src/auth/**"], WorkspaceId: "agentsflow"));
        time.RealDelayPerRead = TimeSpan.Zero;

        Assert.True(claim.Ok, claim.ErrorMessage);
        Assert.Single(homeStore.ListLocks("agentsflow"));
    }

    [Fact]
    public async Task RemoteReviewClaim_EnforcesModelProvenance_AndFencesStaleEpochs()
    {
        var time = new MutableTestTimeProvider();
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        using var peerFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(time);
        var peerStore = peerFixture.CreateStore(time);
        var hub = new InMemoryMqttFederationHub();

        await using var homeBridge = new SwarmBusMqttFederationBridge(
            homeStore,
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true),
            time);
        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerStore,
            hub.CreateClientTransport(),
            CreateNodeOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false),
            time);

        await homeBridge.StartAsync();
        await peerBridge.StartAsync();

        var headSha = "0123456789abcdef0123456789abcdef01234567";

        // Opaque "auto" / "fusion" model provenance is rejected fail-closed
        var opaqueClaim = await peerBridge.LockCoordinator.ClaimReviewRemoteAsync(
            new ReviewClaimRequest("claim", "collaborator-b", PrNumber: 72, HeadSha: headSha, Role: "companion", TtlMinutes: 15, WorkspaceId: "agentsflow"),
            modelFamily: "auto",
            canonicalModelId: "fusion");
        Assert.False(opaqueClaim.Ok);
        Assert.Equal("missing_model_provenance", opaqueClaim.ErrorCode);

        // Explicit provenance succeeds and is reflected in retained reviews snapshot
        var claim = await peerBridge.LockCoordinator.ClaimReviewRemoteAsync(
            new ReviewClaimRequest("claim", "collaborator-b", PrNumber: 72, HeadSha: headSha, Role: "companion", TtlMinutes: 15, WorkspaceId: "agentsflow"),
            modelFamily: "openai",
            canonicalModelId: "gpt-6.2-sol");

        Assert.True(claim.Ok, claim.ErrorMessage);
        Assert.True(claim.ReviewClaimed);

        // Duplicate claim by another reviewer is blocked
        var duplicate = await homeBridge.LockCoordinator.ClaimReviewRemoteAsync(
            new ReviewClaimRequest("claim", "maintainer-home", PrNumber: 72, HeadSha: headSha, Role: "companion", TtlMinutes: 15, WorkspaceId: "agentsflow"),
            modelFamily: "anthropic",
            canonicalModelId: "claude-opus-5-5");
        Assert.False(duplicate.Ok);
        Assert.Equal("already_claimed", duplicate.ErrorCode);

        // Complete review slot with valid LeaseEpoch
        var completed = await peerBridge.LockCoordinator.CompleteReviewRemoteAsync(
            new ReviewClaimRequest("complete", "collaborator-b", PrNumber: 72, HeadSha: headSha, Role: "companion", WorkspaceId: "agentsflow"),
            expectedLeaseEpoch: claim.LeaseEpoch);
        Assert.True(completed.Ok, completed.ErrorMessage);
        Assert.Equal("completed", completed.ReviewStatus);

        var mirrorReviews = peerBridge.LockCoordinator.GetMirroredReviews("agentsflow");
        Assert.NotNull(mirrorReviews);
        var entry = Assert.Single(mirrorReviews!.Claims);
        Assert.Equal("completed", entry.Status);
        Assert.Equal("openai", entry.ModelFamily);
        Assert.Equal("gpt-6.2-sol", entry.CanonicalModelId);

        // Stale snapshot with older LeaseEpoch must be ignored (fencing)
        var staleEnvelope = new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Reviews,
            SenderNodeId = "home-01",
            SenderIdentity = "maintainer-home",
            PayloadJson = FederationJson.SerializePayload(new FederationReviewSnapshot(
                "agentsflow",
                "home-01",
                LeaseEpoch: 0,
                MirroredAtUtc: time.GetUtcNow(),
                Claims: [])),
        };
        Assert.False(peerBridge.LockCoordinator.TryApplyMirroredReviewSnapshot(staleEnvelope, "agentsflow"));
        Assert.Single(peerBridge.LockCoordinator.GetMirroredReviews("agentsflow")!.Claims);
    }

    [Fact]
    public async Task HomeAuthority_RejectsExpiredRpcDeadline_AndRemoteFailsClosedOnDisconnectOrTimeout()
    {
        var time = new MutableTestTimeProvider();
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        using var peerFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(time);
        var peerStore = peerFixture.CreateStore(time);
        var hub = new InMemoryMqttFederationHub();

        var homeOptions = CreateNodeOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true);
        var peerOptions = CreateNodeOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false, rpcTimeoutMs: 120);

        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerStore,
            hub.CreateClientTransport(),
            peerOptions,
            time);

        // 1. Disconnected -> immediate fail-closed without mutating local SQLite store
        var disconnectedResult = await peerBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("collaborator-b", ["src/file.cs"], WorkspaceId: "agentsflow"));
        Assert.False(disconnectedResult.Ok);
        Assert.Equal("federation_disconnected", disconnectedResult.ErrorCode);
        Assert.Empty(peerStore.ListLocks("agentsflow"));

        // 2. Connected, but Home Authority is offline -> bounded timeout fail-closed
        await peerBridge.StartAsync();
        var pendingClaim = peerBridge.LockCoordinator.ClaimLocksRemoteAsync(
            new LockClaimRequest("collaborator-b", ["src/file.cs"], WorkspaceId: "agentsflow"));
        time.Advance(TimeSpan.FromMilliseconds(119));
        Assert.False(pendingClaim.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        var timeoutResult = await pendingClaim;
        Assert.False(timeoutResult.Ok);
        Assert.Equal("authority_timeout", timeoutResult.ErrorCode);
        Assert.Empty(peerStore.ListLocks("agentsflow"));

        // 3. Expired RPC envelope delivered to Home Authority must NOT mutate SQLite
        await using var homeBridge = new SwarmBusMqttFederationBridge(
            homeStore,
            hub.CreateClientTransport(),
            homeOptions,
            time);
        await homeBridge.StartAsync();

        var peerSigner = new FederationEnvelopeSigner(peerOptions, time);
        var expiredEnvelope = peerSigner.SignOutbound(new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.AuthorityRequest,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            CorrelationId = "expired-corr-1",
            ResponseTopic = "agentsflow/core/agentsflow/authority/resp/peer-02",
            TimestampUtc = time.GetUtcNow().Subtract(TimeSpan.FromSeconds(10)),
            ExpiresAtUtc = time.GetUtcNow().Subtract(TimeSpan.FromSeconds(5)),
            PayloadJson = FederationJson.SerializePayload(new FederationAuthorityRequest(
                FederationAuthorityOperations.LockClaim,
                "agentsflow",
                "collaborator-b",
                ["src/expired.cs"])),
        });

        await homeBridge.LockCoordinator.HandleAuthorityRequestAsync(expiredEnvelope);
        Assert.Empty(homeStore.ListLocks("agentsflow"));
    }

    [Fact]
    public async Task SqliteFederationEpochStore_PersistsMonotonicEpochsAcrossRestartsEvenWhenClockRollsBack()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero));
        var (peers, homePriv, _) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(time);
        var epochDbPath = Path.Combine(homeFixture.RootPath, "federation-epochs.db");
        var hub = new InMemoryMqttFederationHub();

        var opts = new MqttFederationOptions
        {
            Enabled = true,
            BrokerHost = "127.0.0.1",
            BrokerPort = 8883,
            UseTls = true,
            TeamId = "core",
            NodeId = "home-01",
            SenderIdentity = "maintainer-home",
            SigningKeyId = "ecdsa:home-01",
            SigningPrivateKeyBase64 = homePriv,
            EpochDatabasePath = epochDbPath,
            AllowedTeams = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "core" },
            AllowedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            AllowedSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "maintainer-home" },
            TrustedPeers = peers,
            HomeAuthorityWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            WorkspaceHomeAuthorities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["agentsflow"] = "home-01" },
        };

        long epochBeforeRestart;
        await using (var bridge1 = new SwarmBusMqttFederationBridge(homeStore, hub.CreateClientTransport(), opts, time))
        {
            await bridge1.StartAsync();
            var claim = await bridge1.LockCoordinator.ClaimLocksRemoteAsync(
                new LockClaimRequest("maintainer-home", ["src/a.cs"], WorkspaceId: "agentsflow"));
            Assert.True(claim.Ok);
            epochBeforeRestart = claim.LeaseEpoch;
        }

        // Roll clock backwards by 1 hour and start a new Home Authority instance on the same SQLite epoch DB
        time.Advance(TimeSpan.FromHours(-1));
        await using var bridge2 = new SwarmBusMqttFederationBridge(homeStore, hub.CreateClientTransport(), opts, time);
        await bridge2.StartAsync();
        var snapshotAfterRestart = await bridge2.LockCoordinator.PublishLockSnapshotAsync("agentsflow");

        Assert.True(
            snapshotAfterRestart.LeaseEpoch > epochBeforeRestart,
            $"Expected restarted LeaseEpoch ({snapshotAfterRestart.LeaseEpoch}) > pre-restart ({epochBeforeRestart}).");
    }

    [Fact]
    public async Task ExpiredClaimAfterCommit_RollsBackOnlyNewPathsAndPreservesPriorOwnedLocks()
    {
        var baseTime = new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero);
        var steppingTime = new StepAfterCallTimeProvider(baseTime, stepAfterCall: 6, TimeSpan.FromSeconds(15));
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(new MutableTestTimeProvider(baseTime));
        var hub = new InMemoryMqttFederationHub();

        // Pre-existing valid lock held by collaborator-b with PrNumber 100
        var preExisting = homeStore.ClaimLocks(new LockClaimRequest("collaborator-b", ["src/existing.cs"], PrNumber: 100, TtlMinutes: 30, WorkspaceId: "agentsflow"));
        Assert.True(preExisting.Ok);

        var homeOptions = CreateNodeOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true);
        var peerOptions = CreateNodeOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false);

        await using var homeBridge = new SwarmBusMqttFederationBridge(homeStore, hub.CreateClientTransport(), homeOptions, steppingTime);
        await homeBridge.StartAsync();
        steppingTime.ResetCounter();

        var peerSigner = new FederationEnvelopeSigner(peerOptions, new MutableTestTimeProvider(baseTime));
        var reqEnvelope = peerSigner.SignOutbound(new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.AuthorityRequest,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            CorrelationId = "contended-corr-1",
            ResponseTopic = "agentsflow/core/agentsflow/authority/resp/peer-02",
            TimestampUtc = baseTime,
            ExpiresAtUtc = baseTime.AddSeconds(5),
            PayloadJson = FederationJson.SerializePayload(new FederationAuthorityRequest(
                FederationAuthorityOperations.LockClaim,
                "agentsflow",
                "collaborator-b",
                ["src/existing.cs", "src/new-expired.cs"],
                PrNumber: 999)),
        });

        await homeBridge.LockCoordinator.HandleAuthorityRequestAsync(reqEnvelope);

        var activeLocks = homeStore.ListLocks("agentsflow");
        var surviving = Assert.Single(activeLocks);
        Assert.Equal("src/existing.cs", surviving.PathPattern);
        Assert.Equal(100, surviving.PrNumber);
        Assert.DoesNotContain(activeLocks, l => l.PathPattern == "src/new-expired.cs");
    }

    private sealed class StepAfterCallTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _initial;
        private readonly int _stepAfterCall;
        private readonly TimeSpan _delta;
        private int _calls;

        public StepAfterCallTimeProvider(DateTimeOffset initial, int stepAfterCall, TimeSpan delta)
        {
            _initial = initial;
            _stepAfterCall = stepAfterCall;
            _delta = delta;
        }

        public void ResetCounter() => Interlocked.Exchange(ref _calls, 0);

        // Deadline checks are driven by GetUtcNow here, so timers must never fire in real time.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new MutableTestTimeProvider().CreateTimer(callback, state, dueTime, period);

        public override DateTimeOffset GetUtcNow()
        {
            var count = Interlocked.Increment(ref _calls);
            return count >= _stepAfterCall ? _initial.Add(_delta) : _initial;
        }
    }

    private static MqttFederationOptions CreateNodeOptions(
        IReadOnlyDictionary<string, TrustedPeerConfig> peers,
        string nodeId,
        string senderIdentity,
        string keyId,
        string privateKeyBase64,
        bool isHomeAuthority,
        int rpcTimeoutMs = 2000) =>
        new()
        {
            Enabled = true,
            BrokerHost = "127.0.0.1",
            BrokerPort = 8883,
            UseTls = true,
            TeamId = "core",
            NodeId = nodeId,
            SenderIdentity = senderIdentity,
            SigningKeyId = keyId,
            SigningPrivateKeyBase64 = privateKeyBase64,
            AuthorityRpcTimeout = TimeSpan.FromMilliseconds(rpcTimeoutMs),
            AllowedTeams = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "core" },
            AllowedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            AllowedSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "maintainer-home", "collaborator-b" },
            TrustedPeers = peers,
            HomeAuthorityWorkspaces = isHomeAuthority
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" }
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            EpochDatabasePath = isHomeAuthority
                ? Path.Combine(Path.GetTempPath(), "agentsflow-fed-tests", $"{Guid.NewGuid():N}-epochs.db")
                : null,
            WorkspaceHomeAuthorities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["agentsflow"] = "home-01",
            },
        };
}
