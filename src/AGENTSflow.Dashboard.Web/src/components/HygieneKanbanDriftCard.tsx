import { useMemo } from 'react';
import {
  Badge,
  Card,
  Link,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  Open16Regular,
  TaskListSquareLtr16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import type { HygieneResponse, WorkspaceScope } from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import type { HygieneCardStyles } from './HygieneRepoCards';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope, type ProjectScopeInfo } from './shared/projectScope';

const useLocalStyles = makeStyles({
  driftRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    flexWrap: 'wrap',
    gap: '8px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  rowMeta: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '6px',
    flexShrink: 0
  },
  boardLink: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold
  }
});

interface HygieneKanbanDriftCardProps {
  hygiene: HygieneResponse;
  scope?: ProjectScopeInfo;
  pausedWorkspaces?: readonly string[] | null;
  styles: HygieneCardStyles;
}

export function HygieneKanbanDriftCard({
  hygiene,
  scope,
  pausedWorkspaces,
  styles
}: HygieneKanbanDriftCardProps) {
  const localStyles = useLocalStyles();
  const isAllScope = !scope || scope.id === 'all';
  const pausedSet = useMemo(
    () =>
      new Set(
        (pausedWorkspaces ?? [])
          .map((w) => normalizeWorkspaceScope(w))
          .filter((w): w is WorkspaceScope => Boolean(w && w !== 'all'))
      ),
    [pausedWorkspaces]
  );

  const rawFindings = useMemo(() => hygiene.kanbanDrift ?? [], [hygiene.kanbanDrift]);
  const findings = useMemo(
    () =>
      isAllScope && pausedSet.size > 0
        ? rawFindings.filter(
            (item) => !pausedSet.has(normalizeWorkspaceScope(item.workspaceId) ?? 'default')
          )
        : rawFindings,
    [isAllScope, pausedSet, rawFindings]
  );
  const hiddenPausedCount = rawFindings.length - findings.length;
  const driftCount =
    isAllScope && pausedSet.size > 0 && hygiene.kanbanDrift
      ? findings.length
      : hygiene.kanbanDriftCount ?? findings.length;
  const scopeText = scope?.label ?? 'All Projects';

  return (
    <Card
      id="section-kanban-drift"
      tabIndex={-1}
      className={styles.card}
      appearance="filled"
      aria-label={`Kanban Drift ${scopeText}`}
      data-testid="hygiene-kanban-drift-card"
    >
      <div className={styles.header}>
        <div className={styles.titleGroup}>
          <TaskListSquareLtr16Regular aria-hidden="true" />
          <h2 className={styles.title}>Kanban Drift · {scopeText}</h2>
        </div>

        {driftCount > 0 ? (
          <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
            <span className="tabular">{driftCount} Drift</span>
          </Badge>
        ) : (
          <Badge
            appearance="tint"
            color="success"
            shape="rounded"
            icon={<CheckmarkCircle16Regular />}
          >
            In Sync
          </Badge>
        )}
      </div>

      {findings.length === 0 ? (
        <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
          All active local issue worktrees are synced with GitHub Kanban.
          {hiddenPausedCount > 0
            ? ` (${hiddenPausedCount} paused workspace ${hiddenPausedCount === 1 ? 'entry' : 'entries'} hidden)`
            : ''}
        </Text>
      ) : (
        <div className={styles.list}>
          {hiddenPausedCount > 0 && (
            <Text size={100} style={{ color: tokens.colorNeutralForeground3 }}>
              {hiddenPausedCount} paused workspace {hiddenPausedCount === 1 ? 'entry' : 'entries'} hidden in All Projects.
            </Text>
          )}
          {findings.map((finding) => (
            <div
              key={`${finding.workspaceId}-${finding.issueNumber}-${finding.branchName}`}
              className={localStyles.driftRow}
              data-testid={`kanban-drift-row-${finding.issueNumber}`}
            >
              <div className={styles.rowMain}>
                <Text
                  weight="semibold"
                  size={200}
                  className={`${styles.rowTitle} mono`}
                  title={finding.branchName}
                >
                  {(finding.projectDisplayName || finding.workspaceId) && (
                    <ContextChip appearance="tint" size="small">
                      {finding.projectDisplayName ?? finding.workspaceId}
                    </ContextChip>
                  )}{' '}
                  #{finding.issueNumber} · {finding.branchName}
                </Text>
                <span className={styles.rowSub} title={`${finding.worktreeName} · ${finding.reason}`}>
                  {finding.worktreeName} · {finding.reason}
                </span>
              </div>

              <div className={localStyles.rowMeta}>
                <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
                  {finding.currentKanbanStatus ?? 'Missing'}
                </Badge>
                {finding.boardUrl && isSafeHttpUrl(finding.boardUrl) && (
                  <Link
                    href={finding.boardUrl}
                    target="_blank"
                    rel="noreferrer"
                    className={localStyles.boardLink}
                    aria-label={`Open GitHub Kanban board for #${finding.issueNumber}`}
                  >
                    Board
                    <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                  </Link>
                )}
              </div>
            </div>
          ))}
        </div>
      )}
    </Card>
  );
}
