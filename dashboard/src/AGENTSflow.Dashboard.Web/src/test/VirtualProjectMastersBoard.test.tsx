import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { RecentShippedTimelineCard } from '../components/RecentShippedTimelineCard';
import {
  PROJECT_GRID_COOKIE,
  PROJECT_GRID_SLOT_COUNT,
  VirtualProjectMastersBoard,
  readProjectGridCookie
} from '../components/VirtualProjectMastersBoard';
import { mobaDarkTheme } from '../theme/mobaFluentTheme';
import type { MultiWorkspaceSummary, WorkspaceProjectPodInfo } from '../types/dashboard';

function makePod(
  workspaceId: string,
  displayName: string,
  overrides?: Partial<WorkspaceProjectPodInfo>
): WorkspaceProjectPodInfo {
  const nowIso = new Date().toISOString();
  return {
    workspaceId,
    displayName,
    githubRepository: `ahuelsmann/${displayName}`,
    repoAvailable: true,
    headShort: 'abc1234',
    headSubject: `feat(${workspaceId}): latest commit`,
    headCommittedAtUtc: nowIso,
    activeGoal: `${displayName} active goal`,
    currentSlice: 'Slice 3',
    leadAgent: 'claude-opus',
    isLeadActive: workspaceId === 'mobaflow',
    decisions: ['Keep PR-free fast slices'],
    seats: [
      {
        seatId: 'codex',
        tool: 'ChatGPT Codex',
        profile: 'P2',
        displayName: 'ChatGPT Codex',
        model: 'GPT-6.2 Sol',
        effectiveState: workspaceId === 'agentsflow' ? 'building' : 'idle',
        isLead: false,
        activity: workspaceId === 'agentsflow' ? 'Building 3x3 board' : null,
        issueNumber: workspaceId === 'agentsflow' ? 68 : null,
        branch: null,
        activeLockCount: workspaceId === 'agentsflow' ? 1 : 0,
        lastUpdatedUtc: nowIso
      },
      {
        seatId: 'claude-opus',
        tool: 'Claude Code',
        profile: 'P1',
        displayName: 'Claude Code',
        model: 'Claude Opus 5.5',
        effectiveState: 'idle',
        isLead: workspaceId === 'mobaflow',
        activity: null,
        issueNumber: null,
        branch: null,
        activeLockCount: 0,
        lastUpdatedUtc: nowIso
      },
      {
        seatId: 'antigravity-gemini',
        tool: 'Antigravity',
        profile: 'P3',
        displayName: 'Antigravity',
        model: 'Gemini 4 Carbon',
        effectiveState: 'testing',
        isLead: false,
        activity: 'Running vitest',
        issueNumber: null,
        branch: null,
        activeLockCount: 0,
        lastUpdatedUtc: nowIso
      }
    ],
    activeWorktrees:
      workspaceId === 'agentsflow'
        ? [
            {
              folderName: 'artifacts/worktrees/issue-68',
              branch: 'feat/68-slice3-4-live-dashboard',
              headShort: 'abc1234',
              isMain: false,
              status: 'active',
              linkedPrNumber: null,
              isDirty: false
            }
          ]
        : [],
    activeLockCount: workspaceId === 'agentsflow' ? 1 : 0,
    queuedIdeaCount: workspaceId === 'moneyflow' ? 1 : 0,
    queuedIdeas:
      workspaceId === 'moneyflow'
        ? [
            {
              id: 11,
              workspaceId: 'moneyflow',
              title: 'Add latency sparkline',
              details: null,
              priority: 1,
              status: 'queued',
              issueNumber: 88,
              createdBy: 'codex',
              createdAtUtc: nowIso,
              updatedAtUtc: nowIso
            }
          ]
        : [],
    ...overrides
  };
}

