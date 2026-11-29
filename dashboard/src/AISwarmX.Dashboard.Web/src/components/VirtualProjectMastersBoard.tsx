import { Badge, Button, Card, Text, Tooltip, makeStyles, tokens } from '@fluentui/react-components';
import {
  ArrowSwap16Regular,
  Branch16Regular,
  CompassNorthwest16Regular,
  Lightbulb16Regular,
  LockClosed16Regular,
  Star16Filled
} from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../api/dashboardClient';
import { getIdentityStyles, type IdentityKey } from '../theme/mobaFluentTheme';
import type {
  MultiWorkspaceSummary,
  VirtualMasterSeatInfo,
  WorkspaceProjectPodInfo,
  WorkspaceScope
} from '../types/dashboard';
import { ProfileBadge } from './RoleAndModelIcons';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface VirtualProjectMastersBoardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark: boolean;
  selectedWorkspace?: WorkspaceScope;
  onSelectWorkspace?: (workspace: WorkspaceScope) => void;
}

const useStyles = makeStyles({
  section: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px'
  },
  srOnly: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    padding: 0,
    margin: '-1px',
    overflow: 'hidden',
    clipPath: 'inset(50%)',
    whiteSpace: 'nowrap',
    border: 0
  },
  bridgeBanner: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '8px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  bridgeGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    minWidth: 0,
    flex: '1 1 320px'
  },
  bridgeText: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    whiteSpace: 'normal',
    wordBreak: 'break-word'
  },
  grid: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '12px',
    '@media (max-width: 1079px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  gridItem: {
    display: 'flex',
    minWidth: 0
  },
  podCardSelected: {
    border: `2px solid ${tokens.colorNeutralForeground1}`,
    boxShadow: tokens.shadow8
  },
  podFocusRow: {
    display: 'flex',
    justifyContent: 'flex-end'
  },
  podCard: {
    width: '100%',
    padding: '12px 14px',
    gap: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between'
  },
  podHeader: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  podTitleRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  podTitleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  podTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  countersRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  roterFadenBox: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  roterFadenHeader: {
    display: 'flex',
    alignItems: 'center',
    gap: '5px',
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    textTransform: 'uppercase',
    letterSpacing: '0.03em',
    color: tokens.colorNeutralForeground3
  },
  goalText: {
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    lineHeight: tokens.lineHeightBase200
  },
  sliceText: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  decisionText: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    whiteSpace: 'normal',
    wordBreak: 'break-word'
  },
  seatsList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  seatRow: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    padding: '7px 9px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  seatTop: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap'
  },
  seatIdentity: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    minWidth: 0,
    flexWrap: 'wrap'
  },
  seatName: {
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  seatModel: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground2
  },
  seatStateGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px'
  },
  seatActivityRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    minWidth: 0
  },
  seatActivityText: {
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    minWidth: 0,
    flex: '1 1 auto'
  },
  seatMeta: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    whiteSpace: 'nowrap',
    flexShrink: 0
  },
  focusTrigger: {
    borderRadius: tokens.borderRadiusSmall,
    ':focus-visible': {
      outline: `2px solid ${tokens.colorStrokeFocus2}`,
      outlineOffset: '2px'
    }
  },
  stripSection: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '5px',
    paddingTop: '6px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  stripList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '5px'
  },
  stripLabel: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    marginRight: '2px'
  },
  noticeText: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground2
  }
});

function toIdentityKey(profile: string): IdentityKey {
  switch (profile.trim().toUpperCase()) {
    case 'P1':
      return 'p1';
    case 'P2':
      return 'p2';
    case 'P3':
      return 'p3';
    case 'P4':
      return 'p4';
    default:
      return 'p3';
  }
}

function formatSeatState(effectiveState: string): {
  label: string;
  tone: 'ok' | 'warn' | 'neutral';
  isActive: boolean;
} {
  const lower = effectiveState.trim().toLowerCase();
  switch (lower) {
    case 'building':
      return { label: 'Building', tone: 'ok', isActive: true };
    case 'testing':
      return { label: 'Testing', tone: 'ok', isActive: true };
    case 'planning':
      return { label: 'Planning', tone: 'warn', isActive: true };
    case 'reviewing':
      return { label: 'Reviewing', tone: 'warn', isActive: true };
    default:
      return { label: 'Idle', tone: 'neutral', isActive: false };
  }
}

