import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { RecentShippedTimelineCard } from '../components/RecentShippedTimelineCard';
import { VirtualProjectMastersBoard } from '../components/VirtualProjectMastersBoard';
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
        effectiveState: workspaceId === 'mobadev' ? 'building' : 'idle',
        isLead: false,
        activity: workspaceId === 'mobadev' ? 'Building 3x3 board' : null,
        issueNumber: workspaceId === 'mobadev' ? 68 : null,
        branch: null,
        activeLockCount: workspaceId === 'mobadev' ? 1 : 0,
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
      workspaceId === 'mobadev'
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
    activeLockCount: workspaceId === 'mobadev' ? 1 : 0,
    queuedIdeaCount: workspaceId === 'sentix' ? 1 : 0,
    queuedIdeas:
      workspaceId === 'sentix'
        ? [
            {
              id: 11,
              workspaceId: 'sentix',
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
      makePod('sentix', 'SentiX'),
      makePod('mobadev', 'AISwarmX')
    ],
    recentShipped24h: [
      {
        workspaceId: 'mobadev',
        projectName: 'AISwarmX',
        githubRepository: 'ahuelsmann/AISwarmX',
        commitSha: '1111111111111111111111111111111111111111',
        shortSha: '1111111',
        subject: 'feat(dashboard): add 3x3 master board',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/AISwarmX/commit/1111111111111111111111111111111111111111'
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
        workspaceId: 'sentix',
        projectName: 'SentiX',
        githubRepository: 'ahuelsmann/SentiX',
        commitSha: '3333333333333333333333333333333333333333',
        shortSha: '3333333',
        subject: 'perf(ingest): batch ticks',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/SentiX/commit/3333333333333333333333333333333333333333'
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
        body: 'Sync dashboard contracts across MOBAflow and AISwarmX',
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

describe('VirtualProjectMastersBoard & RecentShippedTimelineCard', () => {
  it('renders 3 project pods, 3 seats per pod in P2 -> P1 -> P3 order, lead baton, worktrees and queued ideas', () => {
    const summary = makeSummary();
    render(
      <FluentProvider theme={mobaDarkTheme}>
        <VirtualProjectMastersBoard multiWorkspace={summary} nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    const mobaflowPod = screen.getByLabelText('Virtual Project Master MOBAflow');
    const sentixPod = screen.getByLabelText('Virtual Project Master SentiX');
    const aiswarmxPod = screen.getByLabelText('Virtual Project Master AISwarmX');

    expect(mobaflowPod).toBeInTheDocument();
    expect(sentixPod).toBeInTheDocument();
    expect(aiswarmxPod).toBeInTheDocument();

    // Heading hierarchy: h2 section heading above h3 pod headings
    expect(screen.getByRole('heading', { level: 2, name: 'Multi-Project Virtual Masters' })).toBeInTheDocument();

    // Active Lead Baton on MOBAflow
    expect(within(mobaflowPod).getByText('Lead: claude-opus')).toBeInTheDocument();
    expect(within(mobaflowPod).getByText('MOBAflow active goal')).toBeInTheDocument();
    expect(within(mobaflowPod).getByText('Decision: Keep PR-free fast slices')).toBeInTheDocument();

    // Seats ordered P2 -> P1 -> P3 inside semantic list, with honest Idle / Standby — parked labels (no "0 tok")
    const seatList = within(aiswarmxPod).getByRole('list', { name: 'AISwarmX Virtual Master Seats' });
    const seatRows = within(seatList).getAllByTestId(/^seat-row-/);
    expect(seatRows.map((el) => el.getAttribute('data-testid'))).toEqual([
      'seat-row-codex',
      'seat-row-claude-opus',
      'seat-row-antigravity-gemini'
    ]);
    expect(within(aiswarmxPod).getByText('Building')).toBeInTheDocument();
    expect(within(aiswarmxPod).getByText('Idle')).toBeInTheDocument();
    expect(within(aiswarmxPod).getByText('Standby — parked')).toBeInTheDocument();
    expect(screen.queryByText(/0 tok/i)).not.toBeInTheDocument();
    expect(within(aiswarmxPod).getByText('Building 3x3 board · #68')).toBeInTheDocument();
    expect(within(aiswarmxPod).getByText('feat/68-slice3-4-live-dashboard')).toBeInTheDocument();

    // Queued ideas on SentiX
    expect(within(sentixPod).getByText('P1: Add latency sparkline (#88)')).toBeInTheDocument();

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
        name: 'Commit 1111111 in AISwarmX: feat(dashboard): add 3x3 master board (opens in new tab)'
      })
    ).toBeInTheDocument();

    expect(screen.getByText('feat(dashboard): add 3x3 master board')).toBeInTheDocument();
    expect(screen.getByText('fix(trackplan): preserve curve radius')).toBeInTheDocument();
    expect(screen.getByText('perf(ingest): batch ticks')).toBeInTheDocument();

    const filterGroup = screen.getByRole('group', { name: 'Filter 24h shipped commits by project' });
    await user.click(within(filterGroup).getByRole('button', { name: 'SentiX' }));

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
