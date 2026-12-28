import {
  Button,
  Card,
  Link,
  Popover,
  PopoverSurface,
  PopoverTrigger,
  Text,
  Tooltip,
  makeStyles,
  mergeClasses,
  tokens
} from '@fluentui/react-components';
import {
  Branch16Regular,
  Lightbulb16Regular,
  Open16Regular,
  ReOrderDotsVertical16Regular,
  Star16Filled,
  Warning16Regular
} from '@fluentui/react-icons';
import type { WorkspaceProjectPodInfo } from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { CalmStatusRow, ProjectSubTasksZone, RoterFadenZone } from './ProjectWorkspaceZones';
import { podKey } from './projectBoardLayout';
import { GlossaryTooltip } from './GlossaryTooltip';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

const MAX_VISIBLE_WORKTREES = 3;
const MAX_VISIBLE_IDEAS = 3;

const useStyles = makeStyles({
  cardDragging: {
    opacity: 0.55
  },
  moveButton: {
    minWidth: 'auto',
    padding: '2px 4px'
  },
  podCardSelected: {
    border: `1px solid ${tokens.colorNeutralForeground1}`,
    outline: `1px solid ${tokens.colorNeutralForeground1}`
  },
  podCard: {
    cursor: 'grab',
    width: '100%',
    padding: '6px 12px 8px',
    gap: '6px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    boxShadow: 'none',
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'flex-start'
  },
  headerBar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    flexWrap: 'wrap',
    gap: '8px'
  },
  cluster: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '6px',
    minWidth: 0
  },
  podTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    whiteSpace: 'nowrap'
  },
  body: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr)',
    gap: '4px',
    '@media (min-width: 900px)': {
      gridTemplateColumns: 'minmax(0, 1.3fr) minmax(0, 1fr)',
      columnGap: '16px'
    }
  },
  focusTrigger: {
    borderRadius: tokens.borderRadiusSmall,
    ':focus-visible': {
      outline: `2px solid ${tokens.colorStrokeFocus2}`,
      outlineOffset: '2px'
    }
  },
  stripList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'inline-flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '4px'
  },
  stripIcon: {
    display: 'inline-flex',
    alignItems: 'center',
    color: tokens.colorNeutralForeground3
  }
});

export interface ProjectWorkspaceRowProps {
  pod: WorkspaceProjectPodInfo;
  isSelected: boolean;
  isDragging: boolean;
  isMoving: boolean;
  onFocusProject?: () => void;
  onToggleMove: () => void;
  onDragStart: (e: React.DragEvent) => void;
  onDragEnd: () => void;
}

