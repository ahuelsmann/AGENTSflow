import { afterEach, describe, expect, it } from 'vitest';
import { groupAndFilterConfigDocs } from '../components/ConfigDocsCatalogSidebar';
import { shortRoleLabel } from '../components/agentRoundTableActivity';
import { ActiveAgentsStrip, normalizeSubAgentModel } from '../components/ActiveAgentsStrip';
import { sanitizeKanbanWriterText } from '../components/kanbanTextHelpers';
import { formatRemainingUtc } from '../components/SwarmBusLocksSection';
import {
  formatIdleStateLabel,
  resolveCardSubAgentChips,
  resolveMonitorGridSlots,
  resolveMonitorMandate
} from '../components/monitorGridLayout';
import {
  PROJECT_GRID_COOKIE,
  PROJECT_GRID_MAX_SLOT_COUNT,
  clearProjectGridCookie,
  podKey,
  readProjectGridCookie,
  slotsEqual,
  writeProjectGridCookie
} from '../components/projectBoardLayout';
import {
  computeWarningBreakdown,
  mergeIfFresher,
  resolveTheme
} from '../hooks/useDashboardSnapshot';
import type {
  ConfigDocItem,
  DashboardSnapshot,
  MonitorInfo,
  WorkspaceProjectPodInfo
} from '../types/dashboard';

function makeMonitor(id: string, overrides?: Partial<MonitorInfo>): MonitorInfo {
  const nowIso = '2026-12-02T04:00:00.000Z';
  return {
    id,
    displayName: id,
    role: 'Role',
    profile: 'P2',
    tool: 'ChatGPT Codex',
    state: 'idle',
    model: 'GPT-6.2-sol',
    lastActivityUtc: nowIso,
    rateLimitResetLabel: null,
    activeSessionCount: 1,
    automationStatus: null,
    source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false },
    ...overrides
  };
}