function SeatRow({
  seat,
  nowMs,
  isDark,
  styles
}: {
  seat: VirtualMasterSeatInfo;
  nowMs: number;
  isDark: boolean;
  styles: ReturnType<typeof useStyles>;
}) {
  const identity = getIdentityStyles(toIdentityKey(seat.profile), isDark);
  const stateInfo = formatSeatState(seat.effectiveState);

  const activityParts: string[] = [];
  if (seat.activity && seat.activity.trim()) {
    activityParts.push(seat.activity.trim());
  }
  if (seat.issueNumber) {
    activityParts.push(`#${seat.issueNumber}`);
  }
  if (seat.branch && seat.branch.trim()) {
    activityParts.push(seat.branch.trim());
  }

  const activitySummary =
    activityParts.length > 0 ? activityParts.join(' · ') : 'Standby — parked';

  return (
    <li
      className={styles.seatRow}
      style={{ borderLeft: `3px solid ${identity.solid}` }}
      data-testid={`seat-row-${seat.seatId}`}
    >
      <div className={styles.seatTop}>
        <div className={styles.seatIdentity}>
          <ProfileBadge profile={seat.profile} isDark={isDark} />
          <span className={styles.seatName}>{seat.displayName}</span>
          {seat.isLead && (
            <Tooltip content="Holding active Lead Baton for this workspace" relationship="description">
              <span tabIndex={0} className={styles.focusTrigger}>
                <Badge
                  appearance="tint"
                  color="success"
                  size="small"
                  icon={<Star16Filled aria-hidden="true" />}
                >
                  Lead
                </Badge>
              </span>
            </Tooltip>
          )}
          <span className={`${styles.seatModel} mono`}>{seat.model}</span>
        </div>

        <div className={styles.seatStateGroup}>
          {seat.activeLockCount > 0 && (
            <Tooltip
              content={`${seat.activeLockCount} active path lock${seat.activeLockCount === 1 ? '' : 's'}`}
              relationship="description"
            >
              <span tabIndex={0} className={styles.focusTrigger}>
                <ContextChip size="small" icon={<LockClosed16Regular aria-hidden="true" />}>
                  {seat.activeLockCount}
                </ContextChip>
              </span>
            </Tooltip>
          )}
          <StatusBadge
            tone={stateInfo.tone}
            size="small"
            icon={stateInfo.isActive ? <span className="pulse-dot" aria-hidden="true" /> : undefined}
          >
            {stateInfo.label}
          </StatusBadge>
        </div>
      </div>

      <div className={styles.seatActivityRow}>
        <Tooltip content={activitySummary} relationship="description">
          <span tabIndex={0} className={`${styles.seatActivityText} ${styles.focusTrigger}`}>
            {activitySummary}
          </span>
        </Tooltip>
        {seat.lastUpdatedUtc && (
          <span className={`${styles.seatMeta} tabular`}>
            {formatRelativeTimeEn(seat.lastUpdatedUtc, nowMs)}
          </span>
        )}
      </div>
    </li>
  );
}

