import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { PipelineCard } from '../components/PipelineCard';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import { createSnapshotFixture, resetAppTestEnvironment } from './fixtures/appTestFixtures';

describe('AGENTSflow — Live Subagent-to-Issue Card Correlation (#78)', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders multiple same-model correlated active subagents alongside same-model parent without collapsing', () => {
    const snap = createSnapshotFixture();
    const issueCard = {
      ...snap.pipeline.activeIssues![0],
      number: 78,
      itemKind: 'Issue' as const,
      title: 'Live Swarm Telemetry & Subagent-to-Issue Correlation',
      gitHubState: 'OPEN',
      kanbanStatus: 'In progress',
      writer: 'P4',
      workspaceId: 'agentsflow',
      projectDisplayName: 'AGENTSflow',
      participants: [
        {
          agent: 'Parent P4 Worker',
          tool: 'Antigravity',
          role: 'Lead Writer',
          profile: 'P4',
          model: 'Gemini 4 Hydrogen',
          status: 'Active',
          evidenceSource: 'Kanban Writer'
        }
      ],
      activeSubAgents: [
        {
          conversationId: 'bd63d54a-40e1-4253-bfcd-c7bc0a091e74',
          shortId: 'bd63d54a',
          model: 'Gemini 4 Hydrogen',
          profile: 'P4',
          role: 'Telemetry Engineer',
          status: 'Active',
          workspaceId: 'agentsflow',
          issueNumber: 78,
          evidenceSource: 'Antigravity + Worktree + SwarmBus Lock'
        },
        {
          conversationId: 'a19f0011-2233-4455-6677-8899aabbccdd',
          shortId: 'a19f0011',
          model: 'Gemini 4 Hydrogen',
          profile: 'P4',
          role: 'Hook Verification Engineer',
          status: 'Active',
          workspaceId: 'agentsflow',
          issueNumber: 78,
          evidenceSource: 'Antigravity'
        }
      ]
    };

    const pipeline = {
      ...snap.pipeline,
      activeIssues: [issueCard]
    };

    const { rerender } = render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const subagentList = screen.getByRole('list', { name: 'Live active subagents' });
    expect(within(subagentList).getAllByText('Gemini 4 Hydrogen · Active')).toHaveLength(2);
    expect(within(subagentList).getAllByText('P4')).toHaveLength(2);
    expect(within(subagentList).getByText('bd63d54a')).toBeInTheDocument();
    expect(within(subagentList).getByText('a19f0011')).toBeInTheDocument();
    const roundTable = screen.getByRole('img', { name: 'Round table of 3 Agents for Issue #78' });
    expect(roundTable).toBeInTheDocument();
    expect(
      within(roundTable as unknown as HTMLElement).getByRole('button', {
        name: /P4 Lead Writer · Gemini 4 Hydrogen · Assigned$/i
      })
    ).toHaveAttribute('data-seat-status', 'assigned');
    expect(
      within(roundTable as unknown as HTMLElement).getByRole('button', {
        name: /P4 Telemetry Engineer · Gemini 4 Hydrogen · Active · Live working/i
      })
    ).toHaveAttribute('data-seat-status', 'active');
    expect(screen.getByText('2 Active')).toBeInTheDocument();
    expect(screen.getByText('1 Assigned')).toBeInTheDocument();

    rerender(
      <FluentProvider theme={mobaDarkTheme}>
        <PipelineCard
          pipeline={pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={true}
        />
      </FluentProvider>
    );

    expect(screen.getAllByText('Gemini 4 Hydrogen · Active')).toHaveLength(2);
  });

  it('does not render active subagent badges or live Round Table seats on closed issues', () => {
    const snap = createSnapshotFixture();
    const closedIssue = {
      ...snap.pipeline.activeIssues![0],
      number: 99,
      itemKind: 'Issue' as const,
      title: 'Already Closed Issue',
      gitHubState: 'CLOSED',
      kanbanStatus: 'In review',
      participants: [
        {
          agent: 'Closed Board Writer',
          tool: 'Antigravity',
          role: 'Writer',
          profile: 'P3',
          model: 'Gemini 4 Carbon',
          status: 'Active',
          evidenceSource: 'Kanban Writer'
        }
      ],
      activeSubAgents: [
        {
          conversationId: 'stale-99',
          shortId: 'stale-99',
          model: 'Gemini 4 Hydrogen',
          profile: 'P4',
          role: 'Stale Subagent',
          status: 'Active',
          workspaceId: 'agentsflow',
          issueNumber: 99,
          evidenceSource: 'Antigravity'
        }
      ]
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={{ ...snap.pipeline, activeIssues: [closedIssue] }}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(screen.queryByRole('list', { name: 'Live active subagents' })).not.toBeInTheDocument();
    const closedTable = screen.getByRole('img', { name: 'Round table of 1 Agent for Issue #99' });
    expect(closedTable.querySelector('[data-live-working="true"]')).toBeNull();
    expect(closedTable.querySelector('.roundtable-pulse-dot')).toBeNull();
    expect(closedTable.querySelector('.roundtable-pulse-halo')).toBeNull();
    expect(screen.queryByText(/^\d+ Active$/)).not.toBeInTheDocument();
    expect(
      within(closedTable as unknown as HTMLElement).getByRole('button', {
        name: /P3 Writer · Gemini 4 Carbon · Assigned$/i
      })
    ).toHaveAttribute('data-seat-status', 'assigned');
  });

  it('promotes an Assigned seat to Active when a matching live correlated session shares its agent, profile, and model', () => {
    const snap = createSnapshotFixture();
    const issueWithMatchingSession = {
      ...snap.pipeline.activeIssues![0],
      number: 100,
      itemKind: 'Issue' as const,
      title: 'Matching Live Session Promotion',
      gitHubState: 'OPEN',
      kanbanStatus: 'In progress',
      participants: [
        {
          agent: 'codex-100',
          tool: 'ChatGPT Codex',
          role: 'Writer',
          profile: 'P2',
          model: 'GPT-6.2 Sol',
          status: 'Assigned',
          evidenceSource: 'Kanban Writer'
        }
      ],
      activeSubAgents: [
        {
          conversationId: 'session:agentsflow:codex-100',
          shortId: 'codex-100',
          model: 'GPT-6.2 Sol',
          profile: 'P2',
          role: 'Implementing #100',
          status: 'Active',
          workspaceId: 'agentsflow',
          issueNumber: 100,
          evidenceSource: 'SwarmBus Session'
        }
      ]
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={{ ...snap.pipeline, activeIssues: [issueWithMatchingSession] }}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const table = screen.getByRole('img', { name: 'Round table of 1 Agent for Issue #100' });
    const promotedSeat = within(table as unknown as HTMLElement).getByRole('button', {
      name: /P2 Writer · GPT-6\.2 Sol · Active · Live working/i
    });
    expect(promotedSeat).toHaveAttribute('data-live-working', 'true');
    expect(promotedSeat).toHaveAttribute('data-seat-status', 'active');
    expect(screen.getByText('1 Active')).toBeInTheDocument();
    expect(screen.queryByText(/^\d+ Assigned$/)).not.toBeInTheDocument();
  });
});
