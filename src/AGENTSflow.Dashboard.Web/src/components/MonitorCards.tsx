import { useRef, useState } from 'react';
import { Badge, Button, Card, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  ArrowSwap16Regular,
  Bot16Regular,
  CheckmarkCircle16Regular,
  PeopleTeam16Regular,
  Timer16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import { getIdentityStyles } from '../theme/mobaFluentTheme';
import type {
  ActiveAgentsSummary,
  GovernanceResponse,
  MonitorInfo,
  PullRequestInfo,
  TeamPersonaInfo
} from '../types/dashboard';
import { ExternalAdvisoryStrip } from './ExternalAdvisoryStrip';
import { GlossaryTooltip } from './GlossaryTooltip';
import { UnavailableReserveSeatsBar, partitionMasterSeats } from './LiveMasterAgentsStrip';
import { MonitorGridSlot } from './MonitorTileCard';
import { IconGlyphBox, RoleBadge } from './RoleAndModelIcons';
import { findMasterPersona, getAdvisoryPersonas } from './teamPersonaHelpers';
import {
  clearMonitorGridCookie,
  readMonitorGridCookie,
  resolveMonitorGridSlots,
  slotsEqual,
  writeMonitorGridCookie
} from './monitorGridLayout';

export {
  DEFAULT_COMPACT_MONITOR_SLOTS,
  DEFAULT_MONITOR_SLOTS,
  LEGACY_MONITOR_GRID_COOKIES,
  MONITOR_GRID_COMPACT_SLOT_COUNT,
  MONITOR_GRID_COOKIE,
  MONITOR_GRID_SLOT_COUNT,
  clearMonitorGridCookie,
  formatIdleStateLabel,
  readMonitorGridCookie,
  resolveMonitorGridSlotCount,
  resolveMonitorGridSlots,
  writeMonitorGridCookie
} from './monitorGridLayout';

const useStyles = makeStyles({
  triadHeaderCard: {
    padding: '8px 14px',
    marginBottom: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  triadHeaderRow: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: '8px' },
  triadTitleGroup: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px' },
  triadTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  triadControls: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px' },
  escalationPill: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    padding: '3px 8px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    whiteSpace: 'nowrap',
    maxWidth: '100%'
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gridTemplateRows: 'auto',
    gap: '12px',
    '@media (max-width: 799px)': { gridTemplateColumns: 'minmax(0, 1fr)', gridTemplateRows: 'auto' }
  },
  gridTwoByTwo: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gridTemplateRows: 'auto',
    gap: '12px',
    '@media (max-width: 799px)': { gridTemplateColumns: 'minmax(0, 1fr)', gridTemplateRows: 'auto' }
  }
});

export function formatQuotaPauseSuffix(monitors: MonitorInfo[]): string {
  const isReady = (id: string) =>
    monitors.some((m) => m.id === id && (m.state === 'busy' || m.state === 'idle' || m.state === 'standby'));
  const claudeReady = isReady('claude-monitor');
  const codexReady = isReady('codex-monitor');
  const geminiReady = isReady('antigravity-monitor');
  const agOpusReady = isReady('antigravity-opus-head');

  if (claudeReady && codexReady && geminiReady && !agOpusReady) return '(Claude + Codex + Gemini Active)';
  if (!claudeReady && codexReady && (geminiReady || agOpusReady)) {
    if (geminiReady && agOpusReady) return '(Antigravity + Codex Failover)';
    return geminiReady ? '(Codex + Gemini Failover)' : '(Antigravity Opus + Codex Failover)';
  }
  if (claudeReady && !codexReady && geminiReady && agOpusReady) return '(Claude + Antigravity Active)';

  const labelById: Record<string, string> = {
    'claude-monitor': 'Claude',
    'codex-monitor': 'Codex',
    'antigravity-monitor': 'Gemini',
    'antigravity-opus-head': 'Antigravity Opus'
  };
  const activeNames = monitors
    .filter((m) => m.state === 'busy' || m.state === 'idle' || m.state === 'standby')
    .map((m) => labelById[m.id] ?? m.displayName);
  return activeNames.length > 0 ? `(${activeNames.join(' + ')} Active)` : '(No Active Quorum)';
}

interface MonitorCardsProps {
  monitors: MonitorInfo[];
  monitorsSummary?: ActiveAgentsSummary | null;
  teamPersonas?: readonly TeamPersonaInfo[] | null;
  nowMs: number;
  isDark: boolean;
  governance?: GovernanceResponse;
  pullRequests?: PullRequestInfo[];
  onOpenMatrix?: () => void;
}

