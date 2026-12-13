import { useEffect, useRef, useState } from 'react';
import {
  Button, FluentProvider, Link, MessageBar, MessageBarBody, Skeleton, SkeletonItem, Text, makeStyles, tokens
} from '@fluentui/react-components';
import { ArrowUp16Regular, Phone16Regular } from '@fluentui/react-icons';
import { ArchitectureDiagramsView } from './components/ArchitectureDiagramsView';
import { ConfigDocsView } from './components/ConfigDocsView';
import { GovernanceMatrixView } from './components/GovernanceMatrixView';
import { HygieneAndSyncPanel } from './components/HygieneAndSyncPanel';
import { MainLandingTickerCard } from './components/MainLandingTickerCard';
import { MOBILE_VIEWPORT_MEDIA_QUERY, MobileCompanionView } from './components/MobileCompanionView';
import { MonitorCards } from './components/MonitorCards';
import { PipelineCard } from './components/PipelineCard';
import { RecentShippedTimelineCard } from './components/RecentShippedTimelineCard';
import { StatusHeader, type WarningTarget } from './components/StatusHeader';
import { SwarmActivityPulseBar } from './components/SwarmActivityPulseBar';
import { SwarmBusCard } from './components/SwarmBusCard';
import { VirtualProjectMastersBoard } from './components/VirtualProjectMastersBoard';
import { preferredScrollBehavior, useDashboardSnapshot } from './hooks/useDashboardSnapshot';
import { mobaDarkTheme, mobaLightTheme } from './theme/mobaFluentTheme';
import type { ConfigDocsScope, DashboardTab } from './types/dashboard';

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
  const shouldFocusCommunicationRef = useRef(false);
  const communicationSectionRef = useRef<HTMLElement | null>(null);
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
    if (activeTab !== 'communication' || !shouldFocusCommunicationRef.current || !snapshot) return;
    shouldFocusCommunicationRef.current = false;
    window.requestAnimationFrame(() => {
      if (communicationSectionRef.current) {
        communicationSectionRef.current.focus();
        return;
      }
      document.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')?.focus();
    });
  }, [activeTab, snapshot]);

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
      </FluentProvider>
    );
  }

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
          warningCount={snapshot?.warningCount ?? 0}
          warningBreakdown={warningBreakdown}
          onJumpToWarning={handleJumpToWarning}
          changelogVersion={snapshot?.changelogVersion}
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
          communicationUnreadCount={snapshot?.swarmBus?.unreadCount ?? 0}
          hygieneWarningCount={hygieneWarningCount}
          isDark={isDark}
          selectedWorkspace={selectedWorkspace}
          selectedWorkspaceLabel={scope?.label}
          onWorkspaceChange={handleWorkspaceChange}
        />

        <main className={styles.mainContent}>
          {apiError && (
            <MessageBar intent="error" role="alert">
              <MessageBarBody>{apiError}</MessageBarBody>
            </MessageBar>
          )}

          {loading && !snapshot && activeTab !== 'agentsflow-docs' && <LoadingSkeleton styles={styles} />}

          {snapshot && activeTab === 'live' && (
            <>
              <SwarmActivityPulseBar
                swarmBus={snapshot.swarmBus}
                workflowRuns={snapshot.pipeline.workflowRuns}
                workflowRunsSource={snapshot.pipeline.workflowRunsSource}
                monitors={snapshot.monitors.monitors}
                liveConnectionState={liveConnectionState}
                nowMs={nowMs}
                isDark={isDark}
                onOpenCommunication={() => {
                  shouldFocusCommunicationRef.current = true;
                  setActiveTab('communication');
                }}
              />
              <VirtualProjectMastersBoard
                multiWorkspace={snapshot.multiWorkspace}
                nowMs={nowMs}
                isDark={isDark}
                selectedWorkspace={selectedWorkspace}
                onSelectWorkspace={handleWorkspaceChange}
              />
              <RecentShippedTimelineCard
                multiWorkspace={snapshot.multiWorkspace}
                reviewedIssues={snapshot.pipeline.reviewedIssues}
                nowMs={nowMs}
                isDark={isDark}
                selectedWorkspace={selectedWorkspace}
              />
              <MonitorCards
                monitors={snapshot.monitors.monitors}
                monitorsSummary={snapshot.monitors.summary}
                nowMs={nowMs}
                isDark={isDark}
                governance={snapshot.governance}
                pullRequests={snapshot.pipeline.pullRequests}
                onOpenMatrix={() => handleOpenMatrixSync(false)}
              />
              <MainLandingTickerCard pipeline={snapshot.pipeline} nowMs={nowMs} scope={scope} />
              <PipelineCard
                pipeline={snapshot.pipeline}
                monitors={snapshot.monitors.monitors}
                nowMs={nowMs}
                isDark={isDark}
                scope={scope}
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
            <SwarmBusCard
              swarmBus={snapshot.swarmBus}
              nowMs={nowMs}
              liveConnectionState={liveConnectionState}
              sectionRef={communicationSectionRef}
            />
          )}

          {snapshot && activeTab === 'hygiene' && (
            <HygieneAndSyncPanel
              governance={snapshot.governance}
              hygiene={snapshot.hygiene}
              scope={scope}
              availableWorkspaces={snapshot.availableWorkspaces}
              onOpenMatrixSync={handleOpenMatrixSync}
            />
          )}

          {snapshot && activeTab === 'architecture' && (
            <ArchitectureDiagramsView
              snapshot={snapshot}
              isDark={isDark}
              onOpenLive={() => setActiveTab('live')}
              onOpenMatrix={() => handleOpenMatrixSync(false)}
            />
          )}

          {snapshot && activeTab === 'matrix' && (
            <GovernanceMatrixView
              governance={snapshot.governance}
              onlyDrift={onlyDrift}
              onOnlyDriftChange={setOnlyDrift}
              isDark={isDark}
              onOpenDoc={handleOpenDoc}
            />
          )}

          {activeTab === 'agentsflow-docs' && (
            <ConfigDocsView
              key="agentsflow"
              scope="agentsflow"
              isDark={isDark}
              refreshSignal={docsRefreshToken}
              requestedPath={requestedDoc?.scope === 'agentsflow' ? requestedDoc.path : null}
              onConsumeRequestedPath={() => setRequestedDoc(null)}
            />
          )}
        </main>
      </div>
    </FluentProvider>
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
