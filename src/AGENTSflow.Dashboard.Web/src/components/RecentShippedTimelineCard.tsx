import { useMemo, useState } from 'react';
import {
  Button,
  Card,
  Link,
  Text,
  Tooltip,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import { Filter16Regular, History16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type {
  IssueReviewFindingsSummary,
  MultiWorkspaceSummary,
  WorkspaceScope
} from '../types/dashboard';
import { IssueReviewFindingsBlock } from './ReviewFindingsDrawer';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope, scopeLabel } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface RecentShippedTimelineCardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  reviewedIssues?: readonly IssueReviewFindingsSummary[] | null;
  nowMs: number;
  isDark?: boolean;
  selectedWorkspace?: WorkspaceScope;
}

export function extractCommitIssueNumber(subject: string): number | null {
  const match = /\b(?:Close[ds]?|Fix(?:es|ed)?|Resolves?)\s+#(\d{1,6})\b/i.exec(subject);
  if (!match) {
    return null;
  }

  const num = Number.parseInt(match[1], 10);
  return Number.isFinite(num) && num > 0 ? num : null;
}

const DEFAULT_VISIBLE_LIMIT = 8;

const useStyles = makeStyles({
  card: {
    padding: '12px 16px',
    gap: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    flexWrap: 'wrap'
  },
  titleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  list: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  row: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    padding: '6px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    flexWrap: 'wrap'
  },
  rowLeft: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    minWidth: 0,
    flex: '1 1 320px'
  },
  shaLink: {
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    flexShrink: 0
  },
  subject: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1,
    whiteSpace: 'normal',
    wordBreak: 'break-word',
    minWidth: 0,
    flex: '1 1 auto'
  },
  timestamp: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    whiteSpace: 'nowrap',
    flexShrink: 0,
    borderRadius: tokens.borderRadiusSmall
  },
  footerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'flex-start'
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

export function RecentShippedTimelineCard({
  multiWorkspace,
  reviewedIssues,
  nowMs,
  isDark = false,
  selectedWorkspace
}: RecentShippedTimelineCardProps) {
  const styles = useStyles();
  const scopeValue: WorkspaceScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  const [showAll, setShowAll] = useState(false);

  const projectOptions = useMemo(() => {
    if (!multiWorkspace) {
      return [];
    }

    const seen = new Set<string>();
    const options: { id: WorkspaceScope; name: string }[] = [];
    const add = (workspaceId: string, name: string) => {
      const id = normalizeWorkspaceScope(workspaceId);
      if (id && id !== 'all' && !seen.has(id)) {
        seen.add(id);
        options.push({ id, name });
      }
    };
    for (const p of multiWorkspace.projects) {
      add(p.workspaceId, p.displayName);
    }
    for (const c of multiWorkspace.recentShipped24h) {
      add(c.workspaceId, c.projectName);
    }
    return options;
  }, [multiWorkspace]);

  const reviewByRepoIssue = useMemo(() => {
    const map = new Map<string, IssueReviewFindingsSummary>();
    for (const item of reviewedIssues ?? []) {
      map.set(`${item.repo.toLowerCase()}|${item.issueNumber}`, item);
    }
    return map;
  }, [reviewedIssues]);

  if (!multiWorkspace) {
    return null;
  }

  const activeFilter: WorkspaceScope =
    scopeValue !== 'all' && !projectOptions.some((o) => o.id === scopeValue) ? 'all' : scopeValue;

  const filteredCommits =
    activeFilter === 'all'
      ? multiWorkspace.recentShipped24h
      : multiWorkspace.recentShipped24h.filter(
          (c) => normalizeWorkspaceScope(c.workspaceId) === activeFilter
        );

  const visibleCommits = showAll
    ? filteredCommits
    : filteredCommits.slice(0, DEFAULT_VISIBLE_LIMIT);
  const hiddenCount = Math.max(0, filteredCommits.length - visibleCommits.length);

  const commitLabel = multiWorkspace.totalCommits24h === 1 ? 'commit' : 'commits';
  const projectLabel = multiWorkspace.activeWorkspaces24h === 1 ? 'project' : 'projects';

  return (
    <section aria-label="24h Shipped Velocity">
      <Card className={styles.card}>
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <History16Regular aria-hidden="true" />
            <h2 className={styles.title}>24h Shipped Velocity</h2>
            <StatusBadge
              tone={multiWorkspace.totalCommits24h > 0 ? 'ok' : 'neutral'}
              size="small"
            >
              <span className="tabular">
                {multiWorkspace.totalCommits24h} {commitLabel} across{' '}
                {multiWorkspace.activeWorkspaces24h} {projectLabel} in 24h
              </span>
            </StatusBadge>
          </div>

          <ContextChip
            size="small"
            appearance={activeFilter !== 'all' ? 'tint' : 'outline'}
            icon={<Filter16Regular aria-hidden="true" />}
          >
            Scope: {activeFilter === 'all' ? 'All Projects' : (projectOptions.find((o) => o.id === activeFilter)?.name ?? scopeLabel(activeFilter))}
          </ContextChip>
        </div>

        {filteredCommits.length === 0 ? (
          <Text className={styles.empty}>
            No commits shipped in the last 24h{activeFilter !== 'all' ? ` for ${activeFilter}` : ''}.
          </Text>
        ) : (
          <ul className={styles.list} aria-label="Commits shipped in the last 24 hours">
            {visibleCommits.map((item) => {
              const issueNumber = extractCommitIssueNumber(item.subject);
              const repoSlug = (item.gitHubRepository ?? item.githubRepository ?? '').trim().toLowerCase();
              const matchedReview =
                issueNumber !== null && repoSlug.length > 0
                  ? reviewByRepoIssue.get(`${repoSlug}|${issueNumber}`)
                  : undefined;

              return (
                <li
                  key={`${item.workspaceId}-${item.commitSha}`}
                  className={styles.row}
                  style={{ flexDirection: 'column', alignItems: 'stretch' }}
                >
                  <div
                    style={{
                      display: 'flex',
                      alignItems: 'center',
                      justifyContent: 'space-between',
                      gap: '10px',
                      flexWrap: 'wrap'
                    }}
                  >
                    <div className={styles.rowLeft}>
                      <ContextChip size="small">{item.projectName}</ContextChip>
                      <Link
                        href={item.commitUrl}
                        target="_blank"
                        rel="noreferrer"
                        className={`${styles.shaLink} mono`}
                        aria-label={`Commit ${item.shortSha} in ${item.projectName}: ${item.subject} (opens in new tab)`}
                      >
                        {item.shortSha}
                      </Link>
                      <Text className={styles.subject}>{item.subject}</Text>
                    </div>
                    <Tooltip content={formatAbsoluteEn(item.committedAtUtc)} relationship="description">
                      <span className={`${styles.timestamp} tabular`}>
                        {formatRelativeTimeEn(item.committedAtUtc, nowMs)}
                      </span>
                    </Tooltip>
                  </div>
                  {matchedReview && (
                    <IssueReviewFindingsBlock summary={matchedReview} isDark={isDark} />
                  )}
                </li>
              );
            })}
          </ul>
        )}

        {filteredCommits.length > DEFAULT_VISIBLE_LIMIT && (
          <div className={styles.footerRow}>
            <Button
              size="small"
              appearance="subtle"
              onClick={() => setShowAll((prev) => !prev)}
            >
              {showAll ? 'Show fewer' : `Show all (${filteredCommits.length}) · ${hiddenCount} more`}
            </Button>
          </div>
        )}
      </Card>
    </section>
  );
}
