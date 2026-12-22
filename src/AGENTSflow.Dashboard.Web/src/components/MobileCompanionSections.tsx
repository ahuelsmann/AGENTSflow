import { useState } from 'react';
import { Badge, Button, Card, Link, Text, tokens } from '@fluentui/react-components';
import {
  Bot16Regular,
  History16Regular,
  PeopleTeam16Regular,
  ShieldCheckmark16Regular
} from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../api/dashboardClient';
import { getToneStyles, type StatusKey } from '../theme/mobaFluentTheme';
import type {
  ActiveAgentsSummary,
  ActiveIssueInfo,
  IssueReviewFindingsSummary,
  MonitorInfo,
  ShippedCommitInfo,
  SubAgentModelCount
} from '../types/dashboard';
import { KanbanStatusBadge, RiskClassBadge, isSafeHttpUrl } from './PipelineBadgesAndPills';
import { extractCommitIssueNumber } from './RecentShippedTimelineCard';
import { IssueReviewFindingsBlock } from './ReviewFindingsDrawer';
import { ProfileBadge, resolveModelVisual } from './RoleAndModelIcons';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';
import type { MobileCompanionStyles } from './mobileCompanionStyles';

const DEFAULT_MOBILE_COMMIT_LIMIT = 8;

function resolveMonitorStatus(monitor: MonitorInfo): { label: string; tone: StatusKey } {
  switch (monitor.state) {
    case 'busy':
      return { label: 'Busy', tone: 'ok' };
    case 'idle':
      return { label: 'Ready', tone: 'ok' };
    case 'standby':
      return { label: 'Standby', tone: 'neutral' };
    case 'rate_limited':
      return {
        label: monitor.rateLimitResetLabel
          ? `Quota Pause (${monitor.rateLimitResetLabel})`
          : 'Quota Pause',
        tone: 'warn'
      };
    case 'unavailable':
      return { label: 'Unavailable', tone: 'neutral' };
    default:
      return { label: 'Offline', tone: 'neutral' };
  }
}

export function MobileActiveAgentsCard({
  monitors,
  monitorsSummary,
  subAgentsByModel,
  isDark,
  styles
}: {
  monitors: readonly MonitorInfo[];
  monitorsSummary: ActiveAgentsSummary;
  subAgentsByModel: readonly SubAgentModelCount[];
  isDark: boolean;
  styles: MobileCompanionStyles;
}) {
  return (
    <section aria-label="Active Agents">
      <Card className={styles.card}>
        <div className={styles.cardHeader}>
          <div className={styles.cardTitleGroup}>
            <PeopleTeam16Regular aria-hidden="true" />
            <h2 className={styles.cardTitle}>Active Agents</h2>
          </div>
          <StatusBadge tone={monitorsSummary.totalActiveAgents > 0 ? 'ok' : 'neutral'} size="small">
            <span className="tabular">
              {monitorsSummary.standingMonitorsOnline}/{monitorsSummary.standingMonitorsTotal} online
              {monitorsSummary.totalActiveAgents > 0 ? ` · ${monitorsSummary.totalActiveAgents} active` : ''}
              {(monitorsSummary.recentSubAgentsTotal ?? 0) > 0
                ? ` · ${monitorsSummary.recentSubAgentsTotal} recent`
                : ''}
            </span>
          </StatusBadge>
        </div>

        <ul className={styles.list} aria-label="Core Council monitors">
          {monitors.map((monitor) => {
            const visual = resolveModelVisual(monitor.model ?? monitor.displayName);
            const toneStyles = getToneStyles(visual.tone, isDark);
            const stateBadge = resolveMonitorStatus(monitor);
            const detailedSubs = monitor.activeSubAgents ?? [];
            const activeFromDetails = detailedSubs.filter(
              (s) => s.status.trim().toLowerCase() !== 'recent'
            ).length;
            const recentFromDetails = detailedSubs.length - activeFromDetails;
            const subCount =
              detailedSubs.length > 0 ? activeFromDetails : (monitor.activeSubAgentCount ?? 0);
            const recentSubCount =
              detailedSubs.length > 0 ? recentFromDetails : (monitor.recentSubAgentCount ?? 0);

            return (
              <li key={monitor.id} className={styles.row}>
                <div className={styles.agentRowTop}>
                  <div className={styles.agentIdentity}>
                    <span
                      style={{ display: 'inline-flex', alignItems: 'center', color: toneStyles.fg, flexShrink: 0 }}
                      aria-hidden="true"
                    >
                      {visual.icon}
                    </span>
                    <Text className={styles.agentName}>{monitor.displayName}</Text>
                    <ProfileBadge profile={monitor.profile} isDark={isDark} />
                  </div>

                  <div className={styles.chipsWrap}>
                    {subCount > 0 && (
                      <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
                        <Bot16Regular style={{ width: 12, height: 12, marginRight: 3 }} aria-hidden="true" />
                        +{subCount}
                      </Badge>
                    )}
                    {recentSubCount > 0 && (
                      <Badge appearance="outline" color="subtle" shape="rounded" size="small" className="tabular">
                        {recentSubCount} recent
                      </Badge>
                    )}
                    <StatusBadge tone={stateBadge.tone} size="small">
                      {stateBadge.label}
                    </StatusBadge>
                  </div>
                </div>
              </li>
            );
          })}
        </ul>

        {subAgentsByModel.length > 0 && (
          <div className={styles.chipsWrap} role="group" aria-label="Active sub-agents by model">
            {subAgentsByModel.map((entry) => {
              const visual = resolveModelVisual(entry.model);
              const chipStyles = getToneStyles(visual.tone, isDark);
              return (
                <span
                  key={entry.model}
                  className={styles.subAgentChip}
                  style={{
                    backgroundColor: chipStyles.bg,
                    border: `1px solid ${chipStyles.border}`,
                    color: chipStyles.fg
                  }}
                >
                  <span className={styles.dot} style={{ backgroundColor: chipStyles.solid }} aria-hidden="true" />
                  <span>{entry.model}:</span>
                  <span className="tabular" style={{ fontWeight: 600 }}>
                    {entry.count}
                  </span>
                </span>
              );
            })}
          </div>
        )}
      </Card>
    </section>
  );
}