export function MonitorCards({
  monitors,
  monitorsSummary,
  teamPersonas,
  nowMs,
  isDark,
  governance,
  pullRequests = [],
  onOpenMatrix
}: MonitorCardsProps) {
  const styles = useStyles();
  const triadAccent = getIdentityStyles('triad', isDark);
  const [savedSlotIds, setSavedSlotIds] = useState<(string | null)[] | null>(() => readMonitorGridCookie());
  const [draggedSlotIndex, setDraggedSlotIndex] = useState<number | null>(null);
  const [dragOverSlotIndex, setDragOverSlotIndex] = useState<number | null>(null);
  const [movingSlotIndex, setMovingSlotIndex] = useState<number | null>(null);
  const gripButtonRefs = useRef<(HTMLButtonElement | null)[]>([]);

  const { primaryMasters, collapsedReserveMasters } = partitionMasterSeats(monitors);
  const hasCollapsedReserve = collapsedReserveMasters.length > 0;
  const { slots: resolvedSlots, slotIds: resolvedSlotIds } = resolveMonitorGridSlots(
    hasCollapsedReserve ? primaryMasters : monitors,
    savedSlotIds
  );
  const slots =
    hasCollapsedReserve && primaryMasters.length <= 3
      ? primaryMasters
      : resolvedSlots;
  const slotIds =
    hasCollapsedReserve && primaryMasters.length <= 3
      ? primaryMasters.map((m) => m.id)
      : resolvedSlotIds;
  const defaultSlotIds = resolveMonitorGridSlots(
    hasCollapsedReserve ? primaryMasters : monitors,
    null
  ).slotIds;
  const isCustomLayout =
    !(hasCollapsedReserve && primaryMasters.length <= 3) && !slotsEqual(slotIds, defaultSlotIds);
  const isTwoByTwo = !(hasCollapsedReserve && primaryMasters.length <= 3) && slotIds.length <= 4;
  const gridColumns: 2 | 3 = isTwoByTwo ? 2 : 3;
  const gridLabel = hasCollapsedReserve && primaryMasters.length <= 3 ? '3-col' : isTwoByTwo ? '2×2' : '2×3';

  const triadDef = governance?.roles.find((r) => r.role.toLowerCase().includes('triad'));
  const advisoryPersonas = getAdvisoryPersonas(teamPersonas);
  const totalSeats = monitors.length > 0 ? monitors.length : 4;
  const readyCount = monitors.filter((m) => m.state === 'busy' || m.state === 'idle' || m.state === 'standby').length;
  const rateLimitedCount = monitors.filter((m) => m.state === 'rate_limited').length;
  const busyMonitorsCount = monitors.filter((m) => m.state === 'busy').length;
  const totalSubAgentsCount = monitors.reduce((acc, m) => acc + (m.activeSubAgentCount ?? 0), 0);
  const totalActiveAgents = monitorsSummary?.totalActiveAgents ?? busyMonitorsCount + totalSubAgentsCount;

  const codeSliceCount = pullRequests.filter((p) => p.riskClass !== 'L').length;
  const docSliceCount = pullRequests.filter((p) => p.riskClass === 'L').length;
  const wipText = `Code WIP: ${codeSliceCount} / 3${docSliceCount > 0 ? ` (+${docSliceCount} Docs)` : ''}`;

  const clearTransient = () => {
    setDraggedSlotIndex(null);
    setDragOverSlotIndex(null);
    setMovingSlotIndex(null);
  };

  const moveOrSwapSlot = (fromIndex: number, toIndex: number, restoreFocus = false) => {
    if (
      fromIndex >= 0 &&
      fromIndex < slotIds.length &&
      toIndex >= 0 &&
      toIndex < slotIds.length &&
      fromIndex !== toIndex
    ) {
      const nextSlotIds = [...slotIds];
      const targetValue = nextSlotIds[toIndex];
      nextSlotIds[toIndex] = nextSlotIds[fromIndex];
      nextSlotIds[fromIndex] = targetValue;
      setSavedSlotIds(nextSlotIds);
      writeMonitorGridCookie(nextSlotIds);
    }
    clearTransient();
    if (restoreFocus) {
      window.requestAnimationFrame(() => {
        gripButtonRefs.current[toIndex]?.focus();
      });
    }
  };

  const handleResetLayout = () => {
    setSavedSlotIds(null);
    clearMonitorGridCookie();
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
      setDraggedSlotIndex(null);
      setDragOverSlotIndex(null);
    }
  };

  return (
    <section aria-label="Live Monitor Status">
      <Card
        className={styles.triadHeaderCard}
        appearance="filled"
        aria-label="Core Council selection panel"
        style={{ borderLeft: `3px solid ${triadAccent.solid}` }}
      >
        <div className={styles.triadHeaderRow}>
          <div className={styles.triadTitleGroup} title={triadDef?.responsibility}>
            <IconGlyphBox icon={<PeopleTeam16Regular aria-hidden="true" />} tone="purple" isDark={isDark} size="sm" />
            <h3 className={styles.triadTitle}>Core Council · 4 Sessionless Lead Agents</h3>
            <GlossaryTooltip term="Triad" iconOnly />
            <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
              {movingSlotIndex !== null
                ? `Select a target slot (${gridLabel} grid) to place or swap the tile, or click the move icon again to cancel.`
                : 'Omni-Entry across Codex, Claude Code & Antigravity · Drag or use grip to customize layout'}
            </Text>
          </div>

          <div className={styles.triadControls}>
            <Badge
              appearance="tint"
              color={totalActiveAgents > 0 ? 'success' : 'subtle'}
              shape="rounded"
              title="Lead agents and sub-agents that are working right now"
              icon={totalActiveAgents > 0 ? <span className="pulse-dot" aria-hidden="true" /> : <Bot16Regular aria-hidden="true" />}
            >
              <span className="tabular">{totalActiveAgents} active</span>
            </Badge>

            {readyCount === totalSeats ? (
              <Badge appearance="tint" color="success" shape="rounded" icon={<CheckmarkCircle16Regular />}>
                <span className="tabular">Quorum {readyCount} / {totalSeats} Ready</span>
              </Badge>
            ) : rateLimitedCount > 0 ? (
              <Badge appearance="tint" color="warning" shape="rounded" icon={<Timer16Regular />}>
                <span className="tabular">
                  Quorum {readyCount} / {totalSeats} · {rateLimitedCount} Quota Pause {formatQuotaPauseSuffix(monitors)}
                </span>
              </Badge>
            ) : (
              <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
                <span className="tabular">Quorum {readyCount} / {totalSeats} Ready</span>
              </Badge>
            )}

            <GlossaryTooltip term="WIP">
              <Badge appearance="tint" color={codeSliceCount > 3 ? 'warning' : 'subtle'} shape="rounded">
                <span className="tabular">{wipText}</span>
              </Badge>
            </GlossaryTooltip>

            <div
              className={styles.escalationPill}
              title="Human (Maintainer): Product goals, priorities, material UX, architecture & hardware authorizations"
            >
              <RoleBadge role="Human (maintainer)" label="Escalation: Human" isDark={isDark} compact />
            </div>

            {onOpenMatrix && (
              <Button size="small" appearance="subtle" icon={<ArrowRight16Regular />} iconPosition="after" onClick={onOpenMatrix}>
                Selection Rules
              </Button>
            )}
            {isCustomLayout && (
              <Button appearance="subtle" size="small" icon={<ArrowSwap16Regular />} onClick={handleResetLayout}>
                Reset {gridLabel} layout
              </Button>
            )}
          </div>
        </div>
      </Card>

      <div className={isTwoByTwo ? styles.gridTwoByTwo : styles.grid}>
        {slots.map((monitor, slotIndex) => (
          <MonitorGridSlot
            key={`slot-${slotIndex}`}
            monitor={monitor}
            persona={monitor ? findMasterPersona(monitor, teamPersonas) : null}
            slotIndex={slotIndex}
            columns={gridColumns}
            isDark={isDark}
            nowMs={nowMs}
            draggedSlotIndex={draggedSlotIndex}
            dragOverSlotIndex={dragOverSlotIndex}
            movingSlotIndex={movingSlotIndex}
            onDragOverSlot={(idx) => {
              if (dragOverSlotIndex !== idx) setDragOverSlotIndex(idx);
            }}
            onDragLeaveSlot={(idx) => {
              if (dragOverSlotIndex === idx) setDragOverSlotIndex(null);
            }}
            onDropOnSlot={handleDropOnSlot}
            onStartDrag={(idx) => {
              setMovingSlotIndex(null);
              setDraggedSlotIndex(idx);
            }}
            onEndDrag={() => {
              setDraggedSlotIndex(null);
              setDragOverSlotIndex(null);
            }}
            onSelectSlot={(idx) => {
              if (movingSlotIndex !== null) moveOrSwapSlot(movingSlotIndex, idx, true);
            }}
            onToggleMove={(idx) => {
              if (movingSlotIndex === idx) setMovingSlotIndex(null);
              else if (movingSlotIndex !== null) moveOrSwapSlot(movingSlotIndex, idx, true);
              else setMovingSlotIndex(idx);
            }}
            moveButtonRef={(el) => {
              gripButtonRefs.current[slotIndex] = el;
            }}
          />
        ))}
      </div>

      <UnavailableReserveSeatsBar
        seats={collapsedReserveMasters}
        teamPersonas={teamPersonas}
        isDark={isDark}
      />

      <ExternalAdvisoryStrip personas={advisoryPersonas} isDark={isDark} />
    </section>
  );
}