function ProjectPodCard({
  pod,
  nowMs,
  isDark,
  styles,
  isSelected,
  onFocusProject
}: {
  pod: WorkspaceProjectPodInfo;
  nowMs: number;
  isDark: boolean;
  styles: ReturnType<typeof useStyles>;
  isSelected: boolean;
  onFocusProject?: () => void;
}) {
  const latestDecision =
    pod.decisions.length > 0 ? pod.decisions[pod.decisions.length - 1] : null;
  const visibleIdeas = pod.queuedIdeas.slice(0, 3);

  return (
    <Card
      className={isSelected ? `${styles.podCard} ${styles.podCardSelected}` : styles.podCard}
      role="article"
      aria-label={`Virtual Project Master ${pod.displayName}`}
      data-selected={isSelected ? 'true' : undefined}
    >
      {onFocusProject && (
        <div className={styles.podFocusRow}>
          <Button
            size="small"
            appearance={isSelected ? 'primary' : 'subtle'}
            aria-pressed={isSelected}
            aria-label={
              isSelected
                ? `Focused on ${pod.displayName} — show all projects`
                : `Focus project ${pod.displayName}`
            }
            onClick={onFocusProject}
          >
            {isSelected ? 'Focused' : 'Focus project'}
          </Button>
        </div>
      )}
      <div className={styles.podHeader}>
        <div className={styles.podTitleRow}>
          <div className={styles.podTitleGroup}>
            <h3 className={styles.podTitle}>{pod.displayName}</h3>
            {pod.repoAvailable && pod.headShort ? (
              <Tooltip
                content={pod.headSubject ?? `HEAD ${pod.headShort}`}
                relationship="description"
              >
                <span tabIndex={0} className={styles.focusTrigger}>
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
          </div>

          {pod.isLeadActive && pod.leadAgent && (
            <Tooltip
              content={`Active Lead Baton held by ${pod.leadAgent}`}
              relationship="description"
            >
              <span tabIndex={0} className={styles.focusTrigger}>
                <StatusBadge
                  tone="ok"
                  size="small"
                  icon={<Star16Filled aria-hidden="true" />}
                >
                  Lead: {pod.leadAgent}
                </StatusBadge>
              </span>
            </Tooltip>
          )}
        </div>

        <div className={styles.countersRow}>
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
        </div>

        {pod.statusNotice && (
          <div className={styles.countersRow}>
            <StatusBadge tone="warn" size="small">
              Git degraded
            </StatusBadge>
            <Text className={styles.noticeText}>{pod.statusNotice}</Text>
          </div>
        )}
      </div>

      <div className={styles.roterFadenBox}>
        <div className={styles.roterFadenHeader}>
          <CompassNorthwest16Regular aria-hidden="true" />
          <span>Roter Faden</span>
        </div>
        <Text className={styles.goalText}>
          {pod.activeGoal?.trim() ? pod.activeGoal : 'No active goal set'}
        </Text>
        <Text className={styles.sliceText}>
          {pod.currentSlice?.trim() ? `Slice: ${pod.currentSlice}` : 'Awaiting next slice'}
        </Text>
        {latestDecision && (
          <Text className={styles.decisionText}>
            Decision: {latestDecision}
          </Text>
        )}
      </div>

      <ul role="list" className={styles.seatsList} aria-label={`${pod.displayName} Virtual Master Seats`}>
        {pod.seats.map((seat) => (
          <SeatRow
            key={`${pod.workspaceId}-${seat.seatId}`}
            seat={seat}
            nowMs={nowMs}
            isDark={isDark}
            styles={styles}
          />
        ))}
      </ul>

      {(pod.activeWorktrees.length > 0 || visibleIdeas.length > 0) && (
        <div>
          {pod.activeWorktrees.length > 0 && (
            <div className={styles.stripSection}>
              <span className={styles.stripLabel}>
                <Branch16Regular aria-hidden="true" />
                <span>Worktrees</span>
              </span>
              <ul role="list" className={styles.stripList} aria-label={`${pod.displayName} active worktrees`}>
                {pod.activeWorktrees.map((wt) => (
                  <li key={wt.folderName}>
                    <Tooltip content={`Worktree path: ${wt.folderName}`} relationship="description">
                      <span tabIndex={0} className={styles.focusTrigger}>
                        <ContextChip size="small" mono>
                          {wt.branch}
                        </ContextChip>
                      </span>
                    </Tooltip>
                  </li>
                ))}
              </ul>
            </div>
          )}

          {visibleIdeas.length > 0 && (
            <div className={styles.stripSection}>
              <span className={styles.stripLabel}>
                <Lightbulb16Regular aria-hidden="true" />
                <span>Ideas</span>
              </span>
              <ul role="list" className={styles.stripList} aria-label={`${pod.displayName} queued ideas`}>
                {visibleIdeas.map((idea) => {
                  const label = `P${idea.priority}: ${idea.title}${idea.issueNumber ? ` (#${idea.issueNumber})` : ''}`;
                  return (
                    <li key={idea.id}>
                      <Tooltip
                        content={idea.details?.trim() ? idea.details : idea.title}
                        relationship="description"
                      >
                        <span tabIndex={0} className={styles.focusTrigger}>
                          <ContextChip size="small">{label}</ContextChip>
                        </span>
                      </Tooltip>
                    </li>
                  );
                })}
              </ul>
            </div>
          )}
        </div>
      )}
    </Card>
  );
}

export function VirtualProjectMastersBoard({
  multiWorkspace,
  nowMs,
  isDark,
  selectedWorkspace,
  onSelectWorkspace
}: VirtualProjectMastersBoardProps) {
  const styles = useStyles();

  if (!multiWorkspace || multiWorkspace.projects.length === 0) {
    return null;
  }

  const latestCrossProject = multiWorkspace.crossProjectMessages[0] ?? null;

  return (
    <section
      className={styles.section}
      aria-label="Multi-Project Virtual Masters Board"
    >
      <h2 className={styles.srOnly}>Multi-Project Virtual Masters</h2>

      {latestCrossProject && (
        <div
          className={styles.bridgeBanner}
          role="region"
          aria-label="Cross-Project Bridge"
        >
          <div className={styles.bridgeGroup}>
            <StatusBadge tone="warn" size="small" icon={<ArrowSwap16Regular aria-hidden="true" />}>
              Cross-Project Bridge ({multiWorkspace.crossProjectMessages.length})
            </StatusBadge>
            <ContextChip size="small" mono>
              {latestCrossProject.sender} → {latestCrossProject.recipient}
            </ContextChip>
            <ContextChip size="small">{latestCrossProject.topic}</ContextChip>
            <Text className={styles.bridgeText}>
              {latestCrossProject.body}
            </Text>
          </div>
          <Text className={`${styles.seatMeta} tabular`}>
            {formatRelativeTimeEn(latestCrossProject.createdAtUtc, nowMs)}
          </Text>
        </div>
      )}

      <ul role="list" className={styles.grid} aria-label="Workspace Virtual Master Pods">
        {multiWorkspace.projects.map((pod) => (
          <li key={pod.workspaceId} className={styles.gridItem}>
            <ProjectPodCard
              pod={pod}
              nowMs={nowMs}
              isDark={isDark}
              styles={styles}
              isSelected={
                !!selectedWorkspace &&
                selectedWorkspace !== 'all' &&
                normalizeWorkspaceScope(pod.workspaceId) === selectedWorkspace
              }
              onFocusProject={
                onSelectWorkspace
                  ? () => {
                      const id = normalizeWorkspaceScope(pod.workspaceId);
                      if (id) {
                        onSelectWorkspace(selectedWorkspace === id ? 'all' : id);
                      }
                    }
                  : undefined
              }
            />
          </li>
        ))}
      </ul>
    </section>
  );
}
