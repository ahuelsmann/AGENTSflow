import { useState } from 'react';
import { Button, Card, Text, Tooltip, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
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
import { canonicalWorkspaceId, normalizeWorkspaceScope } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface VirtualProjectMastersBoardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark?: boolean;
  selectedWorkspace?: WorkspaceScope;
  onSelectWorkspace?: (workspace: WorkspaceScope) => void;
}

export const PROJECT_GRID_COOKIE = 'agentsflow_project_grid_v1';
/** Pre-#69 project grid cookie / storage key, read as a fallback. */
export const LEGACY_PROJECT_GRID_COOKIE = 'aiswarmx_project_grid_v1';
export const PROJECT_GRID_SLOT_COUNT = 6;
/** Upper bound for persisted slots so a tampered cookie cannot grow the layout without limit. */
export const PROJECT_GRID_MAX_SLOT_COUNT = 32;
export const DEFAULT_PROJECT_SLOTS: (string | null)[] = ['mobaflow', 'moneyflow', 'agentsflow', 'civitas', null, null];

function isValidSlotArray(parsed: unknown): parsed is (string | null)[] {
  return (
    Array.isArray(parsed) &&
    parsed.length >= PROJECT_GRID_SLOT_COUNT &&
    parsed.length <= PROJECT_GRID_MAX_SLOT_COUNT &&
    parsed.every((entry) => entry === null || (typeof entry === 'string' && entry.length > 0))
  );
}

