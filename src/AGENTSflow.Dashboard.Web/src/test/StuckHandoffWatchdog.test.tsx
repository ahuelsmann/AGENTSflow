import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { MobileCompanionView } from '../components/MobileCompanionView';
import { StuckHandoffWatchdogPill } from '../components/StuckHandoffWatchdogPill';
import { SwarmBusCard } from '../components/SwarmBusCard';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { StuckHandoffAlert } from '../types/dashboard';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

function makeStuckAlert(overrides?: Partial<StuckHandoffAlert>): StuckHandoffAlert {
  return {
    messageId: 42,
    workspaceId: 'agentsflow',
    sender: 'codex',
    recipient: 'antigravity-gemini',
    topic: 'review-request',
    issueNumber: 106,
    ageMinutes: 42,
    requiresManualWake: true,
    deduplicationKey: 'watchdog-stuck-42',
    ...overrides
  };
}

describe('AGENTSflow #106 — Deterministic Stuck-Handoff Watchdog UI', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders nothing intrusive when stuckHandoffs is empty or omitted', async () => {
    const snap = createSnapshotFixture();
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 0,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false },
      stuckHandoffs: []
    };
    stubDashboardFetch(snap);

    render(<App />);
    await screen.findByText(/AGENTSflow — Autonomous Dev Engine/i);

    expect(screen.queryByText(/Handoff wartet|Handoffs warten/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/Manual Wake/i)).not.toBeInTheDocument();
  });

  it('displays Watchdog Alert Pill on Live view with Nova manual-wake callout and jumps to Communication tab on click', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 1,
      activeLockCount: 0,
      recentMessages: [
        {
          id: 42,
          createdAtUtc: new Date(Date.now() - 42 * 60_000).toISOString(),
          sender: 'codex',
          recipient: 'antigravity-gemini',
          topic: 'review-request',
          body: 'Waiting for Nova review on #106',
          issueNumber: 106,
          priority: 'high',
          status: 'unread',
          workspaceId: 'agentsflow'
        }
      ],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false },
      stuckHandoffs: [makeStuckAlert()]
    };
    stubDashboardFetch(snap);

    render(<App />);
    const watchdogBtn = await screen.findByRole('button', {
      name: /1 Handoff wartet \(Nova · 42m\).*Manual Wake.*open Communication tab/i
    });

    expect(watchdogBtn).toHaveTextContent('1 Handoff wartet (Nova · 42m)');
    expect(watchdogBtn).toHaveTextContent('Manual Wake');
    expect(watchdogBtn).toHaveAttribute('title', expect.stringContaining('watchdog-stuck-42'));

    await user.click(watchdogBtn);
    const busCard = await screen.findByLabelText('Swarm Bus Cross-Tool MCP Feed');
    const banner = within(busCard).getByRole('status', { name: /1 Handoff wartet \(Nova · 42m\)/i });
    expect(banner).toHaveTextContent('Manual Wake');
    expect(banner).toHaveTextContent('#42 · codex → antigravity-gemini (Nova · 42m · Manual Wake) · review-request');
  });

  it('respects workspace scope filtering on Live view and hides banner in SwarmBusCard when empty', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture({
      availableWorkspaces: [
        { id: 'agentsflow', displayName: 'AGENTSflow', repository: 'ahuelsmann/AGENTSflow', codeWipLimit: 2 },
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 2 }
      ]
    });
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 1,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false },
      stuckHandoffs: [makeStuckAlert({ workspaceId: 'agentsflow', ageMinutes: 42 })]
    };
    stubDashboardFetch(snap);

    render(<App />);
    expect(await screen.findByText('1 Handoff wartet (Nova · 42m)')).toBeInTheDocument();

    const scopeSelect = screen.getByLabelText('Project scope');
    await user.selectOptions(scopeSelect, 'mobaflow');
    expect(screen.queryByText('1 Handoff wartet (Nova · 42m)')).not.toBeInTheDocument();

    const { container } = render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmBusCard
          swarmBus={{
            ...snap.swarmBus,
            stuckHandoffs: []
          }}
          nowMs={Date.now()}
        />
      </FluentProvider>
    );
    expect(within(container).queryByText(/Handoff wartet/i)).not.toBeInTheDocument();
  });

  it('prioritizes Manual Wake recipient in mixed alerts, omits Manual Wake for Codex-only, and renders in dark & mobile views', () => {
    const mixedAlerts: StuckHandoffAlert[] = [
      makeStuckAlert({
        messageId: 10,
        sender: 'antigravity-gemini',
        recipient: 'codex',
        topic: 'build-check',
        ageMinutes: 55,
        requiresManualWake: false,
        deduplicationKey: 'watchdog-stuck-10'
      }),
      makeStuckAlert({
        messageId: 11,
        sender: 'codex',
        recipient: 'antigravity-gemini',
        topic: 'review-request',
        ageMinutes: 42,
        requiresManualWake: true,
        deduplicationKey: 'watchdog-stuck-11'
      })
    ];

    const { container: mixedContainer } = render(
      <FluentProvider theme={mobaDarkTheme}>
        <StuckHandoffWatchdogPill alerts={mixedAlerts} isDark={true} />
      </FluentProvider>
    );
    expect(within(mixedContainer).getByText('2 Handoffs warten (Nova · 42m)')).toBeInTheDocument();
    expect(within(mixedContainer).getByText('Manual Wake')).toBeInTheDocument();

    const { container: codexContainer } = render(
      <FluentProvider theme={mobaDarkTheme}>
        <StuckHandoffWatchdogPill alerts={[mixedAlerts[0]]} isDark={true} />
      </FluentProvider>
    );
    expect(within(codexContainer).getByText('1 Handoff wartet (Codex · 55m)')).toBeInTheDocument();
    expect(within(codexContainer).queryByText('Manual Wake')).not.toBeInTheDocument();

    const snap = createSnapshotFixture();
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 2,
      activeLockCount: 0,
      recentMessages: [],
      activeLocks: [],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false },
      stuckHandoffs: mixedAlerts
    };

    const { container: mobileContainer } = render(
      <FluentProvider theme={mobaDarkTheme}>
        <MobileCompanionView
          snapshot={snap}
          loading={false}
          refreshing={false}
          apiError={null}
          themePreference="dark"
          onThemeChange={vi.fn()}
          isDark={true}
          selectedWorkspace="all"
          onWorkspaceChange={vi.fn()}
          nowMs={Date.now()}
          liveConnectionState="live"
          onRefresh={vi.fn()}
          onSwitchToDesktop={vi.fn()}
        />
      </FluentProvider>
    );
    const mobileBanner = within(mobileContainer).getByRole('status', { name: /2 Handoffs warten \(Nova · 42m\)/i });
    expect(mobileBanner).toHaveTextContent('#11 · codex → antigravity-gemini');
    expect(mobileBanner).toHaveTextContent('#10 · antigravity-gemini → codex');
  });
});
