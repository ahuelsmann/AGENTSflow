import { Badge, Card, Link, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  Bot16Regular,
  BranchFork16Regular,
  Open16Regular,
  PeopleTeam16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type {
  ActiveIssueInfo,
  MonitorsResponse,
  MultiWorkspaceSummary,
  OnDemandSpecialistStatus,
  TeamPersonaInfo,
  WorktreeInfo,
  WorkspaceScope
} from '../types/dashboard';
import { LiveMasterAgentsStrip } from './LiveMasterAgentsStrip';
import { OnDemandSpecialistsStrip } from './OnDemandSpecialistsStrip';
import { ModelBadge } from './RoleAndModelIcons';
import { resolveLiveSubAgentEntries, sortMasterMonitors } from './liveAgentActivityHelpers';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

const useStyles = makeStyles({
  card: {
    padding: '12px 16px',
    gap: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  titleGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  statusGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  feedList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  feedRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '7px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  feedLeft: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    minWidth: 0,
    flex: '1 1 420px'
  },
  feedRight: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    flexShrink: 0
  },
  taskText: {
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    minWidth: 0,
    wordBreak: 'break-word'
  },
  shortId: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3
  },
  emptyFeed: {
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  }
});

interface LiveAgentActivitySectionProps {
  monitorsResponse: MonitorsResponse;
  activeIssues?: readonly ActiveIssueInfo[] | null;
  worktrees?: readonly WorktreeInfo[] | null;
  multiWorkspace?: MultiWorkspaceSummary | null;
  teamPersonas?: readonly TeamPersonaInfo[] | null;
  onDemandSpecialists?: readonly OnDemandSpecialistStatus[] | null;
  selectedWorkspace?: WorkspaceScope;
  snapshotWorkspaceId?: string | null;
  nowMs: number;
  isDark: boolean;
}

