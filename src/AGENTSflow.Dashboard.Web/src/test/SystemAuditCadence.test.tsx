import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ProjectWorkspaceRow } from '../components/ProjectWorkspaceRow';
import { StatusHeader } from '../components/StatusHeader';
import { FlowDeckInspectorPane } from '../components/flowdeck/FlowDeckInspectorPane';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { DashboardSnapshot, WorkspaceProjectPodInfo } from '../types/dashboard';

function makePod(overrides?: Partial<WorkspaceProjectPodInfo>): WorkspaceProjectPodInfo {
  const nowIso = new Date().toISOString();
  return {
    workspaceId: 'agentsflow',
    displayName: 'AGENTSflow',
    githubRepository: 'ahuelsmann/AGENTSflow',
    repoAvailable: true,
    headShort: '591760b',
    headSubject: 'feat(dashboard): v4.4.0',
    headCommittedAtUtc: nowIso,
    activeGoal: 'System Audit #73',
    currentSlice: 'System Audit @ 591760b',
    leadAgent: 'antigravity-gemini',
    isLeadActive: false,
    decisions: ['Plan -> Implement -> Review -> Audit'],
    seats: [],
    activeWorktrees: [],
    activeLockCount: 0,
    queuedIdeaCount: 0,
    queuedIdeas: [],
    roundState: {
      lifecyclePhase: 'auditing',
      roundNumber: 1,
      solStatus: 'active',
      opusStatus: 'pass',
      geminiStatus: 'active'
    },
    ...overrides
  };
}

describe('System Audit lifecycle phase, cadence indicator, and v4.5.0 UX polish', () => {
  it('renders auditing lifecycle phase and Audit cadence chips (ok < 8, warning >= 8, none when null)', () => {
    const { rerender } = render(
      <FluentProvider theme={mobaDarkTheme}>
        <ProjectWorkspaceRow
          pod={makePod({ commitsSinceLastAudit: 3, auditDue: false, lastAuditSha: '591760b' })}
          isSelected={false}
          isDragging={false}
          isMoving={false}
          onToggleMove={() => {}}
          onDragStart={() => {}}
          onDragEnd={() => {}}
        />
      </FluentProvider>
    );

    const strip = screen.getByTestId('round-strip-agentsflow');
    expect(strip).toHaveAttribute('data-phase', 'auditing');
    expect(within(strip).getByText('Audit · Round 1')).toBeInTheDocument();

    const auditChipOk = screen.getByTestId('audit-cadence-agentsflow');
    expect(auditChipOk).toHaveTextContent('Audit: 3 commits');

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <ProjectWorkspaceRow
          pod={makePod({ commitsSinceLastAudit: 8, auditDue: true, lastAuditSha: '591760b' })}
          isSelected={false}
          isDragging={false}
          isMoving={false}
          onToggleMove={() => {}}
          onDragStart={() => {}}
          onDragEnd={() => {}}
        />
      </FluentProvider>
    );

    expect(screen.getByTestId('audit-cadence-agentsflow')).toHaveTextContent('Audit: 8 commits · Due');
    expect(
      within(screen.getByTestId('audit-cadence-agentsflow')).getByRole('button', { name: /^System Audit:/ })
    ).toBeInTheDocument();

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <ProjectWorkspaceRow
          pod={makePod({ commitsSinceLastAudit: null, auditDue: false, lastAuditSha: '591760b' })}
          isSelected={false}
          isDragging={false}
          isMoving={false}
          onToggleMove={() => {}}
          onDragStart={() => {}}
          onDragEnd={() => {}}
        />
      </FluentProvider>
    );

    expect(screen.getByTestId('audit-cadence-agentsflow')).toHaveTextContent('Audit: unavailable');

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <ProjectWorkspaceRow
          pod={makePod({ commitsSinceLastAudit: null, auditDue: false, lastAuditSha: null, lastAuditAtUtc: null })}
          isSelected={false}
          isDragging={false}
          isMoving={false}
          onToggleMove={() => {}}
          onDragStart={() => {}}
          onDragEnd={() => {}}
        />
      </FluentProvider>
    );

    expect(screen.getByTestId('audit-cadence-agentsflow')).toHaveTextContent('Audit: none');
  });

  it('applies high-contrast foreground tokens on Light-mode version badge and wraps long FlowDeck path locks', () => {
    const nowIso = new Date().toISOString();
    const snapshot = {
      generatedAtUtc: nowIso,
      readOnly: true,
      bindAddress: 'http://127.0.0.1:5179',
      overallStatus: 'ok',
      warningCount: 0,
      monitors: { generatedAtUtc: nowIso, monitors: [], source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false } },
      governance: {
        generatedAtUtc: nowIso,
        profiles: [],
        roles: [],
        riskClasses: [],
        agents: [],
        skills: [],
        syncedCount: 0,
        driftCount: 0,
        missingCount: 0,
        source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
      },
      pipeline: {
        generatedAtUtc: nowIso,
        repository: 'ahuelsmann/AGENTSflow',
        pullRequests: [],
        recentlyMerged: [],
        activeIssues: [],
        workflowRuns: [],
        source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
      },
      hygiene: {
        generatedAtUtc: nowIso,
        sessions: [],
        worktrees: [],
        staleWorktreeCount: 0,
        source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
      },
      swarmBus: {
        generatedAtUtc: nowIso,
        unreadCount: 0,
        activeLockCount: 1,
        recentMessages: [],
        activeLocks: [
          {
            id: 1,
            agent: 'feat-73-audit',
            pathPattern: 'src/AGENTSflow.Dashboard.Web/src/components/flowdeck/VeryLongNestedComponentPathWithoutSpacesForWrappingCheck.tsx',
            claimedAtUtc: nowIso,
            expiresAtUtc: new Date(Date.now() + 60_000).toISOString(),
            workspaceId: 'agentsflow'
          }
        ],
        source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
      }
    } as unknown as DashboardSnapshot;

    render(
      <FluentProvider theme={mobaLightTheme}>
        <StatusHeader
          overallStatus="ok"
          warningCount={0}
          warningBreakdown={{ rulesDrift: 0, staleWorktrees: 0, staleBranches: 0, extraSessions: 0, quotaPauses: 0 }}
          onJumpToWarning={() => {}}
          changelogVersion="4.5.0"
          generatedAtUtc={nowIso}
          nowMs={Date.now()}
          refreshing={false}
          onRefresh={() => {}}
          themePreference="light"
          onThemeChange={() => {}}
          activeTab="live"
          onTabChange={() => {}}
          driftBadgeCount={0}
          isDark={false}
        />
        <FlowDeckInspectorPane
          snapshot={snapshot}
          selectedWorkspace="agentsflow"
          logSources={[]}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    const versionBtn = screen.getByRole('button', { name: 'Version v4.5.0 — open CHANGELOG.md' });
    const versionBadge = within(versionBtn).getByText('v4.5.0');
    // Read the inline style: jsdom 29 lowercases custom property names in computed styles.
    expect(versionBadge.style.color).toBe('var(--colorNeutralForeground1)');

    const lockText = screen.getByText(
      'src/AGENTSflow.Dashboard.Web/src/components/flowdeck/VeryLongNestedComponentPathWithoutSpacesForWrappingCheck.tsx'
    );
    expect(lockText).toBeInTheDocument();
  });
});
