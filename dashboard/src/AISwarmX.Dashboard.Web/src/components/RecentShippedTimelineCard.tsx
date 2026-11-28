import { useMemo, useState } from 'react';
import {
  Button,
  Card,
  Link,
  Text,
  ToggleButton,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import { History16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { MultiWorkspaceSummary } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

interface RecentShippedTimelineCardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark?: boolean;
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
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    minWidth: 0,
    flex: '1 1 auto'
  },
  timestamp: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    whiteSpace: 'nowrap',
    flexShrink: 0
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
  nowMs
}: RecentShippedTimelineCardProps) {
  const styles = useStyles();
  const [selectedProject, setSelectedProject] = useState<string>('all');
  const [showAll, setShowAll] = useState(false);

  const projectNames = useMemo(() => {
    if (!multiWorkspace) {
      return [];
    }

    const seen = new Set<string>();
    const names: string[] = [];
    for (const p of multiWorkspace.projects) {
      if (!seen.has(p.displayName)) {
        seen.add(p.displayName);
        names.push(p.displayName);
      }
    }
    for (const c of multiWorkspace.recentShipped24h) {
      if (!seen.has(c.projectName)) {
        seen.add(c.projectName);
        names.push(c.projectName);
      }
    }
    return names;
  }, [multiWorkspace]);

  if (!multiWorkspace) {
    return null;
  }

  const activeFilter =
    selectedProject !== 'all' && !projectNames.includes(selectedProject)
      ? 'all'
      : selectedProject;

  const filteredCommits =
    activeFilter === 'all'
      ? multiWorkspace.recentShipped24h
      : multiWorkspace.recentShipped24h.filter((c) => c.projectName === activeFilter);

  const visibleCommits = showAll
    ? filteredCommits
    : filteredCommits.slice(0, DEFAULT_VISIBLE_LIMIT);
  const hiddenCount = Math.max(0, filteredCommits.length - visibleCommits.length);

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
                {multiWorkspace.totalCommits24h} commits across{' '}
                {multiWorkspace.activeWorkspaces24h} projects in 24h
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
              onClick={() => setSelectedProject('all')}
            >
              All
            </ToggleButton>
            {projectNames.map((name) => (
              <ToggleButton
                key={name}
                size="small"
                appearance={activeFilter === name ? 'primary' : 'subtle'}
                checked={activeFilter === name}
                onClick={() => setSelectedProject(name)}
              >
                {name}
              </ToggleButton>
            ))}
          </div>
        </div>

        {filteredCommits.length === 0 ? (
          <Text className={styles.empty}>
            No commits shipped in the last 24h{activeFilter !== 'all' ? ` for ${activeFilter}` : ''}.
          </Text>
        ) : (
          <div className={styles.list}>
            {visibleCommits.map((item) => (
              <div key={`${item.workspaceId}-${item.commitSha}`} className={styles.row}>
                <div className={styles.rowLeft}>
                  <ContextChip size="small">{item.projectName}</ContextChip>
                  <Link
                    href={item.commitUrl}
                    target="_blank"
                    rel="noreferrer"
                    className={`${styles.shaLink} mono`}
                  >
                    {item.shortSha}
                  </Link>
                  <Text className={styles.subject} title={item.subject}>
                    {item.subject}
                  </Text>
                </div>
                <span
                  className={`${styles.timestamp} tabular`}
                  title={formatAbsoluteEn(item.committedAtUtc)}
                >
                  {formatRelativeTimeEn(item.committedAtUtc, nowMs)}
                </span>
              </div>
            ))}
          </div>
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
