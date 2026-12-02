import { Badge, Card, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  ClipboardTask16Regular,
  LockClosed16Regular,
  Pulse20Regular
} from '@fluentui/react-icons';
import { getStatusStyles, getToneStyles } from '../../theme/mobaFluentTheme';
import type { DashboardSnapshot, WorkspaceScope } from '../../types/dashboard';
import type { FlowDeckLogSourceDto } from '../../types/flowdeckTypes';
import { resolveToolTone } from '../RoleAndModelIcons';
import { formatRemainingUtc } from '../SwarmBusLocksSection';
import { canonicalWorkspaceId, formatWorkspaceDisplayName } from '../shared/projectScope';
import { FlowDeckLogViewer } from './FlowDeckLogViewer';

const useStyles = makeStyles({
  pane: {
    display: 'flex',
    flexDirection: 'column',
    gap: '12px',
    padding: '14px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    height: '100%',
    minHeight: '520px'
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    paddingBottom: '8px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`
  },
  headingGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  subSection: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  subHeading: {
    margin: 0,
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2
  },
  chipList: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    maxHeight: '160px',
    overflowY: 'auto'
  },
  rowCard: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap',
    padding: '6px 8px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200
  },
  rowLeft: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

function matchesWorkspace(rawWorkspaceId: string | null | undefined, selected: WorkspaceScope): boolean {
  if (!selected || selected === 'all') {
    return true;
  }
  if (!rawWorkspaceId || rawWorkspaceId === 'default') {
    return true;
  }
  return canonicalWorkspaceId(rawWorkspaceId) === canonicalWorkspaceId(selected);
}

export interface FlowDeckInspectorPaneProps {
  snapshot: DashboardSnapshot;
  selectedWorkspace: WorkspaceScope;
  logSources: FlowDeckLogSourceDto[];
  nowMs: number;
  isDark: boolean;
}

export function FlowDeckInspectorPane({
  snapshot,
  selectedWorkspace,
  logSources,
  nowMs,
  isDark
}: FlowDeckInspectorPaneProps) {
  const styles = useStyles();
  const monitors = snapshot.monitors?.monitors ?? [];
  const subTasks = (snapshot.swarmBus?.subTasks ?? []).filter((t) =>
    matchesWorkspace(t.workspaceId, selectedWorkspace)
  );
  const activeLocks = (snapshot.swarmBus?.activeLocks ?? []).filter((l) =>
    matchesWorkspace(l.workspaceId, selectedWorkspace)
  );

  return (
    <aside aria-label="Live Swarm Inspector">
      <Card className={styles.pane}>
        <div className={styles.header}>
          <span className={styles.headingGroup}>
            <Pulse20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />
            <h2 className={styles.title}>Live Swarm Inspector</h2>
          </span>
          <Badge appearance="outline" color="subtle" className="tabular">
            {monitors.length} Agents
          </Badge>
        </div>

        <div className={styles.subSection} aria-label="Active Monitors and Core Agents">
          <h3 className={styles.subHeading}>Active Monitors &amp; Core Agents</h3>
          {monitors.length === 0 ? (
            <Text className={styles.empty}>No standing monitors configured.</Text>
          ) : (
            <div className={styles.chipList}>
              {monitors.map((monitor) => {
                const identity = getToneStyles(resolveToolTone(monitor.tool), isDark);
                const stateStatus =
                  monitor.state === 'busy'
                    ? getStatusStyles('ok', isDark)
                    : monitor.state === 'rate_limited'
                      ? getStatusStyles('warn', isDark)
                      : monitor.state === 'offline'
                        ? getStatusStyles('danger', isDark)
                        : getStatusStyles('neutral', isDark);

                return (
                  <div key={monitor.id} className={styles.rowCard}>
                    <span className={styles.rowLeft}>
                      <span
                        style={{
                          padding: '1px 6px',
                          borderRadius: tokens.borderRadiusSmall,
                          backgroundColor: identity.bg,
                          border: `1px solid ${identity.border}`,
                          color: identity.fg,
                          fontWeight: tokens.fontWeightSemibold
                        }}
                      >
                        {monitor.profile}
                      </span>
                      <strong>{monitor.displayName}</strong>
                    </span>
                    <span
                      style={{
                        padding: '1px 6px',
                        borderRadius: tokens.borderRadiusSmall,
                        backgroundColor: stateStatus.bg,
                        border: `1px solid ${stateStatus.border}`,
                        color: stateStatus.fg,
                        fontWeight: tokens.fontWeightSemibold
                      }}
                    >
                      {monitor.state}
                    </span>
                  </div>
                );
              })}
            </div>
          )}
        </div>

        <div className={styles.subSection} aria-label="Active Sub-Tasks">
          <h3 className={styles.subHeading}>
            <ClipboardTask16Regular aria-hidden="true" />
            <span>Sub-Tasks ({subTasks.length})</span>
          </h3>
          {subTasks.length === 0 ? (
            <Text className={styles.empty}>No active bus sub-tasks.</Text>
          ) : (
            <div className={styles.chipList}>
              {subTasks.map((task) => (
                <div key={task.id} className={styles.rowCard}>
                  <span className={styles.rowLeft}>
                    {task.issueNumber ? (
                      <Badge appearance="tint" color="subtle" size="small" className="mono">
                        #{task.issueNumber}
                      </Badge>
                    ) : null}
                    <span>{task.title}</span>
                  </span>
                  <Badge
                    appearance="tint"
                    color={
                      task.status === 'done'
                        ? 'success'
                        : task.status === 'in_progress' || task.status === 'reviewing'
                          ? 'warning'
                          : 'subtle'
                    }
                    size="small"
                  >
                    {task.status}
                  </Badge>
                </div>
              ))}
            </div>
          )}
        </div>

        <div className={styles.subSection} aria-label="Active Path Locks">
          <h3 className={styles.subHeading}>
            <LockClosed16Regular aria-hidden="true" />
            <span>Active Path Locks ({activeLocks.length})</span>
          </h3>
          {activeLocks.length === 0 ? (
            <Text className={styles.empty}>No active path locks.</Text>
          ) : (
            <div className={styles.chipList}>
              {activeLocks.map((lock) => (
                <div key={lock.id} className={styles.rowCard}>
                  <span className={styles.rowLeft}>
                    <strong>{lock.agent}</strong>
                    {lock.workspaceId && lock.workspaceId !== 'default' ? (
                      <Badge appearance="outline" color="subtle" size="small">
                        {formatWorkspaceDisplayName(lock.workspaceId)}
                      </Badge>
                    ) : null}
                    <span className="mono">{lock.pathPattern}</span>
                  </span>
                  <Text size={100} className="tabular" style={{ color: tokens.colorNeutralForeground3 }}>
                    exp {formatRemainingUtc(lock.expiresAtUtc, nowMs)}
                  </Text>
                </div>
              ))}
            </div>
          )}
        </div>

        <FlowDeckLogViewer sources={logSources} />
      </Card>
    </aside>
  );
}
