import {
  Badge,
  Button,
  Menu,
  MenuItemRadio,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Select,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  ArrowClockwise16Regular,
  ChevronDown12Regular,
  Desktop16Regular,
  Eye16Regular,
  Filter16Regular,
  WeatherMoon16Regular,
  WeatherSunny16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { BuildFreshnessBadge } from './shared/BuildFreshnessBadge';
import type {
  BuildFreshnessInfo,
  DashboardTab,
  StuckHandoffAlert,
  ThemePreference,
  WarningBreakdown,
  WorkspaceOptionInfo,
  WorkspaceScope
} from '../types/dashboard';
import { ColorLegendPopover } from './ColorLegendPopover';
import { GlossaryTooltip } from './GlossaryTooltip';
import { StatusHeaderTabs } from './StatusHeaderTabs';
import { StatusHeaderWarningBadge, type WarningTarget } from './StatusHeaderWarningBadge';
import { StuckHandoffWatchdogPill } from './StuckHandoffWatchdogPill';
import { ContextChip } from './shared/ContextChip';
import {
  buildProjectScopeOptions,
  isLanBindOrOrigin,
  normalizeWorkspaceScope,
  scopeLabel
} from './shared/projectScope';

export type { WarningTarget };

const SCOPED_TABS: ReadonlySet<DashboardTab> = new Set([
  'live',
  'communication',
  'hygiene'
]);

const useStyles = makeStyles({
  header: {
    position: 'sticky',
    top: 0,
    zIndex: 20,
    backgroundColor: tokens.colorNeutralBackground1,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    padding: '8px 24px 0'
  },
  inner: {
    maxWidth: '1440px',
    margin: '0 auto',
    display: 'flex',
    flexDirection: 'column',
    gap: '4px'
  },
  topRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px'
  },
  brandGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase500,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    letterSpacing: '-0.01em'
  },
  controls: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px'
  },
  scopeControl: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px'
  },
  scopeSelectActive: {
    minWidth: '132px',
    maxWidth: '170px'
  },
  scopeSelectMuted: {
    minWidth: '132px',
    maxWidth: '170px',
    opacity: 0.72
  },
  scopeHintMuted: {
    color: tokens.colorNeutralForeground3
  }
});

interface StatusHeaderProps {
  overallStatus?: string;
  bindAddress?: string | null;
  warningCount: number;
  warningBreakdown: WarningBreakdown;
  onJumpToWarning: (target: WarningTarget) => void;
  changelogVersion?: string | null;
  buildFreshness?: BuildFreshnessInfo | null;
  onOpenChangelog?: () => void;
  generatedAtUtc?: string;
  nowMs: number;
  refreshing: boolean;
  onRefresh: () => void;
  themePreference: ThemePreference;
  onThemeChange: (pref: ThemePreference) => void;
  activeTab: DashboardTab;
  onTabChange: (tab: DashboardTab) => void;
  driftBadgeCount: number;
  communicationUnreadCount?: number;
  hygieneWarningCount?: number;
  stuckHandoffs?: readonly StuckHandoffAlert[] | null;
  isDark: boolean;
  selectedWorkspace?: WorkspaceScope;
  selectedWorkspaceLabel?: string;
  availableWorkspaces?: readonly WorkspaceOptionInfo[] | null;
  onWorkspaceChange?: (workspace: WorkspaceScope) => void;
}

