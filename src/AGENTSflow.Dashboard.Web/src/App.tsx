import { Suspense, lazy, useEffect, useRef, useState } from 'react';
import {
  Button, FluentProvider, Link, MessageBar, MessageBarBody, Skeleton, SkeletonItem, Text, makeStyles, tokens
} from '@fluentui/react-components';
import { ArrowUp16Regular, Phone16Regular } from '@fluentui/react-icons';
import { LiveActiveIssuesCard } from './components/LiveActiveIssuesCard';
import { LiveAgentActivitySection } from './components/LiveAgentActivitySection';
import { RecentShippedTimelineCard } from './components/RecentShippedTimelineCard';
import { StatusHeader, type WarningTarget } from './components/StatusHeader';
import { filterStuckHandoffsByScope } from './components/StuckHandoffWatchdogPill';
import { normalizeWorkspaceScope } from './components/shared/projectScope';
import { MOBILE_VIEWPORT_MEDIA_QUERY } from './components/shared/viewport';
import {
  formatCodexWakeBadgeLabel,
  resolveScopedCodexWakeHealth
} from './components/CodexWakeHealthBanner';
import { preferredScrollBehavior, useDashboardSnapshot } from './hooks/useDashboardSnapshot';
import { describeLiveConnectionState } from './hooks/snapshotFreshnessHelpers';
import { mobaDarkTheme, mobaLightTheme } from './theme/mobaFluentTheme';
import type { ConfigDocsScope, DashboardTab } from './types/dashboard';

const ArchitectureDiagramsView = lazy(() =>
  import('./components/ArchitectureDiagramsView').then((m) => ({ default: m.ArchitectureDiagramsView }))
);
const ConfigDocsView = lazy(() =>
  import('./components/ConfigDocsView').then((m) => ({ default: m.ConfigDocsView }))
);
const GovernanceMatrixView = lazy(() =>
  import('./components/GovernanceMatrixView').then((m) => ({ default: m.GovernanceMatrixView }))
);
const HygieneAndSyncPanel = lazy(() =>
  import('./components/HygieneAndSyncPanel').then((m) => ({ default: m.HygieneAndSyncPanel }))
);
const SwarmBusCard = lazy(() =>
  import('./components/SwarmBusCard').then((m) => ({ default: m.SwarmBusCard }))
);
const MobileCompanionView = lazy(() =>
  import('./components/MobileCompanionView').then((m) => ({ default: m.MobileCompanionView }))
);