export function MobileActiveIssuesCard({
  openIssues,
  isDark,
  styles
}: {
  openIssues: readonly ActiveIssueInfo[];
  isDark: boolean;
  styles: MobileCompanionStyles;
}) {
  return (
    <section aria-label="Active Issues and Review Findings">
      <Card className={styles.card}>
        <div className={styles.cardHeader}>
          <div className={styles.cardTitleGroup}>
            <ShieldCheckmark16Regular aria-hidden="true" />
            <h2 className={styles.cardTitle}>Open Issues &amp; Reviews</h2>
          </div>
          <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
            {openIssues.length} open
          </Badge>
        </div>

        {openIssues.length === 0 ? (
          <Text className={styles.mutedMeta}>No open issues currently in progress or review.</Text>
        ) : (
          <ul className={styles.list} aria-label="Open issues list">
            {openIssues.map((issue) => (
              <li key={`${issue.workspaceId ?? 'default'}-${issue.number}`} className={styles.row}>
                <div className={styles.chipsWrap}>
                  {issue.projectDisplayName && (
                    <ContextChip size="small" appearance="tint">
                      {issue.projectDisplayName}
                    </ContextChip>
                  )}
                  {isSafeHttpUrl(issue.url) ? (
                    <Link
                      href={issue.url}
                      target="_blank"
                      rel="noreferrer"
                      className="mono"
                      style={{ fontWeight: tokens.fontWeightSemibold }}
                    >
                      #{issue.number}
                    </Link>
                  ) : (
                    <Text className="mono" weight="semibold">
                      #{issue.number}
                    </Text>
                  )}
                  <KanbanStatusBadge status={issue.kanbanStatus} />
                  {issue.riskClass && <RiskClassBadge riskClass={issue.riskClass} />}
                </div>
                <Text className={styles.issueTitle}>{issue.title}</Text>
                {issue.reviewFindings && (
                  <IssueReviewFindingsBlock summary={issue.reviewFindings} isDark={isDark} />
                )}
              </li>
            ))}
          </ul>
        )}
      </Card>
    </section>
  );
}

export function MobileRecentCommitsCard({
  commits,
  reviewByRepoIssue,
  nowMs,
  isDark,
  styles
}: {
  commits: readonly ShippedCommitInfo[];
  reviewByRepoIssue: ReadonlyMap<string, IssueReviewFindingsSummary>;
  nowMs: number;
  isDark: boolean;
  styles: MobileCompanionStyles;
}) {
  const [showAllCommits, setShowAllCommits] = useState(false);
  const visibleCommits = showAllCommits ? commits : commits.slice(0, DEFAULT_MOBILE_COMMIT_LIMIT);

  return (
    <section aria-label="24h Shipped Commits">
      <Card className={styles.card}>
        <div className={styles.cardHeader}>
          <div className={styles.cardTitleGroup}>
            <History16Regular aria-hidden="true" />
            <h2 className={styles.cardTitle}>24h Shipped Commits</h2>
          </div>
          <StatusBadge tone={commits.length > 0 ? 'ok' : 'neutral'} size="small">
            <span className="tabular">{commits.length}</span>
          </StatusBadge>
        </div>

        {commits.length === 0 ? (
          <Text className={styles.mutedMeta}>No commits shipped in the last 24h.</Text>
        ) : (
          <ul className={styles.list} aria-label="Recent 24h shipped commits">
            {visibleCommits.map((commit) => {
              const issueNumber = extractCommitIssueNumber(commit.subject);
              const repoSlug = (commit.gitHubRepository ?? commit.githubRepository ?? '').trim().toLowerCase();
              const matchedReview =
                issueNumber !== null && repoSlug.length > 0
                  ? reviewByRepoIssue.get(`${repoSlug}|${issueNumber}`)
                  : undefined;

              return (
                <li key={`${commit.workspaceId}-${commit.commitSha}`} className={styles.row}>
                  <div className={styles.commitHeader}>
                    <div className={styles.chipsWrap}>
                      <ContextChip size="small">{commit.projectName}</ContextChip>
                      {isSafeHttpUrl(commit.commitUrl) ? (
                        <Link
                          href={commit.commitUrl}
                          target="_blank"
                          rel="noreferrer"
                          className="mono"
                          style={{ fontWeight: tokens.fontWeightSemibold }}
                        >
                          {commit.shortSha}
                        </Link>
                      ) : (
                        <Text className="mono" weight="semibold">
                          {commit.shortSha}
                        </Text>
                      )}
                    </div>
                    <Text size={200} className={`${styles.mutedMeta} tabular`}>
                      {formatRelativeTimeEn(commit.committedAtUtc, nowMs)}
                    </Text>
                  </div>
                  <Text className={styles.commitSubject}>{commit.subject}</Text>
                  {matchedReview && <IssueReviewFindingsBlock summary={matchedReview} isDark={isDark} />}
                </li>
              );
            })}
          </ul>
        )}

        {commits.length > DEFAULT_MOBILE_COMMIT_LIMIT && (
          <Button
            size="small"
            appearance="subtle"
            aria-expanded={showAllCommits}
            onClick={() => setShowAllCommits((prev) => !prev)}
          >
            {showAllCommits ? 'Show fewer' : `Show all (${commits.length})`}
          </Button>
        )}
      </Card>
    </section>
  );
}
