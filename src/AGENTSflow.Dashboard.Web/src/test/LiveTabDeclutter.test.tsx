import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import { resolveLiveSubAgentEntries } from '../components/liveAgentActivityHelpers';
import type { MonitorInfo } from '../types/dashboard';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow #91 — Decluttered 3-Zone Live Dashboard', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders Zone 1 Live Agent Activity with Parent Master, Model Pill, Project + #Issue, enriched role & 4 Master Agents', async () => {
    const snap = createSnapshotFixture();
    const nowIso = snap.generatedAtUtc;
    snap.monitors.monitors = snap.monitors.monitors.map((m): MonitorInfo => {
      if (m.id === 'antigravity-monitor') {
        return {
          ...m,
          state: 'busy' as const,
          activeSubAgentCount: 2,
          activeSubAgentsByModel: { 'Gemini 4 Hydrogen': 2 },
          activeSubAgents: [
            {
              conversationId: 'sub-civitas-63',
              shortId: 'd379a21a',
              model: 'Gemini 4 Hydrogen',
              profile: 'P4',
              role: 'Civitas #63 Async/Parallelism & Galaxy Demo Engineer',
              status: 'Active',
              workspaceId: 'civitas',
              issueNumber: 63,
              evidenceSource: 'Antigravity'
            },
            {
              conversationId: 'sub-agentsflow-91',
              shortId: '325f926f',
              model: 'Gemini 4 Hydrogen',
              profile: 'P4',
              role: 'Subagent',
              status: 'Active',
              workspaceId: 'agentsflow',
              issueNumber: 91,
              evidenceSource: 'Antigravity'
            }
          ]
        };
      }
      if (m.id === 'codex-monitor') {
        return {
          ...m,
          state: 'busy' as const,
          activeSubAgentCount: 1,
          activeSubAgentsByModel: { 'GPT-6.3-astra': 1 },
          activeSubAgents: [
            {
              conversationId: 'codex-sub-1',
              shortId: 'codex-sub',
              model: 'GPT-6.3-astra',
              profile: 'P2',
              role: 'MOBAflow #321 TrackPlan Bench',
              status: 'Active',
              workspaceId: 'mobaflow',
              issueNumber: 321,
              evidenceSource: 'Codex'
            }
          ]
        };
      }
      return { ...m, state: 'standby' as const, activeSubAgentCount: 0, activeSubAgents: [] };
    });
    snap.monitors.summary = {
      standingMonitorsTotal: 4,
      standingMonitorsOnline: 4,
      standingMonitorsBusy: 2,
      activeSubAgentsTotal: 3,
      totalActiveAgents: 5
    };
    snap.hygiene.worktrees = [
      {
        folderName: 'issue-63-async-galaxy-demo-bench',
        branch: 'feat/issue-63-async-galaxy-demo-bench',
        headShort: '9a5c0f32',
        isMain: false,
        status: 'active',
        linkedPrNumber: null,
        isDirty: true,
        workspaceId: 'civitas',
        projectDisplayName: 'Civitas'
      }
    ];
    snap.pipeline.activeIssues = [
      {
        number: 63,
        itemKind: 'Issue',
        title: 'Async/Parallelism & Galaxy Demo',
        url: 'https://github.com/ahuelsmann/Civitas/issues/63',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'civitas',
        projectDisplayName: 'Civitas'
      },
      {
        number: 91,
        itemKind: 'Issue',
        title: 'Radikale Entschlackung des Live-Dashboards',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/91',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const activity = await screen.findByRole('region', { name: 'Live Agent Activity' });
    expect(within(activity).getByText('3 Live Sub-Agents')).toBeInTheDocument();

    const feed = within(activity).getByRole('list', { name: 'Running sub-agents' });
    const rows = within(feed).getAllByRole('listitem');
    expect(rows).toHaveLength(3);

    expect(feed).toHaveTextContent('Civitas #63 Async/Parallelism & Galaxy Demo Engineer');
    expect(feed).toHaveTextContent('feat/issue-63-async-galaxy-demo-bench');
    expect(feed).toHaveTextContent('d379a21a');
    // Generic 'Subagent' role enriched from matched issue #91 title
    expect(feed).toHaveTextContent('Radikale Entschlackung des Live-Dashboards');
    expect(feed).toHaveTextContent('325f926f');
    expect(feed).toHaveTextContent('MOBAflow #321 TrackPlan Bench');
    expect(feed).toHaveTextContent('GPT-6.3-astra');
  });

  it('renders Zone 2 Active Issues ordered In Progress -> In Review, supports 1-click project filters and Backlog toggle', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    const nowIso = snap.generatedAtUtc;
    snap.pipeline.activeIssues = [
      {
        number: 2,
        itemKind: 'Issue',
        title: 'MONEYflow Risk Engine Review',
        url: 'https://github.com/ahuelsmann/MONEYflow/issues/2',
        gitHubState: 'OPEN',
        kanbanStatus: 'In review',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        writer: 'Quorum',
        workspaceId: 'moneyflow',
        projectDisplayName: 'MONEYflow'
      },
      {
        number: 69,
        itemKind: 'Issue',
        title: 'Living Resources Simulation',
        url: 'https://github.com/ahuelsmann/Civitas/issues/69',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'civitas',
        projectDisplayName: 'Civitas',
        activeSubAgents: [
          {
            conversationId: 'sub-69',
            shortId: 'b99e3c59',
            model: 'Gemini 4 Hydrogen',
            profile: 'P4',
            role: 'Simulation Worker',
            status: 'Active',
            workspaceId: 'civitas',
            issueNumber: 69,
            evidenceSource: 'Antigravity'
          }
        ]
      },
      {
        number: 35,
        itemKind: 'Issue',
        title: 'Planned Backlog Item',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/35',
        gitHubState: 'OPEN',
        kanbanStatus: 'Ready',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'mobaflow',
        projectDisplayName: 'MOBAflow'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    const issueList = within(issuesSection).getByRole('list', { name: 'Active issues list' });
    const rows = within(issueList).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    // In progress (#69) rendered before In review (#2)
    expect(rows[0]).toHaveTextContent('#69');
    expect(rows[0]).toHaveTextContent('Gemini 4 Hydrogen');
    expect(rows[1]).toHaveTextContent('#2');

    // 1-click project filter pill
    await user.click(within(issuesSection).getByRole('button', { name: 'Civitas (1)' }));
    expect(within(issuesSection).getByText('#69')).toBeInTheDocument();
    expect(within(issuesSection).queryByText('#2')).not.toBeInTheDocument();

    // Reset to All and toggle Planned / Backlog
    await user.click(within(issuesSection).getByRole('button', { name: 'All (2)' }));
    await user.click(within(issuesSection).getByRole('button', { name: 'Planned / Backlog (1)' }));
    expect(within(issuesSection).getByText('Planned Backlog Item')).toBeInTheDocument();
  });

  it('caps Zone 3 24h Shipped to top 6 items by default with expand toggle', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    const nowIso = snap.generatedAtUtc;
    const commits = Array.from({ length: 8 }, (_, idx) => ({
      workspaceId: 'agentsflow',
      projectName: 'AGENTSflow',
      gitHubRepository: 'ahuelsmann/AGENTSflow',
      commitSha: `sha-${idx}`,
      shortSha: `00000${idx}`,
      subject: `feat(live): shipped slice ${idx + 1}`,
      committedAtUtc: nowIso,
      commitUrl: `https://github.com/ahuelsmann/AGENTSflow/commit/sha-${idx}`
    }));

    snap.multiWorkspace = {
      generatedAtUtc: nowIso,
      projects: [],
      recentShipped24h: commits,
      totalCommits24h: 8,
      activeWorkspaces24h: 1,
      crossProjectMessages: [],
      source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
    };

    stubDashboardFetch(snap);
    render(<App />);

    const shippedSection = await screen.findByRole('region', { name: '24h Shipped Velocity' });
    expect(within(shippedSection).getAllByRole('listitem')).toHaveLength(6);
    expect(within(shippedSection).queryByText('feat(live): shipped slice 7')).not.toBeInTheDocument();

    await user.click(within(shippedSection).getByRole('button', { name: 'Show all (8) · 2 more' }));
    expect(within(shippedSection).getAllByRole('listitem')).toHaveLength(8);
    expect(within(shippedSection).getByText('feat(live): shipped slice 8')).toBeInTheDocument();
  });

  it('does not cross-link a sub-agent to a foreign project issue when the same issue number exists elsewhere', async () => {
    const snap = createSnapshotFixture();
    const nowIso = snap.generatedAtUtc;
    snap.monitors.monitors = snap.monitors.monitors.map((m): MonitorInfo =>
      m.id === 'antigravity-monitor'
        ? {
            ...m,
            state: 'busy',
            activeSubAgentCount: 1,
            activeSubAgentsByModel: { 'Gemini 4 Hydrogen': 1 },
            activeSubAgents: [
              {
                conversationId: 'sub-civitas-63-only',
                shortId: 'c63only',
                model: 'Gemini 4 Hydrogen',
                profile: 'P4',
                role: 'Subagent',
                status: 'Active',
                workspaceId: 'civitas',
                issueNumber: 63,
                evidenceSource: 'Antigravity'
              }
            ]
          }
        : { ...m, state: 'standby', activeSubAgentCount: 0, activeSubAgents: [] }
    );
    // Only MOBAflow #63 exists in open activeIssues (Civitas #63 absent)
    snap.pipeline.activeIssues = [
      {
        number: 63,
        itemKind: 'Issue',
        title: 'Wrong MOBAflow Issue #63',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/63',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'mobaflow',
        projectDisplayName: 'MOBAflow'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const activity = await screen.findByRole('region', { name: 'Live Agent Activity' });
    const feed = within(activity).getByRole('list', { name: 'Running sub-agents' });
    expect(within(feed).getByText('Civitas')).toBeInTheDocument();
    expect(within(feed).getByText('#63')).toBeInTheDocument();
    expect(within(feed).queryByRole('link', { name: /#63/ })).not.toBeInTheDocument();
    expect(within(feed).queryByText('Wrong MOBAflow Issue #63')).not.toBeInTheDocument();
  });

  it('does not guess workspace ownership from a filtered issue list when scoped to one project', () => {
    const snap = createSnapshotFixture();
    const entries = resolveLiveSubAgentEntries({
      monitors: [
        {
          ...snap.monitors.monitors[0],
          id: 'codex-monitor',
          displayName: 'GPT-6.2 Sol',
          activeSubAgentCount: 1,
          activeSubAgents: [
            {
              conversationId: 'unlinked-63',
              shortId: 'u63',
              model: 'GPT-6.3-astra',
              profile: 'P2',
              role: 'Fix #63 benchmark',
              status: 'Active',
              workspaceId: null,
              issueNumber: 63,
              evidenceSource: 'Codex'
            }
          ]
        }
      ],
      activeIssues: [
        {
          number: 63,
          itemKind: 'Issue',
          title: 'Scoped MOBAflow Issue #63',
          url: 'https://github.com/ahuelsmann/MOBAflow/issues/63',
          gitHubState: 'OPEN',
          kanbanStatus: 'In progress',
          lockedAreas: [],
          updatedAtUtc: snap.generatedAtUtc,
          linkedPullRequests: [],
          linkedIssues: [],
          participants: [],
          workspaceId: 'mobaflow',
          projectDisplayName: 'MOBAflow'
        }
      ],
      selectedWorkspace: 'mobaflow'
    });

    expect(entries).toHaveLength(1);
    expect(entries[0].workspaceId).toBeNull();
    expect(entries[0].issueTitle).toBeNull();
    expect(entries[0].issueUrl).toBeNull();

    const switchingToAll = resolveLiveSubAgentEntries({
      monitors: [
        {
          ...snap.monitors.monitors[0],
          id: 'codex-monitor',
          displayName: 'GPT-6.2 Sol',
          activeSubAgentCount: 1,
          activeSubAgents: [
            {
              conversationId: 'unlinked-63-switch',
              shortId: 'u63sw',
              model: 'GPT-6.3-astra',
              profile: 'P2',
              role: 'Fix #63 benchmark',
              status: 'Active',
              workspaceId: null,
              issueNumber: 63,
              evidenceSource: 'Codex'
            }
          ]
        }
      ],
      activeIssues: [
        {
          number: 63,
          itemKind: 'Issue',
          title: 'Stale Scoped MOBAflow Issue #63',
          url: 'https://github.com/ahuelsmann/MOBAflow/issues/63',
          gitHubState: 'OPEN',
          kanbanStatus: 'In progress',
          lockedAreas: [],
          updatedAtUtc: snap.generatedAtUtc,
          linkedPullRequests: [],
          linkedIssues: [],
          participants: [],
          workspaceId: 'mobaflow',
          projectDisplayName: 'MOBAflow'
        }
      ],
      selectedWorkspace: 'all',
      snapshotWorkspaceId: 'mobaflow'
    });

    expect(switchingToAll).toHaveLength(1);
    expect(switchingToAll[0].workspaceId).toBeNull();
    expect(switchingToAll[0].issueTitle).toBeNull();
    expect(switchingToAll[0].issueUrl).toBeNull();
  });

  it('renders Recent Codex threads calmly in both Zone 1 & Zone 2 and displays assigned participant agent names', async () => {
    const snap = createSnapshotFixture();
    const nowIso = snap.generatedAtUtc;
    snap.monitors.monitors = snap.monitors.monitors.map((m): MonitorInfo =>
      m.id === 'codex-monitor'
        ? {
            ...m,
            state: 'busy',
            activeSubAgentCount: 1,
            activeSubAgentsByModel: { 'GPT-6.2-sol': 1 },
            activeSubAgents: [
              {
                conversationId: 'codex-recent-91',
                shortId: 'rec91',
                model: 'GPT-6.2-sol',
                profile: 'P2',
                role: 'AGENTSflow #91 Declutter Review',
                status: 'Recent',
                workspaceId: 'agentsflow',
                issueNumber: 91,
                evidenceSource: 'Codex'
              }
            ]
          }
        : { ...m, state: 'standby', activeSubAgentCount: 0, activeSubAgents: [] }
    );
    snap.monitors.summary = {
      standingMonitorsTotal: 4,
      standingMonitorsOnline: 4,
      standingMonitorsBusy: 1,
      activeSubAgentsTotal: 1,
      totalActiveAgents: 2
    };
    snap.pipeline.activeIssues = [
      {
        number: 91,
        itemKind: 'Issue',
        title: 'Declutter Live Tab',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/91',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow',
        activeSubAgents: [
          {
            conversationId: 'codex-recent-91',
            shortId: 'rec91',
            model: 'GPT-6.2-sol',
            profile: 'P2',
            role: 'AGENTSflow #91 Declutter Review',
            status: 'Recent',
            workspaceId: 'agentsflow',
            issueNumber: 91,
            evidenceSource: 'Codex'
          }
        ]
      },
      {
        number: 92,
        itemKind: 'Issue',
        title: 'Review Assigned Identity',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/92',
        gitHubState: 'OPEN',
        kanbanStatus: 'In review',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'slice-builder-alpha',
            role: 'Reviewer',
            model: 'Claude Sonnet 4.6',
            profile: 'P1',
            tool: 'Claude Code',
            status: 'assigned',
            evidenceSource: 'Kanban'
          }
        ],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const activity = await screen.findByRole('region', { name: 'Live Agent Activity' });
    expect(within(activity).getByText('0 Live Sub-Agents')).toBeInTheDocument();
    expect(within(activity).getByText('1 Recent')).toBeInTheDocument();

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    const issueList = within(issuesSection).getByRole('list', { name: 'Active issues list' });
    const rows = within(issueList).getAllByRole('listitem');
    expect(within(rows[0]).getByText('Recent')).toBeInTheDocument();
    expect(within(rows[0]).queryByText('Active')).not.toBeInTheDocument();
    const issue92Table = within(rows[1]).getByRole('img', { name: 'Round table of 1 Agent for Issue #92' });
    expect(issue92Table).toBeInTheDocument();
    expect(issue92Table.querySelector('[data-agent="slice-builder-alpha"]')).not.toBeNull();
  });

  it('displays subtle Board sync indicator and WIP warning count in LiveActiveIssuesCard', async () => {
    const snap = createSnapshotFixture();
    const syncIso = new Date(Date.parse(snap.generatedAtUtc) - 3 * 60_000).toISOString();
    snap.kanbanSync = {
      lastSyncAtUtc: syncIso,
      ok: true,
      dryRun: false,
      updatedCount: 2,
      addedCount: 0,
      warningCount: 1,
      warnings: [
        {
          workspaceId: 'agentsflow',
          gitHubRepository: 'ahuelsmann/AGENTSflow',
          code: 'WIP_LIMIT_EXCEEDED',
          message: 'WIP > 3 for AGENTSflow: 4 issues In progress.',
          inProgressCount: 4,
          wipThreshold: 3
        }
      ],
      workspaces: [
        {
          workspaceId: 'agentsflow',
          displayName: 'AGENTSflow',
          gitHubRepository: 'ahuelsmann/AGENTSflow',
          ok: true,
          updatedCount: 2,
          inProgressCount: 4
        }
      ]
    };

    stubDashboardFetch(snap);
    render(<App />);

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByText(/Board sync: 3m ago/)).toBeInTheDocument();
    expect(within(issuesSection).getByText(/1 WIP/)).toBeInTheDocument();
  });

  it('labels failed sync as Sync error instead of WIP warning in LiveActiveIssuesCard', async () => {
    const snap = createSnapshotFixture();
    const syncIso = new Date(Date.parse(snap.generatedAtUtc) - 2 * 60_000).toISOString();
    snap.kanbanSync = {
      lastSyncAtUtc: syncIso,
      ok: false,
      dryRun: false,
      updatedCount: 0,
      addedCount: 0,
      warningCount: 1,
      warnings: [
        {
          workspaceId: 'agentsflow',
          gitHubRepository: 'ahuelsmann/AGENTSflow',
          code: 'BOARD_UNAVAILABLE',
          message: 'Could not read GitHub Project #5.'
        }
      ],
      workspaces: []
    };

    stubDashboardFetch(snap);
    render(<App />);

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByText(/Board sync: 2m ago/)).toBeInTheDocument();
    expect(within(issuesSection).getByText(/Sync error/)).toBeInTheDocument();
    expect(within(issuesSection).queryByText(/WIP/)).not.toBeInTheDocument();
  });
});
