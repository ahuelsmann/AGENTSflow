import {
  Badge, Button, Card, MessageBar, MessageBarBody, Text, makeStyles, mergeClasses, tokens
} from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular, Clock16Regular, Prohibited16Regular, ReOrderDotsVertical16Regular, Timer16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatAutomationStatusEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { getToneStyles } from '../theme/mobaFluentTheme';
import type { MonitorInfo, TeamPersonaInfo } from '../types/dashboard';
import { GlossaryTooltip } from './GlossaryTooltip';
import {
  ProfileBadge, RoleBadge, resolveModelVisual, resolveProfileTone, resolveToolTone
} from './RoleAndModelIcons';
import { resolveCardSubAgentChips, resolveMonitorMandate } from './monitorGridLayout';

const useStyles = makeStyles({
  slotWrapper: {
    display: 'flex',
    flexDirection: 'column',
    minHeight: '108px',
    borderRadius: tokens.borderRadiusMedium,
    transitionProperty: 'outline-color, background-color, opacity',
    transitionDuration: '120ms'
  },
  slotDropTarget: { outline: `2px dashed ${tokens.colorBrandStroke1}`, outlineOffset: '1px' },
  slotMoveReady: { cursor: 'pointer' },
  slotIdleEmpty: { minHeight: '0' },
  emptySlot: {
    flex: '1 1 auto',
    minHeight: '108px',
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '4px',
    padding: '10px 14px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px dashed ${tokens.colorNeutralStroke2}`,
    backgroundColor: 'transparent',
    color: tokens.colorNeutralForeground3,
    textAlign: 'center'
  },
  emptySlotActive: { border: `1px dashed ${tokens.colorBrandStroke1}`, color: tokens.colorNeutralForeground1 },
  card: {
    flex: '1 1 auto',
    padding: '10px 14px',
    gap: '8px',
    justifyContent: 'space-between',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    cursor: 'grab'
  },
  cardDragging: { opacity: 0.55 },
  topBand: { display: 'flex', flexDirection: 'column', gap: '6px' },
  headerRow: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '8px', flexWrap: 'wrap' },
  titleGroup: { display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap' },
  moveButton: { minWidth: '24px', width: '24px', height: '24px', padding: '0', color: tokens.colorNeutralForeground3 },
  title: { margin: 0, fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold, color: tokens.colorNeutralForeground1 },
  personaSubtitle: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  roleRow: { display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap' },
  subAgentsRow: { display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap', paddingTop: '2px' },
  subAgentsLabel: {
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.03em'
  },
  subAgentChip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px',
    padding: '2px 7px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200,
    lineHeight: '16px'
  },
  subAgentDot: { width: '6px', height: '6px', borderRadius: '999px', flexShrink: 0 },
  footerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap',
    paddingTop: '8px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  activityWrap: { display: 'inline-flex', alignItems: 'center', gap: '4px', color: tokens.colorNeutralForeground2 }
});

function MonitorStateBadge({ monitorId, state }: Readonly<{ monitorId?: string; state: string }>) {
  if (state === 'busy') {
    return (
      <Badge appearance="tint" color="success" shape="rounded">
        <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5 }}>
          <span className="pulse-dot" aria-hidden="true" />Active / Busy
        </span>
      </Badge>
    );
  }
  if (state === 'idle' || state === 'standby') {
    const label = monitorId === 'antigravity-opus-head' ? 'Standby · Fallback' : 'Ready · On-Demand';
    return <Badge appearance="tint" color="success" shape="rounded" icon={<CheckmarkCircle16Regular />}>{label}</Badge>;
  }
  if (state === 'rate_limited') {
    return <Badge appearance="tint" color="warning" shape="rounded" icon={<Timer16Regular />}>Quota Pause</Badge>;
  }
  return (
    <Badge appearance="tint" color="subtle" shape="rounded" icon={state === 'offline' || state === 'unavailable' ? <Prohibited16Regular /> : <Clock16Regular />}>
      {state === 'unavailable' ? 'Unavailable' : 'Offline / Unknown'}
    </Badge>
  );
}

