import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { MOBILE_VIEWPORT_MEDIA_QUERY } from '../components/MobileCompanionView';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

function stubMobileViewportMatchMedia(isMobile: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === MOBILE_VIEWPORT_MEDIA_QUERY ? isMobile : query.includes('dark'),
    media: query,
    onchange: null,
    addListener: () => {},
    removeListener: () => {},
    addEventListener: () => {},
    removeEventListener: () => {},
    dispatchEvent: () => false
  }));
}

describe('AGENTSflow #90 — MobileCompanionView', () => {
  afterEach(() => {
    window.sessionStorage.clear();
    resetAppTestEnvironment();
  });

  it('activates streamlined MobileCompanionView on < 768px viewports, filters workspace, expands findings, cycles themes, and toggles desktop view', async () => {
    const user = userEvent.setup();
    stubMobileViewportMatchMedia(true);

    const nowIso = new Date().toISOString();
    const commits = [
      {
        workspaceId: 'agentsflow',
        projectName: 'AGENTSflow',
        gitHubRepository: 'ahuelsmann/AGENTSflow',
        commitSha: '1111111abcdef',
        shortSha: '1111111',
        subject: 'feat(dashboard): add LAN read-only mode (Closes #90)',
        committedAtUtc: nowIso,
        commitUrl: 'https://github.com/ahuelsmann/AGENTSflow/commit/1111111'
      },
      ...Array.from({ length: 8 }, (_, idx) => ({
        workspaceId: 'civitas',
        projectName: 'Civitas',
        gitHubRepository: 'ahuelsmann/Civitas',
        commitSha: `222222${idx}abcdef`,
        shortSha: `222222${idx}`,
        subject: `fix(core): tighten audit parser #${idx + 1}`,
        committedAtUtc: nowIso,
        commitUrl: `https://github.com/ahuelsmann/Civitas/commit/222222${idx}`
      }))
    ];

    const base = createSnapshotFixture({
      bindAddress: 'http://0.0.0.0:5179',
      changelogVersion: '4.11.0',
      multiWorkspace: {
        generatedAtUtc: nowIso,
        projects: [],
        totalCommits24h: commits.length,
        activeWorkspaces24h: 2,
        crossProjectMessages: [],
        source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false },
        recentShipped24h: commits
      }
    });

    base.pipeline.reviewedIssues = [
      {
        repo: 'ahuelsmann/AGENTSflow',
        issueNumber: 90,
        issueTitle: 'Safe home-LAN read-only & PWA',
        workspaceId: 'agentsflow',
        totalCount: 1,
        highCount: 0,
        mediumCount: 1,
        lowCount: 0,
        nitCount: 0,
        fixedCount: 1,
        openCount: 0,
        modelFamilies: ['GPT-6.2 Sol'],
        findings: [
          {
            id: 'f-90-1',
            repo: 'ahuelsmann/AGENTSflow',
            issueNumber: 90,
            modelFamily: 'GPT-6.2 Sol',
            role: 'cross-family-reviewer',
            severity: 'medium',
            category: 'security',
            summary: 'Unmap IPv4-mapped IPv6 before RFC-1918 check.',
            status: 'fixed',
            round: 1,
            timestampUtc: nowIso,
            source: 'swarmbus'
          }
        ]
      }
    ];
    base.pipeline.activeIssues = [
      {
        number: 90,
        title: 'Safe home-LAN read-only & Android PWA',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/90',
        gitHubState: 'OPEN',
        kanbanStatus: 'In Review',
        riskClass: 'M',
        lockedAreas: [],
        updatedAtUtc: nowIso,
        linkedPullRequests: [],
        participants: [],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow',
        reviewFindings: base.pipeline.reviewedIssues[0]
      }
    ];

    stubDashboardFetch(base);
    const fetchSpy = vi.mocked(globalThis.fetch);
    render(<App />);

    const mobileView = await screen.findByTestId('mobile-companion-view');
    expect(within(mobileView).getByRole('heading', { name: 'AGENTSflow' })).toBeInTheDocument();
    expect(within(mobileView).getByText('v4.11.0')).toBeInTheDocument();
    expect(within(mobileView).getByText('LAN · Read-Only')).toBeInTheDocument();

    // Theme cycle: System -> Light -> Dark -> System
    const themeBtn = within(mobileView).getByRole('button', { name: /Theme: System/i });
    await user.click(themeBtn);
    expect(within(mobileView).getByRole('button', { name: /Theme: Light/i })).toBeInTheDocument();
    await user.click(within(mobileView).getByRole('button', { name: /Theme: Light/i }));
    expect(within(mobileView).getByRole('button', { name: /Theme: Dark/i })).toBeInTheDocument();
    await user.click(within(mobileView).getByRole('button', { name: /Theme: Dark/i }));
    expect(within(mobileView).getByRole('button', { name: /Theme: System/i })).toBeInTheDocument();

    // Active Agents card
    const agentsCard = within(mobileView).getByRole('region', { name: 'Active Agents' });
    expect(within(agentsCard).getByText('GPT-6.2 Sol')).toBeInTheDocument();
    expect(within(agentsCard).getByText('Gemini 4 Carbon')).toBeInTheDocument();
    expect(within(agentsCard).getByText('Busy')).toBeInTheDocument();

    // Open Issues & Review Findings card with expandable drawer
    const issuesCard = within(mobileView).getByRole('region', {
      name: 'Active Issues and Review Findings'
    });
    expect(within(issuesCard).getByText('Safe home-LAN read-only & Android PWA')).toBeInTheDocument();
    const findingsBtn = within(issuesCard).getByRole('button', {
      name: /Findings \(1\) for ahuelsmann\/AGENTSflow #90/i
    });
    await user.click(findingsBtn);
    expect(
      within(issuesCard).getByText('Unmap IPv4-mapped IPv6 before RFC-1918 check.')
    ).toBeInTheDocument();

    // Recent 24h Shipped Commits card + Show all aria-expanded + workspace filtering
    const commitsCard = within(mobileView).getByRole('region', { name: '24h Shipped Commits' });
    expect(within(commitsCard).getByText('1111111')).toBeInTheDocument();
    const showAllBtn = within(commitsCard).getByRole('button', { name: 'Show all (9)' });
    expect(showAllBtn).toHaveAttribute('aria-expanded', 'false');
    await user.click(showAllBtn);
    expect(
      within(commitsCard).getByRole('button', { name: 'Show fewer' })
    ).toHaveAttribute('aria-expanded', 'true');

    const workspaceSelect = within(mobileView).getByLabelText('Project scope');
    await user.selectOptions(workspaceSelect, 'civitas');

    await waitFor(() => {
      expect(
        fetchSpy.mock.calls.some(([url]) => String(url).includes('workspace=civitas'))
      ).toBe(true);
    });
    expect(within(commitsCard).getByText('2222220')).toBeInTheDocument();
    expect(within(commitsCard).queryByText('1111111')).not.toBeInTheDocument();

    // Toggle to Desktop view and back to Mobile view
    await user.click(within(mobileView).getByRole('button', { name: 'Switch to desktop view' }));
    expect(
      await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' })
    ).toBeInTheDocument();
    expect(screen.queryByTestId('mobile-companion-view')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Switch to mobile view' }));
    expect(await screen.findByTestId('mobile-companion-view')).toBeInTheDocument();
  });
});
