import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { LiveActiveIssuesCard } from '../components/LiveActiveIssuesCard';
import { LiveStoppedRuns } from '../components/LiveStoppedRuns';
import { MobileCompanionView } from '../components/MobileCompanionView';
import { findStoppedRuns } from '../components/stoppedRuns';
import type { SourceHealth, WorkflowRunInfo } from '../types/dashboard';
import { createSnapshotFixture } from './fixtures/appTestFixtures';

const NOW = Date.parse('2026-12-23T19:36:00Z');
const OK: SourceHealth = { status: 'ok', updatedAtUtc: '2026-12-23T19:36:00Z', fromCache: false };

function run(overrides: Partial<WorkflowRunInfo> = {}): WorkflowRunInfo {
  return {
    databaseId: 1,
    workflowId: 100,
    repository: 'ahuelsmann/Civitas',
    workflowName: 'Quality',
    displayTitle: 'Quality',
    headBranch: 'feat/issue-88',
    status: 'completed',
    conclusion: 'cancelled',
    url: 'https://github.com/ahuelsmann/Civitas/actions/runs/1',
    createdAtUtc: '2026-12-23T09:31:00Z',
    updatedAtUtc: '2026-12-23T10:36:00Z',
    ...overrides
  };
}
const later = { databaseId: 2, createdAtUtc: '2026-12-23T12:00:00Z' };

function show(runs: WorkflowRunInfo[], source: SourceHealth | null = OK) {
  return render(
    <FluentProvider>
      <LiveStoppedRuns runs={runs} source={source} nowMs={NOW} />
    </FluentProvider>
  );
}

describe('findStoppedRuns', () => {
  it.each([
    ['failure', 'failed'],
    ['startup_failure', 'could not start'],
    ['timed_out', 'time limit reached'],
    ['cancelled', 'cancelled'],
    ['action_required', 'waiting for approval'],
    ['stale', 'unknown result'],
    [null, 'unknown result']
  ])('reports %s as "%s"', (conclusion, outcome) => {
    expect(findStoppedRuns([run({ conclusion })]).map((s) => s.outcome)).toEqual([outcome]);
  });

  it.each(['success', 'skipped', 'neutral'])('ignores %s', (conclusion) => {
    expect(findStoppedRuns([run({ conclusion })])).toEqual([]);
  });

  it.each([
    { status: 'in_progress', conclusion: null },
    { status: 'queued', conclusion: null },
    { status: 'completed', conclusion: 'success' }
  ])('drops a failure once a newer run is $status', (newer) => {
    const newest = run({ ...later, ...newer });
    expect(findStoppedRuns([run(), newest])).toEqual([]);
    expect(findStoppedRuns([newest, run()])).toEqual([]);
  });

  it.each([{ workflowId: null }, { workflowId: undefined }, { headBranch: '' }])(
    'does not let a newer green run hide a failure when the identity is missing: %o',
    (missing) => {
      const green = run({ ...later, conclusion: 'success', ...missing });
      expect(findStoppedRuns([run(missing), green]).map((s) => s.run.databaseId)).toEqual([1]);
    }
  );

  it.each(['success', null])('does not call a run ended while its state is unknown (%s)', (conclusion) => {
    expect(findStoppedRuns([run({ status: 'unknown', conclusion })]).map((s) => s.outcome)).toEqual([
      'unknown state'
    ]);
  });

  it('drops a failure when the same run is started again', () => {
    const rerun = run({ status: 'in_progress', conclusion: null, updatedAtUtc: '2026-12-23T19:43:00Z' });
    expect(findStoppedRuns([rerun])).toEqual([]);
    expect(findStoppedRuns([run(), rerun])).toEqual([]);
    expect(findStoppedRuns([rerun, run()])).toEqual([]);
  });

  it('reports a rerun that fails again', () => {
    const failedAgain = run({ conclusion: 'failure', updatedAtUtc: '2026-12-23T20:43:00Z' });
    expect(findStoppedRuns([run(), failedAgain]).map((s) => s.run)).toEqual([failedAgain]);
  });

  it('reports a failure that follows a green run', () => {
    const failed = run({ ...later, conclusion: 'failure' });
    expect(findStoppedRuns([run({ conclusion: 'success' }), failed]).map((s) => s.run)).toEqual([failed]);
  });

  it.each([
    { headBranch: 'feat/other' },
    { headBranch: 'FEAT/issue-88' },
    { workflowId: 200 },
    { repository: 'ahuelsmann/MOBAflow' }
  ])('keeps a failure when the newer green run belongs elsewhere: %o', (elsewhere) => {
    const stopped = findStoppedRuns([run(), run({ ...later, conclusion: 'success', ...elsewhere })]);
    expect(stopped.map((s) => s.run.databaseId)).toEqual([1]);
  });
});

