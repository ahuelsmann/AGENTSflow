import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { isParticipantActivelyWorking } from '../components/AgentRoundTable';
import { PipelineCard } from '../components/PipelineCard';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import {
  createSnapshotFixture,
  resetAppTestEnvironment
} from './fixtures/appTestFixtures';

describe('AGENTSflow — Agent Round Table Activity, Geometry & Interaction', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('detects actively working Round Table participants only when live monitor or sub-agent is busy', () => {
    const monitors = createSnapshotFixture().monitors.monitors;
    const codexWriter = {
      agent: 'Codex Writer',
      tool: 'ChatGPT Codex',
      role: 'Writer',
      profile: 'P2',
      model: 'GPT-6.2 Sol',
      status: 'Active',
      evidenceSource: 'GitHub Kanban Assignee'
    };

    expect(isParticipantActivelyWorking(codexWriter, monitors, 'In progress')).toBe(false);

    const busyCodexMonitors = monitors.map((m) =>
      m.id === 'codex-monitor' ? { ...m, state: 'busy' as const } : m
    );
    expect(isParticipantActivelyWorking(codexWriter, busyCodexMonitors, 'In progress')).toBe(true);

    expect(isParticipantActivelyWorking(codexWriter, busyCodexMonitors, 'Merged')).toBe(false);
    expect(
      isParticipantActivelyWorking({ ...codexWriter, status: 'PASS' }, busyCodexMonitors, 'In progress')
    ).toBe(false);
    expect(
      isParticipantActivelyWorking({ ...codexWriter, status: 'Assigned' }, busyCodexMonitors, 'In progress')
    ).toBe(false);

    const agyP1Reviewer = {
      agent: 'Antigravity Opus Reviewer',
      tool: 'Antigravity',
      role: 'Final Reviewer',
      profile: 'P1',
      model: 'Claude Opus 5.5',
      status: 'Active',
      evidenceSource: 'Label'
    };
    const agyP3UiUx = {
      agent: 'Head of UI/UX',
      tool: 'Antigravity',
      role: 'Head of UI/UX',
      profile: 'P3',
      model: 'Gemini 4 Carbon',
      status: 'Active',
      evidenceSource: 'Label'
    };
    expect(isParticipantActivelyWorking(agyP1Reviewer, monitors, 'In review')).toBe(false);
    expect(isParticipantActivelyWorking(agyP3UiUx, monitors, 'In review')).toBe(true);

    const subAgentMonitors = monitors.map((m) =>
      m.id === 'codex-monitor'
        ? { ...m, state: 'standby' as const, activeSubAgentsByModel: { 'gpt-6.2-sol': 1 } }
        : m
    );
    expect(isParticipantActivelyWorking(codexWriter, subAgentMonitors, 'In progress')).toBe(true);

    const onlyBusyGemini = monitors.filter((m) => m.id === 'antigravity-monitor');
    expect(isParticipantActivelyWorking(agyP1Reviewer, onlyBusyGemini, 'In review')).toBe(false);

    const onlyBusyClaudeOpus = monitors.map((m) =>
      m.id === 'claude-monitor' ? { ...m, state: 'busy' as const, activeSubAgentsByModel: null } : m
    );
    const claudeP4Sonnet = {
      agent: 'Claude Sonnet Helper',
      tool: 'Claude Code',
      role: 'Senior Developer',
      profile: 'P4',
      model: 'Claude Sonnet 5.5',
      status: 'Active',
      evidenceSource: 'Subagent'
    };
    expect(isParticipantActivelyWorking(claudeP4Sonnet, onlyBusyClaudeOpus, 'In progress')).toBe(false);
    const busyClaudeWithSonnetSub = onlyBusyClaudeOpus.map((m) =>
      m.id === 'claude-monitor' ? { ...m, activeSubAgentsByModel: { 'claude-sonnet-5-5': 1 } } : m
    );
    expect(isParticipantActivelyWorking(claudeP4Sonnet, busyClaudeWithSonnetSub, 'In progress')).toBe(true);

    expect(isParticipantActivelyWorking(codexWriter, busyCodexMonitors, 'In progress', true)).toBe(false);
  });

  it('renders pulsing halo only on live correlated subagent/live seats and keeps static board writers Assigned', async () => {
    const busySnapshot = createSnapshotFixture();
    busySnapshot.monitors.monitors = busySnapshot.monitors.monitors.map((m) =>
      m.id === 'codex-monitor' ? { ...m, state: 'busy' as const } : m
    );
    busySnapshot.pipeline.activeIssues = [
      {
        number: 47,
        itemKind: 'Issue',
        title: 'Build feature with active Hydrogen Subagent and static Codex Writer',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/47',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P1',
        area: 'UI',
        issueType: 'Feature',
        riskClass: 'M',
        writer: 'Codex',
        lockedAreas: [],
        updatedAtUtc: busySnapshot.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Codex Writer',
            tool: 'ChatGPT Codex',
            role: 'Writer',
            profile: 'P2',
            model: 'GPT-6.2 Sol',
            status: 'Active',
            evidenceSource: 'GitHub Kanban Assignee'
          },
          {
            agent: 'Final Reviewer',
            tool: 'Antigravity',
            role: 'Final Reviewer',
            profile: 'P1',
            model: 'Claude Opus 5.5',
            status: 'Assigned',
            evidenceSource: 'Risk Class M rule'
          }
        ],
        activeSubAgents: [
          {
            conversationId: 'hydrogen-47-live',
            shortId: 'hydrogen-47',
            model: 'Gemini 4 Hydrogen',
            profile: 'P4',
            role: 'Slice Builder',
            status: 'Active',
            workspaceId: 'mobaflow',
            issueNumber: 47,
            evidenceSource: 'Antigravity'
          }
        ],
        boardDriftReason: null
      }
    ];

    const { unmount } = render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={busySnapshot.pipeline}
          monitors={busySnapshot.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    try {
      const liveSubSeat = await screen.findByRole('button', {
        name: /Builder Slice Builder · Gemini 4 Hydrogen · Active · Live working/i
      });
      expect(liveSubSeat).toHaveAttribute('data-live-working', 'true');
      expect(liveSubSeat).toHaveAttribute('data-seat-status', 'active');
      expect(liveSubSeat).toHaveAttribute('aria-pressed', 'false');
      fireEvent.click(liveSubSeat);
      expect(liveSubSeat).toHaveAttribute('aria-pressed', 'true');
      expect(liveSubSeat.querySelector('.roundtable-pulse-halo')).not.toBeNull();
      expect(liveSubSeat.querySelector('.roundtable-pulse-dot')).not.toBeNull();
      const issueSvg = liveSubSeat.closest('svg') as SVGSVGElement;
      expect(issueSvg.querySelectorAll('.roundtable-flow-active[data-flow-active="true"]').length).toBeGreaterThanOrEqual(1);

      const writerSeat = screen.getByRole('button', {
        name: /Systems Writer · GPT-6\.2 Sol · Assigned$/i
      });
      expect(writerSeat).toHaveAttribute('data-live-working', 'false');
      expect(writerSeat).toHaveAttribute('data-seat-status', 'assigned');
      expect(writerSeat.querySelector('.roundtable-pulse-halo')).toBeNull();
      expect(writerSeat.querySelector('.roundtable-pulse-dot')).toBeNull();

      const reviewerSeat = screen.getByRole('button', {
        name: /Architect Final Reviewer · Claude Opus 5\.5 · Assigned/i
      });
      expect(reviewerSeat).toHaveAttribute('data-live-working', 'false');
      expect(reviewerSeat.querySelector('.roundtable-pulse-halo')).toBeNull();
    } finally {
      unmount();
    }

    const standbySnapshot = createSnapshotFixture();
    standbySnapshot.monitors.monitors = standbySnapshot.monitors.monitors.map((m) =>
      m.id === 'codex-monitor' ? { ...m, state: 'standby' as const } : m
    );
    standbySnapshot.pipeline.activeIssues = busySnapshot.pipeline.activeIssues.map((issue) => ({
      ...issue,
      activeSubAgents: []
    }));
    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={standbySnapshot.pipeline}
          monitors={standbySnapshot.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const standbyWriterSeat = await screen.findByRole('button', {
      name: /Systems Writer · GPT-6\.2 Sol · Assigned$/i
    });
    expect(standbyWriterSeat).toHaveAttribute('data-live-working', 'false');
    expect(standbyWriterSeat).toHaveAttribute('data-seat-status', 'assigned');
    expect(standbyWriterSeat.querySelector('.roundtable-pulse-halo')).toBeNull();
    const standbySvg = standbyWriterSeat.closest('svg') as SVGSVGElement;
    expect(standbySvg.querySelectorAll('.roundtable-flow-active')).toHaveLength(0);
  }, 10_000);

  it('animates steering spoke flow when a steering seat is actively working', async () => {
    const snap = createSnapshotFixture();
    snap.monitors.monitors = snap.monitors.monitors.map((m) =>
      m.id === 'claude-monitor' ? { ...m, state: 'busy' as const } : m
    );
    snap.pipeline.activeIssues = [
      {
        number: 58,
        itemKind: 'Issue',
        title: 'Live steering check',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/58',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P1',
        area: 'UI',
        issueType: 'Feature',
        riskClass: 'M',
        writer: 'Claude',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'COO',
            tool: 'Claude Code',
            role: 'Chief Operating Officer (COO)',
            profile: 'P1',
            model: 'Claude Opus 5.5',
            status: 'Active',
            evidenceSource: 'Live'
          }
        ],
        boardDriftReason: null
      }
    ];
    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const cooSeat = await screen.findByRole('button', {
      name: /Architect Chief Operating Officer \(COO\) · Claude Opus 5\.5 · Active · Live working/i
    });
    const svg = cooSeat.closest('svg') as SVGSVGElement;
    const activeLines = svg.querySelectorAll('line.roundtable-flow-active[data-flow-active="true"]');
    expect(activeLines).toHaveLength(1);
  });

  it('renders unclipped Final Reviewer (Quorum) role label in widened AgentRoundTable (SVG_W=1080, CARD_W=340) and compact 0-agent inline bar', async () => {
    const snap = createSnapshotFixture();
    snap.pipeline.activeIssues = [
      {
        number: 61,
        itemKind: 'Issue',
        title: 'Quorum review geometry verification',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/61',
        gitHubState: 'OPEN',
        kanbanStatus: 'In review',
        priority: 'P1',
        area: 'UI',
        issueType: 'Feature',
        riskClass: 'M',
        writer: 'Codex',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Opus Quorum Reviewer',
            tool: 'Antigravity',
            role: 'Final Reviewer (Quorum)',
            profile: 'P1',
            model: 'Orchestrator · Claude Opus 5.5',
            status: 'PASS',
            evidenceSource: 'Kanban Quorum'
          }
        ],
        boardDriftReason: null
      },
      {
        number: 62,
        itemKind: 'Issue',
        title: 'Zero agent inline bar check',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/62',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P2',
        area: 'Docs',
        issueType: 'Task',
        riskClass: 'L',
        writer: null,
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        boardDriftReason: null
      }
    ];

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const quorumTable = await screen.findByRole('img', {
      name: 'Round table of 1 Agent for Issue #61'
    });
    expect(quorumTable.getAttribute('viewBox')).toBe('0 0 1080 128');
    expect(within(quorumTable).getByText('Final Reviewer (Quorum)')).toBeInTheDocument();
    expect(within(quorumTable).getByText('Claude Opus 5.5')).toBeInTheDocument();
    const cardRect = Array.from(quorumTable.querySelectorAll('rect')).find(
      (r) => r.getAttribute('width') === '340' && r.getAttribute('height') === '56'
    );
    expect(cardRect).toBeDefined();

    const emptyBar = screen.getByRole('img', { name: 'Round table of 0 Agents for Issue #62' });
    expect(emptyBar.tagName.toLowerCase()).toBe('div');
    expect(emptyBar.querySelector('svg[viewBox^="0 0 1080"]')).toBeNull();
    expect(within(emptyBar).getByText('0 Agents')).toBeInTheDocument();
    expect(within(emptyBar).getByText('Awaiting Agent Assignment')).toBeInTheDocument();
    expect(within(emptyBar).getByText('· No agent evidence recorded yet')).toBeInTheDocument();
    expect(within(emptyBar).getByText('Class L · In progress')).toBeInTheDocument();
  });

  it('unclips 3-agent Round Table bottom orbit arc (viewBox 0 0 1080 308) and highlights seat without inspector footer bar', async () => {
    const snap = createSnapshotFixture();
    snap.pipeline.activeIssues = [
      {
        number: 73,
        itemKind: 'Issue',
        title: 'Three-seat Round Table bottom arc clipping check',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/73',
        gitHubState: 'OPEN',
        kanbanStatus: 'In review',
        priority: 'P1',
        area: 'UI',
        issueType: 'Bug',
        riskClass: 'L',
        writer: 'Codex',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Codex (GPT-6.2 Sol)',
            tool: 'ChatGPT Codex',
            role: 'Writer',
            profile: 'P2',
            model: 'GPT-6.2 Sol',
            status: 'Implemented',
            evidenceSource: 'Slice Header'
          },
          {
            agent: 'Claude Opus (Claude Opus 5.5)',
            tool: 'Claude Code',
            role: 'Final Reviewer',
            profile: 'P1',
            model: 'Claude Opus 5.5',
            status: 'PASS',
            evidenceSource: 'P1 Final Review'
          },
          {
            agent: 'Antigravity Verifier (Gemini 4 Carbon)',
            tool: 'Antigravity',
            role: 'Cross-Family Verifier',
            profile: 'P3',
            model: 'Gemini 4 Carbon',
            status: 'PASS',
            evidenceSource: 'Cross-Family Check'
          }
        ],
        boardDriftReason: null
      }
    ];

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const roundTableSvg = (await screen.findByRole('img', {
      name: 'Round table of 3 Agents for Issue #73'
    })) as unknown as SVGSVGElement;
    expect(roundTableSvg.getAttribute('viewBox')).toBe('0 0 1080 308');

    const viewBoxParts = (roundTableSvg.getAttribute('viewBox') ?? '').split(' ').map(Number);
    const viewHeight = viewBoxParts[3];
    const orbitGuide = Array.from(roundTableSvg.querySelectorAll('circle')).find(
      (c) => c.getAttribute('r') === '98'
    );
    expect(orbitGuide).toBeDefined();
    const cy = Number(orbitGuide?.getAttribute('cy'));
    const rOrbit = Number(orbitGuide?.getAttribute('r'));
    expect(cy).toBe(192);
    expect(rOrbit).toBe(98);
    expect(viewHeight).toBeGreaterThanOrEqual(cy + rOrbit + 14);

    const writerSeat = within(roundTableSvg as unknown as HTMLElement).getByRole('button', {
      name: /Systems Writer · GPT-6\.2 Sol · Implemented/i
    });
    expect(writerSeat.classList.contains('roundtable-seat')).toBe(true);
    expect(writerSeat).toHaveAttribute('aria-pressed', 'false');

    const seatTitle = writerSeat.querySelector('title');
    expect(seatTitle?.textContent).toBe(
      'Systems · Writer · ChatGPT Codex · GPT-6.2 Sol · Implemented · Evidence: Slice Header'
    );

    fireEvent.mouseEnter(writerSeat);
    expect(writerSeat.querySelector('circle[r="27"]')).not.toBeNull();
    expect(roundTableSvg.parentElement?.children).toHaveLength(1);
    expect(screen.queryByText(/^Evidence:/i)).not.toBeInTheDocument();

    fireEvent.click(writerSeat);
    expect(writerSeat).toHaveAttribute('aria-pressed', 'true');
    expect(writerSeat.querySelector('circle[r="27"]')).not.toBeNull();
    expect(roundTableSvg.parentElement?.children).toHaveLength(1);
    expect(screen.queryByText(/^Evidence:/i)).not.toBeInTheDocument();
  });

  it('downgrades static Kanban board Writers to Assigned when no live subagent is correlated even if standing monitor is busy', async () => {
    const snap = createSnapshotFixture();
    // Global antigravity-monitor (P3 Gemini 4 Carbon) is busy in fixture; neither #81 nor #82 has P3 live session.
    snap.pipeline.activeIssues = [
      {
        number: 81,
        itemKind: 'Issue',
        title: 'Board Writer without live subagent',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/81',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P1',
        area: 'UI',
        issueType: 'Bug',
        riskClass: 'M',
        writer: 'Antigravity (P3 Gemini 4 Carbon)',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Antigravity Writer',
            tool: 'Antigravity',
            role: 'Writer',
            profile: 'P3',
            model: 'Gemini 4 Carbon',
            status: 'Active',
            evidenceSource: 'Kanban Quorum'
          },
          {
            agent: 'Fresh Claude Reviewer',
            tool: 'Claude Code',
            role: 'Final Reviewer (Quorum)',
            profile: 'P1',
            model: 'Claude Opus 5.5',
            status: 'Assigned',
            evidenceSource: 'Kanban Quorum'
          }
        ],
        activeSubAgents: [],
        boardDriftReason: null
      },
      {
        number: 82,
        itemKind: 'Issue',
        title: 'Board Writer with live correlated Hydrogen subagent',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/82',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P1',
        area: 'UI',
        issueType: 'Feature',
        riskClass: 'L',
        writer: 'Antigravity (P3 Gemini 4 Carbon)',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Antigravity Writer',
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
            conversationId: 'live-hydrogen-82',
            shortId: 'hydro-82',
            model: 'Gemini 4 Hydrogen',
            profile: 'P4',
            role: 'Subagent',
            status: 'Active',
            workspaceId: 'agentsflow',
            issueNumber: 82,
            evidenceSource: 'Antigravity'
          }
        ],
        boardDriftReason: null
      }
    ];

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const table81 = await screen.findByRole('img', { name: 'Round table of 2 Agents for Issue #81' });
    const seat81Writer = within(table81 as unknown as HTMLElement).getByRole('button', {
      name: /Creative Writer · Gemini 4 Carbon · Assigned$/i
    });
    expect(seat81Writer).toHaveAttribute('data-live-working', 'false');
    expect(seat81Writer).toHaveAttribute('data-seat-status', 'assigned');
    expect(seat81Writer.querySelector('.roundtable-pulse-dot')).toBeNull();
    expect(within(table81 as unknown as HTMLElement).queryByText('Active')).not.toBeInTheDocument();
    expect(screen.getByText('2 Assigned')).toBeInTheDocument();

    const table82 = screen.getByRole('img', { name: 'Round table of 2 Agents for Issue #82' });
    const seat82Parent = within(table82 as unknown as HTMLElement).getByRole('button', {
      name: /Creative Writer · Gemini 4 Carbon · Assigned$/i
    });
    expect(seat82Parent).toHaveAttribute('data-live-working', 'false');
    expect(seat82Parent).toHaveAttribute('data-seat-status', 'assigned');

    const seat82LiveSub = within(table82 as unknown as HTMLElement).getByRole('button', {
      name: /Builder Subagent · Gemini 4 Hydrogen · Active · Live working/i
    });
    expect(seat82LiveSub).toHaveAttribute('data-live-working', 'true');
    expect(seat82LiveSub).toHaveAttribute('data-seat-status', 'active');
    expect(seat82LiveSub.querySelector('.roundtable-pulse-dot')).not.toBeNull();
    expect(screen.getByText('1 Active')).toBeInTheDocument();
    expect(screen.getByText('1 Assigned')).toBeInTheDocument();
  });
});
