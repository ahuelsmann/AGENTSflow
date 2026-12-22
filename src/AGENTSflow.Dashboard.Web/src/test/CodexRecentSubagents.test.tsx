import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import {
  deriveActiveAgentsSummary,
  formatSubAgentCounts,
  deriveSubAgentsByModel,
  normalizeSubAgentModel
} from '../components/ActiveAgentsStrip';
import { LiveMasterAgentsStrip } from '../components/LiveMasterAgentsStrip';
import { MobileActiveAgentsCard } from '../components/MobileCompanionSections';
import { useMobileCompanionStyles } from '../components/mobileCompanionStyles';
import { resolveLiveSubAgentEntries } from '../components/liveAgentActivityHelpers';
import { resolveCardSubAgentChips } from '../components/monitorGridLayout';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import type { ActiveSubAgentInfo, MonitorInfo, MonitorsResponse } from '../types/dashboard';
import { resetAppTestEnvironment } from './fixtures/appTestFixtures';

const nowIso = '2026-12-18T10:00:00.000Z';

function codexSub(conversationId: string, status: string, overrides?: Partial<ActiveSubAgentInfo>): ActiveSubAgentInfo {
  return {
    conversationId,
    shortId: conversationId.slice(0, 8),
    model: 'GPT-6.3 Astra',
    profile: 'Builder',
    role: `Codex · ${conversationId.slice(0, 8)}`,
    status,
    workspaceId: 'agentsflow',
    issueNumber: null,
    evidenceSource: 'Codex',
    ...overrides
  };
}

function codexMonitor(subs: ActiveSubAgentInfo[]): MonitorInfo {
  // The Codex backend counts Active and Recent threads in activeSubAgentCount/activeSubAgentsByModel;
  // only the detailed list carries the per-thread status.
  return {
    id: 'codex-monitor',
    displayName: 'GPT-6.2 Sol',
    role: 'Systems',
    profile: 'Systems',
    tool: 'ChatGPT Codex',
    state: 'busy',
    model: 'gpt-6.2-sol',
    lastActivityUtc: nowIso,
    rateLimitResetLabel: null,
    activeSessionCount: 1,
    automationStatus: null,
    source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false },
    activeSubAgentCount: subs.length,
    activeSubAgentsByModel: { 'GPT-6.3 Astra': subs.length },
    activeSubAgents: subs
  };
}

