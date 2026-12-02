using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.FlowDeck;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.Dashboard.Api.Providers;
using AGENTSflow.Dashboard.Api.Services;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.FlowDeck;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class FlowDeckEndToEndCommandsTests
{
    [Fact]
    public async Task OverviewAndThreadEvents_ReturnExactFrontendContracts_WhileCommandsStay404WhenDisabled()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "flowdeck-e2e-readonly.db");
        var store = new SwarmBusStore(dbPath);

        var ensured = await store.CreateOrEnsureFlowDeckThreadAsync(new FlowDeckThreadEnsureRequest(
            Title: "Slice 4 Architecture Review",
            WorkspaceId: "mobaflow",
            ThreadId: "thr-review-70",
            IssueNumber: 70));

        var startedTurn = await store.StartFlowDeckTurnAsync(new FlowDeckTurnStartRequest(
            ThreadId: ensured.Thread.Id,
            AgentId: "claude-opus",
            Role: "agent",
            WorkspaceId: "mobaflow",
            Adapter: "review",
            Status: "completed",
            SummaryMd: "All invariants verified."));

        await store.AppendFlowDeckEventAsync(new FlowDeckEventAppendRequest(
            ThreadId: ensured.Thread.Id,
            TurnId: startedTurn.Turn!.Id,
            Kind: "text_delta",
            PayloadJson: "{\"text\":\"chunk-1\"}"));
        await store.AppendFlowDeckEventAsync(new FlowDeckEventAppendRequest(
            ThreadId: ensured.Thread.Id,
            TurnId: startedTurn.Turn!.Id,
            Kind: "status",
            PayloadJson: "{\"status\":\"done\"}"));

        var approval = await store.RequestFlowDeckApprovalAsync(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "claude-opus",
            Title: "Approve Slice 4-5 Rollout",
            SubjectRef: "sha-abc123",
            SummaryMd: "Ready for human review.",
            WorkspaceId: "mobaflow",
            ThreadId: ensured.Thread.Id,
            TurnId: startedTurn.Turn.Id));

        await using var factory = CreateFactory(fx, dbPath, enableActions: false);
        using var client = factory.CreateClient();

        // 1. GET /api/flowdeck/overview?workspace=mobaflow matches flowDeckApi.ts JSON contract
        using var overviewRes = await client.GetAsync("/api/flowdeck/overview?workspace=mobaflow");
        Assert.Equal(HttpStatusCode.OK, overviewRes.StatusCode);
        using (var rawDoc = JsonDocument.Parse(await overviewRes.Content.ReadAsStringAsync()))
        {
            var root = rawDoc.RootElement;
            var threadEl = Assert.Single(root.GetProperty("threads").EnumerateArray());
            Assert.Equal("thr-review-70", threadEl.GetProperty("threadId").GetString());
            Assert.Equal("mobaflow", threadEl.GetProperty("workspaceId").GetString());
            Assert.Equal(70, threadEl.GetProperty("issueNumber").GetInt32());
            Assert.Equal(1, threadEl.GetProperty("pendingApprovalCount").GetInt32());

            var turnEl = Assert.Single(root.GetProperty("turns").EnumerateArray());
            Assert.Equal(startedTurn.Turn.Id, turnEl.GetProperty("turnId").GetString());
            Assert.Equal("claude-opus", turnEl.GetProperty("sender").GetString());
            Assert.Equal("review", turnEl.GetProperty("mode").GetString());
            Assert.Equal("All invariants verified.", turnEl.GetProperty("contentMarkdown").GetString());

            var apprEl = Assert.Single(root.GetProperty("approvals").EnumerateArray());
            Assert.Equal(approval.Approval.Id, apprEl.GetProperty("approvalId").GetString());
            Assert.Equal("Ready for human review.", apprEl.GetProperty("summaryMarkdown").GetString());
            Assert.Equal("pending", apprEl.GetProperty("status").GetString());
            Assert.Equal(1, apprEl.GetProperty("version").GetInt32());
        }

        // Workspace filter excludes unrelated workspaces, while workspace=all includes everything
        var emptyWs = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=civitas");
        Assert.NotNull(emptyWs);
        Assert.Empty(emptyWs.Threads);

        var allWs = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=all");
        Assert.NotNull(allWs);
        Assert.Single(allWs.Threads);

        // 2. GET /api/flowdeck/threads/{threadId}/events?afterSeq=0 and gap-fill afterSeq
        var eventsAll = await client.GetFromJsonAsync<FlowDeckThreadEventsResponse>(
            $"/api/flowdeck/threads/{ensured.Thread.Id}/events?afterSeq=0");
        Assert.NotNull(eventsAll);
        Assert.Equal(2, eventsAll.Events.Count);
        Assert.False(eventsAll.HasMore);
        Assert.Equal("text_delta", eventsAll.Events[0].EventType);
        Assert.Equal("text_delta", eventsAll.Events[0].Title);
        Assert.Contains("chunk-1", eventsAll.Events[0].DetailMarkdown, StringComparison.Ordinal);

        var firstSeq = eventsAll.Events[0].Seq;
        var deltaEvents = await client.GetFromJsonAsync<FlowDeckThreadEventsResponse>(
            $"/api/flowdeck/threads/{ensured.Thread.Id}/events?afterSeq={firstSeq}");
        Assert.NotNull(deltaEvents);
        var singleDelta = Assert.Single(deltaEvents.Events);
        Assert.Equal("status", singleDelta.EventType);
        Assert.Equal(eventsAll.LastSeq, deltaEvents.LastSeq);

        // 3. When EnableActions == false, all command routes remain unmapped (404 Not Found)
        foreach (var path in new[]
                 {
                     $"/api/flowdeck/commands/approvals/{approval.Approval.Id}/resolve",
                     "/api/flowdeck/commands/turns",
                     $"/api/flowdeck/commands/turns/{startedTurn.Turn.Id}/cancel",
                 })
        {
            using var req = CreateCommandPost(path, token: "unused", bodyJson: "{}");
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [Fact]
    public async Task ResolveApprovalCommand_Covers200Dedup_400Validation_404NotFound_409Conflict_And410Expired()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "flowdeck-approvals-cmd.db");
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 02, 18, 0, 0, TimeSpan.Zero));
        var store = new SwarmBusStore(dbPath, new SwarmBusStoreOptions { TimeProvider = clock });

        var okCard = (await store.RequestFlowDeckApprovalAsync(new FlowDeckApprovalCreateRequest(
            Kind: "plan_approval",
            RequestedBy: "codex",
            Title: "Approve Plan A",
            SubjectRef: "plan-v1",
            SummaryMd: "Plan details",
            WorkspaceId: "agentsflow",
            TtlMinutes: 60))).Approval;

        var mismatchCard = (await store.RequestFlowDeckApprovalAsync(new FlowDeckApprovalCreateRequest(
            Kind: "escalation",
            RequestedBy: "claude-opus",
            Title: "Escalation B",
            SubjectRef: "esc-actual-ref",
            SummaryMd: "Needs decision",
            WorkspaceId: "agentsflow",
            TtlMinutes: 60))).Approval;

        var expiringCard = (await store.RequestFlowDeckApprovalAsync(new FlowDeckApprovalCreateRequest(
            Kind: "round_breaker",
            RequestedBy: "antigravity-gemini",
            Title: "Round 4 Breaker",
            SubjectRef: "round-4",
            SummaryMd: "Short TTL",
            WorkspaceId: "agentsflow",
            TimeToLive: TimeSpan.FromMinutes(2)))).Approval;

        await using var factory = CreateFactory(fx, dbPath, enableActions: true, timeProviderOverride: clock);
        using var client = factory.CreateClient();
        var token = await BootstrapTokenAsync(client);

        // 1. 400 Validation errors (missing/empty commandId, expectedVersion < 1, empty expectedSubjectRef, invalid decision)
        string[] invalidBodies =
        [
            "{\"commandId\":\"\",\"expectedVersion\":1,\"expectedSubjectRef\":\"plan-v1\",\"decision\":\"approved\"}",
            "{\"commandId\":\"c-bad-v\",\"expectedVersion\":0,\"expectedSubjectRef\":\"plan-v1\",\"decision\":\"approved\"}",
            "{\"commandId\":\"c-no-v\",\"expectedSubjectRef\":\"plan-v1\",\"decision\":\"approved\"}",
            "{\"commandId\":\"c-no-ref\",\"expectedVersion\":1,\"expectedSubjectRef\":\"\",\"decision\":\"approved\"}",
            "{\"commandId\":\"c-bad-dec\",\"expectedVersion\":1,\"expectedSubjectRef\":\"plan-v1\",\"decision\":\"maybe\"}",
            "{\"commandId\":\"c-null-dec\",\"expectedVersion\":1,\"expectedSubjectRef\":\"plan-v1\"}",
        ];
        foreach (var badJson in invalidBodies)
        {
            using var badReq = CreateCommandPost($"/api/flowdeck/commands/approvals/{okCard.Id}/resolve", token, badJson);
            using var badRes = await client.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // 2. 404 Not Found on unknown approvalId
        using (var notFoundReq = CreateCommandPost(
                   "/api/flowdeck/commands/approvals/fd-appr-missing/resolve",
                   token,
                   "{\"commandId\":\"cmd-404\",\"expectedVersion\":1,\"expectedSubjectRef\":\"x\",\"decision\":\"approved\"}"))
        {
            using var notFoundRes = await client.SendAsync(notFoundReq);
            Assert.Equal(HttpStatusCode.NotFound, notFoundRes.StatusCode);
        }

        // 3. 200 OK on valid optimistic approval + idempotent replay deduplication
        var resolveJson = JsonSerializer.Serialize(new
        {
            commandId = "cmd-resolve-ok-1",
            expectedVersion = 1,
            expectedSubjectRef = "plan-v1",
            decision = "approved",
            note = "LGTM — proceed with slice.",
        });
        using (var okReq = CreateCommandPost($"/api/flowdeck/commands/approvals/{okCard.Id}/resolve", token, resolveJson))
        {
            using var okRes = await client.SendAsync(okReq);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            var body = await okRes.Content.ReadFromJsonAsync<ResolveApprovalCommandResponse>();
            Assert.NotNull(body);
            Assert.True(body.Ok);
            Assert.False(body.Deduplicated);
            Assert.Equal("approved", body.Approval.Status);
            Assert.Equal(2, body.Approval.Version);
            Assert.Equal("flowdeck-human", body.Approval.ResolvedBy);
            Assert.Equal("LGTM — proceed with slice.", body.Approval.DecisionNote);
        }

        // Exact replay with same commandId -> 200 OK deduplicated = true
        using (var replayReq = CreateCommandPost($"/api/flowdeck/commands/approvals/{okCard.Id}/resolve", token, resolveJson))
        {
            using var replayRes = await client.SendAsync(replayReq);
            Assert.Equal(HttpStatusCode.OK, replayRes.StatusCode);
            var replayBody = await replayRes.Content.ReadFromJsonAsync<ResolveApprovalCommandResponse>();
            Assert.NotNull(replayBody);
            Assert.True(replayBody.Deduplicated);
            Assert.Equal("approved", replayBody.Approval.Status);
        }

        // Verify SwarmBus notification message was posted to the requesting agent
        var inbox = await store.GetInboxAsync(agent: "codex", unreadOnly: true, workspaceId: "agentsflow");
        Assert.Contains(inbox.Messages, static m => m.Topic == FlowDeckConstants.ApprovalResolvedTopic);

        // 4. 409 Conflict on stale version (new commandId against already-resolved v2 card)
        using (var conflictVerReq = CreateCommandPost(
                   $"/api/flowdeck/commands/approvals/{okCard.Id}/resolve",
                   token,
                   "{\"commandId\":\"cmd-stale-v1\",\"expectedVersion\":1,\"expectedSubjectRef\":\"plan-v1\",\"decision\":\"rejected\"}"))
        {
            using var conflictVerRes = await client.SendAsync(conflictVerReq);
            Assert.Equal(HttpStatusCode.Conflict, conflictVerRes.StatusCode);
        }

        // 5. 409 Conflict on SubjectMismatch
        using (var mismatchReq = CreateCommandPost(
                   $"/api/flowdeck/commands/approvals/{mismatchCard.Id}/resolve",
                   token,
                   "{\"commandId\":\"cmd-subj-mismatch\",\"expectedVersion\":1,\"expectedSubjectRef\":\"wrong-ref\",\"decision\":\"approved\"}"))
        {
            using var mismatchRes = await client.SendAsync(mismatchReq);
            Assert.Equal(HttpStatusCode.Conflict, mismatchRes.StatusCode);
        }

        // 6. 410 Gone when approval TTL has elapsed
        clock.Advance(TimeSpan.FromMinutes(5));
        using (var expiredReq = CreateCommandPost(
                   $"/api/flowdeck/commands/approvals/{expiringCard.Id}/resolve",
                   token,
                   "{\"commandId\":\"cmd-expired-1\",\"expectedVersion\":1,\"expectedSubjectRef\":\"round-4\",\"decision\":\"approved\"}"))
        {
            using var expiredRes = await client.SendAsync(expiredReq);
            Assert.Equal(HttpStatusCode.Gone, expiredRes.StatusCode);
            var errPayload = await expiredRes.Content.ReadAsStringAsync();
            Assert.Contains("expired", errPayload, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task DispatchAndCancelTurns_AndFlowDeckHub_StreamLiveNotificationsEndToEnd()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "flowdeck-turns-hub.db");

        var blockingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fastClaudeAdapter = new FakeApiTurnAdapter("claude-stream-json", "claude", async (req, onEvent, ct) =>
        {
            if (req.PromptMarkdown.Contains("HOLD_FOR_CANCEL", StringComparison.Ordinal))
            {
                blockingStarted.TrySetResult();
                await blockingHold.Task.WaitAsync(ct);
            }

            await onEvent(new AgentTurnEvent("tool_call", "{\"tool\":\"Read\"}"), ct);
            await onEvent(new AgentTurnEvent("text_delta", "{\"text\":\"Review finding: clean\"}", "Review finding: clean"), ct);
            return new AgentTurnResult("completed", 0, "Review finding: clean");
        });

        await using var factory = CreateFactory(
            fx,
            dbPath,
            enableActions: true,
            extraServices: services =>
            {
                services.AddSingleton<IAgentTurnAdapter>(fastClaudeAdapter);
            });

        using var client = factory.CreateClient();
        var token = await BootstrapTokenAsync(client);

        // Connect SignalR client to /hubs/flowdeck
        var receivedNotifications = new ConcurrentQueue<FlowDeckLiveNotification>();
        var threadEventSignal = new TaskCompletionSource<FlowDeckLiveNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        var walSignal = new TaskCompletionSource<FlowDeckLiveNotification>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var hubConnection = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/flowdeck", opts =>
            {
                opts.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();

        hubConnection.On<FlowDeckLiveNotification>("FlowDeckUpdated", notification =>
        {
            receivedNotifications.Enqueue(notification);
            if (notification.ThreadId == "thr-live-70" && notification.Reason == "turn-events")
            {
                threadEventSignal.TrySetResult(notification);
            }

            if (notification.Reason == "wal-change")
            {
                walSignal.TrySetResult(notification);
            }
        });

        await hubConnection.StartAsync();

        // SubscribeThread rejects malformed / traversal / empty threadId values
        await Assert.ThrowsAsync<HubException>(() => hubConnection.InvokeAsync("SubscribeThread", ""));
        await Assert.ThrowsAsync<HubException>(() => hubConnection.InvokeAsync("SubscribeThread", "../escape"));
        await Assert.ThrowsAsync<HubException>(() => hubConnection.InvokeAsync("SubscribeThread", new string('x', 130)));

        // Valid SubscribeThread joins the thread group cleanly
        await hubConnection.InvokeAsync("SubscribeThread", "thr-live-70");

        // 1. Validate 400 rejections on POST /turns (empty commandId, empty prompt, invalid mode "code", banned model)
        string[] badTurnPayloads =
        [
            "{\"commandId\":\"\",\"targetAgentId\":\"claude-opus\",\"mode\":\"review\",\"promptMarkdown\":\"hi\"}",
            "{\"commandId\":\"t-empty-p\",\"targetAgentId\":\"claude-opus\",\"mode\":\"review\",\"promptMarkdown\":\"   \"}",
            "{\"commandId\":\"t-bad-mode\",\"targetAgentId\":\"claude-opus\",\"mode\":\"implement\",\"promptMarkdown\":\"edit files\"}",
            "{\"commandId\":\"t-fable\",\"targetAgentId\":\"claude-opus\",\"mode\":\"plan\",\"model\":\"Claude Fable 5.2\",\"promptMarkdown\":\"plan\"}",
        ];
        foreach (var badJson in badTurnPayloads)
        {
            using var badReq = CreateCommandPost("/api/flowdeck/commands/turns", token, badJson);
            using var badRes = await client.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }

        // 2. Valid POST /turns ("review") -> 202 Accepted, creates human turn + SwarmBus msg + streaming agent turn
        var dispatchJson = JsonSerializer.Serialize(new
        {
            commandId = "cmd-turn-live-1",
            workspaceId = "agentsflow",
            threadId = "thr-live-70",
            targetAgentId = "claude-opus",
            mode = "review",
            issueNumber = 70,
            promptMarkdown = "Inspect Slice 4-5 endpoints",
        });

        string agentTurnId;
        using (var turnReq = CreateCommandPost("/api/flowdeck/commands/turns", token, dispatchJson))
        {
            using var turnRes = await client.SendAsync(turnReq);
            Assert.Equal(HttpStatusCode.Accepted, turnRes.StatusCode);
            var turnPayload = await turnRes.Content.ReadFromJsonAsync<DispatchTurnCommandResponse>();
            Assert.NotNull(turnPayload);
            Assert.True(turnPayload.Ok);
            Assert.False(turnPayload.Deduplicated);
            Assert.Equal("thr-live-70", turnPayload.Turn.ThreadId);
            Assert.Equal("review", turnPayload.Turn.Mode);
            agentTurnId = turnPayload.Turn.TurnId;
        }

        var coordinator = factory.Services.GetRequiredService<FlowDeckTurnCoordinator>();
        var completedTurn = await coordinator.WaitForTurnAsync(agentTurnId, TimeSpan.FromSeconds(5));
        Assert.NotNull(completedTurn);
        Assert.Equal("completed", completedTurn!.Status);

        // Subscribed SignalR client received turn-events notification
        var livePush = await threadEventSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("thr-live-70", livePush.ThreadId);

        // Overview shows both human prompt turn (completed) and agent response turn (completed)
        var overview = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=agentsflow");
        Assert.NotNull(overview);
        Assert.Equal(2, overview.Turns.Count);
        Assert.Contains(overview.Turns, static t => t.Role == "human" && t.Sender == "flowdeck-human" && t.Status == "completed");
        Assert.Contains(overview.Turns, static t => t.Role == "agent" && t.Sender == "claude-opus" && t.ContentMarkdown == "Review finding: clean");

        // Verify SwarmBus message was recorded (from: flowdeck-human, to: claude-opus, topic: flowdeck-review)
        var store = factory.Services.GetRequiredService<FlowDeckStoreAccessor>().GetActiveStore();
        var busInbox = await store.GetInboxAsync(agent: "claude-opus", unreadOnly: true, workspaceId: "agentsflow");
        Assert.Contains(busInbox.Messages, static m =>
            m.Sender == "flowdeck-human" &&
            m.Recipient == "claude-opus" &&
            m.Topic == "flowdeck-review" &&
            m.IssueNumber == 70);

        // 3. Cancel an in-flight turn -> 200 OK with status = "cancelled"; unknown turnId -> 404 Not Found
        string cancellableTurnId;
        using (var holdReq = CreateCommandPost(
                   "/api/flowdeck/commands/turns",
                   token,
                   JsonSerializer.Serialize(new
                   {
                       commandId = "cmd-turn-cancel-me",
                       workspaceId = "agentsflow",
                       threadId = "thr-live-70",
                       targetAgentId = "claude-opus",
                       mode = "plan",
                       promptMarkdown = "HOLD_FOR_CANCEL",
                   })))
        {
            using var holdRes = await client.SendAsync(holdReq);
            Assert.Equal(HttpStatusCode.Accepted, holdRes.StatusCode);
            var holdPayload = await holdRes.Content.ReadFromJsonAsync<DispatchTurnCommandResponse>();
            cancellableTurnId = holdPayload!.Turn.TurnId;
        }

        await blockingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using (var cancelReq = CreateCommandPost(
                   $"/api/flowdeck/commands/turns/{cancellableTurnId}/cancel",
                   token,
                   "{\"commandId\":\"cmd-cancel-op-1\"}"))
        {
            using var cancelRes = await client.SendAsync(cancelReq);
            Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
            var cancelBody = await cancelRes.Content.ReadFromJsonAsync<CancelTurnCommandResponse>();
            Assert.NotNull(cancelBody);
            Assert.True(cancelBody.Ok);
            Assert.Equal("cancelled", cancelBody.Turn.Status);
        }

        using (var missingCancelReq = CreateCommandPost("/api/flowdeck/commands/turns/fd-turn-does-not-exist/cancel", token, "{}"))
        {
            using var missingCancelRes = await client.SendAsync(missingCancelReq);
            Assert.Equal(HttpStatusCode.NotFound, missingCancelRes.StatusCode);
        }

        // 4. Verify SwarmLiveBroadcastService pushes "wal-change" over /hubs/flowdeck
        var broadcaster = factory.Services
            .GetServices<IHostedService>()
            .OfType<SwarmLiveBroadcastService>()
            .Single();
        await broadcaster.PublishSwarmBusUpdateAsync(CancellationToken.None);

        var walNotification = await walSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("wal-change", walNotification.Reason);
    }

    [Fact]
    public async Task TriFamilyBroadcast_TargetAgentAll_FansOutThreeSessionlessTurns_AndDeduplicatesReplay()
    {
        using var fx = new TempDashboardFixture();
        var dbPath = Path.Combine(fx.RootPath, "flowdeck-broadcast-all.db");

        var fakeClaude = new FakeApiTurnAdapter("claude-stream-json", "claude", async (_, onEvent, ct) =>
        {
            await onEvent(new AgentTurnEvent("text_delta", "{\"text\":\"Opus architecture pass\"}", "Opus architecture pass"), ct);
            return new AgentTurnResult("completed", 0, "Opus architecture pass");
        });

        var fakeCodex = new FakeApiTurnAdapter("codex-exec", "openai", async (_, onEvent, ct) =>
        {
            await onEvent(new AgentTurnEvent("text_delta", "{\"text\":\"Sol repo precision pass\"}", "Sol repo precision pass"), ct);
            return new AgentTurnResult("completed", 0, "Sol repo precision pass");
        });

        await using var factory = CreateFactory(
            fx,
            dbPath,
            enableActions: true,
            extraServices: services =>
            {
                services.AddSingleton<IAgentTurnAdapter>(fakeClaude);
                services.AddSingleton<IAgentTurnAdapter>(fakeCodex);
            });

        using var client = factory.CreateClient();
        var token = await BootstrapTokenAsync(client);

        var broadcastJson = JsonSerializer.Serialize(new
        {
            commandId = "cmd-tri-family-70",
            workspaceId = "agentsflow",
            threadId = "thr-tri-family-70",
            targetAgentId = "all",
            mode = "plan",
            issueNumber = 70,
            promptMarkdown = "Coordinate Tri-Family plan for #70",
        });

        // 1. Initial POST /turns with targetAgentId = "all" -> 202 Accepted returning primary claude-opus turn
        DispatchTurnCommandResponse? initialBody;
        using (var req = CreateCommandPost("/api/flowdeck/commands/turns", token, broadcastJson))
        {
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
            initialBody = await res.Content.ReadFromJsonAsync<DispatchTurnCommandResponse>();
            Assert.NotNull(initialBody);
            Assert.True(initialBody.Ok);
            Assert.False(initialBody.Deduplicated);
            Assert.Equal("claude-opus", initialBody.Turn.Sender);
            Assert.Equal("plan", initialBody.Turn.Mode);
        }

        // Wait for all 3 spawned agent turns on the thread to complete
        var coordinator = factory.Services.GetRequiredService<FlowDeckTurnCoordinator>();
        var overviewBeforeWait = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=agentsflow");
        Assert.NotNull(overviewBeforeWait);
        var agentTurnIds = overviewBeforeWait.Turns
            .Where(static t => t.ThreadId == "thr-tri-family-70" && t.Role == "agent")
            .Select(static t => t.TurnId)
            .ToList();
        Assert.Equal(3, agentTurnIds.Count);

        foreach (var id in agentTurnIds)
        {
            var finalized = await coordinator.WaitForTurnAsync(id, TimeSpan.FromSeconds(5));
            Assert.NotNull(finalized);
            Assert.Equal("completed", finalized!.Status);
        }

        // 2. Verify 1 shared human prompt turn + 3 distinct family turns (claude-opus, codex, antigravity-gemini)
        var overview = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=agentsflow");
        Assert.NotNull(overview);
        var threadTurns = overview.Turns.Where(static t => t.ThreadId == "thr-tri-family-70").ToList();
        Assert.Equal(4, threadTurns.Count);
        Assert.Single(threadTurns, static t => t.Role == "human" && t.Sender == "flowdeck-human" && t.Status == "completed");
        Assert.Contains(threadTurns, static t => t.Role == "agent" && t.Sender == "claude-opus" && t.ContentMarkdown == "Opus architecture pass");
        Assert.Contains(threadTurns, static t => t.Role == "agent" && t.Sender == "codex" && t.ContentMarkdown == "Sol repo precision pass");
        Assert.Contains(threadTurns, static t => t.Role == "agent" && t.Sender == "antigravity-gemini" && t.Status == "completed");

        // Verify single SwarmBus broadcast message (to: "all", topic: "flowdeck-plan")
        var store = factory.Services.GetRequiredService<FlowDeckStoreAccessor>().GetActiveStore();
        var inbox = await store.GetInboxAsync(agent: "codex", unreadOnly: true, workspaceId: "agentsflow");
        var broadcastMsgs = inbox.Messages.Where(static m => m.Topic == "flowdeck-plan" && m.Recipient == "all").ToList();
        Assert.Single(broadcastMsgs);

        // 3. Duplicate commandId replay -> 200 OK with deduplicated = true and zero extra turns created
        using (var replayReq = CreateCommandPost("/api/flowdeck/commands/turns", token, broadcastJson))
        {
            using var replayRes = await client.SendAsync(replayReq);
            Assert.Equal(HttpStatusCode.OK, replayRes.StatusCode);
            var replayBody = await replayRes.Content.ReadFromJsonAsync<DispatchTurnCommandResponse>();
            Assert.NotNull(replayBody);
            Assert.True(replayBody.Ok);
            Assert.True(replayBody.Deduplicated);
            Assert.Equal(initialBody!.Turn.TurnId, replayBody.Turn.TurnId);
        }

        var overviewAfterReplay = await client.GetFromJsonAsync<FlowDeckOverviewResponse>("/api/flowdeck/overview?workspace=agentsflow");
        Assert.Equal(4, overviewAfterReplay!.Turns.Count(static t => t.ThreadId == "thr-tri-family-70"));
    }

    private static WebApplicationFactory<Program> CreateFactory(
        TempDashboardFixture fx,
        string dbPath,
        bool enableActions,
        TimeProvider? timeProviderOverride = null,
        Action<IServiceCollection>? extraServices = null)
    {
        File.WriteAllText(Path.Combine(fx.AgentsFlowPath, "manifest.md"), "# AGENTSflow\n");
        Directory.CreateDirectory(Path.Combine(fx.AgentsFlowPath, "agents"));

        var runner = new PipelineAndWorktreeProviderTests.FakeCommandRunner((_, _) =>
            new CommandResult(0, "[]", string.Empty));

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseUrls("http://127.0.0.1:5179");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Dashboard:BindUrl"] = "http://127.0.0.1:5179",
                        ["Dashboard:AgentsFlowRepoPath"] = fx.AgentsFlowPath,
                        ["Dashboard:MobaFlowRepoPath"] = fx.MobaFlowPath,
                        ["Dashboard:SwarmBusDbPath"] = dbPath,
                        ["Dashboard:ClaudeHomePath"] = fx.ClaudeHomePath,
                        ["Dashboard:CodexHomePath"] = fx.CodexHomePath,
                        ["Dashboard:AntigravityHomePath"] = fx.AntigravityHomePath,
                        ["Dashboard:GeminiConfigPath"] = fx.GeminiConfigPath,
                        ["Dashboard:FlowDeck:EnableActions"] = enableActions ? "true" : "false",
                    });
                });
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ICommandRunner>();
                    services.AddSingleton<ICommandRunner>(runner);
                    if (timeProviderOverride is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton(timeProviderOverride);
                    }

                    extraServices?.Invoke(services);
                });
            });
    }

    private static async Task<string> BootstrapTokenAsync(HttpClient client)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/flowdeck/session");
        req.Headers.Host = "127.0.0.1:5179";
        req.Headers.TryAddWithoutValidation("X-Requested-With", "FlowDeck");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:5179");

        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var payload = await res.Content.ReadFromJsonAsync<FlowDeckSessionResponse>();
        Assert.NotNull(payload?.Token);
        Assert.True(payload.CanResolveApprovals);
        Assert.True(payload.CanDispatchTurns);
        return payload.Token!;
    }

    private static HttpRequestMessage CreateCommandPost(string path, string token, string bodyJson)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.Host = "127.0.0.1:5179";
        req.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:5179");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("X-FlowDeck-Token", token);
        return req;
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class FakeApiTurnAdapter(
        string adapterId,
        string family,
        Func<AgentTurnRequest, Func<AgentTurnEvent, CancellationToken, ValueTask>, CancellationToken, Task<AgentTurnResult>> run)
        : IAgentTurnAdapter
    {
        public string AdapterId => adapterId;
        public string Family => family;
        public AgentTurnCapabilities Capabilities { get; } = new(
            Streaming: true,
            SupportsCancellation: true,
            SupportsIsolatedWorktree: true,
            SupportedModes: FlowDeckModelAllowlist.AllowedSlice5Modes);

        public Task<AgentTurnResult> ExecuteTurnAsync(
            AgentTurnRequest request,
            Func<AgentTurnEvent, CancellationToken, ValueTask> onEvent,
            CancellationToken cancellationToken = default) =>
            run(request, onEvent, cancellationToken);
    }
}
