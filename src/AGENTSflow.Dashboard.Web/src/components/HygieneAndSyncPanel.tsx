import {
  Badge,
  Button,
  Card,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  CheckmarkCircle16Regular,
  ShieldTask16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import type { GovernanceResponse, HygieneResponse, WorkspaceOptionInfo } from '../types/dashboard';
import { EvidenceAndGatesCard } from './EvidenceAndGatesCard';
import { GlossaryTooltip } from './GlossaryTooltip';
import { HygieneKanbanDriftCard } from './HygieneKanbanDriftCard';
import { HygieneRepoCards } from './HygieneRepoCards';
import type { ProjectScopeInfo } from './shared/projectScope';

const useStyles = makeStyles({
  stack: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: '14px',
    alignItems: 'start',
    '@media (max-width: 859px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  },
  card: {
    padding: '14px 16px',
    gap: '12px',
    scrollMarginTop: '96px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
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
  summaryGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(3, minmax(0, 1fr))',
    gap: '8px'
  },
  statTile: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    gap: '2px',
    padding: '10px 8px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  statValue: {
    fontSize: tokens.fontSizeBase500,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  statLabel: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px'
  },
  row: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  rowMain: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    flex: '1 1 0',
    minWidth: 0,
    overflow: 'hidden'
  },
  rowTitle: {
    display: 'block',
    whiteSpace: 'normal',
    overflowWrap: 'anywhere'
  },
  rowSub: {
    display: 'block',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  }
});

interface HygieneAndSyncPanelProps {
  governance: GovernanceResponse;
  hygiene: HygieneResponse;
  onOpenMatrixSync: (onlyDrift: boolean) => void;
  scope?: ProjectScopeInfo;
  availableWorkspaces?: readonly WorkspaceOptionInfo[] | null;
  pausedWorkspaces?: readonly string[] | null;
  isDark?: boolean;
  refreshSignal?: number;
}

const TOOL_DISPLAY_ORDER = ['ChatGPT Codex', 'Claude Code', 'Antigravity'];

function sortSessions<T extends { tool: string }>(sessions: readonly T[]): T[] {
  return [...sessions].sort((a, b) => {
    const idxA = TOOL_DISPLAY_ORDER.indexOf(a.tool);
    const idxB = TOOL_DISPLAY_ORDER.indexOf(b.tool);
    const rankA = idxA === -1 ? Number.MAX_SAFE_INTEGER : idxA;
    const rankB = idxB === -1 ? Number.MAX_SAFE_INTEGER : idxB;
    return rankA - rankB;
  });
}

export function HygieneAndSyncPanel({
  governance,
  hygiene,
  onOpenMatrixSync,
  scope,
  availableWorkspaces,
  pausedWorkspaces,
  isDark = false,
  refreshSignal = 0
}: HygieneAndSyncPanelProps) {
  const styles = useStyles();
  const driftTotal = governance.driftCount + governance.missingCount;

  return (
    <div className={styles.stack}>
      {/* Rules State · Actual vs. Target */}
      <Card
        id="section-rules"
        tabIndex={-1}
        className={styles.card}
        appearance="filled"
        aria-label="Rules State Actual vs Target"
      >
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <ShieldTask16Regular aria-hidden="true" />
            <h2 className={styles.title}>Rules State · Actual vs. Target</h2>
            <GlossaryTooltip term="Drift" iconOnly />
          </div>

          {driftTotal === 0 ? (
            <Badge
              appearance="tint"
              color="success"
              shape="rounded"
              icon={<CheckmarkCircle16Regular />}
            >
              In Sync
            </Badge>
          ) : (
            <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
              <span className="tabular">{driftTotal} Out of Sync</span>
            </Badge>
          )}
        </div>

        <div className={styles.summaryGrid}>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{governance.syncedCount}</span>
            <span className={styles.statLabel}>In Sync</span>
          </div>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{governance.driftCount}</span>
            <span className={styles.statLabel}>Drift</span>
          </div>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{governance.missingCount}</span>
            <span className={styles.statLabel}>Missing</span>
          </div>
        </div>

        <Button
          size="small"
          appearance="subtle"
          icon={<ArrowRight16Regular />}
          iconPosition="after"
          onClick={() => onOpenMatrixSync(driftTotal > 0)}
          style={{ justifyContent: 'space-between' }}
        >
          {driftTotal > 0 ? 'Review Drift' : 'Open Rules'}
        </Button>
      </Card>

      {/* Session Hygiene · Actual vs. Target */}
      <Card
        id="section-sessions"
        tabIndex={-1}
        className={styles.card}
        appearance="filled"
        aria-label="Session Hygiene per Tool"
      >
        <div className={styles.header}>
          <h2 className={styles.title}>Session Hygiene · Actual vs. Target</h2>
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            Target: 1 monitor / tool
          </Text>
        </div>

        <div className={styles.list}>
          {sortSessions(hygiene.sessions).map((session) => (
            <div key={session.tool} className={styles.row}>
              <div className={styles.rowMain}>
                <Text weight="semibold" size={200} className={styles.rowTitle}>
                  {session.tool}
                </Text>
                <span className={styles.rowSub}>
                  {session.notice ? session.notice : session.monitorName}
                </span>
              </div>

              {session.status === 'ok' && (
                <Badge
                  appearance="tint"
                  color="success"
                  shape="rounded"
                  icon={<CheckmarkCircle16Regular />}
                >
                  <span className="tabular">
                    {session.actualCount === 0
                      ? session.notice?.includes('Quota')
                        ? `0 / ${session.targetCount} Quota Pause`
                        : `0 / ${session.targetCount} On-Demand`
                      : `${session.actualCount} / ${session.targetCount} Target`}
                  </span>
                </Badge>
              )}
              {session.status === 'inactive' && (
                <Badge appearance="tint" color="subtle" shape="rounded">
                  <span className="tabular">
                    {session.actualCount} / {session.targetCount} Inactive
                  </span>
                </Badge>
              )}
              {session.status === 'warning' && (
                <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
                  <span className="tabular">
                    {session.actualCount} / {session.targetCount} Warning
                  </span>
                </Badge>
              )}
            </div>
          ))}
        </div>
      </Card>

      <HygieneKanbanDriftCard
        hygiene={hygiene}
        scope={scope}
        pausedWorkspaces={pausedWorkspaces}
        styles={styles}
      />

      <HygieneRepoCards
        hygiene={hygiene}
        scope={scope}
        availableWorkspaces={availableWorkspaces}
        styles={styles}
      />

      <EvidenceAndGatesCard
        workspace={scope?.id}
        isDark={isDark}
        refreshSignal={refreshSignal}
      />
    </div>
  );
}
