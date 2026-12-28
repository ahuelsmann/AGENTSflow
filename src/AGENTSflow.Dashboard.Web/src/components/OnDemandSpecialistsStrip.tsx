import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ShieldCheckmark16Regular } from '@fluentui/react-icons';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type { OnDemandSpecialistStatus } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';

const useStyles = makeStyles({
  container: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    paddingTop: '8px',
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
  chipList: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px',
    listStyle: 'none',
    margin: 0,
    padding: 0
  },
  chip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    padding: '4px 9px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1
  },
  chipName: {
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  chipCategory: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3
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

      <ul className={styles.chipList} aria-label="On-demand specialist roles">
        {specialists.map((specialist) => {
          const isActive =
            specialist.activeCount > 0 || specialist.status.trim().toLowerCase() === 'active';
          const effectiveCount = specialist.activeCount > 0 ? specialist.activeCount : 1;

          return (
            <li
              key={specialist.id}
              className={styles.chip}
              data-specialist-id={specialist.id}
              data-specialist-status={isActive ? 'Active' : 'Standby'}
              title={`${specialist.displayName} (${specialist.category}) — ${
                isActive ? `Active (${effectiveCount})` : 'Standby'
              }`}
              style={
                isActive
                  ? {
                      backgroundColor: okColors.bg,
                      border: `1px solid ${okColors.border}`,
                      color: okColors.fg
                    }
                  : undefined
              }
            >
              {isActive && (
                <span
                  className={`${styles.activeDot} pulse-dot`}
                  style={{ backgroundColor: okColors.solid }}
                  aria-hidden="true"
                />
              )}
              <Text
                size={200}
                className={styles.chipName}
                style={isActive ? { color: okColors.fg } : undefined}
              >
                {specialist.displayName}
              </Text>
              <span
                className={styles.chipCategory}
                style={isActive ? { color: okColors.fg } : undefined}
              >
                {specialist.category}
              </span>
              {isActive ? (
                <Badge appearance="tint" color="success" shape="rounded" size="small">
                  <span className="tabular">Active · {effectiveCount}</span>
                </Badge>
              ) : (
                <Badge appearance="tint" color="subtle" shape="rounded" size="small">
                  Standby
                </Badge>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
