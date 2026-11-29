import { useMemo, useState } from 'react';
import {
  Button,
  Card,
  Link,
  Text,
  ToggleButton,
  Tooltip,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import { History16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { MultiWorkspaceSummary, WorkspaceScope } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface RecentShippedTimelineCardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark?: boolean;
  selectedWorkspace?: WorkspaceScope;
  onSelectWorkspace?: (workspace: WorkspaceScope) => void;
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
  filters: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    flexWrap: 'wrap'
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
  nowMs,
  selectedWorkspace,
  onSelectWorkspace
}: RecentShippedTimelineCardProps) {
  const styles = useStyles();
  const [localScope, setLocalScope] = useState<WorkspaceScope>('all');
  const scopeValue = selectedWorkspace ?? localScope;
  const setScope = (next: WorkspaceScope) => {
    if (onSelectWorkspace) {
      onSelectWorkspace(next);
    } else {
      setLocalScope(next);
    }
  };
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

          <div
            className={styles.filters}
            role="group"
            aria-label="Filter 24h shipped commits by project"
          >
            <ToggleButton
              size="small"
              appearance={activeFilter === 'all' ? 'primary' : 'subtle'}
              checked={activeFilter === 'all'}
              onClick={() => setScope('all')}
            >
              All
            </ToggleButton>
            {projectOptions.map((option) => (
              <ToggleButton
                key={option.id}
                size="small"
                appearance={activeFilter === option.id ? 'primary' : 'subtle'}
                checked={activeFilter === option.id}
                onClick={() => setScope(option.id)}
              >
                {option.name}
              </ToggleButton>
            ))}
          </div>
        </div>

        {filteredCommits.length === 0 ? (
          <Text className={styles.empty}>
            No commits shipped in the last 24h{activeFilter !== 'all' ? ` for ${activeFilter}` : ''}.
          </Text>
        ) : (
          <ul className={styles.list} aria-label="Commits shipped in the last 24 hours">
            {visibleCommits.map((item) => (
              <li key={`${item.workspaceId}-${item.commitSha}`} className={styles.row}>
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
                  <span tabIndex={0} className={`${styles.timestamp} tabular`}>
                    {formatRelativeTimeEn(item.committedAtUtc, nowMs)}
                  </span>
                </Tooltip>
              </li>
            ))}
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
