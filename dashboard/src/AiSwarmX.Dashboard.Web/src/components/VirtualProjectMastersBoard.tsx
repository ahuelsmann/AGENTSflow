import { Fragment, useState } from 'react';
import {
  Button,
  Card,
  Text,
  Tooltip,
  makeStyles,
  mergeClasses,
  tokens
} from '@fluentui/react-components';
import {
  ArrowSwap16Regular,
  Branch16Regular,
  CompassNorthwest16Regular,
  Lightbulb16Regular,
  ReOrderDotsVertical16Regular,
  Star16Filled
} from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../api/dashboardClient';
import type {
  MultiWorkspaceSummary,
  ProjectSubTaskInfo,
  TriFamilyCoverageInfo,
  TriFamilyRoundInfo,
  WorkspaceProjectPodInfo,
  WorkspaceScope
} from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface VirtualProjectMastersBoardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark?: boolean;
  selectedWorkspace?: WorkspaceScope;
  onSelectWorkspace?: (workspace: WorkspaceScope) => void;
}

export const PROJECT_GRID_COOKIE = 'aiswarmx_project_grid_v1';
export const PROJECT_GRID_SLOT_COUNT = 6;
export const DEFAULT_PROJECT_SLOTS: (string | null)[] = [
  'mobaflow',
  'sentix',
  'mobadev',
  null,
  null,
  null
];

function isValidSlotArray(parsed: unknown): parsed is (string | null)[] {
  return (
    Array.isArray(parsed) &&
    parsed.length === PROJECT_GRID_SLOT_COUNT &&
    parsed.every((entry) => entry === null || (typeof entry === 'string' && entry.length > 0))
  );
}

function readCookieSlots(): (string | null)[] | null {
  try {
    if (typeof document === 'undefined' || !document.cookie) {
      return null;
    }
    const prefix = `${PROJECT_GRID_COOKIE}=`;
    for (const part of document.cookie.split(';')) {
      const trimmed = part.trim();
      if (!trimmed.startsWith(prefix)) {
        continue;
      }
      const rawValue = trimmed.slice(prefix.length);
      if (!rawValue) {
        return null;
      }
      const parsed: unknown = JSON.parse(decodeURIComponent(rawValue));
      return isValidSlotArray(parsed) ? parsed : null;
    }
  } catch {
    // Ignore malformed cookies or restricted cookie access.
  }
  return null;
}

export function readProjectGridCookie(): (string | null)[] | null {
  const fromCookie = readCookieSlots();
  if (fromCookie) {
    return fromCookie;
  }
  try {
    const raw = globalThis.localStorage?.getItem(PROJECT_GRID_COOKIE);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (isValidSlotArray(parsed)) {
        return parsed;
      }
    }
  } catch {
    // Ignore restricted storage access.
  }
  return null;
}

export function writeProjectGridCookie(slots: (string | null)[]): void {
  const normalized = Array.from({ length: PROJECT_GRID_SLOT_COUNT }, (_, idx) => {
    const value = slots[idx];
    return typeof value === 'string' && value.length > 0 ? value : null;
  });
  const json = JSON.stringify(normalized);
  try {
    if (typeof document !== 'undefined') {
      document.cookie = `${PROJECT_GRID_COOKIE}=${encodeURIComponent(json)}; path=/; max-age=31536000; SameSite=Lax`;
    }
  } catch {
    // Ignore restricted cookie write errors.
  }
  try {
    globalThis.localStorage?.setItem(PROJECT_GRID_COOKIE, json);
  } catch {
    // Ignore restricted storage write errors.
  }
}

export function clearProjectGridCookie(): void {
  try {
    if (typeof document !== 'undefined') {
      document.cookie = `${PROJECT_GRID_COOKIE}=; path=/; max-age=0; SameSite=Lax`;
    }
  } catch {
    // Ignore restricted cookie write errors.
  }
  try {
    globalThis.localStorage?.removeItem(PROJECT_GRID_COOKIE);
  } catch {
    // Ignore restricted storage errors.
  }
}

function podKey(pod: WorkspaceProjectPodInfo): string {
  return normalizeWorkspaceScope(pod.workspaceId) ?? pod.workspaceId;
}

