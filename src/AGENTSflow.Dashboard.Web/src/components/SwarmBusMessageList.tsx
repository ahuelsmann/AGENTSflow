import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { SwarmBusMessageInfo } from '../types/dashboard';
import type { StatusFilter } from './SwarmBusFilterBar';
import { formatWorkspaceDisplayName } from './shared/projectScope';
import { ContextChip } from './shared/ContextChip';

const useStyles = makeStyles({
  feed: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px'
  },
  row: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  rowTop: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  route: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  meta: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  body: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1,
    lineHeight: tokens.lineHeightBase300,
    whiteSpace: 'pre-wrap',
    wordBreak: 'break-word'
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

export interface SwarmBusMessageListProps {
  messages: SwarmBusMessageInfo[];
  statusFilter: StatusFilter;
  unreadInFeed: number;
  unreadTotal: number;
  emptyNotice?: string | null;
  nowMs: number;
}

export function SwarmBusMessageList({
  messages,
  statusFilter,
  unreadInFeed,
  unreadTotal,
  emptyNotice,
  nowMs
}: SwarmBusMessageListProps) {
  const styles = useStyles();
  const hasOlderUnread = unreadTotal > unreadInFeed;

  return (
    <>
      {messages.length === 0 ? (
        <Text className={styles.empty}>
          {emptyNotice ?? 'No matching cross-tool bus messages.'}
        </Text>
      ) : (
        <div className={styles.feed}>
          {messages.map((msg) => (
            <div key={msg.id} className={styles.row}>
              <div className={styles.rowTop}>
                <span className={styles.route}>
                  <span>
                    #{msg.id} · {msg.sender} → {msg.recipient}
                  </span>
                  {msg.workspaceId && msg.workspaceId !== 'default' ? (
                    <ContextChip appearance="outline">
                      {formatWorkspaceDisplayName(msg.workspaceId)}
                    </ContextChip>
                  ) : null}
                  <ContextChip appearance="outline">
                    {msg.topic}
                  </ContextChip>
                  {msg.priority === 'high' || msg.priority === 'urgent' ? (
                    <Badge appearance="tint" color="warning">
                      {msg.priority}
                    </Badge>
                  ) : null}
                  {msg.prNumber ? (
                    <Badge appearance="tint" color="subtle">
                      PR #{msg.prNumber}
                    </Badge>
                  ) : null}
                  {msg.issueNumber ? (
                    <Badge appearance="tint" color="subtle">
                      #{msg.issueNumber}
                    </Badge>
                  ) : null}
                </span>
                <span className={styles.meta}>
                  <Badge
                    appearance="tint"
                    color={msg.status === 'unread' ? 'warning' : 'success'}
                  >
                    {msg.status === 'acked' ? 'confirmed' : msg.status}
                  </Badge>
                  <span className="tabular" title={formatAbsoluteEn(msg.createdAtUtc)}>
                    {formatRelativeTimeEn(msg.createdAtUtc, nowMs)}
                  </span>
                </span>
              </div>
              <Text className={styles.body}>{msg.body}</Text>
            </div>
          ))}
        </div>
      )}
      {statusFilter === 'unread' && hasOlderUnread ? (
        <Text className={styles.empty}>
          Showing {unreadInFeed} newest of {unreadTotal} total unread messages in SQLite bus.
        </Text>
      ) : null}
    </>
  );
}
