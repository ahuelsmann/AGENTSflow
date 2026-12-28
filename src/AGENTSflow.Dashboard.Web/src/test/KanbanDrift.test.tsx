import { FluentProvider } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { HygieneAndSyncPanel } from '../components/HygieneAndSyncPanel';
import { LiveActiveIssuesCard } from '../components/LiveActiveIssuesCard';
import { ProjectWorkspaceRow } from '../components/ProjectWorkspaceRow';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { KanbanDriftFinding, WorkspaceProjectPodInfo } from '../types/dashboard';
import { createSnapshotFixture, stubDashboardFetch } from './fixtures/appTestFixtures';

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const SAMPLE_DRIFT: KanbanDriftFinding[] = [
  {
    workspaceId: 'agentsflow',
    projectDisplayName: 'AGENTSflow',
    issueNumber: 103,
    branchName: 'feat/issue-103-kanban-drift',
    worktreeName: 'feat-issue-103-kanban-drift',
    currentKanbanStatus: null,
    reason: 'Missing from GitHub Kanban board',
    boardUrl: 'https://github.com/users/example/projects/2'
  },
  {
    workspaceId: 'agentsflow',
    projectDisplayName: 'AGENTSflow',
    issueNumber: 94,
    branchName: 'perf/issue-94-cache',
    worktreeName: 'perf-issue-94-cache',
    currentKanbanStatus: 'Ready',
    reason: "Kanban status is 'Ready' instead of 'In progress' / 'In review'",
    boardUrl: 'https://github.com/users/example/projects/2'
  }
];

describe('Kanban Drift UI (#103)', () => {
  it('renders Kanban-Drift banner with board link in LiveActiveIssuesCard when drift > 0', () => {
    const snap = createSnapshotFixture();
    const pipeline = {
      ...snap.pipeline,
      kanbanDrift: SAMPLE_DRIFT,
      kanbanDriftCount: SAMPLE_DRIFT.length
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <LiveActiveIssuesCard pipeline={pipeline} nowMs={Date.now()} isDark={false} />
      </FluentProvider>
    );

    const banner = screen.getByTestId('kanban-drift-banner');
    expect(banner).toHaveTextContent('2 lokale Issue-Branches fehlen/driften im Kanban');
    expect(banner).toHaveTextContent('#103 (Missing)');
    expect(banner).toHaveTextContent('#94 (Ready)');
    const boardLink = screen.getByRole('link', { name: /GitHub Kanban öffnen/i });
    expect(boardLink).toHaveAttribute('href', 'https://github.com/users/example/projects/2');
  });

  it('hides Kanban-Drift banner in LiveActiveIssuesCard when drift is 0', () => {
    const snap = createSnapshotFixture();
    const pipeline = { ...snap.pipeline, kanbanDrift: [], kanbanDriftCount: 0 };

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <LiveActiveIssuesCard pipeline={pipeline} nowMs={Date.now()} isDark={true} />
      </FluentProvider>
    );

    expect(screen.queryByTestId('kanban-drift-banner')).not.toBeInTheDocument();
  });

  it('renders Kanban-Drift badge on affected project pod in ProjectWorkspaceRow', () => {
    const pod: WorkspaceProjectPodInfo = {
      workspaceId: 'agentsflow',
      displayName: 'AGENTSflow',
      gitHubRepository: 'example/agentsflow',
      repoAvailable: true,
      headShort: 'abc1234',
      headSubject: 'feat: sync',
      headCommittedAtUtc: new Date().toISOString(),
      activeGoal: 'Ship #103',
      currentSlice: null,
      leadAgent: null,
      isLeadActive: false,
      decisions: [],
      seats: [],
      activeWorktrees: [],
      activeLockCount: 0,
      queuedIdeaCount: 0,
      queuedIdeas: [],
      kanbanDrift: SAMPLE_DRIFT,
      kanbanDriftCount: 2
    };

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <ProjectWorkspaceRow
          pod={pod}
          isSelected={false}
          isDragging={false}
          isMoving={false}
          onToggleMove={() => {}}
          onDragStart={() => {}}
          onDragEnd={() => {}}
        />
      </FluentProvider>
    );

    const badge = screen.getByTestId('kanban-drift-badge-agentsflow');
    expect(badge).toHaveTextContent('Kanban Drift: 2');
    const link = screen.getByRole('link', { name: /2 Kanban Drift in AGENTSflow/i });
    expect(link).toHaveAttribute('href', 'https://github.com/users/example/projects/2');
  });

  it('renders detailed Kanban-Drift findings in HygieneAndSyncPanel and In Sync when empty', async () => {
    const snap = createSnapshotFixture();
    stubDashboardFetch(snap);
    const hygieneWithDrift = {
      ...snap.hygiene,
      kanbanDrift: SAMPLE_DRIFT,
      kanbanDriftCount: SAMPLE_DRIFT.length
    };

    const { rerender } = render(
      <FluentProvider theme={mobaLightTheme}>
        <HygieneAndSyncPanel
          governance={snap.governance}
          hygiene={hygieneWithDrift}
          onOpenMatrixSync={() => {}}
        />
      </FluentProvider>
    );

    await screen.findByText(/No verification evidence manifests found/i);
    const card = screen.getByTestId('hygiene-kanban-drift-card');
    expect(card).toHaveTextContent('2 Drift');
    expect(screen.getByTestId('kanban-drift-row-103')).toHaveTextContent('feat/issue-103-kanban-drift');
    expect(screen.getByTestId('kanban-drift-row-103')).toHaveTextContent('Missing');
    expect(screen.getByTestId('kanban-drift-row-94')).toHaveTextContent('Ready');

    rerender(
      <FluentProvider theme={mobaDarkTheme}>
        <HygieneAndSyncPanel
          governance={snap.governance}
          hygiene={{ ...snap.hygiene, kanbanDrift: [], kanbanDriftCount: 0 }}
          onOpenMatrixSync={() => {}}
        />
      </FluentProvider>
    );

    expect(screen.getByTestId('hygiene-kanban-drift-card')).toHaveTextContent('In Sync');
    expect(screen.getByTestId('hygiene-kanban-drift-card')).toHaveTextContent(
      'All active local issue worktrees are synced with GitHub Kanban.'
    );
  });
});
