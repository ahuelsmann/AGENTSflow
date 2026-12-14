import { FluentProvider } from '@fluentui/react-components';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import * as swarmHubClient from '../api/swarmHubClient';
import { App } from '../App';
import { SwarmActivityPulseBar, buildActivitySparklineBuckets } from '../components/SwarmActivityPulseBar';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow — SwarmBus Communication, Activity Pulse & SignalR Live Push', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders Swarm Bus Cross-Tool MCP Feed on dedicated Communication tab with filters and active locks', async () => {
    const user = userEvent.setup();
    const customPayload = createSnapshotFixture({
      swarmBus: {
        generatedAtUtc: new Date().toISOString(),
        unreadCount: 1,
        activeLockCount: 1,
        source: { status: 'ok', updatedAtUtc: new Date().toISOString(), fromCache: false },
        activeLocks: [
          {
            id: 1,
            agent: 'codex',
            pathPattern: 'MOBAdemo/app/src/shell',
            prNumber: 541,
            claimedAtUtc: new Date().toISOString(),
            expiresAtUtc: new Date(Date.now() + 3600_000).toISOString()
          }
        ],
        recentMessages: [
          {
            id: 7,
            createdAtUtc: new Date().toISOString(),
            sender: 'antigravity-gemini',
            recipient: 'codex',
            topic: 'review-pass',
            body: 'P3 UI/UX PASS on PR #541',
            prNumber: 541,
            priority: 'high',
            status: 'unread',
            workspaceId: 'moneyflow'
          },
          {
            id: 6,
            createdAtUtc: new Date().toISOString(),
            sender: 'watchdog',
            recipient: 'claude-opus',
            topic: 'sonar-finding',
            body: 'Acked earlier Sonar pointer',
            prNumber: 537,
            priority: 'normal',
            status: 'acked'
          }
        ]
      }
    });
    stubDashboardFetch(customPayload);

    render(<App />);
    const commTab = await screen.findByRole('tab', { name: /Communication/i });
    expect(within(commTab).getAllByText('1').length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByLabelText('Swarm Bus Cross-Tool MCP Feed')).not.toBeInTheDocument();

    await user.click(commTab);
    const busCard = await screen.findByLabelText('Swarm Bus Cross-Tool MCP Feed');
    expect(within(busCard).getByText('1 Unread')).toBeInTheDocument();
    expect(within(busCard).getByText('1 Locks')).toBeInTheDocument();
    expect(within(busCard).getByText('MOBAdemo/app/src/shell')).toBeInTheDocument();
    expect(within(busCard).getByText(/^\(exp in (?:1h|59m)\)$/)).toBeInTheDocument();
    expect(within(busCard).getByText('P3 UI/UX PASS on PR #541')).toBeInTheDocument();
    expect(within(busCard).getByText('MONEYflow')).toBeInTheDocument();
    expect(within(busCard).getByText('Acked earlier Sonar pointer')).toBeInTheDocument();
    expect(within(busCard).getByText('confirmed')).toBeInTheDocument();
    expect(within(busCard).getByRole('button', { name: /Confirmed \(1\)/i })).toBeInTheDocument();

    await user.click(within(busCard).getByRole('button', { name: /Unread \(1\)/i }));
    expect(within(busCard).getByText('P3 UI/UX PASS on PR #541')).toBeInTheDocument();
    expect(within(busCard).getByText('MONEYflow')).toBeInTheDocument();
    expect(within(busCard).queryByText('Acked earlier Sonar pointer')).not.toBeInTheDocument();
  });

  it('shows window vs total DB unread count when older unread messages fall outside recentMessages', async () => {
    const user = userEvent.setup();
    const customPayload = createSnapshotFixture({
      swarmBus: {
        generatedAtUtc: new Date().toISOString(),
        unreadCount: 5,
        activeLockCount: 0,
        source: { status: 'ok', updatedAtUtc: new Date().toISOString(), fromCache: false },
        activeLocks: [],
        recentMessages: [
          {
            id: 77,
            createdAtUtc: new Date().toISOString(),
            sender: 'antigravity-gemini',
            recipient: 'codex',
            topic: 'review-request',
            body: 'Latest review message in window',
            priority: 'normal',
            status: 'unread'
          }
        ]
      }
    });
    stubDashboardFetch(customPayload);

    render(<App />);
    const commTab = await screen.findByRole('tab', { name: /Communication/i });
    await user.click(commTab);

    const busCard = await screen.findByLabelText('Swarm Bus Cross-Tool MCP Feed');
    const unreadBtn = within(busCard).getByRole('button', { name: /Unread \(1 \/ 5\)/i });
    expect(unreadBtn).toBeInTheDocument();

    await user.click(unreadBtn);
    expect(
      within(busCard).getByText('Showing 1 newest of 5 total unread messages in SQLite bus.')
    ).toBeInTheDocument();
  });

  it('merges live SignalR SwarmBusUpdated pushes and updates Live Push badge', async () => {
    const user = userEvent.setup();
    let capturedHandlers: swarmHubClient.SwarmHubSubscriptionHandlers | null = null;
    const hubSpy = vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    try {
      const initAt = new Date().toISOString();
      const fixture = createSnapshotFixture({
        swarmBus: {
          generatedAtUtc: initAt,
          unreadCount: 0,
          activeLockCount: 0,
          recentMessages: [],
          activeLocks: [],
          source: { status: 'ok', updatedAtUtc: initAt, fromCache: false }
        }
      });
      stubDashboardFetch(fixture);
      render(<App />);

      await user.click(await screen.findByRole('tab', { name: /Communication/i }));
      const busRegion = await screen.findByRole('region', { name: 'Swarm Bus Cross-Tool MCP Feed' });
      expect(within(busRegion).getByText('Live Push')).toBeInTheDocument();

      const pushedAt = new Date().toISOString();
      act(() => {
        capturedHandlers?.onSwarmBusUpdated({
          generatedAtUtc: pushedAt,
          unreadCount: 3,
          activeLockCount: 0,
          recentMessages: [
            {
              id: 999,
              createdAtUtc: pushedAt,
              sender: 'codex',
              recipient: 'antigravity-gemini',
              topic: 'live-signalr-test',
              body: 'Live push delivered via SignalR',
              issueNumber: 56,
              priority: 'high',
              status: 'unread'
            }
          ],
          activeLocks: [],
          source: { status: 'ok', updatedAtUtc: pushedAt, fromCache: false }
        });
      });

      expect(within(busRegion).getByText('3 Unread')).toBeInTheDocument();
      expect(within(busRegion).getByText(/live-signalr-test/)).toBeInTheDocument();
    } finally {
      hubSpy.mockRestore();
    }
  });

  it('retries initial SignalR start failures with backoff and cancels pending retry on dispose', async () => {
    vi.useFakeTimers();
    try {
      const states: swarmHubClient.LiveConnectionState[] = [];
      let startCalls = 0;
      let stopCalls = 0;
      const fakeConn: {
        -readonly [K in keyof swarmHubClient.SwarmHubConnectionLike]: swarmHubClient.SwarmHubConnectionLike[K];
      } = {
        state: 'Disconnected' as never,
        on: () => {},
        onreconnecting: () => {},
        onreconnected: () => {},
        onclose: () => {},
        start: async () => {
          startCalls += 1;
          if (startCalls === 1) {
            throw new Error('backend starting');
          }
          fakeConn.state = 'Connected' as never;
        },
        stop: async () => {
          stopCalls += 1;
        }
      };

      const dispose = swarmHubClient.subscribeSwarmHub(
        {
          onSwarmBusUpdated: () => {},
          onSnapshotUpdated: () => {},
          onStateChange: (s) => states.push(s)
        },
        '/hubs/swarm',
        {
          connectionFactory: () => fakeConn,
          initialRetryBaseMs: 50,
          maxRetryDelayMs: 200
        }
      );

      await act(async () => {
        await Promise.resolve();
      });
      expect(startCalls).toBe(1);
      expect(states).toContain('polling');

      await act(async () => {
        await vi.advanceTimersByTimeAsync(60);
      });
      expect(startCalls).toBe(2);
      expect(states[states.length - 1]).toBe('live');

      dispose();
      expect(stopCalls).toBe(1);

      let disposedStartCalls = 0;
      const failingConn: swarmHubClient.SwarmHubConnectionLike = {
        state: 0 as never,
        on: () => {},
        onreconnecting: () => {},
        onreconnected: () => {},
        onclose: () => {},
        start: async () => {
          disposedStartCalls += 1;
          throw new Error('still offline');
        },
        stop: async () => {}
      };

      const disposeEarly = swarmHubClient.subscribeSwarmHub(
        {
          onSwarmBusUpdated: () => {},
          onSnapshotUpdated: () => {}
        },
        '/hubs/swarm',
        {
          connectionFactory: () => failingConn,
          initialRetryBaseMs: 50,
          maxRetryDelayMs: 200
        }
      );

      await act(async () => {
        await Promise.resolve();
      });
      expect(disposedStartCalls).toBe(1);
      disposeEarly();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(500);
      });
      expect(disposedStartCalls).toBe(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('builds cookie-free SignalR client connections with withCredentials disabled', async () => {
    const signalr = await import('@microsoft/signalr');
    const withUrlSpy = vi.spyOn(signalr.HubConnectionBuilder.prototype, 'withUrl');
    try {
      const conn = swarmHubClient.buildSwarmHubConnection('http://127.0.0.1:5179/hubs/swarm');
      expect(conn).toBeDefined();
      expect(withUrlSpy).toHaveBeenCalledWith('http://127.0.0.1:5179/hubs/swarm', {
        withCredentials: false
      });
    } finally {
      withUrlSpy.mockRestore();
    }
  });

  it('builds deterministic 24-bucket activity sparkline and renders SwarmActivityPulseBar with SwarmBus handoffs', async () => {
    const user = userEvent.setup();
    const nowMs = Date.parse('2026-11-28T12:00:00Z');

    const emptyBuckets = buildActivitySparklineBuckets(null, undefined, nowMs);
    expect(emptyBuckets).toHaveLength(24);
    expect(emptyBuckets.every((b) => b.total === 0)).toBe(true);

    const mixedBuckets = buildActivitySparklineBuckets(
      [
        {
          id: 101,
          createdAtUtc: '2026-11-28T11:55:00Z',
          sender: 'codex',
          recipient: 'claude',
          topic: 'handoff',
          body: 'done',
          priority: 'normal',
          status: 'unread'
        },
        {
          id: 100,
          createdAtUtc: 'invalid-date',
          sender: 'codex',
          recipient: 'claude',
          topic: 'broken',
          body: 'skip',
          priority: 'normal',
          status: 'unread'
        },
        {
          id: 99,
          createdAtUtc: '2026-11-28T05:00:00Z',
          sender: 'codex',
          recipient: 'claude',
          topic: 'old',
          body: 'skip',
          priority: 'normal',
          status: 'acked'
        }
      ],
      [
        {
          databaseId: 1,
          repository: 'ahuelsmann/AGENTSflow',
          workflowName: 'CI',
          displayTitle: 'build',
          headBranch: 'main',
          status: 'completed',
          conclusion: 'success',
          url: 'https://github.com/ahuelsmann/AGENTSflow/actions/runs/1',
          createdAtUtc: '2026-11-28T06:05:00Z',
          updatedAtUtc: '2026-11-28T06:05:00Z'
        }
      ],
      nowMs
    );
    expect(mixedBuckets[23]).toEqual({ index: 23, busCount: 1, ciCount: 0, total: 1 });
    expect(mixedBuckets[0]).toEqual({ index: 0, busCount: 0, ciCount: 1, total: 1 });
    expect(mixedBuckets.reduce((sum, b) => sum + b.total, 0)).toBe(2);

    const snap = createSnapshotFixture();
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 2,
      activeLockCount: 0,
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false },
      recentMessages: [
        {
          id: 404,
          createdAtUtc: snap.generatedAtUtc,
          sender: 'antigravity-gemini',
          recipient: 'codex',
          topic: 'ui-ready',
          body: 'v3.17.0 UI ready',
          priority: 'normal',
          status: 'unread',
          workspaceId: 'mobaflow'
        },
        {
          id: 403,
          createdAtUtc: snap.generatedAtUtc,
          sender: 'codex',
          recipient: 'claude',
          topic: 'review-request',
          body: 'please review',
          priority: 'high',
          status: 'unread',
          workspaceId: 'default'
        },
        {
          id: 402,
          createdAtUtc: snap.generatedAtUtc,
          sender: 'claude',
          recipient: 'all',
          topic: 'merge-ok',
          body: 'merged',
          priority: 'normal',
          status: 'acked'
        },
        {
          id: 401,
          createdAtUtc: snap.generatedAtUtc,
          sender: 'old-sender',
          recipient: 'old-recipient',
          topic: 'hidden-fourth',
          body: 'should not show in pulse bar',
          priority: 'normal',
          status: 'acked'
        }
      ]
    };

    const onOpenComm = vi.fn();
    render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmActivityPulseBar
          swarmBus={snap.swarmBus}
          workflowRuns={snap.pipeline.workflowRuns}
          workflowRunsSource={snap.pipeline.workflowRunsSource}
          monitors={snap.monitors.monitors}
          liveConnectionState="polling"
          nowMs={Date.parse(snap.generatedAtUtc)}
          isDark={false}
          onOpenCommunication={onOpenComm}
        />
      </FluentProvider>
    );

    const pulseRegion = await screen.findByRole('region', { name: 'Live Swarm Activity Pulse' });
    expect(within(pulseRegion).getByText('1/4 working')).toBeInTheDocument();
    expect(within(pulseRegion).getByText('Polling')).toBeInTheDocument();
    expect(
      within(pulseRegion).getByText(/Recent window \(4 · up to 20 bus \/ 12 CI in 6h\)/i)
    ).toBeInTheDocument();
    expect(
      within(pulseRegion).getByRole('img', { name: /Recent activity sparkline over 6 hours/i })
    ).toBeInTheDocument();
    expect(within(pulseRegion).getByText('#404')).toBeInTheDocument();
    expect(within(pulseRegion).getByText('MOBAflow')).toBeInTheDocument();
    expect(within(pulseRegion).queryByText('default')).not.toBeInTheDocument();
    expect(within(pulseRegion).getByText('antigravity-gemini → codex')).toBeInTheDocument();
    expect(within(pulseRegion).getByText('ui-ready')).toBeInTheDocument();
    expect(within(pulseRegion).getByText('#403')).toBeInTheDocument();
    expect(within(pulseRegion).getByText('#402')).toBeInTheDocument();
    expect(within(pulseRegion).queryByText('#401')).not.toBeInTheDocument();

    const openCommBtn = within(pulseRegion).getByRole('button', { name: /Open Communication/i });
    openCommBtn.focus();
    await user.keyboard('{Enter}');
    expect(onOpenComm).toHaveBeenCalledTimes(1);
  });

  it('surfaces cached and degraded feed health warnings in SwarmActivityPulseBar', async () => {
    const cachedSnap = createSnapshotFixture();
    cachedSnap.pipeline.workflowRunsSource = {
      status: 'degraded',
      updatedAtUtc: cachedSnap.generatedAtUtc,
      notice: 'GitHub Actions cached after rate limit.',
      fromCache: true
    };
    const { unmount } = render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmActivityPulseBar
          swarmBus={cachedSnap.swarmBus}
          workflowRuns={cachedSnap.pipeline.workflowRuns}
          workflowRunsSource={cachedSnap.pipeline.workflowRunsSource}
          monitors={cachedSnap.monitors.monitors}
          liveConnectionState="polling"
          nowMs={Date.parse(cachedSnap.generatedAtUtc)}
          isDark={false}
          onOpenCommunication={() => {}}
        />
      </FluentProvider>
    );
    try {
      const pulseRegion = await screen.findByRole('region', { name: 'Live Swarm Activity Pulse' });
      const cachedBadge = within(pulseRegion).getByText('Cached Feed');
      expect(cachedBadge).toBeInTheDocument();
      expect(cachedBadge).toHaveAttribute('title', 'GitHub Actions cached after rate limit.');
    } finally {
      unmount();
    }

    const degradedSnap = createSnapshotFixture();
    degradedSnap.swarmBus = {
      generatedAtUtc: degradedSnap.generatedAtUtc,
      unreadCount: 0,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: {
        status: 'unavailable',
        updatedAtUtc: degradedSnap.generatedAtUtc,
        notice: 'Swarm bus SQLite unavailable.',
        fromCache: false
      }
    };
    render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmActivityPulseBar
          swarmBus={degradedSnap.swarmBus}
          workflowRuns={degradedSnap.pipeline.workflowRuns}
          workflowRunsSource={degradedSnap.pipeline.workflowRunsSource}
          monitors={degradedSnap.monitors.monitors}
          liveConnectionState="polling"
          nowMs={Date.parse(degradedSnap.generatedAtUtc)}
          isDark={false}
          onOpenCommunication={() => {}}
        />
      </FluentProvider>
    );

    const degradedPulse = await screen.findByRole('region', { name: 'Live Swarm Activity Pulse' });
    const degradedBadge = within(degradedPulse).getByText('Feed Degraded');
    expect(degradedBadge).toBeInTheDocument();
    expect(degradedBadge).toHaveAttribute('title', 'Swarm bus SQLite unavailable.');
  });

  it('flags cold-start null CI source as degraded while keeping authoritative empty CI healthy in SwarmActivityPulseBar', async () => {
    const coldFailSnap = createSnapshotFixture();
    coldFailSnap.pipeline.workflowRuns = null;
    coldFailSnap.pipeline.workflowRunsSource = null;
    coldFailSnap.swarmBus = {
      generatedAtUtc: coldFailSnap.generatedAtUtc,
      unreadCount: 0,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: coldFailSnap.generatedAtUtc, fromCache: false }
    };
    const { unmount } = render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmActivityPulseBar
          swarmBus={coldFailSnap.swarmBus}
          workflowRuns={coldFailSnap.pipeline.workflowRuns}
          workflowRunsSource={coldFailSnap.pipeline.workflowRunsSource}
          monitors={coldFailSnap.monitors.monitors}
          liveConnectionState="polling"
          nowMs={Date.parse(coldFailSnap.generatedAtUtc)}
          isDark={false}
          onOpenCommunication={() => {}}
        />
      </FluentProvider>
    );
    try {
      const pulseRegion = await screen.findByRole('region', { name: 'Live Swarm Activity Pulse' });
      const degradedBadge = within(pulseRegion).getByText('Feed Degraded');
      expect(degradedBadge).toBeInTheDocument();
      expect(degradedBadge).toHaveAttribute('title', 'GitHub Actions CI feed unavailable.');
      expect(within(pulseRegion).getByText(/up to 20 bus in 6h · CI unavailable/i)).toBeInTheDocument();
      expect(
        within(pulseRegion).getByRole('img', { name: /CI feed unavailable/i })
      ).toBeInTheDocument();
    } finally {
      unmount();
    }

    const emptyHealthySnap = createSnapshotFixture();
    emptyHealthySnap.pipeline.workflowRuns = [];
    emptyHealthySnap.pipeline.workflowRunsSource = {
      status: 'ok',
      updatedAtUtc: emptyHealthySnap.generatedAtUtc,
      fromCache: false
    };
    emptyHealthySnap.swarmBus = {
      generatedAtUtc: emptyHealthySnap.generatedAtUtc,
      unreadCount: 0,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: emptyHealthySnap.generatedAtUtc, fromCache: false }
    };
    render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmActivityPulseBar
          swarmBus={emptyHealthySnap.swarmBus}
          workflowRuns={emptyHealthySnap.pipeline.workflowRuns}
          workflowRunsSource={emptyHealthySnap.pipeline.workflowRunsSource}
          monitors={emptyHealthySnap.monitors.monitors}
          liveConnectionState="polling"
          nowMs={Date.parse(emptyHealthySnap.generatedAtUtc)}
          isDark={false}
          onOpenCommunication={() => {}}
        />
      </FluentProvider>
    );

    const healthyPulse = await screen.findByRole('region', { name: 'Live Swarm Activity Pulse' });
    expect(within(healthyPulse).queryByText('Feed Degraded')).not.toBeInTheDocument();
    expect(within(healthyPulse).queryByText('Cached Feed')).not.toBeInTheDocument();
    expect(within(healthyPulse).getByText(/up to 20 bus \/ 12 CI in 6h/i)).toBeInTheDocument();
  });
});
