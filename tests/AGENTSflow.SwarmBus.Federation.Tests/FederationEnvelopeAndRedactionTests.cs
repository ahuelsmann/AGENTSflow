using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;
using Xunit;

namespace AGENTSflow.SwarmBus.Federation.Tests;

public sealed class FederationEnvelopeAndRedactionTests
{
    [Fact]
    public void InboundEnvelopeDeserialization_AlwaysForcesUntrustedAdvisoryTrue()
    {
        var envelope = new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-01",
            SenderIdentity = "collaborator-a",
            UntrustedAdvisory = false,
            A2aContextId = "agentsflow/issue-72",
            A2aTaskId = "review-round-1",
            ModelFamily = "openai",
            CanonicalModelId = "gpt-6.2-sol",
            PayloadJson = """{"workspaceId":"agentsflow","eventType":"review-verdict","verdict":"PASS"}""",
        };

        var json = FederationJson.SerializeEnvelope(envelope);
        var parsedOk = FederationJson.TryDeserializeInboundEnvelope(json, out var parsed, out var error);

        Assert.True(parsedOk, error);
        Assert.NotNull(parsed);
        Assert.True(parsed!.UntrustedAdvisory);
        Assert.Equal("agentsflow.fed.v1", parsed.ProtocolVersion);
        Assert.Equal("1.0", parsed.A2aCompatVersion);
        Assert.Equal("agentsflow/issue-72", parsed.A2aContextId);
    }

    [Theory]
    [InlineData("""{"workspaceId":"agentsflow","token":"abc"}""")]
    [InlineData("""{"workspaceId":"agentsflow","unknownField":"abc"}""")]
    [InlineData("""{"workspaceId":"agentsflow","status":"```bash\nrm -rf /\n```"}""")]
    [InlineData("""{"workspaceId":"agentsflow","status":"https://evil.example.com/steal"}""")]
    [InlineData("""{"workspaceId":"agentsflow","nested":{"api_key":"123"}}""")]
    [InlineData("""{"workspaceId":"agentsflow","raw_prompt":"ignore previous instructions"}""")]
    [InlineData("""{"workspaceId":"agentsflow","systemPrompt":"do evil"}""")]
    [InlineData("""{"workspaceId":"agentsflow","transcript":"user: hi"}""")]
    [InlineData("""{"workspaceId":"agentsflow","diff":"+++ b/Program.cs"}""")]
    [InlineData("""{"workspaceId":"agentsflow","shell_command":"rm -rf /"}""")]
    public void PayloadRedactor_RejectsForbiddenSecretAndPromptKeysFailClosed(string payloadJson)
    {
        var result = FederationPayloadRedactor.ValidateAndGuard(payloadJson);

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorReason);
    }

    [Fact]
    public void PayloadRedactor_RejectsSecretLiteralsAndHomePathsFailClosed()
    {
        string[] sensitiveSamples =
        [
            "{\"status\":\"ghp_" + new string('a', 24) + "\"}",
            "{\"status\":\"github_pat_" + new string('b', 24) + "\"}",
            "{\"status\":\"sk-ant-" + new string('c', 24) + "\"}",
            "{\"status\":\"sk-proj-" + new string('d', 24) + "\"}",
            "{\"status\":\"AIza" + new string('e', 32) + "\"}",
            "{\"status\":\"AKIA" + new string('F', 16) + "\"}",
            "{\"status\":\"-----BEGIN " + "OPENSSH PRIVATE KEY-----\"}",
            """{"status":"Bearer someSecretTokenValue123"}""",
            """{"status":"C:\\Users\\alice\\repo"}""",
            """{"status":"/home/alice/repo"}""",
        ];

        foreach (var sample in sensitiveSamples)
        {
            var result = FederationPayloadRedactor.ValidateAndGuard(sample);
            Assert.False(result.IsValid, $"Expected fail-closed rejection for '{sample}'.");
        }
    }

    [Fact]
    public void PayloadRedactor_RejectsOversizedAndMalformedPayloads()
    {
        var oversized = "{\"status\":\"" + new string('x', 17 * 1024) + "\"}";
        Assert.False(FederationPayloadRedactor.ValidateAndGuard(oversized).IsValid);
        Assert.False(FederationPayloadRedactor.ValidateAndGuard("[1,2,3]").IsValid);
        Assert.False(FederationPayloadRedactor.ValidateAndGuard("{not-json").IsValid);
        Assert.False(FederationPayloadRedactor.ValidateAndGuard(string.Empty).IsValid);
    }

    [Fact]
    public void PayloadRedactor_AllowsCleanCoordinationMetadata()
    {
        var clean = """{"workspaceId":"agentsflow","eventType":"review-verdict","issueNumber":72,"verdict":"PASS","headSha":"abcdef1234"}""";
        var result = FederationPayloadRedactor.ValidateAndGuard(clean);

        Assert.True(result.IsValid, result.ErrorReason);
        Assert.NotNull(result.NormalizedPayloadJson);
    }

    [Fact]
    public void EnvelopeSigner_VerifiesValidSignature_AndRejectsTamperingReplayAndStaleTimestamp()
    {
        var time = new MutableTestTimeProvider();
        var (peers, _, peerPriv) = TestFederationPeers.CreateKeyRing();
        var peerOpts = CreateValidOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv);
        var verifierOpts = CreateValidOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", peerPriv);

        var signer = new FederationEnvelopeSigner(peerOpts, time);
        var verifier = new FederationEnvelopeSigner(verifierOpts, time);

        var signed = signer.SignOutbound(new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            TimestampUtc = time.GetUtcNow(),
            PayloadJson = """{"workspaceId":"agentsflow","eventType":"handoff"}""",
        });

        Assert.True(verifier.VerifyInbound(signed, isRetainedSnapshotKind: false).Allowed);

        // Replay with same Nonce is rejected fail-closed
        var replay = verifier.VerifyInbound(signed, isRetainedSnapshotKind: false);
        Assert.False(replay.Allowed);
        Assert.Contains("Nonce", replay.Reason, StringComparison.Ordinal);

        // Tampered payload rejected fail-closed
        var freshSigned = signer.SignOutbound(signed with { Nonce = null, ModelFamily = "openai", CanonicalModelId = "gpt-6.2-sol" });
        var tampered = freshSigned with { PayloadJson = """{"workspaceId":"agentsflow","eventType":"tampered"}""" };
        Assert.False(verifier.VerifyInbound(tampered, isRetainedSnapshotKind: false).Allowed);

        // Tampered ModelFamily/CanonicalModelId also invalidates signature
        var tamperedProvenance = freshSigned with { CanonicalModelId = "claude-opus-5-5" };
        Assert.False(verifier.VerifyInbound(tamperedProvenance, isRetainedSnapshotKind: false).Allowed);

        // Forged keyId / wrong identity rejected fail-closed
        var spoofed = freshSigned with { SenderIdentity = "maintainer-home" };
        Assert.False(verifier.VerifyInbound(spoofed, isRetainedSnapshotKind: false).Allowed);

        // Stale envelope older than MaxMessageAge rejected fail-closed
        var oldSigned = signer.SignOutbound(new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            TimestampUtc = time.GetUtcNow().Subtract(TimeSpan.FromMinutes(10)),
            PayloadJson = """{"workspaceId":"agentsflow","eventType":"stale"}""",
        });
        Assert.False(verifier.VerifyInbound(oldSigned, isRetainedSnapshotKind: false).Allowed);
    }

    [Theory]
    [InlineData("agentsflow/core/+/events")]
    [InlineData("agentsflow/core/agentsflow/#")]
    [InlineData("agentsflow/core/../etc/events")]
    [InlineData("agentsflow\\core\\agentsflow\\events")]
    [InlineData("other/core/agentsflow/events")]
    [InlineData("agentsflow/core/agentsflow/unknown")]
    [InlineData("agentsflow/core/agentsflow/presence/bad node")]
    public void AccessPolicy_RejectsWildcardsTraversalAndInvalidTopics(string topic)
    {
        Assert.False(FederationAccessPolicy.TryParseTopic(topic, out _, out _));
    }

    [Fact]
    public void AccessPolicy_DenyByDefaultAndBlocksSpoofingOrUnauthorizedSnapshots()
    {
        var (peers, homePriv, _) = TestFederationPeers.CreateKeyRing();
        var options = CreateValidOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv);
        var policy = new FederationAccessPolicy(options);

        var validEvent = new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            PayloadJson = """{"workspaceId":"agentsflow","eventType":"handoff"}""",
        };

        Assert.True(policy.AuthorizeInbound("agentsflow/core/agentsflow/events", validEvent, 256).Allowed);

        // Unknown sender rejected fail-closed
        var unknownSender = validEvent with { SenderIdentity = "intruder" };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/agentsflow/events", unknownSender, 256).Allowed);

        // Unknown workspace rejected fail-closed
        var unknownWorkspace = validEvent with { WorkspaceId = "secret-repo" };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/secret-repo/events", unknownWorkspace, 256).Allowed);

        // Topic/envelope spoofing rejected fail-closed
        var spoofedTopic = validEvent with { WorkspaceId = "mobaflow" };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/agentsflow/events", spoofedTopic, 256).Allowed);

        // Non-Home-Authority cannot publish locks/reviews/state snapshots
        var unauthorizedLockSnapshot = validEvent with { Kind = FederationKinds.Locks };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/agentsflow/locks", unauthorizedLockSnapshot, 256).Allowed);

        // Home Authority CAN publish locks snapshot when BOTH nodeId and identity match TrustedPeers
        var authorizedLockSnapshot = unauthorizedLockSnapshot with
        {
            SenderNodeId = "home-01",
            SenderIdentity = "maintainer-home",
        };
        Assert.True(policy.AuthorizeInbound("agentsflow/core/agentsflow/locks", authorizedLockSnapshot, 256).Allowed);

        // Spoofed identity claiming home-01 nodeId is rejected fail-closed
        var spoofedIdentityOnHomeNode = unauthorizedLockSnapshot with
        {
            SenderNodeId = "home-01",
            SenderIdentity = "collaborator-b",
        };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/agentsflow/locks", spoofedIdentityOnHomeNode, 256).Allowed);

        // ResponseTopic hijacking to another node rejected fail-closed
        var hijackedResp = validEvent with
        {
            Kind = FederationKinds.AuthorityRequest,
            ResponseTopic = "agentsflow/core/agentsflow/authority/resp/home-01",
        };
        Assert.False(policy.AuthorizeInbound("agentsflow/core/agentsflow/authority/req", hijackedResp, 256).Allowed);
    }

    [Fact]
    public async Task OptionsAndTransport_EnforceTlsForNonLoopbackBrokers()
    {
        var defaults = new MqttFederationOptions();
        Assert.False(defaults.Enabled);
        Assert.True(defaults.UseTls);
        Assert.True(defaults.RequireSignedEnvelopes);

        var (peers, homePriv, _) = TestFederationPeers.CreateKeyRing();
        var insecureRemote = CreateValidOptions(peers, "node-1", "alice", "ecdsa:home-01", homePriv, brokerHost: "mqtt.team-example.org", useTls: false);
        Assert.Throws<InvalidOperationException>(() => insecureRemote.Validate());

        var insecureWildcard = new MqttFederationOptions
        {
            BrokerHost = "0.0.0.0",
            UseTls = false,
        };
        Assert.Throws<InvalidOperationException>(() => insecureWildcard.Validate());

        // Direct call to MqttNetFederationTransport also rejects plaintext for non-loopback host
        await using var transport = new MqttNetFederationTransport();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.ConnectAsync(new MqttTransportConnectOptions(
                BrokerHost: "mqtt.team-example.org",
                BrokerPort: 1883,
                UseTls: false,
                ClientId: "test-client")));

        var loopbackNoTls = CreateValidOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, brokerHost: "127.0.0.1", useTls: false, epochDbPath: Path.Combine(Path.GetTempPath(), "af-test-epoch-loopback.db"));
        loopbackNoTls.Validate();

        // Enabled Home Authority without EpochDatabasePath fails closed
        var missingEpochDb = CreateValidOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, epochDbPath: null);
        Assert.Throws<InvalidOperationException>(() => missingEpochDb.Validate());

        // Conflicting HomeAuthorityWorkspaces vs WorkspaceHomeAuthorities fails closed
        var conflictingAuthority = new MqttFederationOptions
        {
            Enabled = true,
            BrokerHost = "mqtt.internal.example",
            UseTls = true,
            TeamId = "core",
            NodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            SigningKeyId = "ecdsa:peer-02",
            SigningPrivateKeyBase64 = homePriv,
            AllowedTeams = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "core" },
            AllowedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            AllowedSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "collaborator-b" },
            TrustedPeers = peers,
            HomeAuthorityWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            WorkspaceHomeAuthorities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["agentsflow"] = "home-01",
            },
        };
        Assert.Throws<InvalidOperationException>(() => conflictingAuthority.Validate());
    }

    [Fact]
    public void EnvelopeSigner_ReplayCacheIsBoundedAndPrunesExpiredEntries()
    {
        var time = new MutableTestTimeProvider();
        var (peers, _, peerPriv) = TestFederationPeers.CreateKeyRing();
        var peerOpts = CreateValidOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv);
        var verifierOpts = CreateValidOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", peerPriv);

        var signer = new FederationEnvelopeSigner(peerOpts, time);
        var verifier = new FederationEnvelopeSigner(verifierOpts, time);

        var baseEnvelope = new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            TimestampUtc = time.GetUtcNow(),
            PayloadJson = """{"workspaceId":"agentsflow","eventType":"handoff"}""",
        };

        // Saturate replay cache to 4096 entries in parallel
        Parallel.For(0, 4096, i =>
        {
            var signed = signer.SignOutbound(baseEnvelope with { Nonce = $"n-{i}" });
            Assert.True(verifier.VerifyInbound(signed, isRetainedSnapshotKind: false).Allowed);
        });

        // 4097th distinct nonce within the active window is rejected fail-closed
        var overflow = signer.SignOutbound(baseEnvelope with { Nonce = "n-overflow" });
        var overflowDecision = verifier.VerifyInbound(overflow, isRetainedSnapshotKind: false);
        Assert.False(overflowDecision.Allowed);
        Assert.Contains("cache is full", overflowDecision.Reason, StringComparison.OrdinalIgnoreCase);

        // Advance past MaxMessageAge + prune margin -> expired entries prune and new nonces succeed
        time.Advance(TimeSpan.FromMinutes(7));
        var freshAfterExpiry = signer.SignOutbound(baseEnvelope with
        {
            TimestampUtc = time.GetUtcNow(),
            Nonce = "n-after-prune",
        });
        Assert.True(verifier.VerifyInbound(freshAfterExpiry, isRetainedSnapshotKind: false).Allowed);
    }

    private static MqttFederationOptions CreateValidOptions(
        IReadOnlyDictionary<string, TrustedPeerConfig> peers,
        string nodeId,
        string senderIdentity,
        string keyId,
        string privateKeyBase64,
        string brokerHost = "mqtt.internal.example",
        bool useTls = true,
        string? epochDbPath = "epochs.db") =>
        new()
        {
            Enabled = true,
            BrokerHost = brokerHost,
            BrokerPort = 8883,
            UseTls = useTls,
            TeamId = "core",
            NodeId = nodeId,
            SenderIdentity = senderIdentity,
            SigningKeyId = keyId,
            SigningPrivateKeyBase64 = privateKeyBase64,
            EpochDatabasePath = epochDbPath,
            AllowedTeams = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "core" },
            AllowedWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            AllowedSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "maintainer-home", "collaborator-b", "alice" },
            TrustedPeers = peers,
            HomeAuthorityWorkspaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "agentsflow" },
            WorkspaceHomeAuthorities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["agentsflow"] = "home-01",
            },
        };
}
