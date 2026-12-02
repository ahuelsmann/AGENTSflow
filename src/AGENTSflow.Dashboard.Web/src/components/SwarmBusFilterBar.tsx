import { Text, ToggleButton, makeStyles, tokens } from '@fluentui/react-components';

export type StatusFilter = 'all' | 'unread' | 'acked';

export interface SwarmBusFilterBarProps {
  statusFilter: StatusFilter;
  onStatusFilterChange: (next: StatusFilter) => void;
  totalInFeed: number;
  unreadInFeed: number;
  unreadTotal: number;
  confirmedTotal: number;
}

const useStyles = makeStyles({
  filterBar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  filterButtons: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px'
  },
  caption: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

export function SwarmBusFilterBar({
  statusFilter,
  onStatusFilterChange,
  totalInFeed,
  unreadInFeed,
  unreadTotal,
  confirmedTotal
}: SwarmBusFilterBarProps) {
  const styles = useStyles();
  const hasOlderUnread = unreadTotal > unreadInFeed;

  return (
    <div className={styles.filterBar}>
      <div className={styles.filterButtons} role="group" aria-label="Filter Swarm Bus messages">
        <ToggleButton
          size="small"
          appearance={statusFilter === 'all' ? 'primary' : 'subtle'}
          checked={statusFilter === 'all'}
          onClick={() => onStatusFilterChange('all')}
        >
          All ({totalInFeed})
        </ToggleButton>
        <ToggleButton
          size="small"
          appearance={statusFilter === 'unread' ? 'primary' : 'subtle'}
          checked={statusFilter === 'unread'}
          onClick={() => onStatusFilterChange('unread')}
        >
          {hasOlderUnread ? `Unread (${unreadInFeed} / ${unreadTotal})` : `Unread (${unreadInFeed})`}
        </ToggleButton>
        <ToggleButton
          size="small"
          appearance={statusFilter === 'acked' ? 'primary' : 'subtle'}
          checked={statusFilter === 'acked'}
          onClick={() => onStatusFilterChange('acked')}
        >
          Confirmed ({confirmedTotal})
        </ToggleButton>
      </div>
      <Text className={styles.caption}>
        Shared SQLite MCP channel across Claude Code, ChatGPT Codex &amp; Antigravity
      </Text>
    </div>
  );
}
