import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { AgentRoundTable } from '../components/AgentRoundTable';
import { GovernanceMatrixView } from '../components/GovernanceMatrixView';
import {
  ProfileBadge,
  normalizeRoleProfile,
  resolveProfileTone
} from '../components/RoleAndModelIcons';
import { isParticipantActivelyWorking } from '../components/agentRoundTableActivity';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import { createSnapshotFixture } from './fixtures/appTestFixtures';

describe('Issue #96 canonical role names & legacy P1-P4 alias read mapping', () => {
  it('normalizes legacy P1-P4 aliases and canonical names to canonical roles', () => {
    expect(normalizeRoleProfile('P1')).toBe('Architect');
    expect(normalizeRoleProfile('P2')).toBe('Systems');
    expect(normalizeRoleProfile('P3')).toBe('Creative');
    expect(normalizeRoleProfile('P4')).toBe('Builder');
    expect(normalizeRoleProfile('p1')).toBe('Architect');
    expect(normalizeRoleProfile('Architect')).toBe('Architect');
    expect(normalizeRoleProfile('Systems')).toBe('Systems');
    expect(normalizeRoleProfile('Creative')).toBe('Creative');
    expect(normalizeRoleProfile('Builder')).toBe('Builder');

    expect(resolveProfileTone('Architect')).toBe('orange');
    expect(resolveProfileTone('P1')).toBe('orange');
    expect(resolveProfileTone('Systems')).toBe('teal');
    expect(resolveProfileTone('P2')).toBe('teal');
    expect(resolveProfileTone('Creative')).toBe('blue');
    expect(resolveProfileTone('P3')).toBe('blue');
    expect(resolveProfileTone('Builder')).toBe('pink');
    expect(resolveProfileTone('P4')).toBe('pink');
  });

  it('renders canonical role names on ProfileBadge even when given legacy P1-P4 telemetry', () => {
    render(
      <FluentProvider theme={mobaLightTheme}>
        <div>
          <ProfileBadge profile="P1" isDark={false} />
          <ProfileBadge profile="P2" isDark={false} />
          <ProfileBadge profile="P3" isDark={false} />
          <ProfileBadge profile="P4" isDark={false} />
        </div>
      </FluentProvider>
    );

    expect(screen.getByText('Architect')).toBeInTheDocument();
    expect(screen.getByText('Systems')).toBeInTheDocument();
    expect(screen.getByText('Creative')).toBeInTheDocument();
    expect(screen.getByText('Builder')).toBeInTheDocument();
    expect(screen.queryByText('P1')).not.toBeInTheDocument();
    expect(screen.queryByText('P2')).not.toBeInTheDocument();
    expect(screen.queryByText('P3')).not.toBeInTheDocument();
    expect(screen.queryByText('P4')).not.toBeInTheDocument();
  });

  it('matches standing monitors across canonical names and legacy P1-P4 aliases', () => {
    const snap = createSnapshotFixture();
    const monitors = snap.monitors.monitors.map((m) =>
      m.id === 'codex-monitor'
        ? { ...m, state: 'busy' as const, profile: 'Systems' }
        : m.id === 'antigravity-monitor'
          ? { ...m, state: 'busy' as const, profile: 'Creative' }
          : m.id === 'claude-monitor'
            ? { ...m, state: 'busy' as const, profile: 'Architect' }
            : m
    );

    expect(
      isParticipantActivelyWorking(
        {
          agent: 'codex-1',
          tool: 'ChatGPT Codex',
          role: 'Verifier',
          profile: 'P2',
          model: 'GPT-6.2 Sol',
          status: 'Active',
          evidenceSource: 'Live'
        },
        monitors
      )
    ).toBe(true);

    expect(
      isParticipantActivelyWorking(
        {
          agent: 'ag-1',
          tool: 'Antigravity',
          role: 'Reviewer',
          profile: 'Creative',
          model: 'Gemini 4 Carbon',
          status: 'Active',
          evidenceSource: 'Live'
        },
        monitors
      )
    ).toBe(true);

    // Decoupled family staffing: OpenAI running Architect matches busy monitor whose profile is Architect
    const decoupledMonitors = snap.monitors.monitors.map((m) =>
      m.id === 'codex-monitor' ? { ...m, state: 'busy' as const, profile: 'Architect' } : m
    );
    expect(
      isParticipantActivelyWorking(
        {
          agent: 'codex-arch',
          tool: 'ChatGPT Codex',
          role: 'Architect',
          profile: 'P1',
          model: 'GPT-6.2 Sol',
          status: 'Active',
          evidenceSource: 'Live'
        },
        decoupledMonitors
      )
    ).toBe(true);
  });

  it('filters GovernanceMatrixView by canonical role names including legacy P1-P4 rows', () => {
    const snap = createSnapshotFixture();
    render(
      <FluentProvider theme={mobaLightTheme}>
        <GovernanceMatrixView
          governance={snap.governance}
          onlyDrift={false}
          onOnlyDriftChange={() => {}}
          isDark={false}
        />
      </FluentProvider>
    );

    const systemsFilter = screen.getByRole('button', { name: 'Systems' });
    fireEvent.click(systemsFilter);
    expect(screen.getByText(/Swarm Orchestrator/i)).toBeInTheDocument();
    expect(screen.getByText(/Security & Supply Chain/i)).toBeInTheDocument();

    const creativeFilter = screen.getByRole('button', { name: 'Creative' });
    fireEvent.click(creativeFilter);
    expect(screen.getByText(/Swarm Orchestrator/i)).toBeInTheDocument();
    expect(screen.queryByText(/Security & Supply Chain/i)).not.toBeInTheDocument();
  });

  it('deduplicates mixed legacy P4 participant and canonical Builder activeSubAgent in AgentRoundTable', () => {
    const snap = createSnapshotFixture();
    render(
      <FluentProvider theme={mobaLightTheme}>
        <AgentRoundTable
          centerLabel="#96"
          centerSub="Decoupling"
          centerStatus="In progress"
          centerTone="gold"
          participants={[
            {
              agent: 'hydro-96',
              tool: 'Antigravity',
              role: 'Writer',
              profile: 'P4',
              model: 'Gemini 4 Hydrogen',
              status: 'Assigned',
              evidenceSource: 'Kanban Writer'
            }
          ]}
          activeSubAgents={[
            {
              conversationId: 'conv-hydro-96',
              shortId: 'hydro-96',
              model: 'Gemini 4 Hydrogen',
              profile: 'Builder',
              role: 'Builder',
              status: 'Active',
              workspaceId: 'agentsflow',
              issueNumber: 96,
              evidenceSource: 'Antigravity'
            }
          ]}
          monitors={snap.monitors.monitors}
          isDark={false}
        />
      </FluentProvider>
    );

    const table = screen.getByRole('img', { name: 'Round table of 1 Agent for #96' });
    const seats = within(table as unknown as HTMLElement).getAllByRole('button');
    expect(seats).toHaveLength(1);
    expect(seats[0]).toHaveAttribute('data-seat-status', 'active');
    expect(within(table as unknown as HTMLElement).queryByText('P4')).not.toBeInTheDocument();
    expect(within(table as unknown as HTMLElement).getByText('Bld')).toBeInTheDocument();
  });

  it('deduplicates mixed P4 and Builder duplicates inside participants without live telemetry or when terminal', () => {
    const snap = createSnapshotFixture();
    const mixedParticipants = [
      {
        agent: 'hydro-96',
        tool: 'Antigravity',
        role: 'Writer',
        profile: 'P4',
        model: 'Gemini 4 Hydrogen',
        status: 'Assigned',
        evidenceSource: 'Kanban Writer'
      },
      {
        agent: 'hydro-96',
        tool: 'Antigravity',
        role: 'Writer',
        profile: 'Builder',
        model: 'Gemini 4 Hydrogen',
        status: 'Implemented',
        evidenceSource: 'Slice Header'
      }
    ];

    const { rerender } = render(
      <FluentProvider theme={mobaLightTheme}>
        <AgentRoundTable
          centerLabel="#96"
          centerSub="No live telemetry"
          centerStatus="In review"
          centerTone="gold"
          participants={mixedParticipants}
          monitors={snap.monitors.monitors}
          isDark={false}
        />
      </FluentProvider>
    );

    let table = screen.getByRole('img', { name: 'Round table of 1 Agent for #96' });
    let singleSeat = within(table as unknown as HTMLElement).getAllByRole('button');
    expect(singleSeat).toHaveLength(1);
    expect(within(table as unknown as HTMLElement).getByText('Bld')).toBeInTheDocument();
    expect(singleSeat[0].getAttribute('aria-label')).toContain('Implemented');

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <AgentRoundTable
          centerLabel="#96"
          centerSub="Completed"
          centerStatus="Done"
          centerTone="green"
          isTerminal
          participants={mixedParticipants}
          monitors={snap.monitors.monitors}
          isDark={false}
        />
      </FluentProvider>
    );

    table = screen.getByRole('img', { name: 'Round table of 1 Agent for #96' });
    singleSeat = within(table as unknown as HTMLElement).getAllByRole('button');
    expect(singleSeat).toHaveLength(1);
    expect(singleSeat[0].getAttribute('aria-label')).toContain('Implemented');

    // Distinct review roles (Companion PASS vs Final Reviewer Findings) with same agent/profile/model stay separate.
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <AgentRoundTable
          centerLabel="#96"
          centerSub="Distinct review roles"
          centerStatus="Findings"
          centerTone="red"
          participants={[
            {
              agent: 'codex-1',
              tool: 'ChatGPT Codex',
              role: 'Companion Reviewer',
              profile: 'Systems',
              model: 'GPT-6.2 Sol',
              status: 'PASS',
              evidenceSource: 'Companion Review'
            },
            {
              agent: 'codex-1',
              tool: 'ChatGPT Codex',
              role: 'Final Reviewer',
              profile: 'Systems',
              model: 'GPT-6.2 Sol',
              status: 'Findings',
              evidenceSource: 'Final Review'
            }
          ]}
          monitors={snap.monitors.monitors}
          isDark={false}
        />
      </FluentProvider>
    );

    table = screen.getByRole('img', { name: 'Round table of 2 Agents for #96' });
    const twoSeats = within(table as unknown as HTMLElement).getAllByRole('button');
    expect(twoSeats).toHaveLength(2);
    expect(twoSeats.some((s) => (s.getAttribute('aria-label') ?? '').includes('PASS'))).toBe(true);
    expect(twoSeats.some((s) => (s.getAttribute('aria-label') ?? '').includes('Findings'))).toBe(true);
  });
});
