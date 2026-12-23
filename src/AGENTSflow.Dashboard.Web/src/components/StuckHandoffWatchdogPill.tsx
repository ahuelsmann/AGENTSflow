import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import { Warning16Regular } from '@fluentui/react-icons';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type { StuckHandoffAlert, WorkspaceScope } from '../types/dashboard';
import { normalizeWorkspaceScope } from './shared/projectScope';

const RECIPIENT_LABELS: Record<string, string> = {
  'antigravity-gemini': 'Nova',
  nova: 'Nova',
  'antigravity-opus': 'Antigravity Opus',
  antigravity: 'Antigravity',
  all: 'All / Nova',
  codex: 'Codex',
  'claude-opus': 'Claude Opus',
  'claude-opus-worker': 'Claude Worker',
  'claude-sonnet': 'Claude Sonnet'
};

const useStyles = makeStyles({
  pillButton: {
    padding: 0,
    minWidth: 0,
    height: 'auto',
    borderRadius: '999px'
  },
  pill: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    padding: '2px 10px',
    borderRadius: '999px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: '18px'
  },
  manualWakeTag: {
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightBold,
    textTransform: 'uppercase',
    letterSpacing: '0.02em'
  },
  banner: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '8px 12px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200
  },
  bannerHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    flexWrap: 'wrap',
    gap: '8px'
  },
  bannerLeft: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  bannerList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '3px',
    fontSize: tokens.fontSizeBase200,
    overflowWrap: 'anywhere',
    wordBreak: 'break-word'
  }
});

export function filterStuckHandoffsByScope(
  stuckHandoffs: readonly StuckHandoffAlert[] | null | undefined,
  selectedWorkspace: WorkspaceScope = 'all'
): StuckHandoffAlert[] {
  if (!stuckHandoffs || stuckHandoffs.length === 0) {
    return [];
  }

  const activeScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  if (activeScope === 'all') {
    return [...stuckHandoffs];
  }

  return stuckHandoffs.filter(
    (item) => (normalizeWorkspaceScope(item.workspaceId) ?? 'default') === activeScope
  );
}

export function formatStuckHandoffRecipient(recipient: string): string {
  const trimmed = recipient.trim();
  if (!trimmed) {
    return 'Agent';
  }
  return RECIPIENT_LABELS[trimmed.toLowerCase()] ?? trimmed;
}

function sortAlertsForDisplay(alerts: readonly StuckHandoffAlert[]): StuckHandoffAlert[] {
  return [...alerts].sort(
    (a, b) =>
      Number(b.requiresManualWake) - Number(a.requiresManualWake) ||
      b.ageMinutes - a.ageMinutes ||
      a.messageId - b.messageId
  );
}

export function formatStuckHandoffLabel(alerts: readonly StuckHandoffAlert[]): string {
  if (alerts.length === 0) {
    return '';
  }

  const ordered = sortAlertsForDisplay(alerts);
  const top = ordered[0];
  const recipientLabel = formatStuckHandoffRecipient(top.recipient);
  if (ordered.length === 1) {
    return `1 Handoff wartet (${recipientLabel} · ${top.ageMinutes}m)`;
  }

  return `${ordered.length} Handoffs warten (${recipientLabel} · ${top.ageMinutes}m)`;
}

export function buildStuckHandoffTooltip(alerts: readonly StuckHandoffAlert[]): string {
  const ordered = sortAlertsForDisplay(alerts);
  const lines = ordered.slice(0, 4).map((alert) => {
    const recipientName = formatStuckHandoffRecipient(alert.recipient);
    const wakeNote = alert.requiresManualWake ? ' · Manual Wake' : '';
    const issueNote = alert.issueNumber ? ` #${alert.issueNumber}` : '';
    return `#${alert.messageId} [${alert.workspaceId}] ${alert.sender} → ${alert.recipient} (${recipientName} · ${alert.ageMinutes}m${wakeNote}) · ${alert.topic}${issueNote} (${alert.deduplicationKey})`;
  });

  if (ordered.length > 4) {
    lines.push(`+${ordered.length - 4} further stuck handoff(s)`);
  }

  return `Watchdog (0 AI-Tokens): ${lines.join(' | ')}`;
}

interface StuckHandoffWatchdogPillProps {
  alerts?: readonly StuckHandoffAlert[] | null;
  isDark: boolean;
  variant?: 'pill' | 'banner';
  onOpenCommunication?: () => void;
}

export function StuckHandoffWatchdogPill({
  alerts,
  isDark,
  variant = 'pill',
  onOpenCommunication
}: StuckHandoffWatchdogPillProps) {
  const styles = useStyles();
  if (!alerts || alerts.length === 0) {
    return null;
  }

  const ordered = sortAlertsForDisplay(alerts);
  const top = ordered[0];
  const showManualWake = top.requiresManualWake;
  const toneStyles = getStatusStyles(showManualWake ? 'danger' : 'warn', isDark);
  const label = formatStuckHandoffLabel(ordered);
  const tooltip = buildStuckHandoffTooltip(ordered);

  if (variant === 'banner') {
    return (
      <div
        role="status"
        aria-label={label}
        title={tooltip}
        className={styles.banner}
        style={{
          backgroundColor: toneStyles.bg,
          border: `1px solid ${toneStyles.solid}`,
          color: toneStyles.fg
        }}
      >
        <div className={styles.bannerHeader}>
          <div className={styles.bannerLeft}>
            <Warning16Regular aria-hidden="true" />
            <Text weight="semibold" style={{ color: toneStyles.fg }}>
              {label}
            </Text>
            {showManualWake && (
              <span className={styles.manualWakeTag} style={{ color: toneStyles.fg }}>
                Manual Wake
              </span>
            )}
          </div>
        </div>
        <ul className={styles.bannerList} aria-label="Stuck handoff details">
          {ordered.map((alert) => (
            <li key={alert.deduplicationKey} className="mono">
              #{alert.messageId} · {alert.sender} → {alert.recipient} ({formatStuckHandoffRecipient(alert.recipient)} · {alert.ageMinutes}m{alert.requiresManualWake ? ' · Manual Wake' : ''}) · {alert.topic}
            </li>
          ))}
        </ul>
      </div>
    );
  }

  const pillContent = (
    <span
      className={`${styles.pill} tabular`}
      style={{
        backgroundColor: toneStyles.bg,
        border: `1px solid ${toneStyles.solid}`,
        color: toneStyles.fg
      }}
    >
      <Warning16Regular aria-hidden="true" />
      <span>{label}</span>
      {showManualWake && <span className={styles.manualWakeTag}>Manual Wake</span>}
    </span>
  );

  if (onOpenCommunication) {
    return (
      <Button
        size="small"
        appearance="subtle"
        className={styles.pillButton}
        onClick={onOpenCommunication}
        title={`${tooltip} — click to open Communication`}
        aria-label={`${label}${showManualWake ? ' · Manual Wake' : ''} — open Communication tab`}
      >
        {pillContent}
      </Button>
    );
  }

  return (
    <span role="status" title={tooltip} aria-label={label}>
      {pillContent}
    </span>
  );
}
