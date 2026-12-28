import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { deriveActiveAgentsSummary } from '../components/ActiveAgentsStrip';
import {
  LEGACY_MONITOR_GRID_COOKIES,
  MONITOR_GRID_COOKIE,
  MonitorCards,
  formatQuotaPauseSuffix,
  readMonitorGridCookie
} from '../components/MonitorCards';
import {
  resolveModelVisual,
  resolveProfileTone,
  resolveRoleVisual
} from '../components/RoleAndModelIcons';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow — Decluttered 3-Zone Live Tab, Monitors & Grid Layout', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it(
    'renders calm header, 3 clean Live zones (Live Agent Activity, Active Issues, 24h Shipped), removes noise, and navigates to Hygiene',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);

      expect(
        await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' })
      ).toBeInTheDocument();
      expect(screen.getByText('v3.8.3')).toBeInTheDocument();
      expect(
        screen.getByRole('button', { name: 'Version v3.8.3 — open CHANGELOG.md' })
      ).toBeInTheDocument();
      expect(screen.getByText('Read-Only · 127.0.0.1')).toBeInTheDocument();

      // Noise elimination: removed from Live tab
      expect(screen.queryByRole('region', { name: 'Live Swarm Activity Pulse' })).not.toBeInTheDocument();
      expect(screen.queryByRole('region', { name: 'Multi-Project Virtual Masters Board' })).not.toBeInTheDocument();
      expect(screen.queryByRole('region', { name: 'Live Monitor Status' })).not.toBeInTheDocument();
      expect(screen.queryByLabelText('Main Landing Queue')).not.toBeInTheDocument();

      // Zone 1: Live Agent Activity
      const activitySection = screen.getByRole('region', { name: 'Live Agent Activity' });
      expect(within(activitySection).getByRole('heading', { name: 'Live Agent Activity' })).toBeInTheDocument();
      expect(within(activitySection).getByText('2 Live Sub-Agents')).toBeInTheDocument();
      expect(within(activitySection).getByText('3/4 Masters Ready')).toBeInTheDocument();
      const mastersList = within(activitySection).getByRole('list', { name: 'Master Agents' });
      expect(
        within(mastersList)
          .getAllByRole('heading', { level: 3 })
          .map((h) => h.textContent)
      ).toEqual([
        'GPT-6.2 Sol',
        'Claude Opus 5.6',
        'Claude Opus 5.6 (Fallback)',
        'Gemini 4 Neon'
      ]);
      expect(within(mastersList).getByText(/Quota Pause · 12am \(Europe\/Berlin\)/)).toBeInTheDocument();
      expect(within(mastersList).getByText('Active')).toBeInTheDocument();
      expect(within(mastersList).getAllByText('Standby')).toHaveLength(2);

      // Legend check & color architecture invariants
      expect(screen.queryByRole('region', { name: 'Color and symbol legend' })).not.toBeInTheDocument();
      const legendBtn = screen.getByRole('button', { name: 'Open color and symbol legend' });
      await user.click(legendBtn);
      const legendRegion = await screen.findByRole('region', { name: 'Color and symbol legend' });
      expect(within(legendRegion).getByText('Axis 1 · AI Identity (Who)')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Axis 2 · Status (State)')).toBeInTheDocument();
      await user.click(legendBtn);

      expect(resolveModelVisual('Orchestrator (Neon)').tone).toBe('blue');
      expect(resolveModelVisual('Orchestrator · Gemini 4 Argon').tone).toBe('blue');
      expect(resolveModelVisual('Orchestrator · Claude Opus 5.6').tone).toBe('red');
      expect(resolveModelVisual('Gemini 4 Argon').tone).toBe('blue');
      expect(resolveRoleVisual('Head of AI Strategy').tone).toBe('blue');
      expect(resolveModelVisual('gpt-6.2-sol').tone).toBe('teal');
      expect(resolveRoleVisual('Technical Director & CPM').tone).toBe('teal');
      expect(resolveProfileTone('P2')).toBe('teal');
      expect(resolveProfileTone('P4')).toBe('pink');
      expect(resolveModelVisual('Gemini 4 Hydrogen').tone).toBe('teal');
      expect(resolveRoleVisual('Final Reviewer').tone).toBe('neutral');

      // Zone 2: Active Issues + Open PRs toggle
      const issuesSection = screen.getByRole('region', { name: 'Active Issues' });
      expect(within(issuesSection).getByRole('heading', { name: 'Active Issues' })).toBeInTheDocument();
      await user.click(within(issuesSection).getByRole('button', { name: /Open PRs \(1\)/i }));
      expect(within(issuesSection).getAllByText('#492').length).toBeGreaterThanOrEqual(1);
      expect(within(issuesSection).getByText('Checks Pending')).toBeInTheDocument();
      expect(within(issuesSection).getByText('Gates 2/5:')).toBeInTheDocument();
      expect(within(issuesSection).getByText('Issue #366')).toBeInTheDocument();

      // Hygiene tab
      const hygieneTab = screen.getByRole('tab', { name: /^Hygiene/i });
      expect(within(hygieneTab).getAllByText('8').length).toBeGreaterThanOrEqual(1);
      await user.click(hygieneTab);

      expect(await screen.findByLabelText('Rules State Actual vs Target')).toBeInTheDocument();
      expect(screen.getByLabelText('Session Hygiene per Tool')).toBeInTheDocument();
      expect(screen.getByLabelText('Git Worktrees MOBAflow')).toBeInTheDocument();
      const branchCard = screen.getByLabelText('Branch Hygiene MOBAflow and AGENTSflow');
      expect(within(branchCard).getByText('3 Stale')).toBeInTheDocument();
      expect(within(branchCard).getByText('Active (#492)')).toBeInTheDocument();

      expect(screen.getByText('codex/old-1')).toBeInTheDocument();
      expect(screen.queryByText('codex/old-4')).not.toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: /Show all 4 stale worktrees/i }));
      expect(screen.getByText('codex/old-4')).toBeInTheDocument();
    },
    20_000
  );

  it('keeps deactivated <synthetic> and zero-count card-body sub-agent chips in accessible neutral tokens in MonitorCards', () => {
    const snap = createSnapshotFixture();
    snap.monitors.monitors[0].model = '<synthetic>';
    snap.monitors.monitors[0].state = 'rate_limited';
    snap.monitors.monitors[0].activeSubAgentCount = 0;

    render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={snap.monitors.monitors}
          monitorsSummary={snap.monitors.summary}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    const claudeSubs = within(monitorSection).getByLabelText('Sub-agents for Claude Opus 5.6');
    const zeroChip = within(claudeSubs).getByText('Opus 5.6:').parentElement as HTMLElement;
    expect(zeroChip.style.opacity).not.toBe('0.48');
    expect(zeroChip.style.color).not.toBe('');
    expect(within(monitorSection).queryByText('<synthetic>')).not.toBeInTheDocument();
  });

  it('renders Back to top link at the bottom of Live tab and scrolls to top when clicked', async () => {
    const user = userEvent.setup();
    const scrollToSpy = vi.fn();
    vi.stubGlobal('scrollTo', scrollToSpy);
    stubDashboardFetch();

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const backToTopLink = screen.getByRole('link', { name: /Back to top/i });
    expect(backToTopLink).toBeInTheDocument();
    await user.click(backToTopLink);
    expect(scrollToSpy).toHaveBeenCalledWith(expect.objectContaining({ top: 0 }));
  });

  it('renders a balanced 2x2 MonitorCards grid (4 slots), supports Swap here & drag, persists in cookie, and restores on reload', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();

    const { unmount } = render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={snap.monitors.monitors}
          monitorsSummary={snap.monitors.summary}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    for (let idx = 0; idx < 4; idx += 1) {
      expect(within(monitorSection).getByTestId(`monitor-slot-${idx}`)).toBeInTheDocument();
    }

    await user.click(
      within(monitorSection).getByRole('button', { name: 'Move Claude Opus 5.6 (Fallback)' })
    );
    await user.click(
      within(monitorSection).getByRole('button', {
        name: 'Swap here — replace Claude Opus 5.6 in grid slot 2'
      })
    );

    await waitFor(() => {
      expect(
        within(within(monitorSection).getByTestId('monitor-slot-1')).getByRole('button', {
          name: 'Move Claude Opus 5.6 (Fallback)'
        })
      ).toHaveFocus();
    });

    expect(document.cookie).toContain(`${MONITOR_GRID_COOKIE}=`);
    expect(readMonitorGridCookie()).toEqual([
      'codex-monitor',
      'antigravity-opus-head',
      'antigravity-monitor',
      'claude-monitor'
    ]);

    const slot1 = within(monitorSection).getByTestId('monitor-slot-1');
    const slot2 = within(monitorSection).getByTestId('monitor-slot-2');
    const fallbackCard = slot1.querySelector('[draggable="true"]') as HTMLElement;
    const dataTransfer = {
      data: {} as Record<string, string>,
      effectAllowed: 'move',
      dropEffect: 'move',
      setData(type: string, val: string) {
        this.data[type] = val;
      },
      getData(type: string) {
        return this.data[type] ?? '';
      }
    };
    fireEvent.dragStart(fallbackCard, { dataTransfer });
    fireEvent.dragOver(slot2, { dataTransfer });
    fireEvent.drop(slot2, { dataTransfer });

    expect(readMonitorGridCookie()).toEqual([
      'codex-monitor',
      'antigravity-monitor',
      'antigravity-opus-head',
      'claude-monitor'
    ]);

    unmount();
    render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={snap.monitors.monitors}
          monitorsSummary={snap.monitors.summary}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    const reloadedSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    expect(
      within(within(reloadedSection).getByTestId('monitor-slot-1')).getByRole('heading', {
        name: 'Gemini 4 Neon'
      })
    ).toBeInTheDocument();

    await user.click(within(reloadedSection).getByRole('button', { name: 'Reset 2×2 layout' }));
    expect(readMonitorGridCookie()).toBeNull();
  }, 20_000);

  it('displays dynamic Quorum quota-pause context matching the paused vs ready Root Heads', () => {
    const customPayload = createSnapshotFixture();
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) => {
      if (m.id === 'claude-monitor') {
        return { ...m, state: 'standby', rateLimitResetLabel: null };
      }
      if (m.id === 'antigravity-opus-head') {
        return { ...m, state: 'rate_limited', rateLimitResetLabel: 'Nov 30, 08:14 · quota exhausted' };
      }
      return m;
    });

    render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={customPayload.monitors.monitors}
          monitorsSummary={customPayload.monitors.summary}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    const triadRegion = screen.getByLabelText('Core Council selection panel');
    expect(
      within(triadRegion).getByText('Quorum 3 / 4 · 1 Quota Pause (Claude + Codex + Gemini Active)')
    ).toBeInTheDocument();

    const dualOpusPaused = customPayload.monitors.monitors.map((m) =>
      m.id === 'claude-monitor' || m.id === 'antigravity-opus-head'
        ? { ...m, state: 'rate_limited' as const }
        : { ...m, state: 'standby' as const }
    );
    expect(formatQuotaPauseSuffix(dualOpusPaused)).toBe('(Codex + Gemini Failover)');
  });

  it('renders idle Master Agents cleanly as Standby without false busy or offline counts', async () => {
    const user = userEvent.setup();
    const thirtyMinutesAgoIso = new Date(Date.now() - 30 * 60_000).toISOString();
    const customPayload = createSnapshotFixture();
    customPayload.monitors.summary = undefined;
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) => ({
      ...m,
      state: 'idle',
      lastActivityUtc: m.id === 'antigravity-monitor' ? thirtyMinutesAgoIso : null,
      rateLimitResetLabel: null,
      activeSubAgentCount: 0
    }));
    const derived = deriveActiveAgentsSummary(customPayload.monitors);
    expect(derived.standingMonitorsOnline).toBe(4);
    expect(derived.standingMonitorsBusy).toBe(0);
    expect(derived.totalActiveAgents).toBe(0);

    stubDashboardFetch(customPayload);
    render(<App />);

    const activitySection = await screen.findByRole('region', { name: 'Live Agent Activity' });
    expect(within(activitySection).getAllByText('Standby')).toHaveLength(4);
    expect(within(activitySection).getByText('4/4 Masters Ready')).toBeInTheDocument();
    expect(within(activitySection).getByText('0 Live Sub-Agents')).toBeInTheDocument();
    expect(within(activitySection).queryByText('Offline')).not.toBeInTheDocument();
    expect(within(activitySection).queryByText('Active')).not.toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /Architecture/i }));
    expect(await screen.findAllByText('Idle')).not.toHaveLength(0);
  });

  it('shows a seat without the approved model as Unavailable with the reason and does not count it as ready', async () => {
    const user = userEvent.setup();
    const reason = 'Antigravity offers Claude Opus 5.5, not the approved 5.6.';
    const customPayload = createSnapshotFixture();
    customPayload.monitors.summary = undefined;
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) => ({
      ...m,
      state: m.id === 'antigravity-opus-head' ? 'unavailable' : 'idle',
      source: m.id === 'antigravity-opus-head' ? { ...m.source, notice: reason } : m.source
    }));
    expect(deriveActiveAgentsSummary(customPayload.monitors).standingMonitorsOnline).toBe(3);

    const cards = render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards monitors={customPayload.monitors.monitors} nowMs={Date.now()} isDark={false} />
      </FluentProvider>
    );
    expect(screen.getByText('Unavailable')).toBeInTheDocument();
    expect(screen.getByText(reason)).toBeInTheDocument();
    expect(screen.queryByText('Standby · Fallback')).not.toBeInTheDocument();
    cards.unmount();

    stubDashboardFetch(customPayload);
    render(<App />);
    const activitySection = await screen.findByRole('region', { name: 'Live Agent Activity' });
    expect(within(activitySection).getByText('3/4 Masters Ready')).toBeInTheDocument();
    const mastersList = within(activitySection).getByRole('list', { name: 'Master Agents' });
    expect(within(mastersList).getAllByRole('listitem')).toHaveLength(3);
    expect(within(activitySection).getAllByText('Standby')).toHaveLength(3);
    const collapsedReserve = within(activitySection).getByTestId(
      'collapsed-reserve-seat-antigravity-opus-head'
    );
    expect(within(collapsedReserve).getByText('Unavailable')).toBeInTheDocument();
    expect(within(collapsedReserve).getByText(reason)).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /Architecture/i }));
    expect(await screen.findAllByText('Unavailable')).not.toHaveLength(0);
  }, 20_000);

  it('still shows Offline when a monitor is genuinely unavailable', async () => {
    const customPayload = createSnapshotFixture();
    customPayload.monitors.summary = undefined;
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) =>
      m.id === 'claude-monitor'
        ? {
            ...m,
            state: 'offline',
            source: {
              status: 'unavailable',
              updatedAtUtc: new Date().toISOString(),
              notice: 'Claude home directory not found.',
              fromCache: false
            }
          }
        : m
    );

    stubDashboardFetch(customPayload);
    render(<App />);

    const activitySection = await screen.findByRole('region', { name: 'Live Agent Activity' });
    const mastersList = within(activitySection).getByRole('list', { name: 'Master Agents' });
    expect(within(mastersList).getByText('Offline')).toBeInTheDocument();
  });

  it('falls back to legacy mobadev-theme localStorage and mobadev_monitor_grid_v1 cookie', async () => {
    window.localStorage.setItem('mobadev-theme', 'light');
    const legacyLayout = [
      'antigravity-opus-head',
      'codex-monitor',
      'claude-monitor',
      'antigravity-monitor',
      null,
      null
    ];
    document.cookie = `${LEGACY_MONITOR_GRID_COOKIES[1]}=${encodeURIComponent(JSON.stringify(legacyLayout))}; path=/`;

    stubDashboardFetch();
    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    expect(document.documentElement.dataset.theme).toBe('light');
    expect(window.localStorage.getItem('agentsflow-theme')).toBe('light');
  });

  it('degrades gracefully when backend is unreachable', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('Connection refused')));

    render(<App />);

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /Local dashboard backend unreachable/i
    );
  });

  it('renders the 6 renamed header tabs without FlowDeck and falls back #flowdeck hash to Live', async () => {
    window.history.replaceState(null, '', '#flowdeck');
    stubDashboardFetch();

    render(<App />);

    expect(await screen.findByRole('region', { name: 'Live Agent Activity' })).toBeInTheDocument();

    const tabs = screen.getAllByRole('tab');
    const tabLabels = tabs.map((tab) =>
      tab.querySelector('.fui-Tab__content')?.textContent?.replace(/\d+$/, '').trim()
    );
    expect(tabLabels).toEqual(['Live', 'Communication', 'Hygiene', 'Architecture', 'Rules', 'Manifest']);
    expect(screen.queryByRole('tab', { name: /FlowDeck/i })).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Live' })).toHaveAttribute('aria-selected', 'true');
  });
});
