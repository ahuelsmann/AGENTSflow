import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import { MonitorCards } from '../components/MonitorCards';
import { OnDemandSpecialistsStrip } from '../components/OnDemandSpecialistsStrip';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { OnDemandSpecialistStatus, TeamPersonaInfo } from '../types/dashboard';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

const SAMPLE_PERSONAS: TeamPersonaInfo[] = [
  {
    seatKey: 'codex',
    displayName: 'Systems Lead',
    subtitle: 'Systems · Technical Director',
    kind: 'master',
    readOnly: false
  },
  {
    seatKey: 'claude',
    displayName: 'Core Architect',
    subtitle: 'Architecture · Safety Gate',
    kind: 'master',
    readOnly: false
  },
  {
    seatKey: 'gemini',
    displayName: 'Creative Lead',
    subtitle: 'Product · Visual Systems',
    kind: 'master',
    readOnly: false
  },
  {
    seatKey: 'advisory',
    displayName: 'External Counsel',
    subtitle: 'Independent AI Advisor',
    kind: 'advisory',
    readOnly: true,
    channelLabel: 'Advisory #42',
    channelUrl: 'https://example.invalid/advisory/42'
  }
];

const SEVEN_SPECIALISTS: OnDemandSpecialistStatus[] = [
  { id: 'security-auditor', displayName: 'Security & Supply Chain', category: 'Governance', activeCount: 0, status: 'Standby' },
  { id: 'legal-and-licensing', displayName: 'Legal, Licensing & Compliance', category: 'Governance', activeCount: 0, status: 'Standby' },
  { id: 'head-of-ui-ux', displayName: 'Head of UI/UX', category: 'Engineering', activeCount: 0, status: 'Standby' },
  { id: 'technical-writer', displayName: 'Editorial & Technical Documentation', category: 'Governance', activeCount: 0, status: 'Standby' },
  { id: 'game-art-director', displayName: 'Game Art Director', category: 'Game Design', activeCount: 1, status: 'Active' },
  { id: 'game-mechanics-designer', displayName: 'Game Mechanics Designer', category: 'Game Design', activeCount: 0, status: 'Standby' },
  { id: 'graphics-performance-engineer', displayName: 'Graphics Performance Engineer', category: 'Engineering', activeCount: 2, status: 'Active' }
];

