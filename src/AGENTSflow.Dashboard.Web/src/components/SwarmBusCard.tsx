import { useState, type Ref } from 'react';
import { Badge, Card, makeStyles, tokens } from '@fluentui/react-components';
import { Chat16Regular } from '@fluentui/react-icons';
import type { SwarmBusResponse, WorkspaceScope } from '../types/dashboard';
import {
  CodexWakeHealthBadge,
  CodexWakeHealthBanner,
  resolveScopedCodexWakeHealth
} from './CodexWakeHealthBanner';
import { SwarmBusFilterBar, type StatusFilter } from './SwarmBusFilterBar';
import { SwarmBusLocksSection } from './SwarmBusLocksSection';
import { SwarmBusMessageList } from './SwarmBusMessageList';
import {
  StuckHandoffWatchdogPill,
  filterStuckHandoffsByScope
} from './StuckHandoffWatchdogPill';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope, scopeLabel } from './shared/projectScope';

export { formatRemainingUtc } from './SwarmBusLocksSection';
export type { StatusFilter } from './SwarmBusFilterBar';

interface SwarmBusCardProps {
  swarmBus?: SwarmBusResponse | null;
  nowMs: number;
  liveConnectionState?: 'live' | 'reconnecting' | 'polling';
  selectedWorkspace?: WorkspaceScope;
  selectedWorkspaceLabel?: string;
  isDark?: boolean;
  sectionRef?: Ref<HTMLElement>;
}

const useStyles = makeStyles({
  page: {
    display: 'flex',
    flexDirection: 'column',
    gap: '14px'
  },
  card: {
    padding: '16px 18px',
    gap: '12px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    flexWrap: 'wrap'
  },
  titleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  badges: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  }
});

export function SwarmBusCard({
  swarmBus,
  nowMs,
  liveConnectionState = 'polling',
  selectedWorkspace = 'all',
  selectedWorkspaceLabel,
  isDark = false,
  sectionRef
}: SwarmBusCardProps) {
  const styles = useStyles();
  const [statusFilter, setStatusFilter] = useState<StatusFilter>('all');

  if (!swarmBus) {
    return null;
  }

  const activeScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  const isScoped = activeScope !== 'all';
  const matchesScope = (wsId?: string | null) =>
    !isScoped || (normalizeWorkspaceScope(wsId) ?? 'default') === activeScope;

  const scopedWakeHealth = resolveScopedCodexWakeHealth(swarmBus.codexWakeHealth, selectedWorkspace);
  const scopedSessions = (swarmBus.sessions ?? []).filter((s) => matchesScope(s.workspaceId));
  const scopedIdeas = (swarmBus.queuedIdeas ?? []).filter((i) => matchesScope(i.workspaceId));
  const scopedLocks = swarmBus.activeLocks.filter((l) => matchesScope(l.workspaceId));
  const scopedMessages = swarmBus.recentMessages.filter((m) => matchesScope(m.workspaceId));
  const scopedStuckHandoffs = filterStuckHandoffsByScope(swarmBus.stuckHandoffs, activeScope);

  const unreadInFeed = scopedMessages.filter((m) => m.status === 'unread').length;
  const dbUnreadForScope =
    isScoped && swarmBus.unreadCountByWorkspace
      ? (swarmBus.unreadCountByWorkspace[activeScope] ?? 0)
      : null;
  const unreadTotal = !isScoped
    ? swarmBus.unreadCount
    : dbUnreadForScope !== null
      ? dbUnreadForScope
      : unreadInFeed;
  const activeLockCount = isScoped ? scopedLocks.length : swarmBus.activeLockCount;
  const confirmedTotal = scopedMessages.filter((m) => m.status === 'acked').length;
  const filteredMessages = scopedMessages.filter((m) => {
    if (statusFilter === 'unread') return m.status === 'unread';
    if (statusFilter === 'acked') return m.status === 'acked';
    return true;
  });

  return (
    <section
      ref={sectionRef}
      tabIndex={-1}
      style={{ outline: 'none' }}
      className={styles.page}
      aria-label="Swarm Bus Cross-Tool MCP Feed"
    >
      <Card className={styles.card}>
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <Chat16Regular aria-hidden="true" />
            <h2 className={styles.title}>Swarm Bus · Cross-Tool MCP</h2>
            <ContextChip appearance="tint">Read-Only Feed</ContextChip>
            {isScoped && (
              <ContextChip appearance="outline" size="small">
                Scope: {selectedWorkspaceLabel ?? scopeLabel(activeScope)}
              </ContextChip>
            )}
            <Badge
              appearance="tint"
              color={
                liveConnectionState === 'live'
                  ? 'success'
                  : liveConnectionState === 'reconnecting'
                    ? 'warning'
                    : 'subtle'
              }
            >
              {liveConnectionState === 'live'
                ? 'Live Push'
                : liveConnectionState === 'reconnecting'
                  ? 'Reconnecting…'
                  : 'Polling Fallback'}
            </Badge>
          </div>
          <div className={styles.badges}>
            {swarmBus.codexWakeHealth ? <CodexWakeHealthBadge scoped={scopedWakeHealth} /> : null}
            <Badge
              appearance="tint"
              color={unreadTotal > 0 ? 'warning' : 'success'}
              title="Unread Swarm Bus messages across all agents in the selected scope"
              aria-label={`${unreadTotal} Unread across all agents`}
            >
              <span>{unreadTotal} Unread</span>
              <span style={{ marginLeft: 4, opacity: 0.85 }}>(All Agents)</span>
            </Badge>
            <Badge
              appearance="tint"
              color={activeLockCount > 0 ? 'warning' : 'subtle'}
            >
              {activeLockCount} Locks
            </Badge>
          </div>
        </div>

        <CodexWakeHealthBanner scoped={scopedWakeHealth} nowMs={nowMs} />

        <SwarmBusLocksSection
          sessions={scopedSessions}
          queuedIdeas={scopedIdeas}
          activeLocks={scopedLocks}
          nowMs={nowMs}
        />

        <StuckHandoffWatchdogPill
          alerts={scopedStuckHandoffs}
          isDark={isDark}
          variant="banner"
        />

        <SwarmBusFilterBar
          statusFilter={statusFilter}
          onStatusFilterChange={setStatusFilter}
          totalInFeed={scopedMessages.length}
          unreadInFeed={unreadInFeed}
          unreadTotal={unreadTotal}
          confirmedTotal={confirmedTotal}
        />

        <SwarmBusMessageList
          messages={filteredMessages}
          statusFilter={statusFilter}
          unreadInFeed={unreadInFeed}
          unreadTotal={unreadTotal}
          emptyNotice={swarmBus.source.notice}
          nowMs={nowMs}
        />
      </Card>
    </section>
  );
}