function readCookieSlots(cookieName: string): (string | null)[] | null {
  try {
    if (typeof document === 'undefined' || !document.cookie) {
      return null;
    }
    const prefix = `${cookieName}=`;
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

function readStoredSlots(storageKey: string): (string | null)[] | null {
  try {
    const raw = globalThis.localStorage?.getItem(storageKey);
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

export function readProjectGridCookie(): (string | null)[] | null {
  const slots =
    readCookieSlots(PROJECT_GRID_COOKIE) ??
    readStoredSlots(PROJECT_GRID_COOKIE) ??
    readCookieSlots(LEGACY_PROJECT_GRID_COOKIE) ??
    readStoredSlots(LEGACY_PROJECT_GRID_COOKIE);
  // Pre-#69 slots may still hold legacy workspace ids (mobadev / aiswarmx / sentix).
  return slots ? slots.map((id) => (id === null ? null : canonicalWorkspaceId(id))) : null;
}

export function writeProjectGridCookie(slots: (string | null)[]): void {
  // Persist every slot (projects beyond the default six append extra slots) so reorders of slot >= 7 survive reload.
  const length = Math.min(PROJECT_GRID_MAX_SLOT_COUNT, Math.max(PROJECT_GRID_SLOT_COUNT, slots.length));
  const normalized = Array.from({ length }, (_, idx) => {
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
  // Clear the legacy key too, otherwise the pre-#69 fallback would resurrect an old layout on reload.
  for (const key of [PROJECT_GRID_COOKIE, LEGACY_PROJECT_GRID_COOKIE]) {
    try {
      if (typeof document !== 'undefined') {
        document.cookie = `${key}=; path=/; max-age=0; SameSite=Lax`;
      }
    } catch {
      // Ignore restricted cookie write errors.
    }
    try {
      globalThis.localStorage?.removeItem(key);
    } catch {
      // Ignore restricted storage errors.
    }
  }
}

function podKey(pod: WorkspaceProjectPodInfo): string {
  return normalizeWorkspaceScope(pod.workspaceId) ?? pod.workspaceId;
}

/**
 * Hydrates persisted slot ids with workspaces the backend reports but the saved layout does not know yet
 * (for example a newly onboarded project such as Civitas). Missing ids, in backend order, fill the first
 * `null` slot or the first slot holding a stale id that no longer maps to a project; when no slot is free they
 * are appended after the persisted slots so no project is ever hidden behind an old cookie.
 */
export function hydrateSavedProjectSlots(
  savedSlots: readonly (string | null)[],
  projectIds: readonly string[]
): (string | null)[] {
  const known = new Set(projectIds);
  const seen = new Set<string>();
  const hydrated = savedSlots.map((id) => {
    if (id === null || !known.has(id) || seen.has(id)) {
      return null;
    }
    seen.add(id);
    return id;
  });

  for (const id of projectIds) {
    if (seen.has(id)) {
      continue;
    }
    const freeIdx = hydrated.indexOf(null);
    if (freeIdx === -1) {
      hydrated.push(id);
    } else {
      hydrated[freeIdx] = id;
    }
    seen.add(id);
  }

  return hydrated;
}

export function resolveProjectGridSlots(
  projects: WorkspaceProjectPodInfo[],
  savedSlots: (string | null)[] | null
): { slots: (WorkspaceProjectPodInfo | null)[]; slotIds: (string | null)[] } {
  const byId = new Map<string, WorkspaceProjectPodInfo>();
  for (const pod of projects) {
    const id = podKey(pod);
    if (!byId.has(id)) {
      byId.set(id, pod);
    }
  }

  const slotIds = hydrateSavedProjectSlots(savedSlots ?? DEFAULT_PROJECT_SLOTS, [...byId.keys()]);
  const slots = slotIds.map((id) => (id === null ? null : (byId.get(id) ?? null)));
  return { slots, slotIds };
}

function slotsEqual(left: (string | null)[], right: (string | null)[]): boolean {
  return left.length === right.length && left.every((value, index) => value === right[index]);
}

const useStyles = makeStyles({
  section: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px'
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
    padding: '6px 12px',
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
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    width: '100%'
  },
  slotWrapper: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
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
    minHeight: '32px',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '4px',
    padding: '2px 12px',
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
  roundRow: {
    display: 'inline-flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '6px'
  },
  roundFamilies: {
    display: 'inline-flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    gap: '4px'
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
  zone: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    minWidth: 0
  },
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
  subTaskList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '2px'
  },
  subTaskRow: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'nowrap',
    gap: '5px',
    minWidth: 0,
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
    fontSize: tokens.fontSizeBase200,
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
  },
  noticeText: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground2
  }
});

type Styles = ReturnType<typeof useStyles>;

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

const FAMILY_FULL_NAMES: Record<string, string> = {
  sol: 'Sol (OpenAI)',
  opus: 'Opus (Claude)',
  gemini: 'Gemini (Google)'
};

function CalmStatusRow({
  round,
  coverage,
  styles,
  workspaceId
}: {
  round?: TriFamilyRoundInfo | null;
  coverage?: TriFamilyCoverageInfo | null;
  styles: Styles;
  workspaceId: string;
}) {
  const phase = (round?.lifecyclePhase ?? 'plan').trim().toLowerCase();
  const roundNumber = Math.max(1, round?.roundNumber ?? 1);
  const phaseLabel = phase === 'done' ? 'Done' : (ROUND_PHASES.find((p) => p.key === phase)?.label ?? 'Plan');
  const activeIndex =
    phase === 'done'
      ? ROUND_PHASES.length
      : Math.max(
          0,
          ROUND_PHASES.findIndex((p) => p.key === phase)
        );
  const progression = [
    ...ROUND_PHASES.map((p, i) => (i === activeIndex ? `[${p.label}]` : p.label)),
    ...(phase === 'done' ? ['[Done]'] : [])
  ].join(' → ');
  const families: { key: string; label: string; status: string }[] = [
    {
      key: 'sol',
      label: 'Sol',
      status: (round?.solStatus ?? 'pending').trim().toLowerCase()
    },
    {
      key: 'opus',
      label: 'Opus',
      status: (round?.opusStatus ?? 'pending').trim().toLowerCase()
    },
    {
      key: 'gemini',
      label: 'Gemini',
      status: (round?.geminiStatus ?? 'pending').trim().toLowerCase()
    }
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
          <StatusBadge tone="neutral" size="small">
            Class L · Fast-Path
          </StatusBadge>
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
                <StatusBadge tone={roundStatusTone(f.status)} size="small">
                  {f.label}
                </StatusBadge>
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
const MAX_VISIBLE_WORKTREES = 3;
const MAX_VISIBLE_IDEAS = 3;

function RoterFadenZone({ pod, styles }: { pod: WorkspaceProjectPodInfo; styles: Styles }) {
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
    // Idle project: one muted line; a historical decision stays on the same line, truncated (full text on hover).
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

function ProjectPodRow({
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
  const visibleIdeas = pod.queuedIdeas.slice(0, MAX_VISIBLE_IDEAS);
  const subTasks = pod.activeSubTasks ?? [];
  const visibleSubTasks = subTasks.slice(0, MAX_VISIBLE_SUBTASKS);
  const hiddenSubTasks = Math.max(0, subTasks.length - visibleSubTasks.length);
  const wsKey = podKey(pod);
  const hiddenWorktrees = pod.activeWorktrees.slice(MAX_VISIBLE_WORKTREES);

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
          <CalmStatusRow round={pod.roundState} coverage={pod.familyCoverage} styles={styles} workspaceId={wsKey} />
          {pod.isLeadActive && pod.leadAgent && (
            <Tooltip content={`Active Lead Baton held by ${pod.leadAgent}`} relationship="description">
              <span tabIndex={0} className={styles.focusTrigger}>
                <StatusBadge tone="ok" size="small" icon={<Star16Filled aria-hidden="true" />}>
                  Lead: {pod.leadAgent}
                </StatusBadge>
              </span>
            </Tooltip>
          )}
          {pod.statusNotice && (
            <Tooltip content={pod.statusNotice} relationship="description">
              <span tabIndex={0} className={styles.focusTrigger}>
                <StatusBadge tone="warn" size="small">
                  Git degraded
                </StatusBadge>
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

          {pod.activeWorktrees.length > 0 && (
            <ul role="list" className={styles.stripList} aria-label={`${pod.displayName} active worktrees`}>
              <li className={styles.stripIcon} aria-hidden="true">
                <Branch16Regular />
              </li>
              {pod.activeWorktrees.slice(0, MAX_VISIBLE_WORKTREES).map((wt) => (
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
              {hiddenWorktrees.length > 0 && (
                <li>
                  <Tooltip content={hiddenWorktrees.map((wt) => wt.branch).join(', ')} relationship="description">
                    <span tabIndex={0} className={styles.focusTrigger} data-testid={`worktrees-more-${wsKey}`}>
                      <ContextChip size="small">+{hiddenWorktrees.length} more</ContextChip>
                    </span>
                  </Tooltip>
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
                      <span tabIndex={0} className={styles.focusTrigger}>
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
        <RoterFadenZone pod={pod} styles={styles} />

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
      </div>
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
  const [savedSlotIds, setSavedSlotIds] = useState<(string | null)[] | null>(() => readProjectGridCookie());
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
      fromIndex < slotIds.length &&
      toIndex >= 0 &&
      toIndex < slotIds.length &&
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
            ? 'Select a target position in the list to place or swap the project, or click the move icon again to cancel.'
            : 'Project Workspaces · Drag a row or use its grip to reorder'}
        </Text>
        {isCustomLayout && (
          <Button appearance="subtle" size="small" icon={<ArrowSwap16Regular />} onClick={handleResetLayout}>
            Reset Layout
          </Button>
        )}
      </div>

      <div role="group" className={styles.list} aria-label="Workspace Virtual Master Pods">
        {slots.map((pod, slotIndex) => {
          const isDropHovered =
            dragOverSlotIndex === slotIndex && draggedSlotIndex !== null && draggedSlotIndex !== slotIndex;
          const isMoveTarget = movingSlotIndex !== null && movingSlotIndex !== slotIndex;
          // Empty positions only exist as compact drop targets while the user is reordering.
          const collapsed = !pod && !isArranging;
          const id = pod ? podKey(pod) : null;

          return (
            <div
              key={`slot-${slotIndex}`}
              data-testid={`project-slot-${slotIndex}`}
              aria-label={`Project position ${slotIndex + 1}`}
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
                <ProjectPodRow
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
                  className={mergeClasses(styles.emptySlot, (isDropHovered || isMoveTarget) && styles.emptySlotActive)}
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