describe('AGENTSflow — Codex recent sub-agents and duplicate ids (#98 C4)', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('card chips count only active Codex sub-agents and ignore recent ones', () => {
    const monitor = codexMonitor([
      codexSub('aaaa1111-0000-0000-0000-000000000001', 'Active'),
      codexSub('aaaa2222-0000-0000-0000-000000000002', ' Active '),
      codexSub('aaaa3333-0000-0000-0000-000000000003', 'Recent'),
      codexSub('aaaa4444-0000-0000-0000-000000000004', ' recent ')
    ]);
    const astraKey = normalizeSubAgentModel('GPT-6.3 Astra', 'GPT-6.2-sol').model;

    const chips = resolveCardSubAgentChips(monitor);
    const total = chips.reduce((sum, chip) => sum + chip.count, 0);

    expect(total).toBe(2);
    expect(chips.find((chip) => chip.key === astraKey)?.count).toBe(2);
  });

  it('card chips show no sub-agents when every detailed Codex thread is recent', () => {
    const monitor = codexMonitor([
      codexSub('bbbb1111-0000-0000-0000-000000000001', 'Recent'),
      codexSub('bbbb2222-0000-0000-0000-000000000002', 'Recent')
    ]);

    const chips = resolveCardSubAgentChips(monitor);

    // Without the recent filter the aggregate activeSubAgentsByModel would surface two Astra sub-agents.
    expect(chips.every((chip) => chip.count === 0)).toBe(true);
  });

  it('master strip separates active and recent Codex sub-agents', () => {
    const monitor = codexMonitor([
      codexSub('cccc1111-0000-0000-0000-000000000001', 'Active'),
      codexSub('cccc2222-0000-0000-0000-000000000002', 'Recent'),
      codexSub('cccc3333-0000-0000-0000-000000000003', 'Recent')
    ]);

    render(
      <FluentProvider theme={mobaLightTheme}>
        <LiveMasterAgentsStrip masters={[monitor]} nowMs={Date.parse(nowIso)} isDark={false} />
      </FluentProvider>
    );

    const tile = within(screen.getByRole('list', { name: 'Master Agents' })).getByRole('listitem');
    expect(within(tile).getByText('1 sub-agent')).toBeInTheDocument();
    expect(within(tile).getByText('2 recent')).toBeInTheDocument();
    expect(within(tile).queryByText('3 sub-agents')).not.toBeInTheDocument();
    const astraModel = normalizeSubAgentModel('GPT-6.3 Astra', 'gpt-6.2-sol').model;
    expect(within(tile).getByText(`${astraModel}: 1`)).toBeInTheDocument();
  });

  it('disambiguates duplicate short ids so live sub-agent labels stay unique', () => {
    const duplicateA = codexSub('dup0beef-1111-2222-3333-44445555aaaa', 'Active', { shortId: 'dup0beef' });
    const duplicateB = codexSub('dup0beef-9999-8888-7777-66665555bbbb', 'Active', { shortId: 'dup0beef' });
    const unique = codexSub('uniq1234-0000-0000-0000-000000000000', 'Active');

    const entries = resolveLiveSubAgentEntries({
      monitors: [codexMonitor([duplicateA, duplicateB, unique])]
    });

    expect(entries).toHaveLength(3);
    const shortIds = entries.map((entry) => entry.shortId);
    expect(new Set(shortIds).size).toBe(3);
    expect(shortIds).toContain('dup0beef…aaaa');
    expect(shortIds).toContain('dup0beef…bbbb');
    // Unique short ids are left untouched.
    expect(shortIds).toContain('uniq1234');
    // Keys stay the full conversation ids.
    expect(entries.map((entry) => entry.key).sort()).toEqual(
      [duplicateA.conversationId, duplicateB.conversationId, unique.conversationId].sort()
    );
  });

  it('falls back to the full conversation id when the short-id tails also collide', () => {
    const first = codexSub('same0001-aaaa-bbbb-cccc-00000000abcd', 'Active', { shortId: 'same0001' });
    const second = codexSub('same0001-dddd-eeee-ffff-11111111abcd', 'Active', { shortId: 'same0001' });

    const entries = resolveLiveSubAgentEntries({ monitors: [codexMonitor([first, second])] });
    const shortIds = entries.map((entry) => entry.shortId);

    expect(new Set(shortIds).size).toBe(2);
    expect(shortIds).toContain('same0001…abcd');
    expect(shortIds.some((id) => id === first.conversationId || id === second.conversationId)).toBe(true);
  });

  it('narrow mobile view counts only active sub-agents and displays recent separately (M1)', () => {
    const mixedCodex: MonitorInfo = {
      id: 'codex-monitor',
      displayName: 'GPT-6.2 Sol',
      role: 'Systems',
      profile: 'Systems',
      tool: 'ChatGPT Codex',
      state: 'standby',
      model: 'gpt-6.2-sol',
      lastActivityUtc: nowIso,
      rateLimitResetLabel: null,
      activeSessionCount: 1,
      automationStatus: null,
      source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false },
      activeSubAgentCount: 1,
      recentSubAgentCount: 2,
      activeSubAgentsByModel: { 'GPT-6.3-astra': 1 },
      activeSubAgents: [
        codexSub('mob11111-0000-0000-0000-000000000001', 'Active'),
        codexSub('mob22222-0000-0000-0000-000000000002', 'Recent'),
        codexSub('mob33333-0000-0000-0000-000000000003', 'Recent')
      ]
    };
    const monitorsResponse: MonitorsResponse = {
      generatedAtUtc: nowIso,
      monitors: [mixedCodex],
      source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
    };
    const summary = deriveActiveAgentsSummary(monitorsResponse);
    const byModel = deriveSubAgentsByModel(monitorsResponse).filter((m) => m.count > 0);

    function Harness() {
      const styles = useMobileCompanionStyles();
      return (
        <MobileActiveAgentsCard
          monitors={[mixedCodex]}
          monitorsSummary={summary}
          subAgentsByModel={byModel}
          isDark={false}
          styles={styles}
        />
      );
    }

    render(
      <FluentProvider theme={mobaLightTheme}>
        <Harness />
      </FluentProvider>
    );

    const section = screen.getByRole('region', { name: 'Active Agents' });
    expect(within(section).getByText('1/1 online · 1 active · 2 recent')).toBeInTheDocument();
    expect(within(section).queryByText(/3 active/)).not.toBeInTheDocument();
    const row = within(within(section).getByRole('list', { name: 'Core Council monitors' })).getByRole('listitem');
    expect(within(row).getByText('+1')).toBeInTheDocument();
    expect(within(row).getByText('2 recent')).toBeInTheDocument();
    expect(within(row).queryByText('+3')).not.toBeInTheDocument();
    const byModelGroup = within(section).getByRole('group', { name: 'Active sub-agents by model' });
    expect(byModelGroup).toHaveTextContent(/GPT-6\.3-astra:\s*1/);
    expect(byModelGroup).not.toHaveTextContent(/GPT-6\.3-astra:\s*3/);
  });

  it('labels active and recent sub-agents separately in shared counters', () => {
    expect(formatSubAgentCounts({ activeSubAgentsTotal: 2, recentSubAgentsTotal: 3 })).toBe('2 active · 3 recent');
    expect(formatSubAgentCounts({ activeSubAgentsTotal: 0, recentSubAgentsTotal: 0 })).toBe('0 active');
    expect(formatSubAgentCounts({ activeSubAgentsTotal: 1 })).toBe('1 active');
  });
});