describe('Micro-Sprint #3 — Personalized Live-Board', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders configured master personas alongside model labels on Live tab without altering Masters Ready count', async () => {
    const snap = createSnapshotFixture({
      teamPersonas: SAMPLE_PERSONAS,
      onDemandSpecialists: SEVEN_SPECIALISTS
    });

    stubDashboardFetch(snap);
    render(<App />);

    const activity = await screen.findByRole('region', { name: 'Live Agent Activity' });
    // Advisory persona must NEVER be counted in Masters Ready
    expect(within(activity).getByText('3/4 Masters Ready')).toBeInTheDocument();

    // Master personas render alongside original model labels
    expect(within(activity).getByTestId('live-persona-name-codex')).toHaveTextContent('Systems Lead');
    expect(within(activity).getByTestId('live-persona-subtitle-codex')).toHaveTextContent('Systems · Technical Director');
    expect(within(activity).getByText('GPT-6.2 Sol')).toBeInTheDocument();

    expect(within(activity).getByTestId('live-persona-name-claude')).toHaveTextContent('Core Architect');
    expect(within(activity).getByText('Claude Opus 5.6')).toBeInTheDocument();
    // Primary claude persona must NOT attach to Fallback card
    expect(within(activity).getAllByTestId('live-persona-name-claude')).toHaveLength(1);
    expect(within(activity).getByText('Claude Opus 5.6 (Fallback)')).toBeInTheDocument();

    expect(within(activity).getByTestId('live-persona-name-gemini')).toHaveTextContent('Creative Lead');
    expect(within(activity).getByText('Gemini 4 Neon')).toBeInTheDocument();

    // Advisory strip renders with Advisory · Read-Only badge and https link
    const advisory = within(activity).getByTestId('external-advisory-strip');
    expect(within(advisory).getByText('External Counsel')).toBeInTheDocument();
    expect(within(advisory).getByText('Advisory · Read-Only')).toBeInTheDocument();
    const channelLink = within(advisory).getByRole('link', { name: 'Advisory #42' });
    expect(channelLink).toHaveAttribute('href', 'https://example.invalid/advisory/42');

    // On-Demand Specialists strip renders on Live tab
    const specialistsRegion = within(activity).getByTestId('on-demand-specialists-strip');
    expect(within(specialistsRegion).getByText('2 Active · 5 Standby')).toBeInTheDocument();
    expect(within(specialistsRegion).getByText('Game Art Director')).toBeInTheDocument();
    expect(within(specialistsRegion).getByText('Game Mechanics Designer')).toBeInTheDocument();
    expect(within(specialistsRegion).getByText('Graphics Performance Engineer')).toBeInTheDocument();
  });

  it('renders configured master and advisory personas in MonitorCards without breaking Quorum counts', () => {
    const snap = createSnapshotFixture({ teamPersonas: SAMPLE_PERSONAS });
    const nowMs = Date.parse(snap.generatedAtUtc);

    render(
      <FluentProvider theme={mobaLightTheme}>
        <MonitorCards
          monitors={snap.monitors.monitors}
          monitorsSummary={snap.monitors.summary}
          teamPersonas={SAMPLE_PERSONAS}
          nowMs={nowMs}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(screen.getByText(/Quorum 3 \/ 4/)).toBeInTheDocument();
    expect(screen.getByTestId('persona-name-codex')).toHaveTextContent('Systems Lead');
    expect(screen.getByTestId('persona-name-claude')).toHaveTextContent('Core Architect');
    expect(screen.getAllByTestId('persona-name-claude')).toHaveLength(1);
    expect(screen.getByTestId('persona-name-gemini')).toHaveTextContent('Creative Lead');

    const advisory = screen.getByTestId('external-advisory-strip');
    expect(within(advisory).getByText('External Counsel')).toBeInTheDocument();
    expect(within(advisory).getByText('Advisory · Read-Only')).toBeInTheDocument();
  });

  it('renders OnDemandSpecialistsStrip with all 7 specialists in both Light and Dark themes and highlights active roles', () => {
    for (const isDark of [false, true]) {
      const { unmount } = render(
        <FluentProvider theme={isDark ? mobaDarkTheme : mobaLightTheme}>
          <OnDemandSpecialistsStrip specialists={SEVEN_SPECIALISTS} isDark={isDark} />
        </FluentProvider>
      );

      const strip = screen.getByTestId('on-demand-specialists-strip');
      const items = within(strip).getAllByRole('listitem');
      expect(items).toHaveLength(7);

      const artItem = items.find((el) => el.getAttribute('data-specialist-id') === 'game-art-director');
      expect(artItem).toBeDefined();
      expect(artItem).toHaveAttribute('data-specialist-status', 'Active');
      expect(artItem).toHaveTextContent('Active · 1');

      const perfItem = items.find((el) => el.getAttribute('data-specialist-id') === 'graphics-performance-engineer');
      expect(perfItem).toBeDefined();
      expect(perfItem).toHaveAttribute('data-specialist-status', 'Active');
      expect(perfItem).toHaveTextContent('Active · 2');

      const mechItem = items.find((el) => el.getAttribute('data-specialist-id') === 'game-mechanics-designer');
      expect(mechItem).toBeDefined();
      expect(mechItem).toHaveAttribute('data-specialist-status', 'Standby');
      expect(mechItem).toHaveTextContent('Standby');

      unmount();
    }
  });

  it('hides OnDemandSpecialistsStrip cleanly when specialists list is empty or omitted', () => {
    const { container } = render(
      <FluentProvider theme={mobaLightTheme}>
        <OnDemandSpecialistsStrip specialists={[]} isDark={false} />
      </FluentProvider>
    );

    expect(container.querySelector('[data-testid="on-demand-specialists-strip"]')).toBeNull();
  });
});
