import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import { LockClosed16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type {
  SwarmBusIdeaInfo,
  SwarmBusLockInfo,
  SwarmBusSessionInfo
} from '../types/dashboard';
import { formatWorkspaceDisplayName } from './shared/projectScope';
import { ContextChip } from './shared/ContextChip';

export function formatRemainingUtc(iso: string, nowMs: number): string {
  const ms = Date.parse(iso);
  if (Number.isNaN(ms)) return 'active';
  const remSec = Math.max(0, Math.floor((ms - nowMs) / 1000));
  if (remSec < 60) return 'in <1m';
  const remMin = Math.floor(remSec / 60);
  if (remMin < 60) return `in ${remMin}m`;
  const remHours = Math.floor(remMin / 60);
  const remMinutesRemainder = remMin % 60;
  return remMinutesRemainder > 0 ? `in ${remHours}h ${remMinutesRemainder}m` : `in ${remHours}h`;
}

const useStyles = makeStyles({
  locksStrip: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: '6px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  lockChip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px',
    padding: '3px 8px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

export interface SwarmBusLocksSectionProps {
  sessions?: SwarmBusSessionInfo[] | null;
  queuedIdeas?: SwarmBusIdeaInfo[] | null;
  activeLocks: SwarmBusLockInfo[];
  nowMs: number;
}

export function SwarmBusLocksSection({
  sessions,
  queuedIdeas,
  activeLocks,
  nowMs
}: SwarmBusLocksSectionProps) {
  const styles = useStyles();

  return (
    <>
      {sessions && sessions.length > 0 && (
        <div className={styles.locksStrip} aria-label="Registered Agent Sessions">
          {sessions.map((session) => (
            <span
              key={`${session.workspaceId}-${session.agent}`}
              className={styles.lockChip}
            >
              <strong>{session.agent}</strong>
              {session.workspaceId && session.workspaceId !== 'default' ? (
                <ContextChip appearance="outline" size="small">
                  {formatWorkspaceDisplayName(session.workspaceId)}
                </ContextChip>
              ) : null}
              <Badge
                appearance="tint"
                color={session.effectiveState === 'idle' ? 'subtle' : 'success'}
                size="small"
              >
                {session.effectiveState}
              </Badge>
              {session.model ? <span className="mono">{session.model}</span> : null}
              {session.activity ? <span>{session.activity}</span> : null}
              <time
                dateTime={session.updatedAtUtc}
                title={`Last session update: ${formatAbsoluteEn(session.updatedAtUtc)}`}
                className="tabular"
                style={{ color: tokens.colorNeutralForeground3 }}
              >
                {formatRelativeTimeEn(session.updatedAtUtc, nowMs)}
              </time>
            </span>
          ))}
        </div>
      )}

      {queuedIdeas && queuedIdeas.length > 0 && (
        <div className={styles.locksStrip} aria-label="Queued Project Ideas">
          {queuedIdeas.map((idea) => (
            <span key={idea.id} className={styles.lockChip}>
              <ContextChip appearance="outline" size="small">
                P{idea.priority}
              </ContextChip>
              {idea.workspaceId && idea.workspaceId !== 'default' ? (
                <ContextChip appearance="outline" size="small">
                  {formatWorkspaceDisplayName(idea.workspaceId)}
                </ContextChip>
              ) : null}
              <strong>{idea.title}</strong>
              {idea.issueNumber ? <span>#{idea.issueNumber}</span> : null}
            </span>
          ))}
        </div>
      )}

      <div className={styles.locksStrip} aria-label="Active Cross-Tool Locks">
        {activeLocks.length === 0 ? (
          <Text className={styles.empty}>No active cross-tool path locks.</Text>
        ) : (
          activeLocks.map((lock) => (
            <span key={lock.id} className={styles.lockChip}>
              <LockClosed16Regular aria-hidden="true" />
              <strong>{lock.agent}</strong>
              {lock.workspaceId && lock.workspaceId !== 'default' ? (
                <ContextChip appearance="outline" size="small">
                  {formatWorkspaceDisplayName(lock.workspaceId)}
                </ContextChip>
              ) : null}
              <span>{lock.pathPattern}</span>
              {lock.prNumber ? <span>PR #{lock.prNumber}</span> : null}
              <span>(exp {formatRemainingUtc(lock.expiresAtUtc, nowMs)})</span>
            </span>
          ))
        )}
      </div>
    </>
  );
}
