import { Text, makeStyles, tokens } from '@fluentui/react-components';
import { Bot16Regular } from '@fluentui/react-icons';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type { ActiveSubAgentInfo } from '../types/dashboard';
import { normalizeRoleProfile } from './RoleAndModelIcons';

const useStyles = makeStyles({
  strip: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  label: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2
  },
  badge: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    padding: '2px 8px',
    borderRadius: tokens.borderRadiusCircular,
    border: '1px solid',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase200,
    lineHeight: '18px',
    maxWidth: '100%'
  },
  profileTag: {
    fontWeight: tokens.fontWeightBold,
    fontSize: tokens.fontSizeBase100
  },
  roleText: {
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    maxWidth: '220px'
  },
  shortId: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase100
  }
});

export function LiveSubAgentsStrip({
  subAgents,
  isDark
}: {
  subAgents?: readonly ActiveSubAgentInfo[] | null;
  isDark: boolean;
}) {
  const styles = useStyles();
  if (!subAgents || subAgents.length === 0) {
    return null;
  }

  const okColors = getStatusStyles('ok', isDark);

  return (
    <div className={styles.strip} role="list" aria-label="Live active subagents">
      <span className={styles.label}>
        <Bot16Regular aria-hidden="true" />
        <span>Live Subagents:</span>
      </span>
      {subAgents.map((sub) => {
        const canonicalProfile = normalizeRoleProfile(sub.profile);
        const tooltip = `${canonicalProfile} · ${sub.model} · ${sub.status} · ${sub.role} · ID: ${sub.shortId} · Evidence: ${sub.evidenceSource}`;
        return (
          <span
            key={sub.conversationId}
            role="listitem"
            className={styles.badge}
            style={{
              borderColor: okColors.border
            }}
            title={tooltip}
            aria-label={`${sub.model} · ${sub.status} (${canonicalProfile}, ${sub.role})`}
          >
            <span
              className="pulse-dot"
              style={{ backgroundColor: okColors.solid }}
              aria-hidden="true"
            />
            <span className={`${styles.profileTag} mono`} style={{ color: okColors.fg }}>
              {canonicalProfile}
            </span>
            <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground1 }}>
              {sub.model} · {sub.status}
            </Text>
            {sub.role && sub.role !== 'Subagent' && (
              <span className={styles.roleText}>· {sub.role}</span>
            )}
            <span className={`${styles.shortId} mono`}>{sub.shortId}</span>
          </span>
        );
      })}
    </div>
  );
}
