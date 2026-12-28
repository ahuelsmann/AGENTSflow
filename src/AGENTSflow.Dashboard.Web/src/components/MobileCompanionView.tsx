import { useMemo } from 'react';
import {
  Button,
  Card,
  MessageBar,
  MessageBarBody,
  Select,
  Skeleton,
  SkeletonItem
} from '@fluentui/react-components';
import {
  ArrowClockwise16Regular,
  Desktop16Regular,
  Eye16Regular,
  WeatherMoon16Regular,
  WeatherSunny16Regular
} from '@fluentui/react-icons';
import type { LiveConnectionState } from '../api/swarmHubClient';
import { getStatusStyles, type StatusKey } from '../theme/mobaFluentTheme';
import type {
  ActiveIssueInfo,
  DashboardSnapshot,
  IssueReviewFindingsSummary,
  ThemePreference,
  WorkspaceScope
} from '../types/dashboard';
import { deriveActiveAgentsSummary, deriveSubAgentsByModel } from './ActiveAgentsStrip';
import {
  StuckHandoffWatchdogPill,
  filterStuckHandoffsByScope
} from './StuckHandoffWatchdogPill';
import { LiveStoppedRuns } from './LiveStoppedRuns';
import { BuildFreshnessBadge } from './shared/BuildFreshnessBadge';
import {
  MobileActiveAgentsCard,
  MobileActiveIssuesCard,
  MobileRecentCommitsCard
} from './MobileCompanionSections';
import { useMobileCompanionStyles } from './mobileCompanionStyles';
import { ContextChip } from './shared/ContextChip';
import {
  buildProjectScopeOptions,
  isLanBindOrOrigin,
  normalizeWorkspaceScope
} from './shared/projectScope';

import { MOBILE_VIEWPORT_MEDIA_QUERY } from './shared/viewport';

export { MOBILE_VIEWPORT_MEDIA_QUERY };

interface MobileCompanionViewProps {
  snapshot: DashboardSnapshot | null;
  loading: boolean;
  refreshing: boolean;
  apiError: string | null;
  themePreference: ThemePreference;
  onThemeChange: (pref: ThemePreference) => void;
  isDark: boolean;
  selectedWorkspace: WorkspaceScope;
  onWorkspaceChange: (workspace: WorkspaceScope) => void;
  nowMs: number;
  liveConnectionState: LiveConnectionState;
  onRefresh: () => void;
  onSwitchToDesktop: () => void;
}

function selectMobileIssues(activeIssues: readonly ActiveIssueInfo[] | undefined): ActiveIssueInfo[] {
  if (!activeIssues || activeIssues.length === 0) {
    return [];
  }

  const inProgress = activeIssues.filter((i) => i.kanbanStatus.toLowerCase() === 'in progress');
  const inReview = activeIssues.filter((i) => i.kanbanStatus.toLowerCase() === 'in review');
  return [...inProgress, ...inReview];
}

