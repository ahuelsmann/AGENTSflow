import { Badge, Link, Text, makeStyles, tokens } from '@fluentui/react-components';
import { Eye16Regular, Open16Regular } from '@fluentui/react-icons';
import { getToneStyles } from '../theme/mobaFluentTheme';
import type { TeamPersonaInfo } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { isSafeHttpsUrl } from './teamPersonaHelpers';

const useStyles = makeStyles({
  strip: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    marginTop: '8px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  identity: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    minWidth: 0
  },
  name: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  subtitle: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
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

  const accent = getToneStyles('purple', isDark);

  return (
    <div
      className={styles.strip}
      role="region"
      aria-label="External Advisory"
      data-testid="external-advisory-strip"
      style={{ borderLeft: `3px solid ${accent.solid}` }}
    >
      {personas.map((persona) => {
        const safeUrl = isSafeHttpsUrl(persona.channelUrl) ? persona.channelUrl! : null;
        return (
          <div key={`${persona.seatKey}-${persona.displayName}`} className={styles.row}>
            <div className={styles.identity}>
              <Text className={styles.name}>{persona.displayName}</Text>
              <Badge
                appearance="tint"
                color="subtle"
                shape="rounded"
                size="small"
                icon={<Eye16Regular aria-hidden="true" />}
              >
                Advisory · Read-Only
              </Badge>
              {persona.subtitle && <Text className={styles.subtitle}>{persona.subtitle}</Text>}
            </div>

            {persona.channelLabel &&
              (safeUrl ? (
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
              ))}
          </div>
        );
      })}
    </div>
  );
}