export function ProjectWorkspaceRow({
  pod,
  isSelected,
  isDragging,
  isMoving,
  onFocusProject,
  onToggleMove,
  onDragStart,
  onDragEnd
}: ProjectWorkspaceRowProps) {
  const styles = useStyles();
  const visibleIdeas = pod.queuedIdeas.slice(0, MAX_VISIBLE_IDEAS);
  const wsKey = podKey(pod);
  const hiddenWorktrees = pod.activeWorktrees.slice(MAX_VISIBLE_WORKTREES);
  const kanbanDrift = pod.kanbanDrift ?? [];
  const kanbanDriftCount = pod.kanbanDriftCount ?? kanbanDrift.length;
  const kanbanDriftBoardUrl = kanbanDrift.find((d) => d.boardUrl && isSafeHttpUrl(d.boardUrl))?.boardUrl ?? null;
  const kanbanDriftTooltip = kanbanDrift
    .map((d) => `#${d.issueNumber} (${d.branchName}): ${d.reason}`)
    .join(' · ');

  return (
    <Card
      className={mergeClasses(styles.podCard, isSelected && styles.podCardSelected, isDragging && styles.cardDragging)}
      role="article"
      aria-label={`Virtual Project Master ${pod.displayName}`}
      data-selected={isSelected ? 'true' : undefined}
      draggable
      onDragStart={onDragStart}
      onDragEnd={onDragEnd}
    >
      <div className={styles.headerBar} data-testid={`project-header-${wsKey}`}>
        <div className={styles.cluster}>
          <Button
            appearance={isMoving ? 'primary' : 'subtle'}
            size="small"
            className={styles.moveButton}
            icon={<ReOrderDotsVertical16Regular />}
            aria-label={`Move ${pod.displayName}`}
            aria-pressed={isMoving}
            title="Drag the row or click to move it to another position in the list"
            onClick={(e) => {
              e.stopPropagation();
              onToggleMove();
            }}
          />
          <h3 className={styles.podTitle}>{pod.displayName}</h3>
          {pod.repoAvailable && pod.headShort ? (
            <Tooltip content={pod.headSubject ?? `HEAD ${pod.headShort}`} relationship="description">
              <span className={styles.focusTrigger}>
                <ContextChip size="small" mono>
                  HEAD {pod.headShort}
                </ContextChip>
              </span>
            </Tooltip>
          ) : (
            <StatusBadge tone="neutral" size="small">
              Repo offline
            </StatusBadge>
          )}
          <CalmStatusRow round={pod.roundState} coverage={pod.familyCoverage} workspaceId={wsKey} />
          {pod.isLeadActive && pod.leadAgent && (
            <Tooltip content={`Active Lead Baton held by ${pod.leadAgent}`} relationship="description">
              <span className={styles.focusTrigger}>
                <StatusBadge tone="ok" size="small" icon={<Star16Filled aria-hidden="true" />}>
                  Lead: {pod.leadAgent}
                </StatusBadge>
              </span>
            </Tooltip>
          )}
          {pod.statusNotice && (
            <Tooltip content={pod.statusNotice} relationship="description">
              <span className={styles.focusTrigger}>
                <StatusBadge tone="warn" size="small">
                  Git degraded
                </StatusBadge>
              </span>
            </Tooltip>
          )}
          {kanbanDriftCount > 0 && (
            <Tooltip
              content={kanbanDriftTooltip || `${kanbanDriftCount} lokale Issue-Branches fehlen im Kanban`}
              relationship="description"
            >
              <span className={styles.cluster} data-testid={`kanban-drift-badge-${wsKey}`}>
                {kanbanDriftBoardUrl ? (
                  <Link
                    href={kanbanDriftBoardUrl}
                    target="_blank"
                    rel="noreferrer"
                    onClick={(e) => e.stopPropagation()}
                    style={{ textDecoration: 'none' }}
                    aria-label={`${kanbanDriftCount} Kanban Drift in ${pod.displayName} — GitHub Kanban öffnen`}
                  >
                    <StatusBadge tone="warn" size="small" icon={<Warning16Regular aria-hidden="true" />}>
                      <span className="tabular" style={{ display: 'inline-flex', alignItems: 'center', gap: 3 }}>
                        Kanban Drift: {kanbanDriftCount}
                        <Open16Regular style={{ width: 11, height: 11 }} aria-hidden="true" />
                      </span>
                    </StatusBadge>
                  </Link>
                ) : (
                  <StatusBadge tone="warn" size="small" icon={<Warning16Regular aria-hidden="true" />}>
                    <span className="tabular">Kanban Drift: {kanbanDriftCount}</span>
                  </StatusBadge>
                )}
              </span>
            </Tooltip>
          )}
        </div>

        <div className={styles.cluster}>
          <ContextChip size="small">
            {pod.activeWorktrees.length} active worktree
            {pod.activeWorktrees.length === 1 ? '' : 's'}
          </ContextChip>
          <ContextChip size="small">
            {pod.activeLockCount} lock{pod.activeLockCount === 1 ? '' : 's'}
          </ContextChip>
          <ContextChip size="small">
            {pod.queuedIdeaCount} idea{pod.queuedIdeaCount === 1 ? '' : 's'}
          </ContextChip>

          {typeof pod.commitsSinceLastAudit === 'number' ? (
            <span className={styles.cluster} data-testid={`audit-cadence-${wsKey}`}>
              <Tooltip
                content={
                  pod.auditDue || pod.commitsSinceLastAudit >= 8
                    ? `System Audit due: ${pod.commitsSinceLastAudit} commits on main since last recorded System Audit${pod.lastAuditSha ? ` (${pod.lastAuditSha.slice(0, 7)})` : ''} — periodic cadence is <= 8 merged commits/slices.`
                    : `${pod.commitsSinceLastAudit} commit${pod.commitsSinceLastAudit === 1 ? '' : 's'} on main since last recorded System Audit${pod.lastAuditSha ? ` (${pod.lastAuditSha.slice(0, 7)})` : ''} (periodic cadence: <= 8).`
                }
                relationship="description"
              >
                <span className={styles.focusTrigger}>
                  <StatusBadge
                    tone={pod.auditDue || pod.commitsSinceLastAudit >= 8 ? 'warn' : 'ok'}
                    size="small"
                    icon={
                      pod.auditDue || pod.commitsSinceLastAudit >= 8 ? (
                        <Warning16Regular aria-hidden="true" />
                      ) : undefined
                    }
                  >
                    <span className="tabular">
                      Audit: {pod.commitsSinceLastAudit} commit{pod.commitsSinceLastAudit === 1 ? '' : 's'}
                      {pod.auditDue || pod.commitsSinceLastAudit >= 8 ? ' · Due' : ''}
                    </span>
                  </StatusBadge>
                </span>
              </Tooltip>
              <GlossaryTooltip term="System Audit" iconOnly />
            </span>
          ) : pod.lastAuditSha || pod.lastAuditAtUtc ? (
            <span className={styles.cluster} data-testid={`audit-cadence-${wsKey}`}>
              <Tooltip
                content={`System Audit checkpoint recorded${pod.lastAuditSha ? ` (${pod.lastAuditSha.slice(0, 7)})` : ''}, but commit count on main is unavailable or SHA is not an ancestor of main.`}
                relationship="description"
              >
                <span className={styles.focusTrigger}>
                  <StatusBadge tone="neutral" size="small">
                    Audit: unavailable
                  </StatusBadge>
                </span>
              </Tooltip>
              <GlossaryTooltip term="System Audit" iconOnly />
            </span>
          ) : pod.repoAvailable ? (
            <span className={styles.cluster} data-testid={`audit-cadence-${wsKey}`}>
              <Tooltip
                content="No System Audit SHA/timestamp recorded yet in SwarmBus (periodic cadence: <= 8 merged commits/slices on main)."
                relationship="description"
              >
                <span className={styles.focusTrigger}>
                  <ContextChip size="small">Audit: none</ContextChip>
                </span>
              </Tooltip>
              <GlossaryTooltip term="System Audit" iconOnly />
            </span>
          ) : null}

          {pod.activeWorktrees.length > 0 && (
            <ul role="list" className={styles.stripList} aria-label={`${pod.displayName} active worktrees`}>
              <li className={styles.stripIcon} aria-hidden="true">
                <Branch16Regular />
              </li>
              {pod.activeWorktrees.slice(0, MAX_VISIBLE_WORKTREES).map((wt) => (
                <li key={wt.folderName}>
                  <Tooltip content={`Worktree path: ${wt.folderName}`} relationship="description">
                    <span className={styles.focusTrigger}>
                      <ContextChip size="small" mono>
                        {wt.branch}
                      </ContextChip>
                    </span>
                  </Tooltip>
                </li>
              ))}
              {hiddenWorktrees.length > 0 && (
                <li>
                  <Popover withArrow positioning="below">
                    <PopoverTrigger disableButtonEnhancement>
                      <Button
                        size="small"
                        appearance="subtle"
                        data-testid={`worktrees-more-${wsKey}`}
                        aria-label={`+${hiddenWorktrees.length} more active worktrees for ${pod.displayName}`}
                        style={{ minWidth: 0, padding: '1px 6px', height: 'auto', fontSize: tokens.fontSizeBase100 }}
                      >
                        +{hiddenWorktrees.length} more
                      </Button>
                    </PopoverTrigger>
                    <PopoverSurface>
                      <div style={{ display: 'flex', flexDirection: 'column', gap: 4, maxWidth: 320 }}>
                        <Text size={200} weight="semibold">
                          Additional worktrees ({hiddenWorktrees.length})
                        </Text>
                        {hiddenWorktrees.map((wt) => (
                          <Text key={wt.folderName} size={200} className="mono">
                            {wt.branch}
                          </Text>
                        ))}
                      </div>
                    </PopoverSurface>
                  </Popover>
                </li>
              )}
            </ul>
          )}

          {visibleIdeas.length > 0 && (
            <ul role="list" className={styles.stripList} aria-label={`${pod.displayName} queued ideas`}>
              <li className={styles.stripIcon} aria-hidden="true">
                <Lightbulb16Regular />
              </li>
              {visibleIdeas.map((idea) => {
                const label = `P${idea.priority}: ${idea.title}${idea.issueNumber ? ` (#${idea.issueNumber})` : ''}`;
                return (
                  <li key={idea.id}>
                    <Tooltip content={idea.details?.trim() ? idea.details : idea.title} relationship="description">
                      <span className={styles.focusTrigger}>
                        <ContextChip size="small">{label}</ContextChip>
                      </span>
                    </Tooltip>
                  </li>
                );
              })}
            </ul>
          )}

          {onFocusProject && (
            <Button
              size="small"
              appearance={isSelected ? 'primary' : 'subtle'}
              aria-pressed={isSelected}
              aria-label={
                isSelected ? `Focused on ${pod.displayName} — show all projects` : `Focus project ${pod.displayName}`
              }
              onClick={(e) => {
                e.stopPropagation();
                onFocusProject();
              }}
            >
              {isSelected ? 'Focused' : 'Focus'}
            </Button>
          )}
        </div>
      </div>

      <div className={styles.body}>
        <RoterFadenZone pod={pod} />
        <ProjectSubTasksZone pod={pod} />
      </div>
    </Card>
  );
}