const useStyles = makeStyles({
  appShell: {
    minHeight: '100vh',
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1
  },
  mainContent: {
    maxWidth: '1440px',
    margin: '0 auto',
    padding: '16px 24px 32px',
    display: 'flex',
    flexDirection: 'column',
    gap: '12px'
  },
  monitorsRow: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '12px',
    '@media (max-width: 959px)': { gridTemplateColumns: 'minmax(0, 1fr)' }
  },
  liveFooter: {
    display: 'flex',
    justifyContent: 'flex-end',
    alignItems: 'center',
    paddingTop: '10px',
    marginTop: '4px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  backToTopLink: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold
  },
  tabPanel: {
    display: 'flex',
    flexDirection: 'column',
    gap: '12px'
  },
  mobileReturnBanner: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '6px 12px',
    backgroundColor: tokens.colorNeutralBackground3,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`
  }
});

const HASH_TO_TAB: Record<string, DashboardTab> = {
  live: 'live',
  communication: 'communication',
  hygiene: 'hygiene',
  architecture: 'architecture',
  rules: 'matrix',
  matrix: 'matrix',
  manifest: 'agentsflow-docs',
  'agentsflow-docs': 'agentsflow-docs',
  configuration: 'agentsflow-docs'
};

export function resolveDashboardTabFromHash(hash: string): DashboardTab {
  const normalized = hash.replace(/^#\/?/, '').trim().toLowerCase();
  return HASH_TO_TAB[normalized] ?? 'live';
}

export function App() {
  const styles = useStyles();
  const {
    snapshot, loading, refreshing, apiError, themePreference, setThemePreference, isDark,
    selectedWorkspace, handleWorkspaceChange, nowMs, liveConnectionState, loadSnapshot,
    warningBreakdown, driftBadgeCount, hygieneWarningCount, scope
  } = useDashboardSnapshot();

  const [activeTab, setActiveTab] = useState<DashboardTab>(() =>
    resolveDashboardTabFromHash(window.location.hash)
  );
  const [onlyDrift, setOnlyDrift] = useState(false);
  const [docsRefreshToken, setDocsRefreshToken] = useState(0);
  const [requestedDoc, setRequestedDoc] = useState<{ scope: ConfigDocsScope; path: string } | null>(null);
  const [isMobileViewport, setIsMobileViewport] = useState<boolean>(() =>
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia(MOBILE_VIEWPORT_MEDIA_QUERY).matches
  );
  const [preferDesktopView, setPreferDesktopView] = useState<boolean>(() => {
    try {
      return window.sessionStorage.getItem('agentsflow-mobile-view-mode') === 'desktop';
    } catch {
      return false;
    }
  });

  const updatePreferDesktopView = (preferDesktop: boolean) => {
    setPreferDesktopView(preferDesktop);
    try {
      window.sessionStorage.setItem('agentsflow-mobile-view-mode', preferDesktop ? 'desktop' : 'mobile');
    } catch {
      // Ignore storage access errors.
    }
  };
  const pendingScrollIdRef = useRef<string | null>(null);

  useEffect(() => {
    if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') {
      return undefined;
    }
    const mediaQuery = window.matchMedia(MOBILE_VIEWPORT_MEDIA_QUERY);
    const onChange = (event: MediaQueryListEvent) => setIsMobileViewport(event.matches);
    mediaQuery.addEventListener?.('change', onChange);
    return () => mediaQuery.removeEventListener?.('change', onChange);
  }, []);

  useEffect(() => {
    const onHashChange = () => {
      setActiveTab(resolveDashboardTabFromHash(window.location.hash));
    };
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    if (activeTab !== 'hygiene' || !pendingScrollIdRef.current || !snapshot) return;
    const targetId = pendingScrollIdRef.current;
    pendingScrollIdRef.current = null;
    const scrollBehavior = preferredScrollBehavior();
    window.requestAnimationFrame(() => {
      const el = document.getElementById(targetId);
      el?.scrollIntoView?.({ behavior: scrollBehavior, block: 'start' });
      el?.focus?.({ preventScroll: true });
    });
  }, [activeTab, snapshot]);

  const handleOpenMatrixSync = (filterOnlyDrift: boolean) => {
    setOnlyDrift(filterOnlyDrift);
    setActiveTab('matrix');
  };

  const handleJumpToWarning = (target: WarningTarget) => {
    if (target === 'rules') {
      handleOpenMatrixSync(true);
      return;
    }

    const scrollBehavior = preferredScrollBehavior();
    if (target === 'monitors') {
      setActiveTab('live');
      window.scrollTo?.({ top: 0, behavior: scrollBehavior });
      return;
    }

    const id =
      target === 'worktrees' ? 'section-worktrees' : target === 'branches' ? 'section-branches' : 'section-sessions';
    pendingScrollIdRef.current = id;
    setActiveTab('hygiene');
    if (activeTab === 'hygiene' && snapshot) {
      window.requestAnimationFrame(() => {
        const el = document.getElementById(id);
        el?.scrollIntoView?.({ behavior: scrollBehavior, block: 'start' });
        el?.focus?.({ preventScroll: true });
        pendingScrollIdRef.current = null;
      });
    }
  };

  const handleOpenDoc = (docScope: ConfigDocsScope, relativePath: string) => {
    setRequestedDoc({ scope: docScope, path: relativePath });
    setActiveTab('agentsflow-docs');
  };

  if (isMobileViewport && !preferDesktopView) {
    return (
      <FluentProvider theme={isDark ? mobaDarkTheme : mobaLightTheme}>
        <Suspense fallback={<TabLoadingFallback />}>
          <MobileCompanionView
            snapshot={snapshot}
            loading={loading}
            refreshing={refreshing}
            apiError={apiError}
            themePreference={themePreference}
            onThemeChange={setThemePreference}
            isDark={isDark}
            selectedWorkspace={selectedWorkspace}
            onWorkspaceChange={handleWorkspaceChange}
            nowMs={nowMs}
            liveConnectionState={liveConnectionState}
            onRefresh={() => {
              setDocsRefreshToken((token) => token + 1);
              void loadSnapshot(true);
            }}
            onSwitchToDesktop={() => updatePreferDesktopView(true)}
          />
        </Suspense>
      </FluentProvider>
    );
  }

  const normalizedActiveScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  const scopedStuckHandoffs = filterStuckHandoffsByScope(
    snapshot?.swarmBus?.stuckHandoffs,
    normalizedActiveScope
  );
  const communicationUnreadCount = !snapshot?.swarmBus
    ? 0
    : normalizedActiveScope === 'all'
      ? snapshot.swarmBus.unreadCount
      : snapshot.swarmBus.unreadCountByWorkspace
        ? (snapshot.swarmBus.unreadCountByWorkspace[normalizedActiveScope] ?? 0)
        : snapshot.swarmBus.recentMessages.filter(
            (m) =>
              m.status === 'unread' &&
              (normalizeWorkspaceScope(m.workspaceId) ?? 'default') === normalizedActiveScope
          ).length;

  return (
    <FluentProvider theme={isDark ? mobaDarkTheme : mobaLightTheme}>
      <div id="live-top" className={styles.appShell}>
        {isMobileViewport && preferDesktopView && (
          <div className={styles.mobileReturnBanner}>
            <Text size={200}>Desktop view active on narrow screen</Text>
            <Button
              size="small"
              appearance="subtle"
              icon={<Phone16Regular aria-hidden="true" />}
              onClick={() => updatePreferDesktopView(false)}
              aria-label="Switch to mobile view"
            >
              Mobile view
            </Button>
          </div>
        )}
        <StatusHeader
          overallStatus={snapshot?.overallStatus}
          bindAddress={snapshot?.bindAddress}
          warningCount={snapshot?.warningCount ?? 0}
          warningBreakdown={warningBreakdown}
          onJumpToWarning={handleJumpToWarning}
          changelogVersion={snapshot?.changelogVersion}
          buildFreshness={snapshot?.buildFreshness}
          onOpenChangelog={() => handleOpenDoc('agentsflow', 'CHANGELOG.md')}
          generatedAtUtc={snapshot?.generatedAtUtc}
          nowMs={nowMs}
          refreshing={refreshing}
          onRefresh={() => {
            setDocsRefreshToken((token) => token + 1);
            void loadSnapshot(true);
          }}
          themePreference={themePreference}
          onThemeChange={setThemePreference}
          activeTab={activeTab}
          onTabChange={setActiveTab}
          driftBadgeCount={driftBadgeCount}
          communicationUnreadCount={communicationUnreadCount}
          hygieneWarningCount={hygieneWarningCount}
          stuckHandoffs={scopedStuckHandoffs}
          isDark={isDark}
          selectedWorkspace={selectedWorkspace}
          selectedWorkspaceLabel={scope?.label}
          availableWorkspaces={snapshot?.availableWorkspaces}
          onWorkspaceChange={handleWorkspaceChange}
        />

        <main className={styles.mainContent}>
          <div className="sr-only" role="status" aria-live="polite" aria-atomic="true">
            {describeLiveConnectionState(liveConnectionState)}
          </div>

          {apiError && (
            <MessageBar intent="error" role="alert">
              <MessageBarBody>{apiError}</MessageBarBody>
            </MessageBar>
          )}

          {snapshot &&
            activeTab !== 'communication' &&
            (() => {
              const scopedWake = resolveScopedCodexWakeHealth(
                snapshot.swarmBus?.codexWakeHealth,
                selectedWorkspace
              );
              if (scopedWake.unhealthyWorkspaces.length === 0) {
                return null;
              }
              return (
                <MessageBar
                  intent="error"
                  role="alert"
                  data-testid="codex-wake-global-alert"
                  data-wake-reason={scopedWake.reason}
                >
                  <MessageBarBody>
                    <strong>{formatCodexWakeBadgeLabel(scopedWake.status, scopedWake.reason)}</strong>
                    {' — '}
                    <span>{scopedWake.reason}</span>
                    {' · '}
                    <Link
                      as="button"
                      type="button"
                      onClick={() => setActiveTab('communication')}
                    >
                      Inspect in Communication
                    </Link>
                  </MessageBarBody>
                </MessageBar>
              );
            })()}

          {loading && !snapshot && activeTab !== 'agentsflow-docs' && <LoadingSkeleton styles={styles} />}

          <div
            role="tabpanel"
            id={`tabpanel-${activeTab}`}
            aria-labelledby={`tab-${activeTab}`}
            className={styles.tabPanel}
          >
            {snapshot && activeTab === 'live' && (
              <>
                <LiveAgentActivitySection
                  monitorsResponse={snapshot.monitors}
                  activeIssues={snapshot.pipeline.activeIssues}
                  worktrees={snapshot.hygiene.worktrees}
                  multiWorkspace={snapshot.multiWorkspace}
                  teamPersonas={snapshot.teamPersonas}
                  onDemandSpecialists={snapshot.onDemandSpecialists}
                  selectedWorkspace={selectedWorkspace}
                  snapshotWorkspaceId={snapshot.selectedWorkspaceId}
                  nowMs={nowMs}
                  isDark={isDark}
                />
                <LiveActiveIssuesCard
                  pipeline={snapshot.pipeline}
                  monitors={snapshot.monitors.monitors}
                  kanbanSync={snapshot.kanbanSync}
                  nowMs={nowMs}
                  isDark={isDark}
                  scope={scope}
                  availableWorkspaces={snapshot.availableWorkspaces}
                  pausedWorkspaces={snapshot.pausedWorkspaces}
                />
                <RecentShippedTimelineCard
                  multiWorkspace={snapshot.multiWorkspace}
                  reviewedIssues={snapshot.pipeline.reviewedIssues}
                  nowMs={nowMs}
                  isDark={isDark}
                  selectedWorkspace={selectedWorkspace}
                />
                <div className={styles.liveFooter}>
                  <Link
                    href="#live-top"
                    className={styles.backToTopLink}
                    onClick={(e) => {
                      e.preventDefault();
                      window.scrollTo?.({ top: 0, behavior: preferredScrollBehavior() });
                    }}
                  >
                    <ArrowUp16Regular aria-hidden="true" />
                    <span>Back to top</span>
                  </Link>
                </div>
              </>
            )}

            {snapshot && activeTab === 'communication' && (
              <Suspense fallback={<TabLoadingFallback />}>
                <SwarmBusCard
                  swarmBus={snapshot.swarmBus}
                  nowMs={nowMs}
                  liveConnectionState={liveConnectionState}
                  selectedWorkspace={selectedWorkspace}
                  selectedWorkspaceLabel={scope?.label}
                  isDark={isDark}
                />
              </Suspense>
            )}

            {snapshot && activeTab === 'hygiene' && (
              <Suspense fallback={<TabLoadingFallback />}>
                <HygieneAndSyncPanel
                  governance={snapshot.governance}
                  hygiene={snapshot.hygiene}
                  scope={scope}
                  availableWorkspaces={snapshot.availableWorkspaces}
                  pausedWorkspaces={snapshot.pausedWorkspaces}
                  onOpenMatrixSync={handleOpenMatrixSync}
                  isDark={isDark}
                  refreshSignal={docsRefreshToken}
                />
              </Suspense>
            )}

            {snapshot && activeTab === 'architecture' && (
              <Suspense fallback={<TabLoadingFallback />}>
                <ArchitectureDiagramsView
                  snapshot={snapshot}
                  isDark={isDark}
                  onOpenLive={() => setActiveTab('live')}
                  onOpenMatrix={() => handleOpenMatrixSync(false)}
                />
              </Suspense>
            )}

            {snapshot && activeTab === 'matrix' && (
              <Suspense fallback={<TabLoadingFallback />}>
                <GovernanceMatrixView
                  governance={snapshot.governance}
                  onlyDrift={onlyDrift}
                  onOnlyDriftChange={setOnlyDrift}
                  isDark={isDark}
                  onOpenDoc={handleOpenDoc}
                />
              </Suspense>
            )}

            {activeTab === 'agentsflow-docs' && (
              <Suspense fallback={<TabLoadingFallback />}>
                <ConfigDocsView
                  key="agentsflow"
                  scope="agentsflow"
                  isDark={isDark}
                  refreshSignal={docsRefreshToken}
                  requestedPath={requestedDoc?.scope === 'agentsflow' ? requestedDoc.path : null}
                  onConsumeRequestedPath={() => setRequestedDoc(null)}
                />
              </Suspense>
            )}
          </div>
        </main>
      </div>
    </FluentProvider>
  );
}

function TabLoadingFallback() {
  return (
    <Skeleton aria-label="Loading view" style={{ display: 'flex', flexDirection: 'column', gap: 12, padding: 8 }}>
      <SkeletonItem style={{ height: 44, borderRadius: tokens.borderRadiusMedium }} />
      <SkeletonItem style={{ height: 220, borderRadius: tokens.borderRadiusMedium }} />
    </Skeleton>
  );
}

function LoadingSkeleton({ styles }: { styles: ReturnType<typeof useStyles> }) {
  return (
    <Skeleton aria-label="Loading dashboard" style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
      <div className={styles.monitorsRow}>
        <SkeletonItem style={{ height: 112, borderRadius: tokens.borderRadiusMedium }} />
        <SkeletonItem style={{ height: 112, borderRadius: tokens.borderRadiusMedium }} />
        <SkeletonItem style={{ height: 112, borderRadius: tokens.borderRadiusMedium }} />
      </div>
      <SkeletonItem style={{ height: 68, borderRadius: tokens.borderRadiusMedium }} />
      <SkeletonItem style={{ height: 280, borderRadius: tokens.borderRadiusMedium }} />
    </Skeleton>
  );
}
