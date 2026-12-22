import type { ReactNode } from 'react';
import { CounterBadge, Tab, TabList, makeStyles } from '@fluentui/react-components';
import type { DashboardTab } from '../types/dashboard';

const useStyles = makeStyles({
  tabRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  tabScroll: {
    display: 'flex',
    alignItems: 'center',
    overflowX: 'auto',
    minWidth: 0,
    flex: '1 1 auto'
  },
  rightSlot: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexShrink: 0
  }
});

export interface StatusHeaderTabsProps {
  activeTab: DashboardTab;
  onTabChange: (tab: DashboardTab) => void;
  communicationUnreadCount: number;
  hygieneWarningCount: number;
  driftBadgeCount: number;
  rightSlot?: ReactNode;
}

export function StatusHeaderTabs({
  activeTab,
  onTabChange,
  communicationUnreadCount,
  hygieneWarningCount,
  driftBadgeCount,
  rightSlot
}: StatusHeaderTabsProps) {
  const styles = useStyles();

  return (
    <div className={styles.tabRow}>
      <nav className={styles.tabScroll} aria-label="Dashboard views">
        <TabList
          size="small"
          selectedValue={activeTab}
          onTabSelect={(_, data) => onTabChange(data.value as DashboardTab)}
        >
          <Tab id="tab-live" aria-controls="tabpanel-live" value="live">
            Live
          </Tab>
          <Tab id="tab-communication" aria-controls="tabpanel-communication" value="communication">
            <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
              <span>Communication</span>
              {communicationUnreadCount > 0 && (
                <CounterBadge
                  count={communicationUnreadCount}
                  color="informative"
                  size="small"
                  aria-label={`${communicationUnreadCount} unread Swarm Bus messages`}
                />
              )}
            </span>
          </Tab>
          <Tab id="tab-hygiene" aria-controls="tabpanel-hygiene" value="hygiene">
            <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
              <span>Hygiene</span>
              {hygieneWarningCount > 0 && (
                <CounterBadge
                  count={hygieneWarningCount}
                  color="important"
                  size="small"
                  aria-label={`${hygieneWarningCount} hygiene warnings`}
                />
              )}
            </span>
          </Tab>
          <Tab id="tab-architecture" aria-controls="tabpanel-architecture" value="architecture">
            Architecture
          </Tab>
          <Tab id="tab-matrix" aria-controls="tabpanel-matrix" value="matrix">
            <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
              <span>Rules</span>
              {driftBadgeCount > 0 && (
                <CounterBadge
                  count={driftBadgeCount}
                  color="important"
                  size="small"
                  aria-label={`${driftBadgeCount} governance rule alerts`}
                />
              )}
            </span>
          </Tab>
          <Tab id="tab-agentsflow-docs" aria-controls="tabpanel-agentsflow-docs" value="agentsflow-docs">
            Manifest
          </Tab>
        </TabList>
      </nav>
      {rightSlot && <div className={styles.rightSlot}>{rightSlot}</div>}
    </div>
  );
}