export interface MonitorGridSlotProps {
  monitor: MonitorInfo | null;
  persona?: TeamPersonaInfo | null;
  slotIndex: number;
  columns?: 2 | 3;
  isDark: boolean;
  nowMs: number;
  draggedSlotIndex: number | null;
  dragOverSlotIndex: number | null;
  movingSlotIndex: number | null;
  onDragOverSlot: (slotIndex: number) => void;
  onDragLeaveSlot: (slotIndex: number) => void;
  onDropOnSlot: (e: React.DragEvent, slotIndex: number) => void;
  onStartDrag: (slotIndex: number) => void;
  onEndDrag: () => void;
  onSelectSlot: (slotIndex: number) => void;
  onToggleMove: (slotIndex: number) => void;
  moveButtonRef?: (el: HTMLButtonElement | null) => void;
}

export function MonitorGridSlot(props: MonitorGridSlotProps) {
  const {
    monitor, persona, slotIndex, columns = 3, isDark, nowMs, draggedSlotIndex, dragOverSlotIndex, movingSlotIndex,
    onDragOverSlot, onDragLeaveSlot, onDropOnSlot, onStartDrag, onEndDrag, onSelectSlot, onToggleMove, moveButtonRef
  } = props;
  const styles = useStyles();
  const row = Math.floor(slotIndex / columns) + 1;
  const col = (slotIndex % columns) + 1;
  const gridLabel = columns === 2 ? '2×2' : '2×3';
  const isDropHovered = dragOverSlotIndex === slotIndex && draggedSlotIndex !== null && draggedSlotIndex !== slotIndex;
  const isMoveTarget = movingSlotIndex !== null && movingSlotIndex !== slotIndex;
  const isEmptyIdle = !monitor && !isMoveTarget && draggedSlotIndex === null;
  const isDragging = draggedSlotIndex === slotIndex;
  const isMoving = movingSlotIndex === slotIndex;

  const renderMonitorCard = (item: MonitorInfo) => {
    const automationLabel = formatAutomationStatusEn(item.automationStatus);
    const profileTone = resolveProfileTone(item.profile);
    const identityTone = profileTone !== 'neutral' ? profileTone : resolveToolTone(item.tool);
    const identityStyles = getToneStyles(identityTone, isDark);
    const subAgentChips = resolveCardSubAgentChips(item);

    return (
      <Card
        className={mergeClasses(styles.card, isDragging && styles.cardDragging)}
        appearance="filled"
        draggable
        title={resolveMonitorMandate(item)}
        style={{ borderTop: `3px solid ${identityStyles.solid}` }}
        onDragStart={(e) => {
          onStartDrag(slotIndex);
          e.dataTransfer?.setData('text/plain', String(slotIndex));
          if (e.dataTransfer) e.dataTransfer.effectAllowed = 'move';
        }}
        onDragEnd={onEndDrag}
      >
        <div className={styles.topBand}>
          <div className={styles.headerRow}>
            <div className={styles.titleGroup}>
              <Button
                ref={moveButtonRef}
                appearance={isMoving ? 'primary' : 'subtle'}
                size="small"
                className={styles.moveButton}
                icon={<ReOrderDotsVertical16Regular />}
                aria-label={`Move ${item.displayName}`}
                aria-pressed={isMoving}
                title={`Drag tile or click to move to another ${gridLabel} grid slot`}
                onClick={(e) => {
                  e.stopPropagation();
                  onToggleMove(slotIndex);
                }}
              />
              {persona && (
                <span
                  data-testid={`persona-name-${persona.seatKey}`}
                  style={{
                    display: 'inline-flex',
                    alignItems: 'center',
                    padding: '1px 7px',
                    borderRadius: tokens.borderRadiusMedium,
                    fontSize: tokens.fontSizeBase200,
                    fontWeight: tokens.fontWeightSemibold,
                    lineHeight: '18px',
                    backgroundColor: identityStyles.bg,
                    border: `1px solid ${identityStyles.border}`,
                    color: identityStyles.fg,
                    flexShrink: 0
                  }}
                >
                  {persona.displayName}
                </span>
              )}
              <h2 className={styles.title}>{item.displayName}</h2>
              <GlossaryTooltip term={item.profile}>
                <ProfileBadge profile={item.profile} isDark={isDark} />
              </GlossaryTooltip>
            </div>
            <div style={{ display: 'inline-flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
              {isMoveTarget && (
                <Button
                  appearance="outline"
                  size="small"
                  aria-label={`Swap here — replace ${item.displayName} in grid slot ${slotIndex + 1}`}
                  onClick={(e) => {
                    e.stopPropagation();
                    onSelectSlot(slotIndex);
                  }}
                >
                  Swap here
                </Button>
              )}
              <MonitorStateBadge monitorId={item.id} state={item.state} />
            </div>
          </div>

          {persona?.subtitle && (
            <Text className={styles.personaSubtitle} data-testid={`persona-subtitle-${persona.seatKey}`}>
              {persona.subtitle}
            </Text>
          )}

          <div className={styles.roleRow}>
            <RoleBadge role={item.role} isDark={isDark} compact identityTone={identityTone} />
            <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>· {item.tool}</Text>
            {automationLabel && (
              <Badge appearance="tint" color="subtle" shape="rounded" size="small" title={`Automation: ${item.automationStatus}`}>
                {automationLabel}
              </Badge>
            )}
          </div>

          {item.state === 'rate_limited' && item.rateLimitResetLabel && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody className="tabular">Quota Pause — Reset: {item.rateLimitResetLabel}</MessageBarBody>
            </MessageBar>
          )}
          {(item.source.status !== 'ok' || item.state === 'unavailable') && item.source.notice && (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>{item.source.notice}</MessageBarBody>
            </MessageBar>
          )}

          <div className={styles.subAgentsRow} aria-label={`Sub-agents for ${item.displayName}`}>
            <span className={styles.subAgentsLabel}>Sub-agents</span>
            {subAgentChips.map((chip) => {
              const modelVisual = resolveModelVisual(chip.key);
              const chipTone = modelVisual.tone !== 'neutral' ? modelVisual.tone : resolveProfileTone(chip.profile);
              const chipStyles = getToneStyles(chipTone, isDark);
              const isActiveChip = chip.count > 0;
              return (
                <div
                  key={chip.key}
                  className={styles.subAgentChip}
                  style={
                    isActiveChip
                      ? {
                          backgroundColor: chipStyles.bg,
                          border: `1px solid ${chipStyles.border}`,
                          color: chipStyles.fg
                        }
                      : {
                          backgroundColor: tokens.colorNeutralBackground3,
                          border: `1px solid ${tokens.colorNeutralStroke2}`,
                          color: tokens.colorNeutralForeground2
                        }
                  }
                  title={`${chip.key} (${chip.profile}): ${chip.count} live/recent sub-agent(s)`}
                >
                  <span className={styles.subAgentDot} style={{ backgroundColor: chipStyles.solid }} aria-hidden="true" />
                  <span>{chip.label}:</span>
                  <span className="tabular" style={{ fontWeight: 600 }}>{chip.count}</span>
                </div>
              );
            })}
          </div>
        </div>

        {item.lastActivityUtc && (
          <div className={styles.footerRow} data-testid="monitor-footer">
            <span className={styles.activityWrap} title={`Last Activity: ${formatAbsoluteEn(item.lastActivityUtc)}`}>
              <Clock16Regular style={{ width: 13, height: 13 }} aria-hidden="true" />
              <Text size={200} className="tabular">{formatRelativeTimeEn(item.lastActivityUtc, nowMs)}</Text>
            </span>
          </div>
        )}
      </Card>
    );
  };

  return (
    <div
      data-testid={`monitor-slot-${slotIndex}`}
      aria-label={`Grid slot ${slotIndex + 1} (Row ${row}, Column ${col})`}
      className={mergeClasses(
        styles.slotWrapper,
        isEmptyIdle && styles.slotIdleEmpty,
        (isDropHovered || isMoving) && styles.slotDropTarget,
        isMoveTarget && styles.slotMoveReady
      )}
      onDragOver={(e) => {
        e.preventDefault();
        if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
        onDragOverSlot(slotIndex);
      }}
      onDragEnter={(e) => {
        e.preventDefault();
        onDragOverSlot(slotIndex);
      }}
      onDragLeave={() => onDragLeaveSlot(slotIndex)}
      onDrop={(e) => onDropOnSlot(e, slotIndex)}
      onClick={() => onSelectSlot(slotIndex)}
    >
      {monitor ? renderMonitorCard(monitor) : isEmptyIdle ? null : (
        <div className={mergeClasses(styles.emptySlot, (isDropHovered || isMoveTarget) && styles.emptySlotActive)}>
          {isMoveTarget ? (
            <Button
              appearance="subtle"
              size="small"
              aria-label={`Move here — grid slot ${slotIndex + 1}`}
              onClick={(e) => {
                e.stopPropagation();
                onSelectSlot(slotIndex);
              }}
            >
              Move here
            </Button>
          ) : (
            <Text size={100}>Drop here</Text>
          )}
        </div>
      )}
    </div>
  );
}
