using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Core.Wake;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

[Collection("EnvVarTests")]
public sealed class CodexWakeHealthTests
{
    [Fact]
    public async Task StandingCodexSessionWithoutThreadOrExpiredBeyond72HoursReportsMissingOrExpiredRoute()
    {
        using var envScope = new EnvVarScope(CodexWakeDispatcher.CodexThreadIdEnvVar, null);
        using var legacyEnvScope = new EnvVarScope("MOBADEV_CODEX_THREAD_ID", null);
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var wakeCalls = 0;

        var store = fx.CreateStore(new SwarmBusStoreOptions
        {
            TimeProvider = clock,
            WakeDispatcher = (_, _) =>
            {
                wakeCalls++;
                return Task.FromResult(new SwarmWakeResult(
                    Attempted: false,
                    Ok: false,
                    Target: "codex",
                    Reason: "no_thread_id",
                    Error: "No Codex thread ID configured."));
            }
        });

        // 1. Standing Codex session registered without a thread ID (session_id == null)
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "workspace-alpha",
            Agent: "codex",
            SessionId: null,
            Tool: "codex-cli",
            Model: "gpt-6.2-sol",
            State: "idle"));

        var statusMissing = await store.GetStatusAsync(workspaceId: "workspace-alpha");
        Assert.Equal(0, wakeCalls); // Strictly read-only: never sends artificial wake messages
        Assert.NotNull(statusMissing.CodexWakeHealth);
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, statusMissing.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, statusMissing.CodexWakeHealth.Reason);
        Assert.Equal(1, statusMissing.CodexWakeHealth.UnhealthyWorkspaceCount);
        var wsMissing = Assert.Single(statusMissing.CodexWakeHealth.Workspaces);
        Assert.Equal("workspace-alpha", wsMissing.WorkspaceId);
        Assert.True(wsMissing.HasStandingCodexSession);
        Assert.False(wsMissing.HasResolvableRoute);
        Assert.False(wsMissing.RouteExpired);
        Assert.Equal(CodexWakeRouteSource.None, wsMissing.RouteSource);

        // Storing a message without a resolvable route still succeeds on the bus, but wake health stays unhealthy
        var storedOnly = await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "backlog-check",
            Body: "Message stored while route missing",
            Wake: true,
            WorkspaceId: "workspace-alpha"));
        Assert.True(storedOnly.Ok);
        Assert.Equal("failed", storedOnly.WakeState);

        var statusAfterNoThreadSend = await store.GetStatusAsync(workspaceId: "workspace-alpha");
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, statusAfterNoThreadSend.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, statusAfterNoThreadSend.CodexWakeHealth.Reason);

        // 2. Register a fresh thread ID -> resolves as healthy
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "workspace-alpha",
            Agent: "codex",
            SessionId: "thread-secret-alpha-001",
            Tool: "codex-cli",
            Model: "gpt-6.2-sol",
            State: "idle"));

        var statusFresh = await store.GetStatusAsync(workspaceId: "workspace-alpha");
        Assert.Equal(CodexWakeHealthStatus.Healthy, statusFresh.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Healthy, statusFresh.CodexWakeHealth.Reason);
        Assert.Equal(0, statusFresh.CodexWakeHealth.UnhealthyWorkspaceCount);
        var wsFresh = Assert.Single(statusFresh.CodexWakeHealth.Workspaces);
        Assert.Equal(CodexWakeRouteSource.WorkspaceSession, wsFresh.RouteSource);
        Assert.True(wsFresh.HasResolvableRoute);
        Assert.False(wsFresh.RouteExpired);

        // 3. Advance past 72h freshness window -> route expires and returns missing_or_expired_route
        clock.Advance(TimeSpan.FromHours(SwarmBusConstants.DefaultSessionRegistrationMaxAgeHours + 1));

        var statusExpired = await store.GetStatusAsync(workspaceId: "workspace-alpha");
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, statusExpired.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, statusExpired.CodexWakeHealth.Reason);
        var wsExpired = Assert.Single(statusExpired.CodexWakeHealth.Workspaces);
        Assert.True(wsExpired.RouteExpired);
        Assert.False(wsExpired.HasResolvableRoute);

        // Read-model parity & zero thread-ID/content leaks
        var readModel = new SqliteSwarmBusReadModel(clock);
        var readSnapshot = await readModel.ReadSnapshotAsync(fx.DbPath);
        Assert.NotNull(readSnapshot.CodexWakeHealth);
        Assert.Equal(statusExpired.CodexWakeHealth.Status, readSnapshot.CodexWakeHealth!.Status);
        Assert.Equal(statusExpired.CodexWakeHealth.Reason, readSnapshot.CodexWakeHealth.Reason);

        var serializedHealth = JsonSerializer.Serialize(readSnapshot.CodexWakeHealth);
        Assert.DoesNotContain("thread-secret-alpha-001", serializedHealth, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Message stored while route missing", serializedHealth, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FallbackEnvironmentVariableMakesMissingOrExpiredSessionHealthyWithoutLeakingThreadId()
    {
        using var envScope = new EnvVarScope(CodexWakeDispatcher.CodexThreadIdEnvVar, "thread-fallback-env-secret");
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "workspace-fallback",
            Agent: "codex",
            SessionId: null,
            Tool: "codex-cli",
            State: "idle"));

        var status = await store.GetStatusAsync(workspaceId: "workspace-fallback");
        Assert.Equal(CodexWakeHealthStatus.Healthy, status.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Healthy, status.CodexWakeHealth.Reason);
        var ws = Assert.Single(status.CodexWakeHealth.Workspaces);
        Assert.Equal(CodexWakeRouteSource.FallbackEnv, ws.RouteSource);
        Assert.True(ws.HasResolvableRoute);

        var readSnapshot = await new SqliteSwarmBusReadModel(clock).ReadSnapshotAsync(fx.DbPath);
        Assert.Equal(status.CodexWakeHealth.Reason, readSnapshot.CodexWakeHealth!.Reason);

        var serialized = JsonSerializer.Serialize(status.CodexWakeHealth);
        Assert.DoesNotContain("thread-fallback-env-secret", serialized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DispatchFailureRemainsVisibleUntilSubsequentSuccessfulWakeRecovery()
    {
        using var envScope = new EnvVarScope(CodexWakeDispatcher.CodexThreadIdEnvVar, null);
        using var legacyEnvScope = new EnvVarScope("MOBADEV_CODEX_THREAD_ID", null);
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.Zero));
        var shouldSucceed = false;

        var store = fx.CreateStore(new SwarmBusStoreOptions
        {
            TimeProvider = clock,
            WakeDispatcher = (ctx, _) => Task.FromResult(shouldSucceed
                ? new SwarmWakeResult(
                    Attempted: true,
                    Ok: true,
                    Target: ctx.Recipient,
                    ThreadId: ctx.CodexThreadId,
                    Reason: "steer")
                : new SwarmWakeResult(
                    Attempted: true,
                    Ok: false,
                    Target: ctx.Recipient,
                    ThreadId: ctx.CodexThreadId,
                    Reason: "app_server_error",
                    Error: "Sensitive connection error with cred=redacted-secret-value-999"))
        });

        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "workspace-dispatch",
            Agent: "codex",
            SessionId: "thread-dispatch-secret",
            Tool: "codex-cli",
            State: "idle"));

        // 1. Wake dispatch fails while message storage succeeds
        var failedSend = await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "review-request",
            Body: "Confidential review payload",
            Wake: true,
            WorkspaceId: "workspace-dispatch"));
        Assert.True(failedSend.Ok);
        Assert.Equal("failed", failedSend.WakeState);

        var statusFailed = await store.GetStatusAsync(workspaceId: "workspace-dispatch");
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, statusFailed.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.DispatchFailed, statusFailed.CodexWakeHealth.Reason);
        var wsFailed = Assert.Single(statusFailed.CodexWakeHealth.Workspaces);
        Assert.Equal("app_server_error", wsFailed.LastDispatchFailureCode);
        Assert.False(wsFailed.LastWakeOk);

        // 2. Storing a non-wake message does NOT clear dispatch_failed
        clock.Advance(TimeSpan.FromMinutes(2));
        var nonWakeSend = await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "note",
            Body: "Stored without wake",
            Wake: false,
            WorkspaceId: "workspace-dispatch"));
        Assert.True(nonWakeSend.Ok);

        var statusStillFailed = await store.GetStatusAsync(workspaceId: "workspace-dispatch");
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, statusStillFailed.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.DispatchFailed, statusStillFailed.CodexWakeHealth.Reason);

        // Redaction check: neither thread ID, raw error/token, nor message body appear in wake health
        var serializedFailed = JsonSerializer.Serialize(statusStillFailed.CodexWakeHealth);
        Assert.DoesNotContain("thread-dispatch-secret", serializedFailed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("redacted-secret-value-999", serializedFailed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Confidential review payload", serializedFailed, StringComparison.OrdinalIgnoreCase);

        // 3. Subsequent successful wake recovery clears dispatch_failed -> healthy
        clock.Advance(TimeSpan.FromMinutes(3));
        shouldSucceed = true;
        var recoveredSend = await store.SendMessageAsync(new SwarmSendRequest(
            From: "claude-opus",
            To: "codex",
            Topic: "recovery-ping",
            Body: "Recovery check",
            Wake: true,
            WorkspaceId: "workspace-dispatch"));
        Assert.True(recoveredSend.Ok);
        Assert.Equal("ok", recoveredSend.WakeState);

        var statusRecovered = await store.GetStatusAsync(workspaceId: "workspace-dispatch");
        Assert.Equal(CodexWakeHealthStatus.Healthy, statusRecovered.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Healthy, statusRecovered.CodexWakeHealth.Reason);
        var wsRecovered = Assert.Single(statusRecovered.CodexWakeHealth.Workspaces);
        Assert.True(wsRecovered.LastWakeOk);
        Assert.Null(wsRecovered.LastDispatchFailureCode);

        // Read-model parity after recovery
        var readSnapshot = await new SqliteSwarmBusReadModel(clock).ReadSnapshotAsync(fx.DbPath);
        Assert.Equal(CodexWakeHealthStatus.Healthy, readSnapshot.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Healthy, readSnapshot.CodexWakeHealth.Reason);
    }

    [Fact]
    public async Task WorkspaceIsolationKeepsBrokenHealthyAndUnknownWorkspacesIndependent()
    {
        using var envScope = new EnvVarScope(CodexWakeDispatcher.CodexThreadIdEnvVar, null);
        using var legacyEnvScope = new EnvVarScope("MOBADEV_CODEX_THREAD_ID", null);
        using var fx = new TempBusFixture();
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 0, 0, TimeSpan.Zero));
        var store = fx.CreateStore(new SwarmBusStoreOptions { TimeProvider = clock });

        // ws-broken: standing Codex session with missing thread ID
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "ws-broken",
            Agent: "codex",
            SessionId: null,
            Tool: "codex-cli",
            State: "idle"));

        // ws-healthy: fresh standing Codex session with valid thread ID
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "ws-healthy",
            Agent: "codex",
            SessionId: "thread-ws-healthy",
            Tool: "codex-cli",
            State: "building"));

        // ws-unknown: only Claude session, no Codex session or wakes
        await store.UpsertSessionAsync(new AgentSessionUpsertRequest(
            WorkspaceId: "ws-unknown",
            Agent: "claude-opus",
            SessionId: "claude-session-1",
            Tool: "claude-code",
            State: "planning"));

        var brokenStatus = await store.GetStatusAsync(workspaceId: "ws-broken");
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, brokenStatus.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, brokenStatus.CodexWakeHealth.Reason);

        var healthyStatus = await store.GetStatusAsync(workspaceId: "ws-healthy");
        Assert.Equal(CodexWakeHealthStatus.Healthy, healthyStatus.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Healthy, healthyStatus.CodexWakeHealth.Reason);

        var unknownStatus = await store.GetStatusAsync(workspaceId: "ws-unknown");
        Assert.Equal(CodexWakeHealthStatus.Unknown, unknownStatus.CodexWakeHealth!.Status);
        Assert.Equal(CodexWakeHealthReason.Unknown, unknownStatus.CodexWakeHealth.Reason);

        // Read-model all-workspace view preserves exact per-workspace states
        var readSnapshot = await new SqliteSwarmBusReadModel(clock).ReadSnapshotAsync(fx.DbPath);
        Assert.Equal(CodexWakeHealthStatus.Unhealthy, readSnapshot.CodexWakeHealth!.Status);
        Assert.Equal(1, readSnapshot.CodexWakeHealth.UnhealthyWorkspaceCount);

        var byWs = readSnapshot.CodexWakeHealth.Workspaces.ToDictionary(w => w.WorkspaceId, StringComparer.Ordinal);
        Assert.Equal(CodexWakeHealthReason.MissingOrExpiredRoute, byWs["ws-broken"].Reason);
        Assert.Equal(CodexWakeHealthReason.Healthy, byWs["ws-healthy"].Reason);
        Assert.Equal(CodexWakeHealthReason.Unknown, byWs["ws-unknown"].Reason);
    }

    private sealed class EnvVarScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public EnvVarScope(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
