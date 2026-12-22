import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { MOBILE_VIEWPORT_MEDIA_QUERY } from '../components/MobileCompanionView';
import { mergeIfFresher } from '../hooks/snapshotFreshnessHelpers';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow #97 (v4.13.0) — Round Table Restoration, Header & Scope Fixes', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('restores AgentRoundTable on active Live issues while keeping Live decluttered, and shows dynamic LAN bind + Nucleora scope', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    snap.changelogVersion = '4.13.0';
    snap.bindAddress = 'http://0.0.0.0:5179';
    snap.availableWorkspaces = [
      { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/1', codeWipLimit: 3 },
      { id: 'moneyflow', displayName: 'MONEYflow', repository: 'ahuelsmann/MONEYflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/4', codeWipLimit: 3 },
      { id: 'agentsflow', displayName: 'AGENTSflow', repository: 'ahuelsmann/AGENTSflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/5', codeWipLimit: 2 },
      { id: 'civitas', displayName: 'Civitas', repository: 'ahuelsmann/Civitas', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/6', codeWipLimit: 3 },
      { id: 'nucleora', displayName: 'Nucleora', repository: 'ahuelsmann/Nucleora', projectBoardUrl: null, codeWipLimit: 3 }
    ];
    snap.kanbanSync = {
      lastSyncAtUtc: snap.generatedAtUtc,
      ok: true,
      dryRun: false,
      updatedCount: 0,
      addedCount: 0,
      warningCount: 0,
      warnings: [],
      workspaces: []
    };
    snap.pipeline.activeIssues = [
      {
        number: 97,
        itemKind: 'Issue',
        title: 'Restore Round Table & Neon primary',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/97',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        priority: 'P1',
        area: 'Dashboard',
        issueType: 'Feature',
        riskClass: 'M',
        writer: 'Gemini 4 Neon',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Nova',
            tool: 'Antigravity',
            role: 'Orchestrator',
            profile: 'Creative',
            model: 'Gemini 4 Carbon',
            status: 'Assigned',
            evidenceSource: 'Kanban Quorum'
          }
        ],
        activeSubAgents: [
          {
            conversationId: 'ca7acc8c-sub',
            shortId: 'ca7acc8c',
            model: 'Gemini 4 Hydrogen',
            profile: 'Builder',
            role: 'Release Engineer',
            status: 'Active',
            workspaceId: 'agentsflow',
            issueNumber: 97,
            evidenceSource: 'Antigravity'
          }
        ],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow'
      },
      {
        number: 12,
        itemKind: 'Issue',
        title: 'Nucleora Configuration Store',
        url: 'https://github.com/ahuelsmann/Nucleora/issues/12',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [],
        workspaceId: 'nucleora',
        projectDisplayName: 'Nucleora'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    expect(await screen.findByText('Read-Only · LAN')).toBeInTheDocument();
    expect(screen.queryByText('Read-Only · 127.0.0.1')).not.toBeInTheDocument();

    // Decluttered zones remain absent
    expect(screen.queryByRole('region', { name: 'Live Swarm Activity Pulse' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Multi-Project Virtual Masters Board' })).not.toBeInTheDocument();

    // Board sync unconfigured instead of fake green Xm ago
    const issuesSection = screen.getByRole('region', { name: 'Active Issues' });
    expect(within(issuesSection).getByText('Board sync: unconfigured')).toBeInTheDocument();

    // Nucleora appears as 5th workspace pill & in header scope dropdown
    expect(within(issuesSection).getByRole('button', { name: 'Nucleora (1)' })).toBeInTheDocument();
    const scopeSelect = screen.getByRole('combobox', { name: 'Project scope' });
    expect(within(scopeSelect).getByRole('option', { name: 'Nucleora' })).toBeInTheDocument();

    // AgentRoundTable is restored on active Live issue #97 and normalizes legacy Carbon -> Neon
    const roundTable = within(issuesSection).getByRole('img', {
      name: 'Round table of 2 Agents for Issue #97'
    });
    expect(roundTable).toBeInTheDocument();
    expect(within(roundTable as unknown as HTMLElement).getByText('Gemini 4 Neon')).toBeInTheDocument();
    expect(within(roundTable as unknown as HTMLElement).getByText('Gemini 4 Hydrogen')).toBeInTheDocument();

    // Communication tab filters by selectedWorkspace
    snap.swarmBus = {
      generatedAtUtc: snap.generatedAtUtc,
      unreadCount: 2,
      activeLockCount: 2,
      sessions: [
        {
          agent: 'agentsflow-agent',
          tool: 'Antigravity',
          model: 'Gemini 4 Neon',
          state: 'building',
          effectiveState: 'building',
          activity: 'Fixing #97',
          workspaceId: 'agentsflow',
          registeredAtUtc: snap.generatedAtUtc,
          updatedAtUtc: snap.generatedAtUtc
        },
        {
          agent: 'nucleora-agent',
          tool: 'Codex',
          model: 'GPT-6.2 Sol',
          state: 'building',
          effectiveState: 'building',
          activity: 'Building #12',
          workspaceId: 'nucleora',
          registeredAtUtc: snap.generatedAtUtc,
          updatedAtUtc: snap.generatedAtUtc
        }
      ],
      queuedIdeas: [],
      activeLocks: [
        {
          id: 1,
          agent: 'agentsflow-agent',
          pathPattern: 'src/AGENTSflow.Dashboard.Web',
          claimedAtUtc: snap.generatedAtUtc,
          expiresAtUtc: new Date(Date.now() + 600_000).toISOString(),
          workspaceId: 'agentsflow'
        },
        {
          id: 2,
          agent: 'nucleora-agent',
          pathPattern: 'src/Nucleora.Configuration',
          claimedAtUtc: snap.generatedAtUtc,
          expiresAtUtc: new Date(Date.now() + 600_000).toISOString(),
          workspaceId: 'nucleora'
        }
      ],
      recentMessages: [
        {
          id: 10,
          sender: 'agentsflow-agent',
          recipient: 'coo',
          topic: 'status',
          body: 'Working on AGENTSflow #97',
          priority: 'normal',
          status: 'unread',
          createdAtUtc: snap.generatedAtUtc,
          workspaceId: 'agentsflow'
        },
        {
          id: 11,
          sender: 'nucleora-agent',
          recipient: 'coo',
          topic: 'status',
          body: 'Working on Nucleora #12',
          priority: 'normal',
          status: 'unread',
          createdAtUtc: snap.generatedAtUtc,
          workspaceId: 'nucleora'
        }
      ],
      source: { status: 'ok', updatedAtUtc: snap.generatedAtUtc, fromCache: false }
    };

    await user.selectOptions(scopeSelect, 'nucleora');
    const commTab = screen.getByRole('tab', { name: /Communication/i });
    expect(within(commTab).getAllByText('1').length).toBeGreaterThanOrEqual(1);
    await user.click(commTab);

    const commSection = await screen.findByRole('region', { name: 'Swarm Bus Cross-Tool MCP Feed' });
    expect(within(commSection).getByText('Scope: Nucleora')).toBeInTheDocument();
    expect(within(commSection).getByText('1 Unread')).toBeInTheDocument();
    expect(within(commSection).getByText('1 Locks')).toBeInTheDocument();
    expect(within(commSection).getByText('Working on Nucleora #12')).toBeInTheDocument();
    expect(within(commSection).queryByText('Working on AGENTSflow #97')).not.toBeInTheDocument();
  }, 15_000);

  it('announces Rules tab for drift-only alerts and detects RFC-1918 LAN bind addresses', async () => {
    const snap = createSnapshotFixture();
    snap.bindAddress = 'http://192.168.1.50 ; http://localhost:5179';
    snap.overallStatus = 'warnings';
    snap.warningCount = 1;
    snap.hygiene.staleWorktreeCount = 0;
    snap.hygiene.staleLocalBranchCount = 0;
    snap.hygiene.staleRemoteBranchCount = 0;
    snap.hygiene.sessions = [];
    snap.monitors.monitors = snap.monitors.monitors.map((m) => ({ ...m, state: 'standby' as const }));
    snap.governance.driftCount = 2;
    stubDashboardFetch(snap);

    render(<App />);
    expect(await screen.findByText('Read-Only · LAN')).toBeInTheDocument();
    const driftBtn = screen.getByRole('button', { name: /Drift: 2 — open Rules tab/i });
    expect(driftBtn).toBeInTheDocument();
  });

  it('renders build freshness badge in header for behind, up_to_date, and unknown states (C10)', async () => {
    const behindSnap = createSnapshotFixture();
    behindSnap.changelogVersion = '4.13.0';
    behindSnap.buildFreshness = {
      status: 'behind',
      buildCommitShort: 'a163460',
      mainCommitShort: '251e24c',
      commitsBehind: 3,
      mainFetchedAtUtc: behindSnap.generatedAtUtc
    };
    stubDashboardFetch(behindSnap);
    const { unmount } = render(<App />);
    const behindBadge = await screen.findByText('Update available, restart needed');
    expect(behindBadge).toBeInTheDocument();
    expect(behindBadge.closest('span[title]')).toHaveAttribute(
      'title',
      expect.stringMatching(/\(3 changes\).*restart the dashboard.*build a163460, main 251e24c, checked /)
    );
    expect(
      screen.getByText('Update available (3 changes). Update, rebuild and restart the dashboard.')
    ).toBeInTheDocument();
    unmount();
    resetAppTestEnvironment();

    const behindWithoutCountSnap = createSnapshotFixture();
    behindWithoutCountSnap.buildFreshness = {
      status: 'behind',
      buildCommitShort: 'a163460',
      mainCommitShort: '251e24c'
    };
    stubDashboardFetch(behindWithoutCountSnap);
    const { unmount: unmountBehindNoCount } = render(<App />);
    expect(await screen.findByText('Update available, restart needed')).toBeInTheDocument();
    expect(screen.queryByText(/1 change/)).not.toBeInTheDocument();
    expect(
      screen.getByText('Update available. Update, rebuild and restart the dashboard.')
    ).toBeInTheDocument();
    unmountBehindNoCount();
    resetAppTestEnvironment();

    const okSnap = createSnapshotFixture();
    okSnap.buildFreshness = {
      status: 'up_to_date',
      buildCommitShort: '251e24c',
      mainCommitShort: '251e24c',
      commitsBehind: 0
    };
    stubDashboardFetch(okSnap);
    const { unmount: unmountOk } = render(<App />);
    expect(await screen.findByText('Up to date (last check unknown)')).toBeInTheDocument();
    expect(screen.getByText('Dashboard is up to date, last check unknown')).toBeInTheDocument();
    unmountOk();
    resetAppTestEnvironment();

    const unknownSnap = createSnapshotFixture();
    unknownSnap.buildFreshness = { status: 'unknown' };
    stubDashboardFetch(unknownSnap);
    const { unmount: unmountUnknown } = render(<App />);
    expect(await screen.findByText('Version check not possible')).toBeInTheDocument();
    expect(screen.getByText('Version check not possible. It is unknown whether an update is available.')).toBeInTheDocument();
    unmountUnknown();
    resetAppTestEnvironment();

    // CheckedAtUtc ordering: a live telemetry snapshot carrying an older build check never overwrites a newer build check.
    const newerChecked = {
      ...okSnap,
      generatedAtUtc: '2026-12-20T12:00:00Z',
      buildFreshness: {
        status: 'up_to_date',
        buildCommitShort: '251e24c',
        mainCommitShort: '251e24c',
        commitsBehind: 0,
        checkedAtUtc: '2026-12-20T12:00:05Z'
      }
    };
    const laterSnapOlderFreshness = {
      ...behindSnap,
      generatedAtUtc: '2026-12-20T12:00:10Z',
      buildFreshness: {
        status: 'behind',
        buildCommitShort: 'a163460',
        mainCommitShort: '251e24c',
        commitsBehind: 3,
        checkedAtUtc: '2026-12-20T11:59:00Z'
      }
    };
    const merged = mergeIfFresher(newerChecked, laterSnapOlderFreshness, true, 'all');
    expect(merged.buildFreshness?.status).toBe('up_to_date');

    // Even when an incoming live snapshot has an earlier overall generatedAtUtc (keepFresherMeta = true),
    // a newer buildFreshness.checkedAtUtc wins over an older build check.
    const laterSnapStaleCheck = {
      ...behindSnap,
      generatedAtUtc: '2026-12-20T12:00:25Z',
      buildFreshness: {
        status: 'behind',
        buildCommitShort: 'a163460',
        mainCommitShort: '251e24c',
        commitsBehind: 3,
        checkedAtUtc: '2026-12-20T11:58:00Z'
      }
    };
    const earlierSnapFreshCheck = {
      ...okSnap,
      generatedAtUtc: '2026-12-20T12:00:05Z',
      buildFreshness: {
        status: 'up_to_date',
        buildCommitShort: '251e24c',
        mainCommitShort: '251e24c',
        commitsBehind: 0,
        checkedAtUtc: '2026-12-20T12:00:08Z'
      }
    };
    const liveFreshWins = mergeIfFresher(laterSnapStaleCheck, earlierSnapFreshCheck, true, 'all');
    expect(liveFreshWins.buildFreshness?.status).toBe('up_to_date');

    // Rollback/older backend snapshot omitting buildFreshness clears stale build badge cleanly.
    const newerSnapWithoutFreshness = {
      ...behindSnap,
      generatedAtUtc: '2026-12-20T12:00:20Z',
      buildFreshness: null
    };
    const cleared = mergeIfFresher(newerChecked, newerSnapWithoutFreshness, true, 'all');
    expect(cleared.buildFreshness).toBeNull();

    const missingFreshnessSnap = createSnapshotFixture();
    missingFreshnessSnap.buildFreshness = null;
    stubDashboardFetch(missingFreshnessSnap);
    const { unmount: unmountMissing } = render(<App />);
    expect(await screen.findByText('Version check not possible')).toBeInTheDocument();
    unmountMissing();
    resetAppTestEnvironment();

    // Mobile header renders the same build freshness indicator beside the version chip.
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query === MOBILE_VIEWPORT_MEDIA_QUERY,
      media: query,
      onchange: null,
      addListener: () => {},
      removeListener: () => {},
      addEventListener: () => {},
      removeEventListener: () => {},
      dispatchEvent: () => false
    }));
    stubDashboardFetch(okSnap);
    render(<App />);
    expect(await screen.findByText('Up to date (last check unknown)')).toBeInTheDocument();
  });

  it('renders HUMAN badge without negative overlap over adjacent participant avatars in AgentRoundTable', async () => {
    const snap = createSnapshotFixture();
    snap.pipeline.activeIssues = [
      {
        number: 89,
        itemKind: 'Issue',
        title: 'Release Gate Review',
        url: 'https://github.com/ahuelsmann/AGENTSflow/issues/89',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        lockedAreas: [],
        updatedAtUtc: snap.generatedAtUtc,
        linkedPullRequests: [],
        linkedIssues: [],
        participants: [
          {
            agent: 'Andreas',
            tool: 'Maintainer',
            role: 'Maintainer',
            profile: 'HUMAN',
            model: 'Maintainer',
            status: 'Assigned',
            evidenceSource: 'GitHub Assignee'
          },
          {
            agent: 'Nova',
            tool: 'Antigravity',
            role: 'Orchestrator',
            profile: 'Systems',
            model: 'Gemini 4 Neon',
            status: 'Assigned',
            evidenceSource: 'Kanban Quorum'
          }
        ],
        workspaceId: 'agentsflow',
        projectDisplayName: 'AGENTSflow'
      }
    ];

    stubDashboardFetch(snap);
    render(<App />);

    const issuesSection = await screen.findByRole('region', { name: 'Active Issues' });
    const humanBadge = within(issuesSection).getByText('HUMAN');
    const systemsBadge = within(issuesSection).getByText('Systems');

    const stack = humanBadge.parentElement!;
    expect(stack).toContainElement(systemsBadge);
    expect(getComputedStyle(stack).display).toBe('inline-flex');
    expect(getComputedStyle(stack).gap).toBe('4px');
    expect(getComputedStyle(humanBadge).width).not.toBe('20px');
    expect(getComputedStyle(humanBadge).marginLeft).not.toBe('-6px');
    expect(getComputedStyle(systemsBadge).marginLeft).not.toBe('-6px');

    // SVG Round Table renders compact non-overflowing "Hum" label for HUMAN profile.
    const roundTableImg = within(issuesSection).getByRole('img', {
      name: 'Round table of 2 Agents for Issue #89'
    });
    expect(within(roundTableImg as unknown as HTMLElement).getByText('Hum')).toBeInTheDocument();
  });
});
