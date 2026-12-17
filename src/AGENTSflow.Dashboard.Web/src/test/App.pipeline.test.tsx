import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import { MainLandingTickerCard, rankPullRequestsForMain } from '../components/MainLandingTickerCard';
import { PipelineCard } from '../components/PipelineCard';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow — Pipeline, Main Landing Queue & CI Workflow Runs', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it(
    'displays explicit BLOCKED reason banner directly under blocked PRs',
    async () => {
      const user = userEvent.setup();
      const blockedSnapshot = createSnapshotFixture();
      blockedSnapshot.pipeline.pullRequests = [
        {
          ...blockedSnapshot.pipeline.pullRequests[0],
          number: 501,
          title: 'ci(quality): enforce C# whitespace gate (RF-10 slice 3)',
          mergeState: 'BLOCKED',
          ciStatus: 'pending',
          sonarStatus: 'pass',
          projectStatus: 'In review',
          mergeBlockReasons: [
            'Draft PR (not yet marked Ready for review)',
            '2 checks running: Windows desktop build, Backend mutation testing'
          ]
        }
      ];
      stubDashboardFetch(blockedSnapshot);

      render(<App />);
      await user.click(await screen.findByRole('button', { name: /Open PRs \(1\)/i }));
      expect(await screen.findByText('BLOCKED')).toBeInTheDocument();
      expect(screen.getByText('Kanban: In review')).toBeInTheDocument();
      const blockedLabel = screen.getByText('Blocked reason:');
      expect(blockedLabel).toBeInTheDocument();
      expect(blockedLabel.parentElement).toHaveTextContent(
        /Draft PR \(not yet marked Ready for review\).*2 checks running/
      );
    },
    10_000
  );

  it(
    'displays Open Issues by default in workflow order (Ready -> In progress -> In review) with Round Table everywhere',
    async () => {
      stubDashboardFetch();

      render(<App />);
      await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

      const issuesSection = screen.getByRole('region', { name: 'Active Issues' });
      expect(within(issuesSection).getByRole('heading', { name: 'Active Issues' })).toBeInTheDocument();
      expect(within(issuesSection).getByText('3 In Progress')).toBeInTheDocument();
      expect(within(issuesSection).getByText('1 In Review')).toBeInTheDocument();

      expect(screen.getByRole('link', { name: /Open GitHub Kanban/i })).toHaveAttribute(
        'href',
        'https://github.com/users/ahuelsmann/projects/1'
      );

      expect(
        screen.getByText('ci(quality): enforce C# whitespace gate (RF-10 slice 3)')
      ).toBeInTheDocument();
      expect(screen.getByText('RF-10: Formatting baseline and gate')).toBeInTheDocument();
      expect(screen.getAllByText('PR #501').length).toBeGreaterThanOrEqual(1);
      expect(
        screen.getByText('Quality and refactoring programme: RF-01 through RF-18')
      ).toBeInTheDocument();
      expect(screen.queryByText('No PR yet')).not.toBeInTheDocument();

      expect(screen.getAllByText('COO (Claude)').length).toBeGreaterThanOrEqual(1);
      expect(screen.getAllByText('Awaiting Agent Assignment').length).toBeGreaterThanOrEqual(1);

      expect(
        screen.getByText('ci: keep documentation consistent within each pull request')
      ).toBeInTheDocument();
      expect(screen.getByText(/Closed on GitHub — move to Done on Kanban/)).toBeInTheDocument();
    },
    10_000
  );

  it('omits redundant Writer pill when issue has Round Table participants and normalizes Kanban Argon model to Neon', async () => {
    const snap = createSnapshotFixture();
    snap.pipeline.activeIssues![2].writer = 'REDUNDANT_MULTI_AGENT_WRITER_TEXT';
    snap.pipeline.activeIssues![2].participants = [
      {
        agent: 'Antigravity Specialist',
        tool: 'Antigravity',
        role: 'UI/UX & Docs Swarm',
        profile: 'P3',
        model: 'Gemini 4 Argon',
        status: 'Assigned',
        evidenceSource: 'Kanban Quorum'
      }
    ];
    stubDashboardFetch(snap);

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const issuesSection = screen.getByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByRole('heading', { name: 'Active Issues' })).toBeInTheDocument();
    expect(
      within(issuesSection).queryByText(/REDUNDANT_MULTI_AGENT_WRITER_TEXT/)
    ).not.toBeInTheDocument();
    expect(within(issuesSection).getAllByText('COO (Claude)').length).toBeGreaterThanOrEqual(1);
    expect(within(issuesSection).getByText('Gemini 4 Neon')).toBeInTheDocument();
  });

  it('renders Main Landing Queue in exact arrival order with Just landed on main strip', async () => {
    const base = createSnapshotFixture();
    const templatePr = base.pipeline.pullRequests[0]!;
    const nowIso = new Date().toISOString();
    const customPayload = createSnapshotFixture({
      pipeline: {
        ...base.pipeline,
        pullRequests: [
          {
            ...templatePr,
            number: 544,
            title: 'ci: scope Stryker lanes (#539)',
            isDraft: true,
            autoMergeEnabled: false,
            mergeState: 'CLEAN',
            ciStatus: 'pending',
            sonarStatus: 'pending',
            linkedIssues: [{ number: 539, url: 'https://github.com/ahuelsmann/MOBAflow/issues/539' }],
            updatedAtUtc: nowIso
          },
          {
            ...templatePr,
            number: 540,
            title: 'docs: HelpTopics drift (#510 S1)',
            isDraft: false,
            autoMergeEnabled: true,
            mergeState: 'CLEAN',
            ciStatus: 'pass',
            sonarStatus: 'pass',
            linkedIssues: [{ number: 510, url: 'https://github.com/ahuelsmann/MOBAflow/issues/510' }],
            updatedAtUtc: nowIso
          },
          {
            ...templatePr,
            number: 541,
            title: 'feat: MOBAdemo shell (#430 slice 7)',
            isDraft: false,
            autoMergeEnabled: false,
            mergeState: 'CLEAN',
            ciStatus: 'pass',
            sonarStatus: 'pass',
            linkedIssues: [{ number: 430, url: 'https://github.com/ahuelsmann/MOBAflow/issues/430' }],
            updatedAtUtc: nowIso
          }
        ],
        recentlyMerged: [
          {
            ...templatePr,
            number: 537,
            title: 'feat(ci): MOBAdemo CI job (#430 slice 4)',
            state: 'MERGED',
            stateLabel: 'Merged',
            isDraft: false,
            mergedAtUtc: nowIso,
            updatedAtUtc: nowIso
          }
        ]
      }
    });

    const ranked = rankPullRequestsForMain(customPayload.pipeline.pullRequests);
    expect(ranked.map((r) => r.pr.number)).toEqual([540, 541, 544]);
    expect(ranked.map((r) => r.stageLabel)).toEqual([
      'Auto-Merge · Ready',
      'Ready · Checks Green',
      'CI / Review Running'
    ]);

    render(
      <FluentProvider theme={mobaLightTheme}>
        <MainLandingTickerCard
          pipeline={customPayload.pipeline}
          nowMs={Date.now()}
          scope={{ id: 'all', label: 'All Projects' }}
        />
      </FluentProvider>
    );

    const queueCard = await screen.findByLabelText('Main Landing Queue');
    expect(within(queueCard).getByText('3 Approaching main')).toBeInTheDocument();
    expect(within(queueCard).getByText('1 Landed')).toBeInTheDocument();

    const orderedList = within(queueCard).getByRole('list', { name: 'Features approaching main' });
    const rows = within(orderedList).getAllByRole('listitem');
    expect(rows).toHaveLength(3);
    expect(rows[0]).toHaveTextContent('#1');
    expect(rows[0]).toHaveTextContent('PR #540');
    expect(rows[0]).toHaveTextContent('Auto-Merge · Ready');
    expect(rows[1]).toHaveTextContent('#2');
    expect(rows[1]).toHaveTextContent('PR #541');
    expect(rows[2]).toHaveTextContent('#3');
    expect(rows[2]).toHaveTextContent('PR #544');

    const landedStrip = within(queueCard).getByLabelText('Just landed on main');
    expect(within(landedStrip).getByText('PR #537')).toBeInTheDocument();
  });

  it('renders static Open Issues badge without toggle buttons when pullRequests is empty', async () => {
    const snap = createSnapshotFixture();
    snap.pipeline.pullRequests = [];
    stubDashboardFetch(snap);

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    const issuesSection = screen.getByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByRole('heading', { name: 'Active Issues' })).toBeInTheDocument();
    expect(within(issuesSection).queryByRole('button', { name: /Open PRs/i })).not.toBeInTheDocument();
    expect(within(issuesSection).getByRole('button', { name: /Active \(4\)/i })).toBeInTheDocument();
  });

  it('renders live CI workflow runs strip across monitored repositories', async () => {
    const snapshot = createSnapshotFixture();
    snapshot.pipeline.workflowRuns = [
      {
        databaseId: 7001,
        repository: 'ahuelsmann/MONEYflow',
        workflowName: 'MONEYflow Linux CI',
        displayTitle: 'feat: decision swarm T-10',
        headBranch: 'feat/phase3-decision-swarm',
        status: 'in_progress',
        conclusion: null,
        url: 'https://github.com/ahuelsmann/MONEYflow/actions/runs/7001',
        createdAtUtc: snapshot.generatedAtUtc,
        updatedAtUtc: snapshot.generatedAtUtc
      },
      {
        databaseId: 7002,
        repository: 'ahuelsmann/MOBAflow',
        workflowName: 'WinUI Build & Tests',
        displayTitle: 'fix: TrackPlanPage automation',
        headBranch: 'main',
        status: 'completed',
        conclusion: 'success',
        url: 'https://github.com/ahuelsmann/MOBAflow/actions/runs/7002',
        createdAtUtc: snapshot.generatedAtUtc,
        updatedAtUtc: snapshot.generatedAtUtc
      }
    ];

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snapshot.pipeline}
          monitors={snapshot.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const strip = await screen.findByRole('region', { name: /Running and Recent CI Pipelines/i });
    expect(strip).toHaveTextContent('1 running');
    expect(strip).toHaveTextContent('MONEYflow');
    expect(strip).toHaveTextContent('MONEYflow Linux CI');
    expect(strip).toHaveTextContent('MOBAflow');
    expect(strip).toHaveTextContent('WinUI Build & Tests');
  });

  it('merges In progress and In review into one active group, hides Ready backlog, and shows inline PR title on LinkedPullRequestPill', async () => {
    const snap = createSnapshotFixture();
    const makeReadyIssue = (num: number) => ({
      number: num,
      itemKind: 'Issue' as const,
      title: `Ready backlog slice #${num}`,
      url: `https://github.com/ahuelsmann/MOBAflow/issues/${num}`,
      gitHubState: 'OPEN',
      kanbanStatus: 'Ready',
      priority: 'P2',
      area: 'Core',
      issueType: 'Feature',
      riskClass: 'M',
      writer: null,
      lockedAreas: [],
      updatedAtUtc: snap.generatedAtUtc,
      linkedPullRequests: [],
      linkedIssues: [],
      participants: [],
      boardDriftReason: null
    });

    snap.pipeline.activeIssues = [
      ...snap.pipeline.activeIssues!,
      makeReadyIssue(601),
      makeReadyIssue(602)
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByText('3 In Progress')).toBeInTheDocument();
    expect(within(issuesSection).getByText('1 In Review')).toBeInTheDocument();
    expect(within(issuesSection).getByRole('button', { name: 'Planned / Backlog (2)' })).toBeInTheDocument();

    expect(within(issuesSection).queryByText('Ready backlog slice #601')).not.toBeInTheDocument();

    expect(
      within(issuesSection).getByText(
        '· ci(quality): enforce C# whitespace gate (RF-10 slice 3)'
      )
    ).toBeInTheDocument();
  });
});