export function LiveAgentActivitySection({
  monitorsResponse,
  activeIssues,
  worktrees,
  multiWorkspace,
  teamPersonas,
  onDemandSpecialists,
  selectedWorkspace = 'all',
  snapshotWorkspaceId,
  nowMs,
  isDark
}: LiveAgentActivitySectionProps) {
  const styles = useStyles();
  const orderedMasters = sortMasterMonitors(monitorsResponse.monitors);
  const subAgentEntries = resolveLiveSubAgentEntries({
    monitors: orderedMasters,
    activeIssues,
    worktrees,
    multiWorkspace,
    selectedWorkspace,
    snapshotWorkspaceId
  });

  const onlineMasters = orderedMasters.filter(
    (m) => m.state === 'busy' || m.state === 'idle' || m.state === 'standby'
  ).length;
  const activeDetailedCount = subAgentEntries.filter(
    (e) => !e.isAggregateFallback && e.status.trim().toLowerCase() !== 'recent'
  ).length;
  const recentDetailedCount = subAgentEntries.filter(
    (e) => !e.isAggregateFallback && e.status.trim().toLowerCase() === 'recent'
  ).length;
  const aggregateFallbackCount = subAgentEntries.filter((e) => e.isAggregateFallback).length;
  const monitorActiveCount = orderedMasters.reduce((sum, m) => {
    const detailed = m.activeSubAgents ?? [];
    if (detailed.length > 0) {
      return sum + detailed.filter((s) => s.status.trim().toLowerCase() !== 'recent').length;
    }
    return sum + (m.activeSubAgentCount ?? 0);
  }, 0);
  const hasAnyDetailedSubAgents = orderedMasters.some((m) => (m.activeSubAgents?.length ?? 0) > 0);
  const totalRunningCount = hasAnyDetailedSubAgents
    ? monitorActiveCount
    : (monitorsResponse.summary?.activeSubAgentsTotal ?? monitorActiveCount);
  const effectiveLiveCount = Math.max(activeDetailedCount + aggregateFallbackCount, totalRunningCount);
  const okColors = getStatusStyles('ok', isDark);

  return (
    <section aria-label="Live Agent Activity">
      <Card className={styles.card} appearance="filled">
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <PeopleTeam16Regular aria-hidden="true" />
            <h2 className={styles.title}>Live Agent Activity</h2>
            <StatusBadge
              tone={effectiveLiveCount > 0 ? 'ok' : 'neutral'}
              icon={
                effectiveLiveCount > 0 ? (
                  <span className="pulse-dot" aria-hidden="true" />
                ) : (
                  <Bot16Regular aria-hidden="true" />
                )
              }
            >
              <span className="tabular">
                {effectiveLiveCount} {effectiveLiveCount === 1 ? 'Live Sub-Agent' : 'Live Sub-Agents'}
              </span>
            </StatusBadge>
            {recentDetailedCount > 0 && (
              <ContextChip appearance="outline" className="tabular">
                {recentDetailedCount} Recent
              </ContextChip>
            )}
          </div>

          <div className={styles.statusGroup}>
            <ContextChip appearance="outline" className="tabular">
              {onlineMasters}/{orderedMasters.length} Masters Ready
            </ContextChip>
          </div>
        </div>

        {subAgentEntries.length === 0 ? (
          <div className={styles.emptyFeed}>
            <Text size={200}>
              No sub-agents actively executing right now — standing Master Agents are on standby.
            </Text>
          </div>
        ) : (
          <ul className={styles.feedList} aria-label="Running sub-agents">
            {subAgentEntries.map((entry) => (
              <li key={entry.key} className={styles.feedRow}>
                <div className={styles.feedLeft}>
                  <ContextChip
                    size="small"
                    appearance="outline"
                    title={`Parent Master: ${entry.parentDisplayName} (${entry.parentProfile})`}
                  >
                    {entry.parentDisplayName}
                  </ContextChip>

                  <ModelBadge model={entry.model} isDark={isDark} />

                  {entry.projectLabel && (
                    <ContextChip size="small" appearance="tint">
                      {entry.projectLabel}
                    </ContextChip>
                  )}

                  {entry.issueNumber !== null &&
                    (entry.issueUrl ? (
                      <Link
                        href={entry.issueUrl}
                        target="_blank"
                        rel="noreferrer"
                        className="mono"
                        style={{
                          display: 'inline-flex',
                          alignItems: 'center',
                          gap: 3,
                          fontWeight: tokens.fontWeightSemibold,
                          fontSize: tokens.fontSizeBase200,
                          flexShrink: 0
                        }}
                        title={entry.issueTitle ?? `Open #${entry.issueNumber} on GitHub`}
                      >
                        #{entry.issueNumber}
                        <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                      </Link>
                    ) : (
                      <span
                        className="mono"
                        style={{
                          fontWeight: tokens.fontWeightSemibold,
                          fontSize: tokens.fontSizeBase200
                        }}
                      >
                        #{entry.issueNumber}
                      </span>
                    ))}

                  <Text className={styles.taskText} title={entry.issueTitle ?? entry.taskLabel}>
                    {entry.taskLabel}
                  </Text>

                  {entry.branchLabel && (
                    <ContextChip
                      size="small"
                      mono
                      icon={<BranchFork16Regular style={{ width: 12, height: 12 }} />}
                      title={`Active worktree branch: ${entry.branchLabel}`}
                    >
                      {entry.branchLabel}
                    </ContextChip>
                  )}

                  <span className={`${styles.shortId} mono`}>{entry.shortId}</span>
                </div>

                <div className={styles.feedRight}>
                  <Badge appearance="tint" color="subtle" shape="rounded" size="small">
                    {entry.evidenceSource}
                  </Badge>
                  <StatusBadge
                    tone={entry.status.trim().toLowerCase() === 'recent' ? 'neutral' : 'ok'}
                    size="small"
                    icon={
                      entry.status.trim().toLowerCase() === 'recent' ? undefined : (
                        <span
                          className="pulse-dot"
                          style={{ backgroundColor: okColors.solid }}
                          aria-hidden="true"
                        />
                      )
                    }
                  >
                    {entry.status}
                  </StatusBadge>
                  {entry.parentLastActivityUtc && (
                    <Text
                      size={100}
                      className="tabular"
                      style={{ color: tokens.colorNeutralForeground3 }}
                      title={formatAbsoluteEn(entry.parentLastActivityUtc)}
                    >
                      {formatRelativeTimeEn(entry.parentLastActivityUtc, nowMs)}
                    </Text>
                  )}
                </div>
              </li>
            ))}
          </ul>
        )}

        <LiveMasterAgentsStrip
          masters={orderedMasters}
          teamPersonas={teamPersonas}
          nowMs={nowMs}
          isDark={isDark}
        />
        <OnDemandSpecialistsStrip specialists={onDemandSpecialists} isDark={isDark} />
      </Card>
    </section>
  );
}