function makeSummary(): MultiWorkspaceSummary {
  const nowIso = new Date().toISOString();
  return {
    generatedAtUtc: nowIso,
    projects: [
      makePod('mobaflow', 'MOBAflow'),
      makePod('moneyflow', 'MONEYflow'),
      makePod('agentsflow', 'AGENTSflow')
    ],
    recentShipped24h: [
      {
        workspaceId: 'agentsflow',
        projectName: 'AGENTSflow',
        githubRepository: 'ahuelsmann/AGENTSflow',
        commitSha: '1111111111111111111111111111111111111111',
        shortSha: '1111111',
        subject: 'feat(dashboard): add 3x3 master board',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/AGENTSflow/commit/1111111111111111111111111111111111111111'
      },
      {
        workspaceId: 'mobaflow',
        projectName: 'MOBAflow',
        githubRepository: 'ahuelsmann/MOBAflow',
        commitSha: '2222222222222222222222222222222222222222',
        shortSha: '2222222',
        subject: 'fix(trackplan): preserve curve radius',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/MOBAflow/commit/2222222222222222222222222222222222222222'
      },
      {
        workspaceId: 'moneyflow',
        projectName: 'MONEYflow',
        githubRepository: 'ahuelsmann/MONEYflow',
        commitSha: '3333333333333333333333333333333333333333',
        shortSha: '3333333',
        subject: 'perf(ingest): batch ticks',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/MONEYflow/commit/3333333333333333333333333333333333333333'
      }
    ],
    totalCommits24h: 3,
    activeWorkspaces24h: 3,
    crossProjectMessages: [
      {
        id: 44,
        createdAtUtc: nowIso,
        sender: 'antigravity-gemini',
        recipient: 'codex',
        topic: 'cross-project-handoff',
        body: 'Sync dashboard contracts across MOBAflow and AGENTSflow',
        prNumber: null,
        issueNumber: 68,
        priority: 'high',
        replyToId: null,
        status: 'unread',
        ackedBy: null,
        workspaceId: 'aiswarmx'
      }
    ],
    source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
  };
}

function clearGridPersistence() {
  document.cookie = `${PROJECT_GRID_COOKIE}=; path=/; max-age=0`;
  globalThis.localStorage?.removeItem(PROJECT_GRID_COOKIE);
}

function renderBoard(summary: MultiWorkspaceSummary) {
  return render(
    <FluentProvider theme={mobaDarkTheme}>
      <VirtualProjectMastersBoard multiWorkspace={summary} nowMs={Date.now()} isDark />
    </FluentProvider>
  );
}

