import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  Clock16Regular,
  Prohibited16Regular,
  Timer16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { getToneStyles } from '../theme/mobaFluentTheme';
import type { MonitorInfo, TeamPersonaInfo } from '../types/dashboard';
import { normalizeSubAgentModel } from './ActiveAgentsStrip';
import { ExternalAdvisoryStrip } from './ExternalAdvisoryStrip';
import {
  ProfileBadge,
  resolveModelVisual,
  resolveProfileTone,
  resolveToolTone
} from './RoleAndModelIcons';
import { findMasterPersona, getAdvisoryPersonas } from './teamPersonaHelpers';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

const useStyles = makeStyles({
  mastersGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(4, minmax(0, 1fr))',
    gap: '8px',
    '@media (max-width: 1099px)': {
      gridTemplateColumns: 'repeat(2, minmax(0, 1fr))'
    },
    '@media (max-width: 639px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  mastersGridThree: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '8px',
    '@media (max-width: 1099px)': {
      gridTemplateColumns: 'repeat(2, minmax(0, 1fr))'
    },
    '@media (max-width: 639px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  mastersGridTwo: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: '8px',
    '@media (max-width: 639px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  mastersGridOne: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr)',
    gap: '8px'
  },
  reserveNoticeList: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    marginTop: '6px'
  },
  reserveNoticeRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap',
    padding: '4px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px dashed ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground2
  },
  reserveNoticeIdentity: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    minWidth: 0
  },
  masterTile: {
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    gap: '6px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  masterTop: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap'
  },
  masterIdentity: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    minWidth: 0
  },
  masterName: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  personaSubtitle: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  masterBottom: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap'
  },
  masterMetaChips: {
    display: 'flex',
    alignItems: 'center',
    gap: '5px',
    flexWrap: 'wrap'
  },
  miniModelChip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    padding: '1px 6px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: '16px'
  },
  dot: {
    width: '6px',
    height: '6px',
    borderRadius: '999px',
    flexShrink: 0
  }
});

function MasterStatePill({
  state,
  rateLimitResetLabel
}: {
  state: string;
  rateLimitResetLabel?: string | null;
}) {
  if (state === 'busy') {
    return (
      <Badge appearance="tint" color="success" shape="rounded" size="small">
        <span style={{ display: 'inline-flex', alignItems: 'center', gap: 5 }}>
          <span className="pulse-dot" aria-hidden="true" />
          Active
        </span>
      </Badge>
    );
  }
  if (state === 'idle' || state === 'standby') {
    return (
      <Badge
        appearance="tint"
        color="subtle"
        shape="rounded"
        size="small"
        icon={<CheckmarkCircle16Regular />}
      >
        Standby
      </Badge>
    );
  }
  if (state === 'rate_limited') {
    return (
      <Badge
        appearance="tint"
        color="warning"
        shape="rounded"
        size="small"
        icon={<Timer16Regular />}
        title={rateLimitResetLabel ? `Quota Pause — Reset: ${rateLimitResetLabel}` : 'Quota Pause'}
      >
        {rateLimitResetLabel ? `Quota Pause · ${rateLimitResetLabel}` : 'Quota Pause'}
      </Badge>
    );
  }
  return (
    <Badge
      appearance="tint"
      color="subtle"
      shape="rounded"
      size="small"
      icon={
        state === 'offline' || state === 'unavailable' ? <Prohibited16Regular /> : <Clock16Regular />
      }
    >
      {state === 'unavailable' ? 'Unavailable' : 'Offline'}
    </Badge>
  );
}

export function isCollapsibleUnavailableReserveSeat(monitor: MonitorInfo): boolean {
  if (monitor.state !== 'unavailable') {
    return false;
  }
  const detailedCount = monitor.activeSubAgents?.length ?? 0;
  const activeCount = monitor.activeSubAgentCount ?? 0;
  return detailedCount === 0 && activeCount === 0;
}

export function partitionMasterSeats(monitors: readonly MonitorInfo[]): {
  primaryMasters: MonitorInfo[];
  collapsedReserveMasters: MonitorInfo[];
} {
  const primaryMasters: MonitorInfo[] = [];
  const collapsedReserveMasters: MonitorInfo[] = [];
  for (const monitor of monitors) {
    if (isCollapsibleUnavailableReserveSeat(monitor)) {
      collapsedReserveMasters.push(monitor);
    } else {
      primaryMasters.push(monitor);
    }
  }
  if (primaryMasters.length === 0) {
    return { primaryMasters: [...monitors], collapsedReserveMasters: [] };
  }
  return { primaryMasters, collapsedReserveMasters };
}

export function UnavailableReserveSeatsBar({
  seats,
  teamPersonas,
  isDark
}: {
  seats: readonly MonitorInfo[];
  teamPersonas?: readonly TeamPersonaInfo[] | null;
  isDark: boolean;
}) {
  const styles = useStyles();
  if (seats.length === 0) {
    return null;
  }

  return (
    <div className={styles.reserveNoticeList} data-testid="collapsed-reserve-seats">
      {seats.map((monitor) => {
        const persona = findMasterPersona(monitor, teamPersonas);
        return (
          <div
            key={monitor.id}
            className={styles.reserveNoticeRow}
            data-testid={`collapsed-reserve-seat-${monitor.id}`}
          >
            <div className={styles.reserveNoticeIdentity}>
              <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
                Reserve:
              </Text>
              {persona && (
                <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground1 }}>
                  {persona.displayName}
                </Text>
              )}
              <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground1 }}>
                {monitor.displayName}
              </Text>
              <ProfileBadge profile={monitor.profile} isDark={isDark} />
              <MasterStatePill
                state={monitor.state}
                rateLimitResetLabel={monitor.rateLimitResetLabel}
              />
            </div>
            {monitor.source.notice && (
              <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
                {monitor.source.notice}
              </Text>
            )}
          </div>
        );
      })}
    </div>
  );
}

