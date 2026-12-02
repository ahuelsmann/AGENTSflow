import { Text, Tooltip, makeStyles, tokens } from '@fluentui/react-components';
import { CompassNorthwest16Regular } from '@fluentui/react-icons';
import type {
  ProjectSubTaskInfo,
  TriFamilyCoverageInfo,
  TriFamilyRoundInfo,
  WorkspaceProjectPodInfo
} from '../types/dashboard';
import { podKey } from './projectBoardLayout';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

export const MAX_VISIBLE_SUBTASKS = 4;

const useStyles = makeStyles({
  roundRow: { display: 'inline-flex', alignItems: 'center', flexWrap: 'wrap', gap: '6px' },
  roundFamilies: { display: 'inline-flex', alignItems: 'center', flexWrap: 'wrap', gap: '4px' },
  zone: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: 0 },
  zoneLine: {
    display: 'flex',
    alignItems: 'baseline',
    gap: '6px',
    minWidth: 0,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200
  },
  zoneLabel: {
    display: 'inline-flex',
    alignItems: 'center',
    alignSelf: 'center',
    gap: '4px',
    flexShrink: 0,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    textTransform: 'uppercase',
    letterSpacing: '0.03em',
    color: tokens.colorNeutralForeground3
  },
  goalText: {
    flexShrink: 1,
    minWidth: 0,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  sliceText: {
    flexShrink: 0,
    maxWidth: '45%',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  mutedText: {
    minWidth: 0,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  decisionText: {
    fontSize: tokens.fontSizeBase100,
    lineHeight: tokens.lineHeightBase100,
    color: tokens.colorNeutralForeground3,
    wordBreak: 'break-word',
    display: '-webkit-box',
    WebkitBoxOrient: 'vertical',
    WebkitLineClamp: 2,
    overflow: 'hidden'
  },
  decisionInline: {
    flex: '1 1 auto',
    minWidth: 0,
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  subTaskList: { listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: '2px' },
  subTaskRow: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'nowrap',
    gap: '5px',
    minWidth: 0,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1
  },
  subTaskTitle: { flex: '1 1 auto', minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' },
  subTaskEmpty: { fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground3 },
  focusTrigger: {
    borderRadius: tokens.borderRadiusSmall,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' }
  }
});

const ROUND_PHASES = [
  { key: 'plan', label: 'Plan' },
  { key: 'implement', label: 'Implement' },
  { key: 'review', label: 'Review' }
] as const;

const ROUND_STATUS_LABELS: Record<string, string> = {
  pending: 'Pending',
  active: 'Active',
  pass: 'PASS',
  findings: 'Findings'
};

function roundStatusTone(status: string): 'ok' | 'warn' | 'neutral' | 'danger' {
  if (status === 'pass') return 'ok';
  if (status === 'findings') return 'danger';
  if (status === 'active') return 'warn';
  return 'neutral';
}

const FAMILY_FULL_NAMES: Record<string, string> = {
  sol: 'Sol (OpenAI)',
  opus: 'Opus (Claude)',
  gemini: 'Gemini (Google)'
};

export function CalmStatusRow({
  round,
  coverage,
  workspaceId
}: {
  round?: TriFamilyRoundInfo | null;
  coverage?: TriFamilyCoverageInfo | null;
  workspaceId: string;
}) {
  const styles = useStyles();
  const phase = (round?.lifecyclePhase ?? 'plan').trim().toLowerCase();
  const roundNumber = Math.max(1, round?.roundNumber ?? 1);
  const phaseLabel = phase === 'done' ? 'Done' : (ROUND_PHASES.find((p) => p.key === phase)?.label ?? 'Plan');
  const activeIndex = phase === 'done' ? ROUND_PHASES.length : Math.max(0, ROUND_PHASES.findIndex((p) => p.key === phase));
  const progression = [
    ...ROUND_PHASES.map((p, i) => (i === activeIndex ? `[${p.label}]` : p.label)),
    ...(phase === 'done' ? ['[Done]'] : [])
  ].join(' → ');
  const families = [
    { key: 'sol', label: 'Sol', status: (round?.solStatus ?? 'pending').trim().toLowerCase() },
    { key: 'opus', label: 'Opus', status: (round?.opusStatus ?? 'pending').trim().toLowerCase() },
    { key: 'gemini', label: 'Gemini', status: (round?.geminiStatus ?? 'pending').trim().toLowerCase() }
  ];
  const isFastPath = coverage?.riskClass?.toUpperCase() === 'L' && !families.some((f) => f.status === 'active');

  return (
    <div
      className={styles.roundRow}
      role="group"
      aria-label="Tri-Family Iterative Round"
      data-testid={`round-strip-${workspaceId}`}
      data-phase={phase}
      data-round={roundNumber}
    >
      <Tooltip content={`${progression} · Round ${roundNumber}`} relationship="description">
        <span tabIndex={0} className={styles.focusTrigger} data-testid={`round-pill-${workspaceId}`}>
          <StatusBadge tone={phase === 'done' ? 'ok' : 'neutral'} size="small">
            {phaseLabel} · Round {roundNumber}
          </StatusBadge>
        </span>
      </Tooltip>
      <span className={styles.roundFamilies}>
        {isFastPath ? (
          <StatusBadge tone="neutral" size="small">Class L · Fast-Path</StatusBadge>
        ) : (
          families.map((f) => (
            <Tooltip
              key={f.key}
              content={`${FAMILY_FULL_NAMES[f.key]}: ${ROUND_STATUS_LABELS[f.status] ?? f.status}`}
              relationship="description"
            >
              <span
                tabIndex={0}
                className={styles.focusTrigger}
                data-testid={`round-family-${f.key}-${workspaceId}`}
                data-status={f.status}
              >
                <StatusBadge tone={roundStatusTone(f.status)} size="small">{f.label}</StatusBadge>
              </span>
            </Tooltip>
          ))
        )}
      </span>
    </div>
  );
}

const SUBTASK_STATUS_LABELS: Record<string, string> = {
  in_progress: 'Active',
  reviewing: 'Review',
  pending: 'Pending',
  done: 'Done'
};

function SubTaskRow({ task, styles }: { task: ProjectSubTaskInfo; styles: ReturnType<typeof useStyles> }) {
  const statusKey = task.status.trim().toLowerCase();
  const statusLabel = SUBTASK_STATUS_LABELS[statusKey] ?? task.status;
  const tone = statusKey === 'done' ? 'ok' : statusKey === 'pending' ? 'neutral' : 'warn';
  const isSequential = task.executionMode.trim().toLowerCase() === 'sequential';
  const familyLabel = task.assignedModel?.trim() || task.assignedFamily;

  return (
    <li className={styles.subTaskRow} data-testid={`subtask-${task.id}`}>
      <ContextChip size="small">{isSequential ? 'Sequential' : 'Parallel'}</ContextChip>
      <span className={styles.subTaskTitle} title={task.title}>{task.title}</span>
      <ContextChip size="small">{familyLabel}</ContextChip>
      <StatusBadge tone={tone} size="small">{statusLabel}</StatusBadge>
    </li>
  );
}

export function RoterFadenZone({ pod }: { pod: WorkspaceProjectPodInfo }) {
  const styles = useStyles();
  const goal = pod.activeGoal?.trim() ?? '';
  const slice = pod.currentSlice?.trim() ?? '';
  const latestDecision = pod.decisions.length > 0 ? pod.decisions[pod.decisions.length - 1] : null;
  const label = (
    <span className={styles.zoneLabel}>
      <CompassNorthwest16Regular aria-hidden="true" />
      <span>Roter Faden</span>
    </span>
  );

  if (!goal && !slice) {
    return (
      <div className={styles.zone} data-testid={`roter-faden-${podKey(pod)}`} data-empty="true">
        <div className={styles.zoneLine}>
          {label}
          <span className={styles.mutedText}>No active goal set · Awaiting next slice</span>
          {latestDecision && (
            <span className={styles.decisionInline} title={`Decision: ${latestDecision}`}>
              Decision: {latestDecision}
            </span>
          )}
        </div>
      </div>
    );
  }

  return (
    <div className={styles.zone} data-testid={`roter-faden-${podKey(pod)}`}>
      <div className={styles.zoneLine}>
        {label}
        <span className={goal ? styles.goalText : styles.mutedText} title={goal || undefined}>
          {goal || 'No active goal set'}
        </span>
        <span className={styles.sliceText} title={slice ? `Slice: ${slice}` : undefined}>
          {slice ? `· Slice: ${slice}` : '· Awaiting next slice'}
        </span>
      </div>
      {latestDecision && (
        <span className={styles.decisionText} title={`Decision: ${latestDecision}`}>
          Decision: {latestDecision}
        </span>
      )}
    </div>
  );
}

export function ProjectSubTasksZone({ pod }: { pod: WorkspaceProjectPodInfo }) {
  const styles = useStyles();
  const wsKey = podKey(pod);
  const subTasks = pod.activeSubTasks ?? [];
  const visibleSubTasks = subTasks.slice(0, MAX_VISIBLE_SUBTASKS);
  const hiddenSubTasks = Math.max(0, subTasks.length - visibleSubTasks.length);

  return (
    <div className={styles.zone} data-testid={`subtasks-${wsKey}`}>
      {visibleSubTasks.length > 0 ? (
        <>
          <ul role="list" className={styles.subTaskList} aria-label={`${pod.displayName} sub-tasks`}>
            {visibleSubTasks.map((task) => (
              <SubTaskRow key={task.id} task={task} styles={styles} />
            ))}
          </ul>
          {hiddenSubTasks > 0 && <Text className={styles.subTaskEmpty}>+{hiddenSubTasks} more</Text>}
        </>
      ) : (
        <Text className={styles.subTaskEmpty}>No active sub-tasks</Text>
      )}
    </div>
  );
}
