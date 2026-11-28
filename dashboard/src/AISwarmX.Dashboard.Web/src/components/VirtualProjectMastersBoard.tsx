import { Badge, Card, Text, makeStyles, tokens } from '@fluentui/react-components';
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
  WorkspaceProjectPodInfo
} from '../types/dashboard';
import { ProfileBadge } from './RoleAndModelIcons';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

interface VirtualProjectMastersBoardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark: boolean;
}

const useStyles = makeStyles({
  section: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px'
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
    minWidth: 0
  },
  bridgeText: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    maxWidth: '720px'
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '12px',
    '@media (max-width: 1079px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  podCard: {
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
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  seatsList: {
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
  stripSection: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '5px',
    paddingTop: '6px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  stripLabel: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    marginRight: '2px'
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
      return { label: 'Idle · 0 tok', tone: 'neutral', isActive: false };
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
    activityParts.length > 0 ? activityParts.join(' · ') : 'Standby — 0 tok';

  return (
    <div
      className={styles.seatRow}
      style={{ borderLeft: `3px solid ${identity.solid}` }}
      data-testid={`seat-row-${seat.seatId}`}
    >
      <div className={styles.seatTop}>
        <div className={styles.seatIdentity}>
          <ProfileBadge profile={seat.profile} isDark={isDark} />
          <span className={styles.seatName}>{seat.displayName}</span>
          {seat.isLead && (
            <Badge
              appearance="tint"
              color="success"
              size="small"
              icon={<Star16Filled aria-hidden="true" />}
              title="Holding active Lead Baton"
            >
              Lead
            </Badge>
          )}
          <span className={`${styles.seatModel} mono`}>{seat.model}</span>
        </div>

        <div className={styles.seatStateGroup}>
          {seat.activeLockCount > 0 && (
            <ContextChip
              size="small"
              icon={<LockClosed16Regular aria-hidden="true" />}
              title={`${seat.activeLockCount} active path lock(s)`}
            >
              {seat.activeLockCount}
            </ContextChip>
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
        <span className={styles.seatActivityText} title={activitySummary}>
          {activitySummary}
        </span>
        {seat.lastUpdatedUtc && (
          <span className={`${styles.seatMeta} tabular`}>
            {formatRelativeTimeEn(seat.lastUpdatedUtc, nowMs)}
          </span>
        )}
      </div>
    </div>
  );
}

function ProjectPodCard({
  pod,
  nowMs,
  isDark,
  styles
}: {
  pod: WorkspaceProjectPodInfo;
  nowMs: number;
  isDark: boolean;
  styles: ReturnType<typeof useStyles>;
}) {
  const latestDecision =
    pod.decisions.length > 0 ? pod.decisions[pod.decisions.length - 1] : null;
  const visibleIdeas = pod.queuedIdeas.slice(0, 3);

  return (
    <Card
      className={styles.podCard}
      aria-label={`Virtual Project Master ${pod.displayName}`}
    >
      <div className={styles.podHeader}>
        <div className={styles.podTitleRow}>
          <div className={styles.podTitleGroup}>
            <h3 className={styles.podTitle}>{pod.displayName}</h3>
            {pod.repoAvailable && pod.headShort ? (
              <ContextChip
                size="small"
                mono
                title={pod.headSubject ?? `HEAD ${pod.headShort}`}
              >
                HEAD {pod.headShort}
              </ContextChip>
            ) : (
              <StatusBadge tone="neutral" size="small">
                Repo offline
              </StatusBadge>
            )}
          </div>

          {pod.isLeadActive && pod.leadAgent && (
            <StatusBadge
              tone="ok"
              size="small"
              icon={<Star16Filled aria-hidden="true" />}
            >
              Lead: {pod.leadAgent}
            </StatusBadge>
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
          <Text className={styles.decisionText} title={latestDecision}>
            Decision: {latestDecision}
          </Text>
        )}
      </div>

      <div className={styles.seatsList} aria-label={`${pod.displayName} Virtual Master Seats`}>
        {pod.seats.map((seat) => (
          <SeatRow
            key={`${pod.workspaceId}-${seat.seatId}`}
            seat={seat}
            nowMs={nowMs}
            isDark={isDark}
            styles={styles}
          />
        ))}
      </div>

      {(pod.activeWorktrees.length > 0 || visibleIdeas.length > 0) && (
        <div>
          {pod.activeWorktrees.length > 0 && (
            <div className={styles.stripSection} aria-label={`${pod.displayName} active worktrees`}>
              <span className={styles.stripLabel}>
                <Branch16Regular aria-hidden="true" />
                <span>Worktrees</span>
              </span>
              {pod.activeWorktrees.map((wt) => (
                <ContextChip key={wt.folderName} size="small" mono title={wt.folderName}>
                  {wt.branch}
                </ContextChip>
              ))}
            </div>
          )}

          {visibleIdeas.length > 0 && (
            <div className={styles.stripSection} aria-label={`${pod.displayName} queued ideas`}>
              <span className={styles.stripLabel}>
                <Lightbulb16Regular aria-hidden="true" />
                <span>Ideas</span>
              </span>
              {visibleIdeas.map((idea) => (
                <ContextChip
                  key={idea.id}
                  size="small"
                  title={idea.details ?? idea.title}
                >
                  {`P${idea.priority}: ${idea.title}${idea.issueNumber ? ` (#${idea.issueNumber})` : ''}`}
                </ContextChip>
              ))}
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
  isDark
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
      {latestCrossProject && (
        <div className={styles.bridgeBanner} aria-label="Cross-Project Bridge">
          <div className={styles.bridgeGroup}>
            <StatusBadge tone="warn" size="small" icon={<ArrowSwap16Regular aria-hidden="true" />}>
              Cross-Project Bridge ({multiWorkspace.crossProjectMessages.length})
            </StatusBadge>
            <ContextChip size="small" mono>
              {latestCrossProject.sender} → {latestCrossProject.recipient}
            </ContextChip>
            <ContextChip size="small">{latestCrossProject.topic}</ContextChip>
            <Text className={styles.bridgeText} title={latestCrossProject.body}>
              {latestCrossProject.body}
            </Text>
          </div>
          <Text className={`${styles.seatMeta} tabular`}>
            {formatRelativeTimeEn(latestCrossProject.createdAtUtc, nowMs)}
          </Text>
        </div>
      )}

      <div className={styles.grid}>
        {multiWorkspace.projects.map((pod) => (
          <ProjectPodCard
            key={pod.workspaceId}
            pod={pod}
            nowMs={nowMs}
            isDark={isDark}
            styles={styles}
          />
        ))}
      </div>
    </section>
  );
}
