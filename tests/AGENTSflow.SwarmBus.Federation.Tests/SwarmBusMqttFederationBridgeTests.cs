using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Bridge;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;
using Xunit;

namespace AGENTSflow.SwarmBus.Federation.Tests;

public sealed class SwarmBusMqttFederationBridgeTests
{
    [Fact]
    public async Task DisabledBridge_DoesNotConnectOnStart()
    {
        using var fixture = new TempFederationBusFixture();
        var store = fixture.CreateStore();
        var hub = new InMemoryMqttFederationHub();
        var transport = (InMemoryMqttFederationHub.HubTransport)hub.CreateClientTransport();

        await using var bridge = new SwarmBusMqttFederationBridge(
            store,
            transport,
            new MqttFederationOptions { Enabled = false });

        await bridge.StartAsync();

        Assert.False(bridge.IsEnabled);
        Assert.False(bridge.IsConnected);
        Assert.Null(transport.LastConnectOptions);
    }

    [Fact]
    public async Task Bridge_ConfiguresTlsPersistentSessionAndLastWillPresenceOnDisconnect()
    {
        var time = new MutableTestTimeProvider();
        var (peers, homePriv, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var homeFixture = new TempFederationBusFixture();
        using var peerFixture = new TempFederationBusFixture();
        var homeStore = homeFixture.CreateStore(time);
        var peerStore = peerFixture.CreateStore(time);
        var hub = new InMemoryMqttFederationHub();
        var peerTransport = (InMemoryMqttFederationHub.HubTransport)hub.CreateClientTransport();

        await using var homeBridge = new SwarmBusMqttFederationBridge(
            homeStore,
            hub.CreateClientTransport(),
            CreateOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true),
            time);
        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerStore,
            peerTransport,
            CreateOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false),
            time);

        await homeBridge.StartAsync();
        await peerBridge.StartAsync();

        // Verify TLS 1.3, CleanStart=false, and Last Will configured
        Assert.NotNull(peerTransport.LastConnectOptions);
        Assert.True(peerTransport.LastConnectOptions!.UseTls);
        Assert.False(peerTransport.LastConnectOptions.CleanStart);
        Assert.NotNull(peerTransport.LastConnectOptions.LastWill);
        Assert.Equal("agentsflow/core/agentsflow/presence/peer-02", peerTransport.LastConnectOptions.LastWill!.Topic);
        Assert.True(peerTransport.LastConnectOptions.LastWill.Retain);

        var homePresence = homeBridge.GetPeerPresence("agentsflow");
        Assert.Contains(homePresence, p => p.NodeId == "peer-02" && p.Status == "online");

        // Unexpected disconnect later triggers broker LWT -> Home node observes peer-02 offline
        time.Advance(TimeSpan.FromSeconds(5));
        await hub.SimulateUnexpectedDisconnectAsync(peerTransport.LastConnectOptions.ClientId);
        homePresence = homeBridge.GetPeerPresence("agentsflow");
        Assert.Contains(homePresence, p => p.NodeId == "peer-02" && p.Status == "offline");
    }

    [Fact]
    public async Task FailedStartupCleanup_RequestsDisconnectWithWillMessage_AndPreservesOriginalException()
    {
        var (peers, _, peerPriv) = TestFederationPeers.CreateKeyRing();
        using var peerFixture = new TempFederationBusFixture();
        var peerStore = peerFixture.CreateStore();
        var failingTransport = new RefusingStartupTransport();

        await using var bridge = new SwarmBusMqttFederationBridge(
            peerStore,
            failingTransport,
            CreateOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.StartAsync());
        Assert.Contains("SUBACK refused", ex.Message, StringComparison.Ordinal);
        Assert.True(failingTransport.DisconnectPublishWill);
    }

    private sealed class RefusingStartupTransport : IMqttFederationTransport
    {
        public bool IsConnected { get; private set; }
        public bool? DisconnectPublishWill { get; private set; }
        public void SetMessageHandler(Func<MqttFederationMessage, Task>? handler) { }
        public Task ConnectAsync(MqttTransportConnectOptions options, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task SubscribeAsync(IReadOnlyList<string> topicFilters, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("SUBACK refused by broker.");
        public Task PublishAsync(MqttFederationMessage message, CancellationToken cancellationToken = default) =>
            throw new MQTTnet.Exceptions.MqttCommunicationException("PUBACK timed out.");
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => DisconnectAsync(false, cancellationToken);
        public Task DisconnectAsync(bool publishWill, CancellationToken cancellationToken = default)
        {
            DisconnectPublishWill = publishWill;
            IsConnected = false;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TwoNodeEndToEndBridge_MirrorsStateBacklogEventsAndRejectsUnsignedOrSecretPayloads()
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
            CreateOptions(peers, "home-01", "maintainer-home", "ecdsa:home-01", homePriv, isHomeAuthority: true),
            time);
        await using var peerBridge = new SwarmBusMqttFederationBridge(
            peerStore,
            hub.CreateClientTransport(),
            CreateOptions(peers, "peer-02", "collaborator-b", "ecdsa:peer-02", peerPriv, isHomeAuthority: false),
            time);

        await homeBridge.StartAsync();
        await peerBridge.StartAsync();

        // 1. Home Authority updates project state and publishes retained state snapshot
        homeStore.UpdateProjectState(new ProjectStateUpdateRequest(
            WorkspaceId: "agentsflow",
            Agent: "sol",
            ActiveGoal: "Implement #72 MQTT federation",
            CurrentSlice: "Slice 1",
            LifecyclePhase: "review",
            RoundNumber: 1,
            SolStatus: "pass",
            WriterFamilies: ["Anthropic"],
            SolModel: "gpt-6.2-sol",
            RiskClass: "M"));

        await homeBridge.PublishProjectStateAsync("agentsflow");
        var mirroredState = peerBridge.GetMirroredProjectState("agentsflow");
        Assert.NotNull(mirroredState);
        Assert.Equal("Implement #72 MQTT federation", mirroredState!.ActiveGoal);
        Assert.Equal("review", mirroredState.LifecyclePhase);
        Assert.Equal("home-01", mirroredState.AuthorityNodeId);

        // 2. Local SwarmBus messages (> 50 backlog!) mirror in ascending ID order without skipping
        for (var i = 1; i <= 55; i++)
        {
            homeStore.SendMessage(new SwarmSendRequest(
                From: "sol",
                To: "all",
                Topic: $"handoff-{i}",
                Body: "Internal local note with C:\\Users\\alice\\secret",
                IssueNumber: 72,
                PrNumber: 172,
                WorkspaceId: "agentsflow"));
        }

        var mirroredCount = await homeBridge.MirrorLocalEventsAsync("agentsflow");
        Assert.Equal(55, mirroredCount);

        // Also verify inbound event attempting to target headless 'watchdog' is downgraded to 'all' with Wake=false
        await homeBridge.PublishCoordinationEventAsync(new FederationCoordinationEvent(
            WorkspaceId: "agentsflow",
            EventType: "review-verdict",
            Topic: "review-verdict",
            IssueNumber: 72,
            PrNumber: 172,
            Status: "pass",
            Verdict: "PASS",
            Recipient: "watchdog"));

        var peerInbox = await peerStore.GetInboxAsync("all", unreadOnly: true, limit: 100, workspaceId: "agentsflow");
        Assert.Equal(56, peerInbox.Messages.Count);
        var ingested = peerInbox.Messages.First(m => m.Topic == "federated/handoff-1");
        Assert.Equal("federated:maintainer-home@home-01", ingested.FromSafe());
        Assert.Equal("all", ingested.Recipient);
        Assert.Equal(72, ingested.IssueNumber);
        Assert.Equal(172, ingested.PrNumber);
        Assert.Null(ingested.WakeState); // never auto-wakes

        using (var doc = JsonDocument.Parse(ingested.Body))
        {
            Assert.Equal("federated-peer", doc.RootElement.GetProperty("origin").GetString());
            Assert.False(doc.RootElement.GetProperty("authoritative").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("untrustedAdvisory").GetBoolean());
        }

        // Raw local secret/home-path note was NEVER mirrored in the body
        Assert.DoesNotContain("alice", ingested.Body, StringComparison.OrdinalIgnoreCase);

        var downgradedWatchdog = peerInbox.Messages.First(m => m.Topic == "federated/review-verdict");
        Assert.Equal("all", downgradedWatchdog.Recipient);
        Assert.Null(downgradedWatchdog.WakeState);

        // 3. Re-running MirrorLocalEventsAsync does not duplicate
        Assert.Equal(0, await homeBridge.MirrorLocalEventsAsync("agentsflow"));

        // 4. Unsigned / forged inbound envelope is rejected fail-closed before payload parsing
        var unsignedEnvelope = new FederationEnvelope
        {
            TeamId = "core",
            WorkspaceId = "agentsflow",
            Kind = FederationKinds.Events,
            SenderNodeId = "peer-02",
            SenderIdentity = "collaborator-b",
            PayloadJson = "{\"workspaceId\":\"agentsflow\",\"eventType\":\"review\",\"status\":\"ghp_" + new string('z', 24) + "\"}",
        };
        await homeBridge.HandleInboundMessageAsync(new MqttFederationMessage(
            "agentsflow/core/agentsflow/events",
            FederationJson.SerializeEnvelope(unsignedEnvelope)));

        Assert.Equal(1, homeBridge.RejectedInboundCount);
        Assert.Contains("Signature", homeBridge.LastRejectedReason, StringComparison.Ordinal);
        var homeMessages = (await homeStore.GetInboxAsync("all", unreadOnly: true, workspaceId: "agentsflow")).Messages;
        Assert.DoesNotContain(homeMessages, m => m.Sender.StartsWith("federated:", StringComparison.Ordinal));
    }

    private static MqttFederationOptions CreateOptions(
        IReadOnlyDictionary<string, TrustedPeerConfig> peers,
        string nodeId,
        string senderIdentity,
        string keyId,
        string privateKeyBase64,
        bool isHomeAuthority) =>
        new()
        {
            Enabled = true,
            BrokerHost = "mqtt.team.internal",
            BrokerPort = 8883,
            UseTls = true,
            TeamId = "core",
            NodeId = nodeId,
            SenderIdentity = senderIdentity,
            SigningKeyId = keyId,
            SigningPrivateKeyBase64 = privateKeyBase64,
            ModelFamily = "openai",
            CanonicalModelId = "gpt-6.2-sol",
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

file static class SwarmMessageTestExtensions
{
    public static string FromSafe(this SwarmMessageEnvelope msg) => msg.Sender;
}