export function StatusHeader({
  overallStatus,
  bindAddress,
  warningCount,
  warningBreakdown,
  onJumpToWarning,
  changelogVersion,
  buildFreshness,
  onOpenChangelog,
  generatedAtUtc,
  nowMs,
  refreshing,
  onRefresh,
  themePreference,
  onThemeChange,
  activeTab,
  onTabChange,
  driftBadgeCount,
  communicationUnreadCount = 0,
  hygieneWarningCount = 0,
  stuckHandoffs,
  isDark,
  selectedWorkspace = 'all',
  selectedWorkspaceLabel,
  availableWorkspaces,
  onWorkspaceChange
}: StatusHeaderProps) {
  const styles = useStyles();
  const isLanBound = isLanBindOrOrigin(bindAddress);
  const scopeOptions = buildProjectScopeOptions(availableWorkspaces);
  const activeScopeTag =
    selectedWorkspace !== 'all' ? (selectedWorkspaceLabel ?? scopeLabel(selectedWorkspace, availableWorkspaces)) : null;

  const isScopedTab = SCOPED_TABS.has(activeTab);
  const activeScopeDisplay = selectedWorkspaceLabel ?? scopeLabel(selectedWorkspace, availableWorkspaces);
  const themeLabel =
    themePreference === 'light' ? 'Light' : themePreference === 'dark' ? 'Dark' : 'System';
  const themeIcon =
    themePreference === 'light' ? (
      <WeatherSunny16Regular aria-hidden="true" />
    ) : themePreference === 'dark' ? (
      <WeatherMoon16Regular aria-hidden="true" />
    ) : (
      <Desktop16Regular aria-hidden="true" />
    );

  const scopeHintNode = onWorkspaceChange ? (
    isScopedTab ? (
      <ContextChip
        size="small"
        appearance={selectedWorkspace !== 'all' ? 'tint' : 'outline'}
        icon={<Filter16Regular aria-hidden="true" />}
      >
        {selectedWorkspace !== 'all' ? `Filtered: ${activeScopeDisplay}` : 'Scope: All Projects'}
      </ContextChip>
    ) : (
      <Text size={100} className={styles.scopeHintMuted}>
        Global view · Project scope applies on Live, Communication &amp; Hygiene
      </Text>
    )
  ) : undefined;

  return (
    <header className={styles.header}>
      <div className={styles.inner}>
        <div className={styles.topRow}>
          <div className={styles.brandGroup}>
            <h1 className={styles.title}>AGENTSflow — Autonomous Dev Engine</h1>
            {changelogVersion && (
              <Button
                size="small"
                appearance="transparent"
                style={{ padding: 0, minWidth: 0, height: 'auto' }}
                onClick={onOpenChangelog}
                title="Internal version from CHANGELOG.md — open changelog"
                aria-label={`Version v${changelogVersion} — open CHANGELOG.md`}
              >
                <Badge
                  appearance="outline"
                  color="subtle"
                  shape="rounded"
                  className="mono"
                  style={{
                    color: tokens.colorNeutralForeground1,
                    borderColor: tokens.colorNeutralStroke1
                  }}
                >
                  v{changelogVersion}
                </Badge>
              </Button>
            )}
            <BuildFreshnessBadge buildFreshness={buildFreshness} nowMs={nowMs} />
            <GlossaryTooltip term="Read-Only" showIcon>
              <ContextChip
                appearance="tint"
                icon={<Eye16Regular />}
                title={bindAddress ? `Bound: ${bindAddress}` : undefined}
              >
                {isLanBound ? 'Read-Only · LAN' : 'Read-Only · 127.0.0.1'}
              </ContextChip>
            </GlossaryTooltip>
            <StatusHeaderWarningBadge
              overallStatus={overallStatus}
              warningCount={warningCount}
              warningBreakdown={warningBreakdown}
              activeScopeTag={activeScopeTag}
              onJumpToWarning={onJumpToWarning}
              onOpenHygiene={() => onTabChange('hygiene')}
            />
            <StuckHandoffWatchdogPill
              alerts={stuckHandoffs}
              isDark={isDark}
              onOpenCommunication={() => onTabChange('communication')}
            />
          </div>

          <div className={styles.controls}>
            <Text
              size={200}
              className="tabular"
              style={{ color: tokens.colorNeutralForeground2 }}
              title={generatedAtUtc ? `Updated: ${formatAbsoluteEn(generatedAtUtc)}` : undefined}
            >
              Updated: {formatRelativeTimeEn(generatedAtUtc, nowMs)}
            </Text>

            {onWorkspaceChange && (
              <div className={styles.scopeControl}>
                <Select
                  size="small"
                  aria-label="Project scope"
                  value={selectedWorkspace}
                  className={isScopedTab ? styles.scopeSelectActive : styles.scopeSelectMuted}
                  title={
                    isScopedTab
                      ? `Project scope filter: ${activeScopeDisplay}`
                      : `Project scope (${activeScopeDisplay}) — applies on scoped tabs`
                  }
                  onChange={(_, data) => {
                    const next = normalizeWorkspaceScope(data.value) ?? 'all';
                    onWorkspaceChange(next);
                  }}
                >
                  {scopeOptions.map((option) => (
                    <option key={option.id} value={option.id}>
                      {option.label}
                    </option>
                  ))}
                </Select>
              </div>
            )}

            <ColorLegendPopover isDark={isDark} />

            <Button
              size="small"
              appearance="subtle"
              onClick={onRefresh}
              disabled={refreshing}
              aria-label="Refresh dashboard"
              icon={
                <ArrowClockwise16Regular className={refreshing ? 'spin' : undefined} aria-hidden="true" />
              }
            >
              Refresh
            </Button>

            <Menu
              checkedValues={{ theme: [themePreference] }}
              onCheckedValueChange={(_, data) => {
                const picked = data.checkedItems[0];
                if (picked === 'system' || picked === 'light' || picked === 'dark') {
                  onThemeChange(picked);
                }
              }}
            >
              <MenuTrigger disableButtonEnhancement>
                <Button
                  size="small"
                  appearance="subtle"
                  icon={themeIcon}
                  aria-label={`Color theme: ${themeLabel}`}
                  title={`Color theme: ${themeLabel}`}
                >
                  <span style={{ display: 'inline-flex', alignItems: 'center', gap: 4 }}>
                    <span>{themeLabel}</span>
                    <ChevronDown12Regular aria-hidden="true" />
                  </span>
                </Button>
              </MenuTrigger>
              <MenuPopover>
                <MenuList>
                  <MenuItemRadio name="theme" value="system" icon={<Desktop16Regular />}>
                    System
                  </MenuItemRadio>
                  <MenuItemRadio name="theme" value="light" icon={<WeatherSunny16Regular />}>
                    Light
                  </MenuItemRadio>
                  <MenuItemRadio name="theme" value="dark" icon={<WeatherMoon16Regular />}>
                    Dark
                  </MenuItemRadio>
                </MenuList>
              </MenuPopover>
            </Menu>
          </div>
        </div>

        <StatusHeaderTabs
          activeTab={activeTab}
          onTabChange={onTabChange}
          communicationUnreadCount={communicationUnreadCount}
          hygieneWarningCount={hygieneWarningCount}
          driftBadgeCount={driftBadgeCount}
          rightSlot={scopeHintNode}
        />
      </div>
    </header>
  );
}
