import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ShieldCheckmark16Regular } from '@fluentui/react-icons';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import { resolvePersonaAccent } from '../theme/personaAccents';
import type { OnDemandSpecialistStatus } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';

const useStyles = makeStyles({
  container: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    paddingTop: '10px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  titleGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.03em'
  },
  cardGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(245px, 1fr))',
    gap: '10px',
    listStyle: 'none',
    margin: 0,
    padding: 0
  },
  card: {
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '10px 14px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    minWidth: 0
  },
  cardHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  personaPill: {
    display: 'inline-flex',
    alignItems: 'center',
    padding: '1px 7px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: '18px',
    flexShrink: 0
  },
  roleTitle: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    lineHeight: tokens.lineHeightBase300
  },
  footerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  activeBadgeContent: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px'
  },
  activeDot: {
    width: '6px',
    height: '6px',
    borderRadius: '999px',
    flexShrink: 0
  }
});

interface OnDemandSpecialistsStripProps {
  specialists?: readonly OnDemandSpecialistStatus[] | null;
  isDark: boolean;
}

export function OnDemandSpecialistsStrip({
  specialists,
  isDark
}: OnDemandSpecialistsStripProps) {
  const styles = useStyles();

  if (!specialists || specialists.length === 0) {
    return null;
  }

  const okColors = getStatusStyles('ok', isDark);
  const activeSpecialistsCount = specialists.filter(
    (s) => s.activeCount > 0 || s.status.trim().toLowerCase() === 'active'
  ).length;
  const standbyCount = specialists.length - activeSpecialistsCount;

  return (
    <div
      className={styles.container}
      role="region"
      aria-label="On-Demand Specialists"
      data-testid="on-demand-specialists-strip"
    >
      <div className={styles.header}>
        <div className={styles.titleGroup}>
          <ShieldCheckmark16Regular
            aria-hidden="true"
            style={{ color: tokens.colorNeutralForeground2 }}
          />
          <h3 className={styles.title}>On-Demand Specialists</h3>
          <ContextChip appearance="outline" size="small" className="tabular">
            {activeSpecialistsCount > 0
              ? `${activeSpecialistsCount} Active · ${standbyCount} Standby`
              : `${specialists.length} Standby`}
          </ContextChip>
        </div>
      </div>

      <ul className={styles.cardGrid} aria-label="On-demand specialist roles">
        {specialists.map((specialist) => {
          const isActive =
            specialist.activeCount > 0 || specialist.status.trim().toLowerCase() === 'active';
          const effectiveCount = specialist.activeCount > 0 ? specialist.activeCount : 1;
          const { key: accentKey, tokens: accent } = resolvePersonaAccent(
            specialist.accentColor,
            specialist.category,
            isDark
          );

          return (
            <li
              key={specialist.id}
              className={styles.card}
              data-specialist-id={specialist.id}
              data-specialist-status={isActive ? 'Active' : 'Standby'}
              data-accent-color={accentKey}
              title={`${specialist.personaName ? `${specialist.personaName} · ` : ''}${
                specialist.displayName
              } (${specialist.category}) — ${isActive ? `Active (${effectiveCount})` : 'Standby'}`}
              style={{ borderTop: `3px solid ${accent.topBorder}` }}
            >
              <div className={styles.cardHeader}>
                {specialist.personaName ? (
                  <span
                    className={styles.personaPill}
                    data-testid={`specialist-persona-${specialist.id}`}
                    style={{
                      backgroundColor: accent.badgeBg,
                      border: `1px solid ${accent.badgeBorder}`,
                      color: accent.badgeFg
                    }}
                  >
                    {specialist.personaName}
                  </span>
                ) : (
                  <ContextChip appearance="outline" size="small">
                    {specialist.category}
                  </ContextChip>
                )}

                {isActive ? (
                  <Badge appearance="tint" color="success" shape="rounded" size="small">
                    <span className={styles.activeBadgeContent}>
                      <span
                        className={`${styles.activeDot} pulse-dot`}
                        style={{ backgroundColor: okColors.solid }}
                        aria-hidden="true"
                      />
                      <span className="tabular">Active · {effectiveCount}</span>
                    </span>
                  </Badge>
                ) : (
                  <Badge appearance="tint" color="subtle" shape="rounded" size="small">
                    Standby
                  </Badge>
                )}
              </div>

              <Text className={styles.roleTitle}>{specialist.displayName}</Text>

              {specialist.personaName && (
                <div className={styles.footerRow}>
                  <ContextChip appearance="outline" size="small">
                    {specialist.category}
                  </ContextChip>
                </div>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
