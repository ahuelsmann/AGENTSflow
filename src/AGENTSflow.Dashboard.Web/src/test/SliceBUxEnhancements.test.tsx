import { FluentProvider } from '@fluentui/react-components';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import { deriveActiveAgentsSummary, resolveActiveSummaryTone } from '../components/ActiveAgentsStrip';
import { GlossaryTooltip } from '../components/GlossaryTooltip';
import { MonitorCards } from '../components/MonitorCards';
import { stateToStatusKey } from '../components/architectureDiagramModel';
import { FlowDeckLogViewer } from '../components/flowdeck/FlowDeckLogViewer';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import type { MonitorInfo } from '../types/dashboard';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow v4.4.0 Slice B — UX-1..UX-6 enhancements', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('UX-1: renders compact theme menu and contextual scope hint across scoped vs global tabs', async () => {
    const user = userEvent.setup();
    stubDashboardFetch();

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    expect(screen.getByRole('combobox', { name: 'Project scope' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Color theme:/i })).toBeInTheDocument();
    expect(screen.getAllByText('Scope: All Projects').length).toBeGreaterThanOrEqual(1);

    await user.click(screen.getByRole('tab', { name: 'Architecture' }));
    expect(
      await screen.findByText(
        /Global view · Project scope applies on Live, Communication & Hygiene/i
      )
    ).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: /^Hygiene/i }));
    expect(screen.queryByText(/Global view · Project scope applies/i)).not.toBeInTheDocument();
  });

  it('UX-2: uses green/ok semantics for Active / Busy and reserves warn/amber for Quota Pause', async () => {
    const snap = createSnapshotFixture();
    const summary = deriveActiveAgentsSummary(snap.monitors);
    expect(resolveActiveSummaryTone(summary)).toBe('ok');
    expect(stateToStatusKey('busy')).toBe('ok');
    expect(stateToStatusKey('standby')).toBe('ok');
    expect(stateToStatusKey('rate_limited')).toBe('warn');
    expect(stateToStatusKey('offline')).toBe('danger');

    stubDashboardFetch(snap);
    render(<App />);
    const activitySection = await screen.findByRole('region', { name: 'Live Agent Activity' });

    const mastersList = within(activitySection).getByRole('list', { name: 'Master Agents' });
    const busyBadge = within(mastersList).getByText('Active').closest('.fui-Badge');
    const liveSummaryBadge = within(activitySection).getByText('2 Live Sub-Agents').closest('.fui-Badge');
    const quotaBadge = within(mastersList).getByText(/Quota Pause/).closest('.fui-Badge');

    expect(busyBadge).toHaveClass('fui-Badge');
    expect(busyBadge?.className).not.toEqual(quotaBadge?.className);
    expect(liveSummaryBadge).toHaveClass('fui-Badge');
    expect(liveSummaryBadge?.className).not.toEqual(quotaBadge?.className);
  });

  it('UX-4 & UX-6: uses 6-slot 3x2 grid with Move here when > 4 monitors exist, and removes passive GlossaryTooltip tabIndex', async () => {
    const user = userEvent.setup();
    const base = createSnapshotFixture();
    const extraMonitor: MonitorInfo = {
      ...base.monitors.monitors[0],
      id: 'extra-monitor',
      displayName: 'Extra Worker',
      state: 'standby'
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={[...base.monitors.monitors, extraMonitor]}
          monitorsSummary={base.monitors.summary}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const section = screen.getByRole('region', { name: 'Live Monitor Status' });
    for (let idx = 0; idx < 6; idx += 1) {
      expect(within(section).getByTestId(`monitor-slot-${idx}`)).toBeInTheDocument();
    }

    await user.click(within(section).getByRole('button', { name: 'Move Extra Worker' }));
    const moveHereBtn = within(section).getByRole('button', { name: 'Move here — grid slot 6' });
    expect(moveHereBtn).toHaveTextContent('Move here');
    expect(within(section).getAllByRole('button', { name: /^Swap here/ }).length).toBeGreaterThanOrEqual(4);

    moveHereBtn.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => {
      expect(
        within(within(section).getByTestId('monitor-slot-5')).getByRole('button', {
          name: 'Move Extra Worker'
        })
      ).toHaveFocus();
    });

    // Passive GlossaryTooltip has no tabIndex, whereas showIcon / iconOnly renders a focusable button
    const { container: glossaryContainer } = render(
      <FluentProvider theme={mobaLightTheme}>
        <div>
          <GlossaryTooltip term="WIP">
            <span>Passive WIP</span>
          </GlossaryTooltip>
          <GlossaryTooltip term="Read-Only" showIcon>
            <span>Icon Chip</span>
          </GlossaryTooltip>
          <GlossaryTooltip term="Triad" iconOnly />
        </div>
      </FluentProvider>
    );
    expect(within(glossaryContainer).getByText('Passive WIP').parentElement).not.toHaveAttribute('tabindex');
    expect(within(glossaryContainer).getByRole('button', { name: /^Read-Only:/ })).toBeInTheDocument();
    expect(within(glossaryContainer).getByRole('button', { name: /^Triad:/ })).toBeInTheDocument();
  });

  it('UX-5: FlowDeckLogViewer renders clear empty state when 0 log sources exist', () => {
    render(
      <FluentProvider theme={mobaLightTheme}>
        <FlowDeckLogViewer sources={[]} embedded />
      </FluentProvider>
    );

    expect(screen.getByRole('status')).toHaveTextContent(/No session log sources matched yet/i);
    expect(screen.queryByText(/Select a discovered session log source/i)).not.toBeInTheDocument();
  });
});
