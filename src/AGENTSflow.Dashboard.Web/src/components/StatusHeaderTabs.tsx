import { CounterBadge, Tab, TabList, makeStyles } from '@fluentui/react-components';
import type { DashboardTab } from '../types/dashboard';

const useStyles = makeStyles({
  tabRow: {
    display: 'flex',
    alignItems: 'center',
    overflowX: 'auto'
  }
});

export interface StatusHeaderTabsProps {
  activeTab: DashboardTab;
  onTabChange: (tab: DashboardTab) => void;
  communicationUnreadCount: number;
  hygieneWarningCount: number;
  driftBadgeCount: number;
}

export function StatusHeaderTabs({
  activeTab,
  onTabChange,
  communicationUnreadCount,
  hygieneWarningCount,
  driftBadgeCount
}: StatusHeaderTabsProps) {
  const styles = useStyles();

  return (
    <nav className={styles.tabRow} aria-label="Dashboard views">
      <TabList
        selectedValue={activeTab}
        onTabSelect={(_, data) => onTabChange(data.value as DashboardTab)}
      >
        <Tab value="live">Live Operations</Tab>
        <Tab value="flowdeck">FlowDeck</Tab>
        <Tab value="communication">
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
            <span>Communication</span>
            {communicationUnreadCount > 0 && (
              <CounterBadge count={communicationUnreadCount} color="informative" size="small" />
            )}
          </span>
        </Tab>
        <Tab value="hygiene">
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
            <span>Hygiene</span>
            {hygieneWarningCount > 0 && (
              <CounterBadge count={hygieneWarningCount} color="important" size="small" />
            )}
          </span>
        </Tab>
        <Tab value="architecture">Architecture</Tab>
        <Tab value="matrix">
          <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
            <span>Matrix &amp; Rules</span>
            {driftBadgeCount > 0 && (
              <CounterBadge count={driftBadgeCount} color="important" size="small" />
            )}
          </span>
        </Tab>
        <Tab value="agentsflow-docs">Configuration</Tab>
      </TabList>
    </nav>
  );
}
