import { Badge, Link, Text, makeStyles, tokens } from '@fluentui/react-components';
import { Eye16Regular, Open16Regular } from '@fluentui/react-icons';
import { resolvePersonaAccent } from '../theme/personaAccents';
import type { TeamPersonaInfo } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { isSafeHttpsUrl } from './teamPersonaHelpers';

const useStyles = makeStyles({
  strip: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))',
    gap: '10px',
    marginTop: '10px'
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
  headerRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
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
  subtitle: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    lineHeight: tokens.lineHeightBase200
  },
  footerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'flex-start',
    gap: '8px',
    flexWrap: 'wrap'
  },
  channelLink: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold
  }
});

interface ExternalAdvisoryStripProps {
  personas: readonly TeamPersonaInfo[];
  isDark: boolean;
}

export function ExternalAdvisoryStrip({ personas, isDark }: ExternalAdvisoryStripProps) {
  const styles = useStyles();
  if (personas.length === 0) {
    return null;
  }

  return (
    <div
      className={styles.strip}
      role="region"
      aria-label="External Advisory"
      data-testid="external-advisory-strip"
    >
      {personas.map((persona) => {
        const safeUrl = isSafeHttpsUrl(persona.channelUrl) ? persona.channelUrl! : null;
        const { key: accentKey, tokens: accent } = resolvePersonaAccent(
          persona.accentColor,
          'Advisory',
          isDark
        );

        return (
          <div
            key={`${persona.seatKey}-${persona.displayName}`}
            className={styles.card}
            data-testid={`advisory-card-${persona.seatKey}`}
            data-accent-color={accentKey}
            style={{ borderTop: `3px solid ${accent.topBorder}` }}
          >
            <div className={styles.headerRow}>
              <span
                className={styles.personaPill}
                data-testid={`advisory-persona-${persona.seatKey}`}
                style={{
                  backgroundColor: accent.badgeBg,
                  border: `1px solid ${accent.badgeBorder}`,
                  color: accent.badgeFg
                }}
              >
                {persona.displayName}
              </span>
              <Badge
                appearance="tint"
                color="subtle"
                shape="rounded"
                size="small"
                icon={<Eye16Regular aria-hidden="true" />}
              >
                Advisory · Read-Only
              </Badge>
            </div>

            {persona.subtitle && <Text className={styles.subtitle}>{persona.subtitle}</Text>}

            {persona.channelLabel && (
              <div className={styles.footerRow}>
                {safeUrl ? (
                  <Link
                    href={safeUrl}
                    target="_blank"
                    rel="noopener noreferrer"
                    className={styles.channelLink}
                  >
                    <span>{persona.channelLabel}</span>
                    <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                  </Link>
                ) : (
                  <ContextChip appearance="outline" size="small">
                    {persona.channelLabel}
                  </ContextChip>
                )}
              </div>
            )}
          </div>
        );
      })}
    </div>
  );
}