export function LiveMasterAgentsStrip({
  masters,
  teamPersonas,
  nowMs,
  isDark
}: {
  masters: readonly MonitorInfo[];
  teamPersonas?: readonly TeamPersonaInfo[] | null;
  nowMs: number;
  isDark: boolean;
}) {
  const styles = useStyles();
  const advisoryPersonas = getAdvisoryPersonas(teamPersonas);
  const { primaryMasters, collapsedReserveMasters } = partitionMasterSeats(masters);
  const gridClassName =
    primaryMasters.length === 1
      ? styles.mastersGridOne
      : primaryMasters.length === 2
        ? styles.mastersGridTwo
        : primaryMasters.length === 3
          ? styles.mastersGridThree
          : styles.mastersGrid;

  return (
    <div>
      <div className={gridClassName} role="list" aria-label="Master Agents">
        {primaryMasters.map((monitor) => {
          const persona = findMasterPersona(monitor, teamPersonas);
          const profileTone = resolveProfileTone(monitor.profile);
        const identityTone = profileTone !== 'neutral' ? profileTone : resolveToolTone(monitor.tool);
        const identityStyles = getToneStyles(identityTone, isDark);
        const detailedSubs = monitor.activeSubAgents ?? [];
        const activeSubs = detailedSubs.filter(
          (s) => s.status.trim().toLowerCase() !== 'recent'
        );
        const recentSubCount = detailedSubs.length > 0 ? detailedSubs.length - activeSubs.length : 0;
        const subCount =
          detailedSubs.length > 0 ? activeSubs.length : (monitor.activeSubAgentCount ?? 0);

        const activeModelCounts = (() => {
          if (detailedSubs.length > 0) {
            const grouped = new Map<string, { model: string; profile: string; count: number }>();
            for (const sub of activeSubs) {
              const norm = normalizeSubAgentModel(sub.model, monitor.model ?? 'Gemini 4 Neon');
              const existing = grouped.get(norm.model);
              if (existing) {
                existing.count += 1;
              } else {
                grouped.set(norm.model, { model: norm.model, profile: norm.profile, count: 1 });
              }
            }
            return Array.from(grouped.values());
          }

          return Object.entries(monitor.activeSubAgentsByModel ?? {})
            .filter(([, count]) => count > 0)
            .map(([rawModel, count]) => ({
              ...normalizeSubAgentModel(rawModel, monitor.model ?? 'Gemini 4 Neon'),
              count
            }));
        })();

        return (
          <div
            key={monitor.id}
            role="listitem"
            className={styles.masterTile}
            style={{ borderTop: `3px solid ${identityStyles.solid}` }}
          >
            <div className={styles.masterTop}>
              <div className={styles.masterIdentity}>
                {persona && (
                  <span
                    data-testid={`live-persona-name-${persona.seatKey}`}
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
                <h3 className={styles.masterName} title={monitor.displayName}>
                  {monitor.displayName}
                </h3>
                <ProfileBadge profile={monitor.profile} isDark={isDark} />
              </div>
              <MasterStatePill
                state={monitor.state}
                rateLimitResetLabel={monitor.rateLimitResetLabel}
              />
            </div>

            {persona?.subtitle && (
              <Text
                className={styles.personaSubtitle}
                title={persona.subtitle}
                data-testid={`live-persona-subtitle-${persona.seatKey}`}
              >
                {persona.subtitle}
              </Text>
            )}

            {monitor.state === 'unavailable' && monitor.source.notice && (
              <Text size={200}>{monitor.source.notice}</Text>
            )}

            <div className={styles.masterBottom}>
              <div className={styles.masterMetaChips}>
                <StatusBadge
                  appearance={subCount > 0 ? 'tint' : 'outline'}
                  tone={subCount > 0 ? 'ok' : 'neutral'}
                  size="small"
                  className="tabular"
                >
                  {subCount} {subCount === 1 ? 'sub-agent' : 'sub-agents'}
                </StatusBadge>
                {recentSubCount > 0 && (
                  <ContextChip appearance="outline" size="small" className="tabular">
                    {recentSubCount} recent
                  </ContextChip>
                )}
                {activeModelCounts.map((entry) => {
                  const mv = resolveModelVisual(entry.model);
                  const chipStyles = getToneStyles(
                    mv.tone !== 'neutral' ? mv.tone : resolveProfileTone(entry.profile),
                    isDark
                  );
                  return (
                    <span
                      key={entry.model}
                      className={`${styles.miniModelChip} tabular`}
                      style={{
                        backgroundColor: chipStyles.bg,
                        border: `1px solid ${chipStyles.border}`,
                        color: chipStyles.fg
                      }}
                    >
                      <span
                        className={styles.dot}
                        style={{ backgroundColor: chipStyles.solid }}
                        aria-hidden="true"
                      />
                      <span>
                        {entry.model}: {entry.count}
                      </span>
                    </span>
                  );
                })}
              </div>

              {monitor.lastActivityUtc && (
                <Text
                  size={100}
                  className="tabular"
                  style={{ color: tokens.colorNeutralForeground3 }}
                  title={`Last Activity: ${formatAbsoluteEn(monitor.lastActivityUtc)}`}
                >
                  {formatRelativeTimeEn(monitor.lastActivityUtc, nowMs)}
                </Text>
              )}
            </div>
          </div>
        );
      })}
      </div>

      <UnavailableReserveSeatsBar
        seats={collapsedReserveMasters}
        teamPersonas={teamPersonas}
        isDark={isDark}
      />

      <ExternalAdvisoryStrip personas={advisoryPersonas} isDark={isDark} />
    </div>
  );
}