describe('VirtualProjectMastersBoard free-placement grid, sub-tasks and tri-family strip', () => {
  beforeEach(clearGridPersistence);

  it('uses the 6-slot 3x2 grid with default placement and collapses empty idle rows', () => {
    renderBoard(makeSummary());
    expect(PROJECT_GRID_SLOT_COUNT).toBe(6);
    for (const [idx, name] of ['MOBAflow', 'MONEYflow', 'AGENTSflow'].entries()) {
      const slot = screen.getByTestId(`project-slot-${idx}`);
      expect(within(slot).getByLabelText(`Virtual Project Master ${name}`)).toBeInTheDocument();
    }
    expect(screen.queryByText('Drop here')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reset Layout' })).not.toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: /^Move / })).toHaveLength(3);
  });

  it('swaps cards via drag & drop, persists the arrangement and resets the layout', () => {
    renderBoard(makeSummary());
    const dataTransfer = { setData: () => {}, getData: () => '0', effectAllowed: 'move', dropEffect: 'move' };
    const first = screen.getByLabelText('Virtual Project Master MOBAflow');

    fireEvent.dragStart(first, { dataTransfer });
    expect(screen.getAllByText('Drop here').length).toBeGreaterThan(0);
    fireEvent.drop(screen.getByTestId('project-slot-4'), { dataTransfer });

    expect(
      within(screen.getByTestId('project-slot-4')).getByLabelText('Virtual Project Master MOBAflow')
    ).toBeInTheDocument();
    expect(readProjectGridCookie()).toEqual([null, 'moneyflow', 'agentsflow', null, 'mobaflow', null]);
    expect(globalThis.localStorage.getItem(PROJECT_GRID_COOKIE)).toContain('mobaflow');

    fireEvent.click(screen.getByRole('button', { name: 'Reset Layout' }));
    expect(readProjectGridCookie()).toBeNull();
    expect(
      within(screen.getByTestId('project-slot-0')).getByLabelText('Virtual Project Master MOBAflow')
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reset Layout' })).not.toBeInTheDocument();
  });

  it('supports click/keyboard move via the grip button and restores a saved arrangement', async () => {
    const user = userEvent.setup();
    const { unmount } = renderBoard(makeSummary());
    const grip = screen.getByRole('button', { name: 'Move MONEYflow' });
    grip.focus();
    await user.keyboard('{Enter}');
    expect(grip).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getAllByText('Place here').length).toBeGreaterThan(0);
    await user.click(screen.getByRole('button', { name: 'Place in project slot 6' }));
    expect(readProjectGridCookie()).toEqual(['mobaflow', null, 'agentsflow', null, null, 'moneyflow']);

    unmount();
    renderBoard(makeSummary());
    expect(
      within(screen.getByTestId('project-slot-5')).getByLabelText('Virtual Project Master MONEYflow')
    ).toBeInTheDocument();
  });

  it('renders the calm status row, Class L fast-path badge and parallel/sequential sub-tasks with +N more', () => {
    const now = new Date().toISOString();
    const task = (id: number, mode: string, status: string, family: string, model: string | null) => ({
      id,
      workspaceId: 'agentsflow',
      issueNumber: 70,
      title: `Sub-task ${id}`,
      executionMode: mode,
      status,
      assignedFamily: family,
      assignedModel: model,
      riskClass: 'M',
      updatedAtUtc: now
    });
    const base = makeSummary();
    const summary: MultiWorkspaceSummary = {
      ...base,
      projects: base.projects.map((pod) => {
        if (pod.workspaceId === 'agentsflow') {
          return {
            ...pod,
            familyCoverage: { openAi: true, claude: true, gemini: false, riskClass: 'M' },
            activeSubTasks: [
              task(1, 'parallel', 'in_progress', 'openai', 'GPT-6.2 Sol'),
              task(2, 'sequential', 'reviewing', 'claude', null),
              task(3, 'parallel', 'pending', 'gemini', 'Gemini 4 Carbon'),
              task(4, 'sequential', 'done', 'claude', 'Claude Sonnet 5.5'),
              task(5, 'parallel', 'pending', 'claude', null)
            ]
          };
        }
        if (pod.workspaceId === 'moneyflow') {
          return { ...pod, familyCoverage: { openAi: false, claude: true, gemini: false, riskClass: 'L' } };
        }
        return pod;
      })
    };
    renderBoard(summary);

    const pod = screen.getByLabelText('Virtual Project Master AGENTSflow');
    expect(screen.getByTestId('round-family-sol-agentsflow')).toHaveAttribute('data-status', 'pending');
    expect(within(pod).queryByText('Class L · Fast-Path')).not.toBeInTheDocument();
    expect(
      within(screen.getByLabelText('Virtual Project Master MONEYflow')).getByText('Class L · Fast-Path')
    ).toBeInTheDocument();

    expect(within(pod).getAllByTestId(/^subtask-/)).toHaveLength(4);
    expect(within(pod).getByText('+1 more')).toBeInTheDocument();
    expect(within(pod).getByText('GPT-6.2 Sol')).toBeInTheDocument();
    expect(within(pod).getAllByText('Parallel').length).toBeGreaterThanOrEqual(2);
    expect(within(pod).getAllByText('Sequential').length).toBeGreaterThanOrEqual(2);
    for (const label of ['Active', 'Review', 'Pending', 'Done']) {
      expect(within(pod).getAllByText(label).length).toBeGreaterThanOrEqual(1);
    }
    expect(within(pod).queryByText(/No active sub-tasks/)).not.toBeInTheDocument();
  });

  it('renders the Tri-Family Iterative Round Strip with phase stepper and per-family verdict pills', () => {
    const base = makeSummary();
    const summary: MultiWorkspaceSummary = {
      ...base,
      projects: base.projects.map((pod) =>
        pod.workspaceId === 'agentsflow'
          ? {
              ...pod,
              roundState: {
                lifecyclePhase: 'review',
                roundNumber: 3,
                solStatus: 'pass',
                opusStatus: 'findings',
                geminiStatus: 'active'
              }
            }
          : pod
      )
    };
    renderBoard(summary);

    const strip = screen.getByTestId('round-strip-agentsflow');
    expect(strip).toHaveAttribute('data-phase', 'review');
    expect(strip).toHaveAttribute('data-round', '3');
    expect(within(strip).getByText('Review · Round 3')).toBeInTheDocument();
    expect(within(strip).queryByText('Plan')).not.toBeInTheDocument();
    expect(screen.getByTestId('round-family-sol-agentsflow')).toHaveAttribute('data-status', 'pass');
    expect(screen.getByTestId('round-family-opus-agentsflow')).toHaveAttribute('data-status', 'findings');
    expect(screen.getByTestId('round-family-gemini-agentsflow')).toHaveAttribute('data-status', 'active');
    expect(within(strip).getByText('Sol')).toBeInTheDocument();
    expect(within(strip).getByText('Opus')).toBeInTheDocument();
    expect(within(strip).getByText('Gemini')).toBeInTheDocument();

    // Pods without round state default to Plan · Round 1 with all families pending.
    const defaultStrip = screen.getByTestId('round-strip-moneyflow');
    expect(defaultStrip).toHaveAttribute('data-phase', 'plan');
    expect(within(defaultStrip).getByText('Plan · Round 1')).toBeInTheDocument();
    expect(screen.getByTestId('round-family-sol-moneyflow')).toHaveAttribute('data-status', 'pending');
  });

  it('caps visible worktree chips at 3 and shows a +N more chip', () => {
    const base = makeSummary();
    const wt = (i: number) => ({
      folderName: `artifacts/worktrees/wt-${i}`,
      branch: `feat/branch-${i}`,
      headShort: `abc000${i}`,
      isMain: false,
      status: 'active',
      linkedPrNumber: null,
      isDirty: false
    });
    const summary: MultiWorkspaceSummary = {
      ...base,
      projects: base.projects.map((pod) =>
        pod.workspaceId === 'agentsflow' ? { ...pod, activeWorktrees: [1, 2, 3, 4, 5].map(wt) } : pod
      )
    };
    renderBoard(summary);
    const pod = screen.getByLabelText('Virtual Project Master AGENTSflow');
    expect(within(pod).getByText('feat/branch-3')).toBeInTheDocument();
    expect(within(pod).queryByText('feat/branch-4')).not.toBeInTheDocument();
    expect(within(pod).getByText('+2 more')).toBeInTheDocument();
    expect(within(pod).getByText('5 active worktrees')).toBeInTheDocument();
  });
});

describe('VirtualProjectMastersBoard & RecentShippedTimelineCard', () => {
  it('renders 3 project pods, 3 seats per pod in P2 -> P1 -> P3 order, lead baton, worktrees and queued ideas', () => {
    const summary = makeSummary();
    render(
      <FluentProvider theme={mobaDarkTheme}>
        <VirtualProjectMastersBoard multiWorkspace={summary} nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    const mobaflowPod = screen.getByLabelText('Virtual Project Master MOBAflow');
    const moneyflowPod = screen.getByLabelText('Virtual Project Master MONEYflow');
    const agentsflowPod = screen.getByLabelText('Virtual Project Master AGENTSflow');

    expect(mobaflowPod).toBeInTheDocument();
    expect(moneyflowPod).toBeInTheDocument();
    expect(agentsflowPod).toBeInTheDocument();

    // Heading hierarchy: h2 section heading above h3 pod headings
    expect(screen.getByRole('heading', { level: 2, name: 'Multi-Project Virtual Masters' })).toBeInTheDocument();

    // Active Lead Baton on MOBAflow
    expect(within(mobaflowPod).getByText('Lead: claude-opus')).toBeInTheDocument();
    expect(within(mobaflowPod).getByText('MOBAflow active goal')).toBeInTheDocument();
    expect(within(mobaflowPod).getByText('Decision: Keep PR-free fast slices')).toBeInTheDocument();

    // Streamlined card: no per-project seat list any more (Core Council sits globally in MonitorCards)
    expect(screen.queryByRole('list', { name: /Virtual Master Seats/ })).not.toBeInTheDocument();
    expect(screen.queryByTestId(/^seat-row-/)).not.toBeInTheDocument();
    expect(within(agentsflowPod).getByText('HEAD abc1234')).toBeInTheDocument();
    expect(within(agentsflowPod).getByText('Roter Faden')).toBeInTheDocument();
    expect(within(agentsflowPod).getByText('No active sub-tasks — ready for next issue decomposition')).toBeInTheDocument();
    expect(within(agentsflowPod).getByRole('group', { name: 'Tri-Family Iterative Round' })).toBeInTheDocument();

    // Queued ideas on MONEYflow
    expect(within(moneyflowPod).getByText('P1: Add latency sparkline (#88)')).toBeInTheDocument();

    // Cross-project bridge banner with landmark region role
    const bridge = screen.getByRole('region', { name: 'Cross-Project Bridge' });
    expect(within(bridge).getByText('Cross-Project Bridge (1)')).toBeInTheDocument();
  });

  it('renders 24h Shipped Velocity timeline with singular/plural labels, descriptive commit aria-labels, and project filter', async () => {
    const user = userEvent.setup();
    const summary = makeSummary();

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <RecentShippedTimelineCard multiWorkspace={summary} nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    expect(screen.getByRole('heading', { name: '24h Shipped Velocity' })).toBeInTheDocument();
    expect(screen.getByText('3 commits across 3 projects in 24h')).toBeInTheDocument();
    expect(
      screen.getByRole('link', {
        name: 'Commit 1111111 in AGENTSflow: feat(dashboard): add 3x3 master board (opens in new tab)'
      })
    ).toBeInTheDocument();

    expect(screen.getByText('feat(dashboard): add 3x3 master board')).toBeInTheDocument();
    expect(screen.getByText('fix(trackplan): preserve curve radius')).toBeInTheDocument();
    expect(screen.getByText('perf(ingest): batch ticks')).toBeInTheDocument();

    const filterGroup = screen.getByRole('group', { name: 'Filter 24h shipped commits by project' });
    await user.click(within(filterGroup).getByRole('button', { name: 'MONEYflow' }));

    expect(screen.getByText('perf(ingest): batch ticks')).toBeInTheDocument();
    expect(screen.queryByText('feat(dashboard): add 3x3 master board')).not.toBeInTheDocument();
    expect(screen.queryByText('fix(trackplan): preserve curve radius')).not.toBeInTheDocument();

    await user.click(within(filterGroup).getByRole('button', { name: 'All' }));
    expect(screen.getByText('feat(dashboard): add 3x3 master board')).toBeInTheDocument();
  });

  it('uses singular commit and project labels when count is 1', () => {
    const base = makeSummary();
    const singleSummary: MultiWorkspaceSummary = {
      ...base,
      recentShipped24h: [base.recentShipped24h[0]],
      totalCommits24h: 1,
      activeWorkspaces24h: 1
    };

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <RecentShippedTimelineCard multiWorkspace={singleSummary} nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    expect(screen.getByText('1 commit across 1 project in 24h')).toBeInTheDocument();
  });
});
