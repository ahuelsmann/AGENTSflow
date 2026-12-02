import { useState } from 'react';
import { Button, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { ArrowSwap16Regular } from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../api/dashboardClient';
import type { MultiWorkspaceSummary, WorkspaceScope } from '../types/dashboard';
import { ProjectWorkspaceRow } from './ProjectWorkspaceRow';
import {
  clearProjectGridCookie,
  podKey,
  readProjectGridCookie,
  resolveProjectGridSlots,
  slotsEqual,
  writeProjectGridCookie
} from './projectBoardLayout';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

export {
  DEFAULT_PROJECT_SLOTS,
  LEGACY_PROJECT_GRID_COOKIE,
  PROJECT_GRID_COOKIE,
  PROJECT_GRID_MAX_SLOT_COUNT,
  PROJECT_GRID_SLOT_COUNT,
  clearProjectGridCookie,
  hydrateSavedProjectSlots,
  readProjectGridCookie,
  resolveProjectGridSlots,
  writeProjectGridCookie
} from './projectBoardLayout';

interface VirtualProjectMastersBoardProps {
  multiWorkspace?: MultiWorkspaceSummary | null;
  nowMs: number;
  isDark?: boolean;
  selectedWorkspace?: WorkspaceScope;
  onSelectWorkspace?: (workspace: WorkspaceScope) => void;
}

const useStyles = makeStyles({
  section: { display: 'flex', flexDirection: 'column', gap: '8px' },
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
  bridgeGroup: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px', minWidth: 0, flex: '1 1 320px' },
  bridgeText: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    whiteSpace: 'normal',
    wordBreak: 'break-word'
  },
  seatMeta: { fontSize: tokens.fontSizeBase100, color: tokens.colorNeutralForeground3, whiteSpace: 'nowrap', flexShrink: 0 },
  gridToolbar: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '8px', flexWrap: 'wrap' },
  gridHint: { fontSize: tokens.fontSizeBase200, color: tokens.colorNeutralForeground2 },
  list: { display: 'flex', flexDirection: 'column', gap: '8px', width: '100%' },
  slotWrapper: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    minWidth: 0,
    borderRadius: tokens.borderRadiusMedium,
    transitionProperty: 'outline-color, background-color, opacity',
    transitionDuration: '120ms'
  },
  slotDropTarget: { outline: `2px dashed ${tokens.colorBrandStroke1}`, outlineOffset: '1px' },
  slotMoveReady: { cursor: 'pointer' },
  slotCollapsed: { display: 'none' },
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
  emptySlotActive: { border: `1px dashed ${tokens.colorBrandStroke1}`, color: tokens.colorNeutralForeground1 }
});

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

  const handleDropOnSlot = (e: React.DragEvent, slotIndex: number) => {
    e.preventDefault();
    const raw = e.dataTransfer?.getData('text/plain');
    const parsed = raw !== undefined && raw !== '' ? Number.parseInt(raw, 10) : Number.NaN;
    const fromIndex = Number.isInteger(parsed) ? parsed : draggedSlotIndex;
    if (fromIndex !== null && Number.isInteger(fromIndex)) {
      moveOrSwapSlot(fromIndex, slotIndex);
    } else {
      clearTransient();
    }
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
                if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
                if (dragOverSlotIndex !== slotIndex) setDragOverSlotIndex(slotIndex);
              }}
              onDragEnter={(e) => {
                e.preventDefault();
                setDragOverSlotIndex(slotIndex);
              }}
              onDragLeave={() => {
                if (dragOverSlotIndex === slotIndex) setDragOverSlotIndex(null);
              }}
              onDrop={(e) => handleDropOnSlot(e, slotIndex)}
              onClick={() => {
                if (movingSlotIndex !== null) moveOrSwapSlot(movingSlotIndex, slotIndex);
              }}
            >
              {pod && id ? (
                <ProjectWorkspaceRow
                  pod={pod}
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
                          if (scope) onSelectWorkspace(selectedWorkspace === scope ? 'all' : scope);
                        }
                      : undefined
                  }
                  onToggleMove={() => {
                    if (movingSlotIndex === slotIndex) setMovingSlotIndex(null);
                    else if (movingSlotIndex !== null) moveOrSwapSlot(movingSlotIndex, slotIndex);
                    else setMovingSlotIndex(slotIndex);
                  }}
                  onDragStart={(e) => {
                    setMovingSlotIndex(null);
                    setDraggedSlotIndex(slotIndex);
                    e.dataTransfer?.setData('text/plain', String(slotIndex));
                    if (e.dataTransfer) e.dataTransfer.effectAllowed = 'move';
                  }}
                  onDragEnd={() => {
                    setDraggedSlotIndex(null);
                    setDragOverSlotIndex(null);
                  }}
                />
              ) : isArranging ? (
                <div className={mergeClasses(styles.emptySlot, (isDropHovered || isMoveTarget) && styles.emptySlotActive)}>
                  {isMoveTarget ? (
                    <Button
                      appearance="subtle"
                      size="small"
                      aria-label={`Place in project slot ${slotIndex + 1}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        if (movingSlotIndex !== null) moveOrSwapSlot(movingSlotIndex, slotIndex);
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