describe('Extracted web modularization helpers (#71 Slice 10)', () => {
  afterEach(() => {
    clearProjectGridCookie();
    window.localStorage.clear();
  });

  it('normalizes podKey and clamps persisted project grid slots to PROJECT_GRID_MAX_SLOT_COUNT', () => {
    const pod = { workspaceId: 'AiSwarmX' } as WorkspaceProjectPodInfo;
    expect(podKey(pod)).toBe('agentsflow');
    expect(slotsEqual(['mobaflow', null], ['mobaflow', null])).toBe(true);
    expect(slotsEqual(['mobaflow', null], ['moneyflow', null])).toBe(false);

    expect(shortRoleLabel('Codex · fix-companion-ui · #1111')).toBe('Codex · fix-companion-ui · #1111');
    expect(shortRoleLabel('Codex · cross-family-wt · #2222')).toBe('Codex · cross-family-wt · #2222');

    const oversized = Array.from({ length: 40 }, (_, i) => (i === 0 ? 'mobadev' : null));
    writeProjectGridCookie(oversized);
    const restored = readProjectGridCookie();
    expect(restored).not.toBeNull();
    expect(restored).toHaveLength(PROJECT_GRID_MAX_SLOT_COUNT);
    expect(restored?.[0]).toBe('agentsflow');

    clearProjectGridCookie();
    expect(window.localStorage.getItem(PROJECT_GRID_COOKIE)).toBeNull();
  });

  it('formats SwarmBus lock expiry countdowns deterministically across ranges', () => {
    const nowMs = Date.parse('2026-12-02T04:00:00.000Z');
    expect(formatRemainingUtc('not-a-date', nowMs)).toBe('active');
    expect(formatRemainingUtc('2026-12-02T04:00:45.000Z', nowMs)).toBe('in <1m');
    expect(formatRemainingUtc('2026-12-02T04:18:00.000Z', nowMs)).toBe('in 18m');
    expect(formatRemainingUtc('2026-12-02T06:00:00.000Z', nowMs)).toBe('in 2h');
    expect(formatRemainingUtc('2026-12-02T06:15:00.000Z', nowMs)).toBe('in 2h 15m');
  });

  it('resolves monitor grid slots, mandates, idle labels, and sub-agent chips cleanly', () => {
    const monitors = [
      makeMonitor('antigravity-monitor', { activeSubAgentsByModel: { 'Gemini 4 Hydrogen': 2 } }),
      makeMonitor('codex-monitor', { activeSubAgentCount: 3 }),
      makeMonitor('claude-monitor')
    ];

    const resolvedCompact = resolveMonitorGridSlots(monitors, [
      'claude-monitor',
      'claude-monitor',
      'unknown-monitor',
      null,
      'codex-monitor',
      null
    ]);
    expect(resolvedCompact.slotIds).toEqual([
      'claude-monitor',
      'codex-monitor',
      'antigravity-monitor',
      null
    ]);

    const fiveMonitors = [
      ...monitors,
      makeMonitor('antigravity-opus-head'),
      makeMonitor('extra-head')
    ];
    const resolvedSix = resolveMonitorGridSlots(fiveMonitors, [
      'claude-monitor',
      'claude-monitor',
      'unknown-monitor',
      null,
      'codex-monitor',
      null
    ]);
    expect(resolvedSix.slotIds).toEqual([
      'claude-monitor',
      'antigravity-monitor',
      'antigravity-opus-head',
      'extra-head',
      'codex-monitor',
      null
    ]);

    expect(resolveMonitorMandate(monitors[1])).toContain('ChatGPT Codex');
    const codexChips = resolveCardSubAgentChips(monitors[1]);
    expect(codexChips[0]).toMatchObject({ key: 'GPT-6.2-sol', count: 3 });

    const agChips = resolveCardSubAgentChips(monitors[0]);
    expect(agChips.find((c) => c.key === 'Gemini 4 Hydrogen')?.count).toBe(2);

    const opusFallback = makeMonitor('antigravity-opus-head', {
      activeSubAgentCount: 3,
      activeSubAgentsByModel: {
        'Gemini 4 Hydrogen': 2,
        'GPT-OSS 120B': 1,
        'Claude Sonnet 5.6': 1
      }
    });
    const opusChips = resolveCardSubAgentChips(opusFallback);
    expect(opusChips).toEqual([
      { key: 'Claude Opus 5.6', label: 'Opus 5.6', profile: 'Architect', count: 0 },
      { key: 'Claude Sonnet 5.6', label: 'Sonnet 5.6', profile: 'Builder', count: 1 }
    ]);

    const opusWithOnlyNonClaude = makeMonitor('antigravity-opus-head', {
      activeSubAgentCount: 2,
      activeSubAgentsByModel: { 'Gemini 4 Hydrogen': 2 }
    });
    expect(resolveCardSubAgentChips(opusWithOnlyNonClaude)).toEqual([
      { key: 'Claude Opus 5.6', label: 'Opus 5.6', profile: 'Architect', count: 0 },
      { key: 'Claude Sonnet 5.6', label: 'Sonnet 5.6', profile: 'Builder', count: 0 }
    ]);

    const nowMs = Date.parse('2026-12-02T04:10:00.000Z');
    expect(formatIdleStateLabel('2026-12-02T04:00:00.000Z', nowMs)).toBe('Idle · no activity for 10 min');
    expect(formatIdleStateLabel(null, nowMs)).toBe('Idle · inactive');
  });

  it('preserves scoped views and fresher SwarmBus data in mergeIfFresher and computes warnings', () => {
    const baseIso = '2026-12-02T04:05:00.000Z';
    const olderIso = '2026-12-02T04:01:00.000Z';
    const okSource = { status: 'ok' as const, updatedAtUtc: baseIso, fromCache: false };

    const prev: DashboardSnapshot = {
      generatedAtUtc: baseIso,
      readOnly: true,
      bindAddress: 'http://127.0.0.1:5179',
      overallStatus: 'warnings',
      warningCount: 4,
      selectedWorkspaceId: 'moneyflow',
      availableWorkspaces: null,
      monitors: {
        generatedAtUtc: baseIso,
        source: okSource,
        monitors: [makeMonitor('claude-monitor', { state: 'rate_limited' })]
      },
      governance: {
        generatedAtUtc: baseIso,
        profiles: [],
        roles: [],
        riskClasses: [],
        agents: [],
        skills: [],
        syncedCount: 1,
        driftCount: 2,
        missingCount: 1,
        source: okSource
      },
      pipeline: {
        generatedAtUtc: baseIso,
        repository: 'ahuelsmann/MONEYflow',
        pullRequests: [],
        recentlyMerged: [],
        activeIssues: [],
        projectBoardAvailable: true,
        source: okSource
      },
      hygiene: {
        generatedAtUtc: baseIso,
        worktrees: [],
        staleWorktreeCount: 1,
        branches: [],
        staleLocalBranchCount: 2,
        staleRemoteBranchCount: 1,
        sessions: [{ tool: 'Codex', monitorName: 'codex-monitor', targetCount: 1, actualCount: 2, status: 'warning' }],
        source: okSource
      },
      swarmBus: {
        generatedAtUtc: baseIso,
        unreadCount: 5,
        activeLockCount: 0,
        activeLocks: [],
        recentMessages: [],
        source: okSource
      }
    };

    const incoming = {
      ...prev,
      selectedWorkspaceId: 'mobaflow',
      pipeline: { ...prev.pipeline, repository: 'ahuelsmann/MOBAflow' },
      swarmBus: { ...prev.swarmBus!, generatedAtUtc: olderIso, unreadCount: 0 }
    };

    const merged = mergeIfFresher(prev, incoming);
    expect(merged.selectedWorkspaceId).toBe('moneyflow');
    expect(merged.pipeline.repository).toBe('ahuelsmann/MONEYflow');
    expect(merged.swarmBus?.unreadCount).toBe(5);

    expect(computeWarningBreakdown(prev)).toEqual({
      rulesDrift: 3,
      staleWorktrees: 1,
      staleBranches: 3,
      extraSessions: 1,
      quotaPauses: 1,
      kanbanDrift: 0
    });

    const multiExtraSnap = {
      ...prev,
      hygiene: {
        ...prev.hygiene,
        sessions: [{ tool: 'Claude', monitorName: 'claude-monitor', targetCount: 1, actualCount: 4, status: 'warning' }]
      }
    };
    expect(computeWarningBreakdown(multiExtraSnap).extraSessions).toBe(3);
    expect(computeWarningBreakdown(null).rulesDrift).toBe(0);
    expect(resolveTheme('light')).toBe('light');
    expect(resolveTheme('dark')).toBe('dark');
  });

  it('groups and filters ConfigDocs catalog items case-insensitively', () => {
    const docs: ConfigDocItem[] = [
      { scope: 'agentsflow', repository: 'ahuelsmann/AGENTSflow', group: 'Core Docs', fileName: 'AGENTS.md', relativePath: 'AGENTS.md', sizeBytes: 100, lastModifiedUtc: '' },
      { scope: 'agentsflow', repository: 'ahuelsmann/AGENTSflow', group: 'Agent Profiles', fileName: 'coo.md', relativePath: 'agents/coo.md', sizeBytes: 80, lastModifiedUtc: '' },
      { scope: 'agentsflow', repository: 'ahuelsmann/AGENTSflow', group: 'Core Docs', fileName: 'CHANGELOG.md', relativePath: 'CHANGELOG.md', sizeBytes: 200, lastModifiedUtc: '' }
    ];

    expect(groupAndFilterConfigDocs(docs, '')).toHaveLength(2);
    const filtered = groupAndFilterConfigDocs(docs, 'AGENT');
    expect(filtered).toHaveLength(2);
    expect(filtered[0][1].map((d) => d.fileName)).toEqual(['AGENTS.md']);
    expect(filtered[1][1].map((d) => d.fileName)).toEqual(['coo.md']);
  });

  it('normalizes Gemini 4 Carbon/Argon onto Gemini 4 Neon (Creative), Gemini 4 Hydrogen onto Builder, and sanitizes Claude Fable 5.2 (#87)', () => {
    expect(ActiveAgentsStrip).toBeDefined();
    expect(normalizeSubAgentModel('Gemini 4 Neon')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('gemini-4-neon')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('gemini-pro-orchestrator-neon')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('Orchestrator (Neon)')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('Gemini 4 Carbon')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('Gemini 4 Argon')).toEqual({ model: 'Gemini 4 Neon', profile: 'Creative' });
    expect(normalizeSubAgentModel('Gemini 4 Hydrogen')).toEqual({ model: 'Gemini 4 Hydrogen', profile: 'Builder' });
    expect(normalizeSubAgentModel('gemini-4-hydrogen-xhigh')).toEqual({ model: 'Gemini 4 Hydrogen', profile: 'Builder' });
    expect(normalizeSubAgentModel('GPT-OSS 120B (Antigravity)')).toEqual({ model: 'GPT-OSS 120B', profile: 'Systems' });
    expect(normalizeSubAgentModel('GPT-6.2-sol (Antigravity)')).toEqual({ model: 'GPT-6.2-sol', profile: 'Systems' });
    expect(normalizeSubAgentModel('GPT-6.3-astra (Antigravity)')).toEqual({ model: 'GPT-6.3-astra', profile: 'Builder' });
    expect(normalizeSubAgentModel('gpt-6.2-astra')).toEqual({ model: 'GPT-6.3-astra', profile: 'Builder' });
    expect(normalizeSubAgentModel('Claude Fable 5.2')).toEqual({ model: 'Claude Sonnet 5.6', profile: 'Builder' });
    expect(sanitizeKanbanWriterText('Gemini 4 Neon')).toBe('Gemini 4 Neon');
    expect(sanitizeKanbanWriterText('Gemini 4 Carbon')).toBe('Gemini 4 Neon');
    expect(sanitizeKanbanWriterText('gemini-4-neon')).toBe('Gemini 4 Neon');
    expect(sanitizeKanbanWriterText('gemini-pro-orchestrator-neon')).toBe('Gemini 4 Neon');
    expect(sanitizeKanbanWriterText('Orchestrator (Neon)')).toBe('Gemini 4 Neon');
    expect(sanitizeKanbanWriterText('gemini-4-neon-high')).toBe('gemini-4-neon-high');
    expect(sanitizeKanbanWriterText('Writer: claude-fable-5-2')).toBe('Writer: Claude Sonnet 5.6');
    expect(sanitizeKanbanWriterText('ONLY claude-fable-5-2 is strictly prohibited')).toBe('ONLY claude-fable-5-2 is strictly prohibited');
    expect(sanitizeKanbanWriterText('Never select claude-fable-5-2.')).toBe('Never select claude-fable-5-2.');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is strictly prohibited (claude-fable-5-2).')).toBe(
      'Claude Fable 5.2 is strictly prohibited (claude-fable-5-2).'
    );
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is strictly prohibited as a writer model (claude-fable-5-2).')).toBe(
      'Claude Fable 5.2 is strictly prohibited as a writer model (claude-fable-5-2).'
    );
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is strictly prohibited, but the fallback remains (claude-fable-5-2).')).toBe(
      'Claude Fable 5.2 is strictly prohibited, but the fallback remains (Claude Sonnet 5.6).'
    );
  });
});
