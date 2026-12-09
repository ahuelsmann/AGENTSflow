import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { deriveActiveAgentsSummary } from '../components/ActiveAgentsStrip';
import {
  formatQuotaPauseSuffix,
  LEGACY_MONITOR_GRID_COOKIES,
  MONITOR_GRID_COOKIE,
  readMonitorGridCookie
} from '../components/MonitorCards';
import {
  resolveModelVisual,
  resolveProfileTone,
  resolveRoleVisual
} from '../components/RoleAndModelIcons';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow — Live Operations, Monitors & Grid Layout', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it(
    'renders Agent Swarm header, compact monitor cards, 1-line Triad with Code WIP, PR gates & collapsible stale worktrees',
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

      expect(
        screen.queryByRole('region', { name: 'Live Active Agents and Sub-Agents Summary' })
      ).not.toBeInTheDocument();

      const monitorSectionPreview = screen.getByRole('region', { name: 'Live Monitor Status' });
      const triadBar = within(monitorSectionPreview).getByLabelText(
        'Core Council selection panel'
      );
      expect(within(triadBar).getByText('3 Busy / Recent')).toBeInTheDocument();

      const codexSubs = within(monitorSectionPreview).getByLabelText('Sub-agents for GPT-6.2 Sol');
      expect(within(codexSubs).getByText('GPT-6.2 Sol:')).toBeInTheDocument();
      expect(within(codexSubs).getByText('GPT-6.2 Astra:')).toBeInTheDocument();

      const claudeSubs = within(monitorSectionPreview).getByLabelText('Sub-agents for Claude Opus 5.5');
      expect(within(claudeSubs).getByText('Opus 5.5:')).toBeInTheDocument();
      expect(within(claudeSubs).getByText('Sonnet 5.5:')).toBeInTheDocument();
      expect(within(claudeSubs).getByText('Haiku 4.5:')).toBeInTheDocument();

      const geminiSubs = within(monitorSectionPreview).getByLabelText('Sub-agents for Gemini 4 Carbon');
      expect(within(geminiSubs).getByText('Carbon:')).toBeInTheDocument();
      expect(within(geminiSubs).getByText('Hydrogen:')).toBeInTheDocument();
      expect(within(geminiSubs).getByText('GPT-OSS 120B:')).toBeInTheDocument();

      const opusSubs = within(monitorSectionPreview).getByLabelText('Sub-agents for Claude Opus 5.5 (Fallback)');
      expect(within(opusSubs).getByText('Opus 5.5:')).toBeInTheDocument();
      expect(within(opusSubs).getByText('Sonnet 5.5:')).toBeInTheDocument();
      expect(within(opusSubs).queryByText('Haiku 4.5:')).not.toBeInTheDocument();

      expect(screen.queryByRole('region', { name: 'Color and symbol legend' })).not.toBeInTheDocument();
      const legendBtn = screen.getByRole('button', { name: 'Open color and symbol legend' });
      await user.click(legendBtn);
      const legendRegion = await screen.findByRole('region', { name: 'Color and symbol legend' });
      expect(within(legendRegion).getByText('Axis 1 · AI Identity (Who)')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Axis 2 · Status (State)')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Active / Healthy / Ready')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Quota Pause / Pending / Drift')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Round Table Key')).toBeInTheDocument();
      expect(within(legendRegion).getByText('Fast Delivery (Sonnet 5.5 & Hydrogen)')).toBeInTheDocument();
      await user.click(legendBtn);
      expect(screen.queryByRole('region', { name: 'Color and symbol legend' })).not.toBeInTheDocument();

      const pipelineToggleLabels = within(
        screen.getByRole('group', { name: 'Filter pipeline view' })
      )
        .getAllByRole('button')
        .map((btn) => btn.textContent?.trim());
      expect(pipelineToggleLabels).toEqual(['Open Issues (4)', 'Open PRs (1)']);

      const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
      expect(
        within(monitorSection)
          .getAllByRole('heading', { level: 2 })
          .map((h) => h.textContent)
      ).toEqual([
        'GPT-6.2 Sol',
        'Claude Opus 5.5',
        'Gemini 4 Carbon',
        'Claude Opus 5.5 (Fallback)'
      ]);
      expect(screen.getByText(/Reset: 12am \(Europe\/Berlin\)/)).toBeInTheDocument();
      expect(screen.getByText('Active · Hourly')).toBeInTheDocument();
      expect(screen.getAllByText(/Ready · On-Demand|Standby · Fallback/).length).toBeGreaterThanOrEqual(2);
      expect(screen.getByText('Active / Busy')).toBeInTheDocument();

      const triadRegion = screen.getByLabelText('Core Council selection panel');
      expect(screen.getByRole('heading', { name: 'Core Council · 4 Sessionless Lead Agents' })).toBeInTheDocument();
      expect(
        screen.getByText('Quorum 3 / 4 · 1 Quota Pause (Antigravity + Codex Failover)')
      ).toBeInTheDocument();
      expect(screen.getByText('Code WIP: 0 / 3 (+1 Docs)')).toBeInTheDocument();
      expect(screen.getByText('Escalation: Human')).toBeInTheDocument();
      expect(within(triadRegion).getByRole('button', { name: 'Selection Rules' })).toBeInTheDocument();
      expect(monitorSection.contains(triadRegion)).toBe(true);
      expect(screen.queryByText('CPM & TD')).not.toBeInTheDocument();
      expect(screen.queryByText('Opus Root')).not.toBeInTheDocument();
      expect(resolveModelVisual('Orchestrator (Neon)').tone).toBe('blue');
      expect(resolveModelVisual('Orchestrator · Gemini 4 Argon').tone).toBe('blue');
      expect(resolveModelVisual('Orchestrator · Claude Opus 5.5').tone).toBe('orange');
      expect(resolveModelVisual('Gemini 4 Argon').tone).toBe('blue');
      expect(resolveRoleVisual('Head of AI Strategy').tone).toBe('blue');
      expect(resolveModelVisual('gpt-6.2-sol').tone).toBe('teal');
      expect(resolveRoleVisual('Technical Director & CPM').tone).toBe('teal');
      expect(resolveProfileTone('P2')).toBe('teal');
      expect(resolveProfileTone('P4')).toBe('pink');
      expect(resolveModelVisual('Gemini 4 Hydrogen').tone).toBe('pink');
      expect(resolveRoleVisual('Final Reviewer').tone).toBe('neutral');

      await user.click(screen.getByRole('button', { name: /Open PRs \(1\)/i }));
      expect(screen.getByText('Repository: ahuelsmann/MOBAflow')).toBeInTheDocument();
      expect(screen.getAllByText('#492').length).toBeGreaterThanOrEqual(1);
      expect(screen.getByText('Checks Pending')).toBeInTheDocument();
      expect(screen.getByText('Gates 2/5:')).toBeInTheDocument();
      expect(screen.getByText('Issue #366')).toBeInTheDocument();
      expect(screen.getByText('2 Agents')).toBeInTheDocument();
      expect(screen.getByRole('img', { name: 'Round table of 2 Agents for #492' })).toBeInTheDocument();
      const pipelineSection = screen.getByLabelText('Task and CI Pipeline');
      expect(within(pipelineSection).getByRole('heading', { name: 'Task & CI Pipeline' })).toBeInTheDocument();
      expect(within(pipelineSection).queryByRole('button', { name: 'Pills' })).not.toBeInTheDocument();
      expect(within(pipelineSection).queryByRole('button', { name: 'Round Table' })).not.toBeInTheDocument();
      expect(within(pipelineSection).queryByRole('button', { name: /Arrows:/i })).not.toBeInTheDocument();
      expect(screen.getByText('GPT-6 Astra')).toBeInTheDocument();
      expect(screen.getByText('Implemented')).toBeInTheDocument();
      expect(within(pipelineSection).getByText('Final Reviewer')).toBeInTheDocument();
      expect(within(pipelineSection).getByText('Claude Opus 5.5')).toBeInTheDocument();
      expect(screen.getByText(/missing read:project scope/i)).toBeInTheDocument();

      expect(screen.queryByRole('button', { name: /Closed PRs/i })).not.toBeInTheDocument();
      expect(screen.queryByLabelText('Git Worktrees MOBAflow')).not.toBeInTheDocument();
      expect(screen.queryByLabelText('Branch Hygiene MOBAflow and AGENTSflow')).not.toBeInTheDocument();

      const hygieneTab = screen.getByRole('tab', { name: /^Hygiene/i });
      expect(within(hygieneTab).getAllByText('8').length).toBeGreaterThanOrEqual(1);
      await user.click(hygieneTab);

      expect(await screen.findByLabelText('Rules State Actual vs Target')).toBeInTheDocument();
      expect(screen.getByLabelText('Session Hygiene per Tool')).toBeInTheDocument();
      expect(screen.getByLabelText('Git Worktrees MOBAflow')).toBeInTheDocument();

      const branchCard = screen.getByLabelText('Branch Hygiene MOBAflow and AGENTSflow');
      expect(within(branchCard).getByText('3 Stale')).toBeInTheDocument();
      expect(within(branchCard).getByText('claude/old-merged-branch')).toBeInTheDocument();
      expect(within(branchCard).getByText('ui/old-dev')).toBeInTheDocument();
      expect(within(branchCard).getByText('codex/stale-remote')).toBeInTheDocument();
      expect(within(branchCard).getByText('Active (#492)')).toBeInTheDocument();

      expect(screen.getByText('codex/old-1')).toBeInTheDocument();
      expect(screen.queryByText('codex/old-4')).not.toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: /Show all 4 stale worktrees/i }));
      expect(screen.getByText('codex/old-4')).toBeInTheDocument();
    },
    20_000
  );

  it('keeps deactivated <synthetic> and zero-count card-body sub-agent chips in accessible neutral tokens without 0.48 opacity', async () => {
    const snap = createSnapshotFixture();
    snap.monitors.monitors[0].model = '<synthetic>';
    snap.monitors.monitors[0].state = 'rate_limited';
    snap.monitors.monitors[0].activeSubAgentCount = 0;
    stubDashboardFetch(snap);

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    const claudeSubs = within(monitorSection).getByLabelText('Sub-agents for Claude Opus 5.5');
    const zeroChip = within(claudeSubs).getByText('Opus 5.5:').parentElement as HTMLElement;
    expect(zeroChip.style.opacity).not.toBe('0.48');
    expect(zeroChip.style.color).not.toBe('');

    expect(within(monitorSection).queryByText('<synthetic>')).not.toBeInTheDocument();
  });

  it('renders Back to top link at the bottom of Live Operations and scrolls to top when clicked', async () => {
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

  it('renders per-card body sub-agent counts by model with accessible neutral zero-count chips when summary is omitted', async () => {
    const snap = createSnapshotFixture();
    snap.monitors.summary = null;
    snap.monitors.monitors[1].activeSubAgentsByModel = { 'gpt-6.2-sol': 1 };
    snap.monitors.monitors[2].activeSubAgentsByModel = {
      'gemini-4-hydrogen-xhigh': 2,
      'gpt-oss-120b': 1
    };
    snap.monitors.monitors[3].activeSubAgentsByModel = { 'claude-opus-5-5-medium': 1 };
    stubDashboardFetch(snap);

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    const codexSubs = within(monitorSection).getByLabelText('Sub-agents for GPT-6.2 Sol');
    expect(within(codexSubs).getByText('GPT-6.2 Sol:').parentElement?.style.color).not.toBe('');

    const geminiSubs = within(monitorSection).getByLabelText(
      'Sub-agents for Gemini 4 Carbon'
    );
    const hydrogenChip = within(geminiSubs).getByText('Hydrogen:').parentElement as HTMLElement;
    expect(hydrogenChip.style.color).not.toBe('');
    expect(hydrogenChip).toHaveTextContent('2');
    expect(within(geminiSubs).getByText('GPT-OSS 120B:').parentElement?.style.color).not.toBe('');

    const carbonChip = within(geminiSubs).getByText('Carbon:').parentElement as HTMLElement;
    expect(carbonChip.style.opacity).not.toBe('0.48');
    expect(carbonChip.style.color).not.toBe('');

    const opusSubs = within(monitorSection).getByLabelText('Sub-agents for Claude Opus 5.5 (Fallback)');
    expect(within(opusSubs).getByText('Opus 5.5:').parentElement?.style.color).not.toBe('');
    expect(within(opusSubs).getByText('Sonnet 5.5:').parentElement?.style.opacity).not.toBe('0.48');
  });

  it('renders a balanced 2x2 monitor grid (4 slots) for <= 4 monitors, supports Swap here & drag, persists in cookie, and restores on reload', async () => {
    const user = userEvent.setup();
    stubDashboardFetch();

    const { unmount } = render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    for (let idx = 0; idx < 4; idx += 1) {
      expect(within(monitorSection).getByTestId(`monitor-slot-${idx}`)).toBeInTheDocument();
    }
    expect(within(monitorSection).queryByTestId('monitor-slot-4')).not.toBeInTheDocument();
    expect(within(monitorSection).queryByTestId('monitor-slot-5')).not.toBeInTheDocument();

    expect(
      within(within(monitorSection).getByTestId('monitor-slot-3')).getByRole('heading', {
        name: 'Claude Opus 5.5 (Fallback)'
      })
    ).toBeInTheDocument();

    await user.click(
      within(monitorSection).getByRole('button', { name: 'Move Claude Opus 5.5 (Fallback)' })
    );
    await user.click(
      within(monitorSection).getByRole('button', {
        name: 'Swap here — replace Claude Opus 5.5 in grid slot 2'
      })
    );

    await waitFor(() => {
      expect(
        within(within(monitorSection).getByTestId('monitor-slot-1')).getByRole('button', {
          name: 'Move Claude Opus 5.5 (Fallback)'
        })
      ).toHaveFocus();
    });

    expect(
      within(within(monitorSection).getByTestId('monitor-slot-1')).getByRole('heading', {
        name: 'Claude Opus 5.5 (Fallback)'
      })
    ).toBeInTheDocument();
    expect(
      within(within(monitorSection).getByTestId('monitor-slot-3')).getByRole('heading', {
        name: 'Claude Opus 5.5'
      })
    ).toBeInTheDocument();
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
    expect(fallbackCard).not.toBeNull();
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
    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });
    const reloadedSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    expect(
      within(within(reloadedSection).getByTestId('monitor-slot-1')).getByRole('heading', {
        name: 'Gemini 4 Carbon'
      })
    ).toBeInTheDocument();
    expect(
      within(within(reloadedSection).getByTestId('monitor-slot-2')).getByRole('heading', {
        name: 'Claude Opus 5.5 (Fallback)'
      })
    ).toBeInTheDocument();
    expect(
      within(within(reloadedSection).getByTestId('monitor-slot-3')).getByRole('heading', {
        name: 'Claude Opus 5.5'
      })
    ).toBeInTheDocument();

    await user.click(within(reloadedSection).getByRole('button', { name: 'Reset 2×2 layout' }));
    expect(readMonitorGridCookie()).toBeNull();
    expect(
      within(within(reloadedSection).getByTestId('monitor-slot-3')).getByRole('heading', {
        name: 'Claude Opus 5.5 (Fallback)'
      })
    ).toBeInTheDocument();
  }, 20_000);

  it('displays dynamic Quorum quota-pause context matching the paused vs ready Root Heads', async () => {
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
    stubDashboardFetch(customPayload);

    render(<App />);
    const triadRegion = await screen.findByLabelText('Core Council selection panel');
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

  it('renders idle monitors with inactive duration hint and excludes them from busy counts', async () => {
    const user = userEvent.setup();
    const thirtyMinutesAgoIso = new Date(Date.now() - 30 * 60_000).toISOString();
    const customPayload = createSnapshotFixture();
    customPayload.monitors.summary = undefined;
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) => {
      if (m.id === 'antigravity-monitor') {
        return {
          ...m,
          state: 'idle',
          lastActivityUtc: thirtyMinutesAgoIso,
          activeSubAgentCount: 0
        };
      }
      if (m.id === 'claude-monitor') {
        return {
          ...m,
          state: 'idle',
          lastActivityUtc: null,
          rateLimitResetLabel: null,
          activeSubAgentCount: 0
        };
      }
      if (m.id === 'codex-monitor') {
        return { ...m, activeSubAgentCount: 0 };
      }
      return m;
    });
    const derived = deriveActiveAgentsSummary(customPayload.monitors);
    expect(derived.standingMonitorsOnline).toBe(4);
    expect(derived.standingMonitorsBusy).toBe(0);
    expect(derived.totalActiveAgents).toBe(0);

    stubDashboardFetch(customPayload);
    render(<App />);

    const monitorSection = await screen.findByRole('region', { name: 'Live Monitor Status' });
    expect(within(monitorSection).getAllByText('Ready · On-Demand').length).toBeGreaterThanOrEqual(1);
    expect(within(monitorSection).queryByText(/Idle · /)).not.toBeInTheDocument();
    expect(within(monitorSection).queryByText(/Offline \/ Unknown/)).not.toBeInTheDocument();
    expect(within(monitorSection).queryByText('Active / Busy')).not.toBeInTheDocument();
    expect(within(monitorSection).getByText('Quorum 4 / 4 Ready')).toBeInTheDocument();
    expect(within(monitorSection).getByText('0 Busy / Recent')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /Architecture/i }));
    expect(await screen.findAllByText('Idle')).not.toHaveLength(0);
  });

  it('shows sessionless Core Council agents as Ready · On-Demand without false offline warnings', async () => {
    const customPayload = createSnapshotFixture();
    customPayload.monitors.summary = undefined;
    customPayload.monitors.monitors = customPayload.monitors.monitors.map((m) => ({
      ...m,
      state: 'idle',
      lastActivityUtc: null,
      rateLimitResetLabel: null,
      activeSubAgentCount: 0,
      source: {
        status: 'ok',
        updatedAtUtc: new Date().toISOString(),
        notice: 'Sessionless on-demand ready.',
        fromCache: false
      }
    }));

    stubDashboardFetch(customPayload);
    render(<App />);

    const monitorSection = await screen.findByRole('region', { name: 'Live Monitor Status' });
    expect(
      within(monitorSection).getByRole('heading', { name: 'Core Council · 4 Sessionless Lead Agents' })
    ).toBeInTheDocument();
    expect(within(monitorSection).getAllByText('Ready · On-Demand')).toHaveLength(3);
    expect(within(monitorSection).getAllByText('Standby · Fallback')).toHaveLength(1);
    expect(within(monitorSection).queryByText('Sessionless on-demand ready.')).not.toBeInTheDocument();
    expect(within(monitorSection).queryByText(/Offline \/ Unknown/)).not.toBeInTheDocument();
    expect(within(monitorSection).queryByText('No active session detected.')).not.toBeInTheDocument();
  });

  it('still warns for genuinely unavailable tools', async () => {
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

    const monitorSection = await screen.findByRole('region', { name: 'Live Monitor Status' });
    expect(await within(monitorSection).findByText('Claude home directory not found.')).toBeInTheDocument();
    expect(within(monitorSection).getByText('Offline / Unknown')).toBeInTheDocument();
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

    const monitorSection = screen.getByRole('region', { name: 'Live Monitor Status' });
    expect(
      within(within(monitorSection).getByTestId('monitor-slot-0')).getByRole('heading', {
        name: 'Claude Opus 5.5 (Fallback)'
      })
    ).toBeInTheDocument();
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

    expect(await screen.findByRole('region', { name: 'Live Monitor Status' })).toBeInTheDocument();

    const tabs = screen.getAllByRole('tab');
    const tabLabels = tabs.map((tab) =>
      tab.querySelector('.fui-Tab__content')?.textContent?.replace(/\d+$/, '').trim()
    );
    expect(tabLabels).toEqual(['Live', 'Communication', 'Hygiene', 'Architecture', 'Rules', 'Manifest']);
    expect(screen.queryByRole('tab', { name: /FlowDeck/i })).not.toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Live' })).toHaveAttribute('aria-selected', 'true');
  });
});