export function MobileCompanionView({
  snapshot,
  loading,
  refreshing,
  apiError,
  themePreference,
  onThemeChange,
  isDark,
  selectedWorkspace,
  onWorkspaceChange,
  nowMs,
  liveConnectionState,
  onRefresh,
  onSwitchToDesktop
}: MobileCompanionViewProps) {
  const styles = useMobileCompanionStyles();
  const isLan = isLanBindOrOrigin(snapshot?.bindAddress);
  const scopeOptions = buildProjectScopeOptions(snapshot?.availableWorkspaces);
  const connectionTone: StatusKey =
    liveConnectionState === 'live' ? 'ok' : liveConnectionState === 'reconnecting' ? 'warn' : 'neutral';
  const connectionStyles = getStatusStyles(connectionTone, isDark);

  const monitorsSummary = useMemo(
    () => (snapshot ? deriveActiveAgentsSummary(snapshot.monitors) : null),
    [snapshot]
  );
  const subAgentsByModel = useMemo(
    () => (snapshot ? deriveSubAgentsByModel(snapshot.monitors).filter((m) => m.count > 0) : []),
    [snapshot]
  );
  const openIssues = useMemo(
    () => selectMobileIssues(snapshot?.pipeline.activeIssues),
    [snapshot]
  );
  const reviewByRepoIssue = useMemo(() => {
    const map = new Map<string, IssueReviewFindingsSummary>();
    for (const item of snapshot?.pipeline.reviewedIssues ?? []) {
      map.set(`${item.repo.toLowerCase()}|${item.issueNumber}`, item);
    }
    return map;
  }, [snapshot]);
  const filteredCommits = useMemo(() => {
    const commits = snapshot?.multiWorkspace?.recentShipped24h ?? [];
    const scope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
    if (scope === 'all') {
      return commits;
    }
    return commits.filter((c) => normalizeWorkspaceScope(c.workspaceId) === scope);
  }, [snapshot, selectedWorkspace]);

  const scopedStuckHandoffs = useMemo(
    () => filterStuckHandoffsByScope(snapshot?.swarmBus?.stuckHandoffs, selectedWorkspace),
    [snapshot, selectedWorkspace]
  );

  const nextTheme: ThemePreference =
    themePreference === 'system' ? 'light' : themePreference === 'light' ? 'dark' : 'system';
  const themeLabel =
    themePreference === 'light' ? 'Light' : themePreference === 'dark' ? 'Dark' : 'System';
  const nextThemeLabel = `Theme: ${themeLabel} — switch to ${nextTheme}`;

  return (
    <div id="live-top" className={styles.shell} data-testid="mobile-companion-view">
      <header className={styles.header}>
        <div className={styles.headerInner}>
          <div className={styles.brandRow}>
            <div className={styles.brandGroup}>
              <h1 className={styles.title}>AGENTSflow</h1>
              {snapshot?.changelogVersion && (
                <ContextChip appearance="outline" size="small" className="mono">
                  v{snapshot.changelogVersion}
                </ContextChip>
              )}
              <BuildFreshnessBadge buildFreshness={snapshot?.buildFreshness} nowMs={nowMs} size="small" />
              <ContextChip size="small" appearance="tint" icon={<Eye16Regular aria-hidden="true" />}>
                <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5 }}>
                  <span
                    className={styles.dot}
                    style={{ backgroundColor: connectionStyles.solid }}
                    aria-hidden="true"
                  />
                  <span>{isLan ? 'LAN · Read-Only' : 'Live · Read-Only'}</span>
                </span>
              </ContextChip>
            </div>

            <Button
              size="small"
              appearance="subtle"
              icon={<Desktop16Regular aria-hidden="true" />}
              onClick={onSwitchToDesktop}
              aria-label="Switch to desktop view"
            >
              Desktop view
            </Button>
          </div>

          <div className={styles.controlsRow}>
            <Select
              size="small"
              aria-label="Project scope"
              value={selectedWorkspace}
              className={styles.scopeSelect}
              onChange={(_, data) => {
                onWorkspaceChange(normalizeWorkspaceScope(data.value) ?? 'all');
              }}
            >
              {scopeOptions.map((opt) => (
                <option key={opt.id} value={opt.id}>
                  {opt.label}
                </option>
              ))}
            </Select>

            <Button
              size="small"
              appearance="subtle"
              disabled={refreshing}
              onClick={onRefresh}
              aria-label="Refresh dashboard"
              icon={
                <ArrowClockwise16Regular className={refreshing ? 'spin' : undefined} aria-hidden="true" />
              }
            >
              Refresh
            </Button>

            <Button
              size="small"
              appearance="subtle"
              onClick={() => onThemeChange(nextTheme)}
              aria-label={nextThemeLabel}
              title={`Theme: ${themePreference}`}
              icon={
                themePreference === 'light' ? (
                  <WeatherSunny16Regular aria-hidden="true" />
                ) : themePreference === 'dark' ? (
                  <WeatherMoon16Regular aria-hidden="true" />
                ) : (
                  <Desktop16Regular aria-hidden="true" />
                )
              }
            >
              {themeLabel}
            </Button>
          </div>
        </div>
      </header>

      <main className={styles.main}>
        <StuckHandoffWatchdogPill
          alerts={scopedStuckHandoffs}
          isDark={isDark}
          variant="banner"
        />
        {apiError && (
          <MessageBar intent="error" role="alert">
            <MessageBarBody>{apiError}</MessageBarBody>
          </MessageBar>
        )}

        {loading && !snapshot && (
          <Card className={styles.card} aria-label="Loading mobile dashboard">
            <Skeleton>
              <SkeletonItem size={24} style={{ width: '55%', marginBottom: 8 }} />
              <SkeletonItem size={48} style={{ width: '100%', marginBottom: 8 }} />
              <SkeletonItem size={48} style={{ width: '100%' }} />
            </Skeleton>
          </Card>
        )}

        {snapshot && monitorsSummary && (
          <>
            <MobileActiveAgentsCard
              monitors={snapshot.monitors.monitors}
              monitorsSummary={monitorsSummary}
              subAgentsByModel={subAgentsByModel}
              isDark={isDark}
              styles={styles}
            />
            <LiveStoppedRuns
              runs={snapshot.pipeline.workflowRuns}
              source={snapshot.pipeline.workflowRunsSource}
              nowMs={nowMs}
              standalone
            />
            <MobileActiveIssuesCard openIssues={openIssues} isDark={isDark} styles={styles} />
            <MobileRecentCommitsCard
              commits={filteredCommits}
              reviewByRepoIssue={reviewByRepoIssue}
              nowMs={nowMs}
              isDark={isDark}
              styles={styles}
            />
          </>
        )}
      </main>
    </div>
  );
}