describe('LiveStoppedRuns', () => {
  it('shows project, reason, branch, age and an accessible link', () => {
    show([run()]);
    const region = screen.getByRole('region', { name: 'Stopped automated checks' });
    const row = within(region).getByRole('listitem');
    expect(row).toHaveTextContent('Civitas');
    expect(row).toHaveTextContent('Quality cancelled');
    expect(row).toHaveTextContent('branch feat/issue-88');
    expect(row).toHaveTextContent('9h ago');
    expect(region).toHaveTextContent('Covers only the 5 newest check runs per project.');
    expect(within(row).getByRole('link', { name: /View details: Civitas, Quality cancelled, branch feat\/issue-88/ }))
      .toHaveAttribute('href', run().url);
  });

  it('offers no link for an unsafe address', () => {
    show([run({ url: 'javascript:alert(1)' })]);
    expect(screen.queryByRole('link')).toBeNull();
  });

  it('stays hidden when all is well', () => {
    show([run({ conclusion: 'success' })]);
    expect(screen.queryByRole('region')).toBeNull();
  });

  it.each([null, { ...OK, status: 'unavailable' as const }])('says when results are missing', (source) => {
    show([], source);
    expect(screen.getByRole('region')).toHaveTextContent('Check results could not be loaded');
  });

  it.each([{ ...OK, status: 'degraded' as const }, { ...OK, fromCache: true }])(
    'says when results may be old',
    (source) => {
      show([run()], source);
      expect(screen.getByRole('listitem')).toBeInTheDocument();
      expect(screen.getByRole('region')).toHaveTextContent('Some check results may be missing or out of date.');
    }
  );

  it('shows every loaded stopped run with its link', () => {
    const runs = Array.from({ length: 7 }, (_, i) =>
      run({ databaseId: i + 1, repository: `ahuelsmann/${i < 4 ? 'Civitas' : 'MOBAflow'}`, headBranch: `feat/${i}` })
    );
    show(runs);
    expect(screen.getAllByRole('link')).toHaveLength(7);
  });

  it('is part of the Live view', () => {
    const pipeline = createSnapshotFixture().pipeline;
    pipeline.workflowRuns = [run()];
    render(
      <FluentProvider>
        <LiveActiveIssuesCard pipeline={pipeline} nowMs={NOW} isDark={false} />
      </FluentProvider>
    );
    expect(screen.getByRole('region', { name: 'Stopped automated checks' })).toHaveTextContent('Quality cancelled');
    expect(screen.getByRole('heading', { name: 'Stopped automated checks', level: 3 })).toBeInTheDocument();
  });

  it('follows the project filter above the list', () => {
    const pipeline = createSnapshotFixture().pipeline;
    pipeline.workflowRuns = [
      run({ workspaceId: 'civitas', projectDisplayName: 'Civitas' }),
      run({ databaseId: 2, repository: 'ahuelsmann/MOBAflow', workspaceId: 'mobaflow', projectDisplayName: 'MOBAflow' })
    ];
    render(
      <FluentProvider>
        <LiveActiveIssuesCard pipeline={pipeline} nowMs={NOW} isDark={false} />
      </FluentProvider>
    );
    const region = screen.getByRole('region', { name: 'Stopped automated checks' });
    expect(within(region).getAllByRole('listitem')).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: /^MOBAflow \(/ }));
    expect(within(region).getByRole('listitem')).toHaveTextContent('MOBAflow');
  });

  it('is part of the phone view', () => {
    const snapshot = createSnapshotFixture();
    snapshot.pipeline.workflowRuns = [run()];
    const ignore = () => {};
    render(
      <FluentProvider>
        <MobileCompanionView
          snapshot={snapshot}
          loading={false}
          refreshing={false}
          apiError={null}
          themePreference="light"
          onThemeChange={ignore}
          isDark={false}
          selectedWorkspace="all"
          onWorkspaceChange={ignore}
          nowMs={NOW}
          liveConnectionState="live"
          onRefresh={ignore}
          onSwitchToDesktop={ignore}
        />
      </FluentProvider>
    );
    expect(screen.getByRole('region', { name: 'Stopped automated checks' })).toHaveTextContent('Quality cancelled');
    expect(screen.getByRole('heading', { name: 'Stopped automated checks', level: 2 })).toBeInTheDocument();
  });
});