export function resolveProjectGridSlots(
  projects: WorkspaceProjectPodInfo[],
  savedSlots: (string | null)[] | null
): { slots: (WorkspaceProjectPodInfo | null)[]; slotIds: (string | null)[] } {
  const byId = new Map(projects.map((p) => [podKey(p), p]));
  const slots: (WorkspaceProjectPodInfo | null)[] = Array.from(
    { length: PROJECT_GRID_SLOT_COUNT },
    () => null
  );
  const placed = new Set<string>();
  const sourceOrder = savedSlots ?? DEFAULT_PROJECT_SLOTS;

  for (let i = 0; i < PROJECT_GRID_SLOT_COUNT; i += 1) {
    const id = sourceOrder[i];
    if (typeof id === 'string' && !placed.has(id)) {
      const pod = byId.get(id);
      if (pod) {
        slots[i] = pod;
        placed.add(id);
      }
    }
  }

  for (const [id, pod] of byId) {
    if (placed.has(id)) {
      continue;
    }
    const freeIdx = slots.indexOf(null);
    if (freeIdx === -1) {
      break;
    }
    slots[freeIdx] = pod;
    placed.add(id);
  }

  return { slots, slotIds: slots.map((pod) => (pod ? podKey(pod) : null)) };
}

function slotsEqual(left: (string | null)[], right: (string | null)[]): boolean {
  return left.length === right.length && left.every((value, index) => value === right[index]);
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
  gridToolbar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  gridHint: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '12px',
    '@media (max-width: 1079px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  slotWrapper: {
    display: 'flex',
    flexDirection: 'column',
    minWidth: 0,
    borderRadius: tokens.borderRadiusMedium,
    transitionProperty: 'outline-color, background-color, opacity',
    transitionDuration: '120ms'
  },
  slotDropTarget: {
    outline: `2px dashed ${tokens.colorBrandStroke1}`,
    outlineOffset: '1px'
  },
  slotMoveReady: {
    cursor: 'pointer'
  },
  slotCollapsed: {
    display: 'none'
  },
  emptySlot: {
    flex: '1 1 auto',
    minHeight: '120px',
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '4px',
    padding: '10px 14px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px dashed ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground3,
    textAlign: 'center'
  },
  emptySlotActive: {
    border: `1px dashed ${tokens.colorBrandStroke1}`,
    color: tokens.colorNeutralForeground1
  },
  cardDragging: {
    opacity: 0.55
  },
  moveButton: {
    minWidth: 'auto',
    padding: '2px 4px'
  },
  podCardSelected: {
    border: `2px solid ${tokens.colorNeutralForeground1}`,
    boxShadow: tokens.shadow8
  },
  podCard: {
    flex: '1 1 auto',
    cursor: 'grab',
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
  familyStrip: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '5px'
  },
  roundStrip: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px'
  },
  roundRow: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '5px'
  },
  phaseOn: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 8px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    backgroundColor: tokens.colorBrandBackground2,
    color: tokens.colorBrandForeground2,
    border: `1px solid ${tokens.colorBrandStroke1}`
  },
  phaseDone: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 8px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorPaletteGreenForeground1,
    border: `1px solid ${tokens.colorPaletteGreenBorder1}`
  },
  phaseOff: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 8px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    border: `1px dashed ${tokens.colorNeutralStroke2}`
  },
  familyChipOn: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 8px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    backgroundColor: tokens.colorPaletteGreenBackground1,
    color: tokens.colorPaletteGreenForeground1,
    border: `1px solid ${tokens.colorPaletteGreenBorder1}`
  },
  familyChipOff: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 8px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    border: `1px dashed ${tokens.colorNeutralStroke2}`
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
  subTaskSection: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px'
  },
  subTaskList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '4px'
  },
  subTaskRow: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '5px',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1
  },
  subTaskTitle: {
    flex: '1 1 auto',
    minWidth: 0,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  subTaskEmpty: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3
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

type Styles = ReturnType<typeof useStyles>;

function TriFamilyStrip({
  coverage,
  styles,
  workspaceId
}: {
  coverage?: TriFamilyCoverageInfo | null;
  styles: Styles;
  workspaceId: string;
}) {
  const isFastPath = coverage?.riskClass?.toUpperCase() === 'L';
  const chip = (label: string, key: string, on: boolean) => (
    <span
      className={on ? styles.familyChipOn : styles.familyChipOff}
      data-testid={`family-${key}-${workspaceId}`}
      data-active={on ? 'true' : 'false'}
    >
      {label}
    </span>
  );

  return (
    <div
      className={styles.familyStrip}
      role="group"
      aria-label="3-Family Principle"
      data-testid={`family-strip-${workspaceId}`}
    >
      {chip('OpenAI', 'openai', !!coverage?.openAi)}
      <span aria-hidden="true">·</span>
      {chip('Claude', 'claude', !!coverage?.claude)}
      <span aria-hidden="true">·</span>
      {chip('Gemini', 'gemini', !!coverage?.gemini)}
      {isFastPath && (
        <StatusBadge tone="neutral" size="small">
          Class L · Fast-Path
        </StatusBadge>
      )}
    </div>
  );
}

const ROUND_PHASES: { key: string; label: string }[] = [
  { key: 'plan', label: 'Plan' },
  { key: 'implement', label: 'Implement' },
  { key: 'review', label: 'Review' }
];

const ROUND_STATUS_LABELS: Record<string, string> = {
  pending: 'Pending',
  active: 'Active',
  pass: 'PASS',
  findings: 'Findings'
};

function roundStatusTone(status: string): 'ok' | 'warn' | 'neutral' | 'danger' {
  switch (status) {
    case 'pass':
      return 'ok';
    case 'findings':
      return 'danger';
    case 'active':
      return 'warn';
    default:
      return 'neutral';
  }
}

function TriFamilyRoundStrip({
  round,
  styles,
  workspaceId
}: {
  round?: TriFamilyRoundInfo | null;
  styles: Styles;
  workspaceId: string;
}) {
  const phase = (round?.lifecyclePhase ?? 'plan').trim().toLowerCase();
  const roundNumber = Math.max(1, round?.roundNumber ?? 1);
  const activeIndex = phase === 'done' ? ROUND_PHASES.length : Math.max(0, ROUND_PHASES.findIndex((p) => p.key === phase));
  const families: { key: string; label: string; status: string }[] = [
    { key: 'sol', label: 'Sol', status: (round?.solStatus ?? 'pending').trim().toLowerCase() },
    { key: 'opus', label: 'Opus', status: (round?.opusStatus ?? 'pending').trim().toLowerCase() },
    { key: 'gemini', label: 'Gemini', status: (round?.geminiStatus ?? 'pending').trim().toLowerCase() }
  ];

  return (
    <div
      className={styles.roundStrip}
      role="group"
      aria-label="Tri-Family Iterative Round"
      data-testid={`round-strip-${workspaceId}`}
      data-phase={phase}
      data-round={roundNumber}
    >
      <div className={styles.roundRow}>
        {ROUND_PHASES.map((p, index) => {
          const cls =
            index < activeIndex ? styles.phaseDone : index === activeIndex ? styles.phaseOn : styles.phaseOff;
          const label = p.key === 'review' ? `${p.label} · Round ${roundNumber}` : p.label;
          return (
            <Fragment key={p.key}>
              {index > 0 && <span aria-hidden="true">→</span>}
              <span
                className={cls}
                data-testid={`round-phase-${p.key}-${workspaceId}`}
                data-current={index === activeIndex ? 'true' : 'false'}
              >
                {label}
              </span>
            </Fragment>
          );
        })}
        {phase === 'done' && (
          <StatusBadge tone="ok" size="small">
            Done
          </StatusBadge>
        )}
      </div>
      <div className={styles.roundRow}>
        {families.map((f) => (
          <span key={f.key} data-testid={`round-family-${f.key}-${workspaceId}`} data-status={f.status}>
            <StatusBadge tone={roundStatusTone(f.status)} size="small">
              {f.label} · {ROUND_STATUS_LABELS[f.status] ?? f.status}
            </StatusBadge>
          </span>
        ))}
      </div>
    </div>
  );
}

const SUBTASK_STATUS_LABELS: Record<string, string> = {
  in_progress: 'Active',
  reviewing: 'Review',
  pending: 'Pending',
  done: 'Done'
};

function SubTaskRow({ task, styles }: { task: ProjectSubTaskInfo; styles: Styles }) {
  const statusKey = task.status.trim().toLowerCase();
  const statusLabel = SUBTASK_STATUS_LABELS[statusKey] ?? task.status;
  const tone = statusKey === 'done' ? 'ok' : statusKey === 'pending' ? 'neutral' : 'warn';
  const isSequential = task.executionMode.trim().toLowerCase() === 'sequential';
  const familyLabel = task.assignedModel?.trim() || task.assignedFamily;

  return (
    <li className={styles.subTaskRow} data-testid={`subtask-${task.id}`}>
      <ContextChip size="small">{isSequential ? 'Sequential' : 'Parallel'}</ContextChip>
      <span className={styles.subTaskTitle} title={task.title}>
        {task.title}
      </span>
      <ContextChip size="small">{familyLabel}</ContextChip>
      <StatusBadge tone={tone} size="small">
        {statusLabel}
      </StatusBadge>
    </li>
  );
}

const MAX_VISIBLE_SUBTASKS = 4;

function ProjectPodCard({
  pod,
  styles,
  isSelected,
  isDragging,
  isMoving,
  onFocusProject,
  onToggleMove,
  onDragStart,
  onDragEnd
}: {
  pod: WorkspaceProjectPodInfo;
  styles: Styles;
  isSelected: boolean;
  isDragging: boolean;
  isMoving: boolean;
  onFocusProject?: () => void;
  onToggleMove: () => void;
  onDragStart: (e: React.DragEvent) => void;
  onDragEnd: () => void;
}) {
  const latestDecision = pod.decisions.length > 0 ? pod.decisions[pod.decisions.length - 1] : null;
  const visibleIdeas = pod.queuedIdeas.slice(0, 3);
  const subTasks = pod.activeSubTasks ?? [];
  const visibleSubTasks = subTasks.slice(0, MAX_VISIBLE_SUBTASKS);
  const hiddenSubTasks = Math.max(0, subTasks.length - visibleSubTasks.length);
  const wsKey = podKey(pod);

  return (
    <Card
      className={mergeClasses(
        styles.podCard,
        isSelected && styles.podCardSelected,
        isDragging && styles.cardDragging
      )}
      role="article"
      aria-label={`Virtual Project Master ${pod.displayName}`}
      data-selected={isSelected ? 'true' : undefined}
      draggable
      onDragStart={onDragStart}
      onDragEnd={onDragEnd}
    >
      <div className={styles.podHeader}>
        <div className={styles.podTitleRow}>
          <div className={styles.podTitleGroup}>
            <Button
              appearance={isMoving ? 'primary' : 'subtle'}
              size="small"
              className={styles.moveButton}
              icon={<ReOrderDotsVertical16Regular />}
              aria-label={`Move ${pod.displayName}`}
              aria-pressed={isMoving}
              title="Drag card or click to move to another project grid slot"
              onClick={(e) => {
                e.stopPropagation();
                onToggleMove();
              }}
            />
            <h3 className={styles.podTitle}>{pod.displayName}</h3>
            {pod.repoAvailable && pod.headShort ? (
              <Tooltip content={pod.headSubject ?? `HEAD ${pod.headShort}`} relationship="description">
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

          <div className={styles.podTitleGroup}>
            {onFocusProject && (
              <Button
                size="small"
                appearance={isSelected ? 'primary' : 'subtle'}
                aria-pressed={isSelected}
                aria-label={
                  isSelected
                    ? `Focused on ${pod.displayName} — show all projects`
                    : `Focus project ${pod.displayName}`
                }
                onClick={(e) => {
                  e.stopPropagation();
                  onFocusProject();
                }}
              >
                {isSelected ? 'Focused' : 'Focus'}
              </Button>
            )}
            {pod.isLeadActive && pod.leadAgent && (
              <Tooltip content={`Active Lead Baton held by ${pod.leadAgent}`} relationship="description">
                <span tabIndex={0} className={styles.focusTrigger}>
                  <StatusBadge tone="ok" size="small" icon={<Star16Filled aria-hidden="true" />}>
                    Lead: {pod.leadAgent}
                  </StatusBadge>
                </span>
              </Tooltip>
            )}
          </div>
        </div>

        <TriFamilyStrip coverage={pod.familyCoverage} styles={styles} workspaceId={wsKey} />
        <TriFamilyRoundStrip round={pod.roundState} styles={styles} workspaceId={wsKey} />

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
        {latestDecision && <Text className={styles.decisionText}>Decision: {latestDecision}</Text>}
      </div>

      <div className={styles.subTaskSection} data-testid={`subtasks-${wsKey}`}>
        {visibleSubTasks.length > 0 ? (
          <>
            <ul role="list" className={styles.subTaskList} aria-label={`${pod.displayName} sub-tasks`}>
              {visibleSubTasks.map((task) => (
                <SubTaskRow key={task.id} task={task} styles={styles} />
              ))}
            </ul>
            {hiddenSubTasks > 0 && (
              <Text className={styles.subTaskEmpty}>+{hiddenSubTasks} more</Text>
            )}
          </>
        ) : (
          <Text className={styles.subTaskEmpty}>
            No active sub-tasks — ready for next issue decomposition
          </Text>
        )}
      </div>

      <div className={styles.countersRow}>
        <ContextChip size="small">
          {pod.activeWorktrees.length} active worktree{pod.activeWorktrees.length === 1 ? '' : 's'}
        </ContextChip>
        <ContextChip size="small">
          {pod.activeLockCount} lock{pod.activeLockCount === 1 ? '' : 's'}
        </ContextChip>
        <ContextChip size="small">
          {pod.queuedIdeaCount} idea{pod.queuedIdeaCount === 1 ? '' : 's'}
        </ContextChip>
      </div>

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
  selectedWorkspace,
  onSelectWorkspace
}: VirtualProjectMastersBoardProps) {
  const styles = useStyles();
  const [savedSlotIds, setSavedSlotIds] = useState<(string | null)[] | null>(() =>
    readProjectGridCookie()
  );
  const [draggedSlotIndex, setDraggedSlotIndex] = useState<number | null>(null);
  const [dragOverSlotIndex, setDragOverSlotIndex] = useState<number | null>(null);
  const [movingSlotIndex, setMovingSlotIndex] = useState<number | null>(null);

  if (!multiWorkspace || multiWorkspace.projects.length === 0) {
    return null;
  }

  const { slots, slotIds } = resolveProjectGridSlots(multiWorkspace.projects, savedSlotIds);
  const defaultSlotIds = resolveProjectGridSlots(multiWorkspace.projects, null).slotIds;
  const isCustomLayout = !slotsEqual(slotIds, defaultSlotIds);
  const latestCrossProject = multiWorkspace.crossProjectMessages[0] ?? null;
  const isArranging = draggedSlotIndex !== null || movingSlotIndex !== null;

  const clearTransient = () => {
    setDraggedSlotIndex(null);
    setDragOverSlotIndex(null);
    setMovingSlotIndex(null);
  };

  const moveOrSwapSlot = (fromIndex: number, toIndex: number) => {
    if (
      fromIndex >= 0 &&
      fromIndex < PROJECT_GRID_SLOT_COUNT &&
      toIndex >= 0 &&
      toIndex < PROJECT_GRID_SLOT_COUNT &&
      fromIndex !== toIndex
    ) {
      const next = [...slotIds];
      const target = next[toIndex];
      next[toIndex] = next[fromIndex];
      next[fromIndex] = target;
      setSavedSlotIds(next);
      writeProjectGridCookie(next);
    }
    clearTransient();
  };

  const handleResetLayout = () => {
    setSavedSlotIds(null);
    clearProjectGridCookie();
    clearTransient();
  };

  // A row is collapsed when nothing in it holds a project and the user is not arranging.
  const rowHasProject = (row: number) =>
    slots.slice(row * 3, row * 3 + 3).some((pod) => pod !== null);

  return (
    <section className={styles.section} aria-label="Multi-Project Virtual Masters Board">
      <h2 className={styles.srOnly}>Multi-Project Virtual Masters</h2>

      {latestCrossProject && (
        <div className={styles.bridgeBanner} role="region" aria-label="Cross-Project Bridge">
          <div className={styles.bridgeGroup}>
            <StatusBadge tone="warn" size="small" icon={<ArrowSwap16Regular aria-hidden="true" />}>
              Cross-Project Bridge ({multiWorkspace.crossProjectMessages.length})
            </StatusBadge>
            <ContextChip size="small" mono>
              {latestCrossProject.sender} → {latestCrossProject.recipient}
            </ContextChip>
            <ContextChip size="small">{latestCrossProject.topic}</ContextChip>
            <Text className={styles.bridgeText}>{latestCrossProject.body}</Text>
          </div>
          <Text className={`${styles.seatMeta} tabular`}>
            {formatRelativeTimeEn(latestCrossProject.createdAtUtc, nowMs)}
          </Text>
        </div>
      )}

      <div className={styles.gridToolbar}>
        <Text className={styles.gridHint}>
          {movingSlotIndex !== null
            ? 'Select a target slot (3×2 grid) to place or swap the project, or click the move icon again to cancel.'
            : 'Project Workspaces · Drag or use grip to customize layout'}
        </Text>
        {isCustomLayout && (
          <Button
            appearance="subtle"
            size="small"
            icon={<ArrowSwap16Regular />}
            onClick={handleResetLayout}
          >
            Reset Layout
          </Button>
        )}
      </div>

      <div role="group" className={styles.grid} aria-label="Workspace Virtual Master Pods">
        {slots.map((pod, slotIndex) => {
          const row = Math.floor(slotIndex / 3);
          const col = (slotIndex % 3) + 1;
          const isDropHovered =
            dragOverSlotIndex === slotIndex &&
            draggedSlotIndex !== null &&
            draggedSlotIndex !== slotIndex;
          const isMoveTarget = movingSlotIndex !== null && movingSlotIndex !== slotIndex;
          const collapsed = !pod && !isArranging && !rowHasProject(row);
          const id = pod ? podKey(pod) : null;

          return (
            <div
              key={`slot-${slotIndex}`}
              data-testid={`project-slot-${slotIndex}`}
              aria-label={`Project slot ${slotIndex + 1} (Row ${row + 1}, Column ${col})`}
              className={mergeClasses(
                styles.slotWrapper,
                collapsed && styles.slotCollapsed,
                (isDropHovered || movingSlotIndex === slotIndex) && styles.slotDropTarget,
                isMoveTarget && styles.slotMoveReady
              )}
              onDragOver={(e) => {
                e.preventDefault();
                if (e.dataTransfer) {
                  e.dataTransfer.dropEffect = 'move';
                }
                if (dragOverSlotIndex !== slotIndex) {
                  setDragOverSlotIndex(slotIndex);
                }
              }}
              onDragEnter={(e) => {
                e.preventDefault();
                setDragOverSlotIndex(slotIndex);
              }}
              onDragLeave={() => {
                if (dragOverSlotIndex === slotIndex) {
                  setDragOverSlotIndex(null);
                }
              }}
              onDrop={(e) => {
                e.preventDefault();
                const raw = e.dataTransfer?.getData('text/plain');
                const parsed = raw !== undefined && raw !== '' ? Number.parseInt(raw, 10) : Number.NaN;
                const fromIndex = Number.isInteger(parsed) ? parsed : draggedSlotIndex;
                if (fromIndex !== null && Number.isInteger(fromIndex)) {
                  moveOrSwapSlot(fromIndex, slotIndex);
                } else {
                  clearTransient();
                }
              }}
              onClick={() => {
                if (movingSlotIndex !== null) {
                  moveOrSwapSlot(movingSlotIndex, slotIndex);
                }
              }}
            >
              {pod && id ? (
                <ProjectPodCard
                  pod={pod}
                  styles={styles}
                  isDragging={draggedSlotIndex === slotIndex}
                  isMoving={movingSlotIndex === slotIndex}
                  isSelected={
                    !!selectedWorkspace &&
                    selectedWorkspace !== 'all' &&
                    normalizeWorkspaceScope(pod.workspaceId) === selectedWorkspace
                  }
                  onFocusProject={
                    onSelectWorkspace
                      ? () => {
                          const scope = normalizeWorkspaceScope(pod.workspaceId);
                          if (scope) {
                            onSelectWorkspace(selectedWorkspace === scope ? 'all' : scope);
                          }
                        }
                      : undefined
                  }
                  onToggleMove={() => {
                    if (movingSlotIndex === slotIndex) {
                      setMovingSlotIndex(null);
                    } else if (movingSlotIndex !== null) {
                      moveOrSwapSlot(movingSlotIndex, slotIndex);
                    } else {
                      setMovingSlotIndex(slotIndex);
                    }
                  }}
                  onDragStart={(e) => {
                    setMovingSlotIndex(null);
                    setDraggedSlotIndex(slotIndex);
                    e.dataTransfer?.setData('text/plain', String(slotIndex));
                    if (e.dataTransfer) {
                      e.dataTransfer.effectAllowed = 'move';
                    }
                  }}
                  onDragEnd={() => {
                    setDraggedSlotIndex(null);
                    setDragOverSlotIndex(null);
                  }}
                />
              ) : isArranging ? (
                <div
                  className={mergeClasses(
                    styles.emptySlot,
                    (isDropHovered || isMoveTarget) && styles.emptySlotActive
                  )}
                >
                  {isMoveTarget ? (
                    <Button
                      appearance="subtle"
                      size="small"
                      aria-label={`Place in project slot ${slotIndex + 1}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        if (movingSlotIndex !== null) {
                          moveOrSwapSlot(movingSlotIndex, slotIndex);
                        }
                      }}
                    >
                      Place here
                    </Button>
                  ) : (
                    <Text size={100}>Drop here</Text>
                  )}
                </div>
              ) : null}
            </div>
          );
        })}
      </div>
    </section>
  );
}
