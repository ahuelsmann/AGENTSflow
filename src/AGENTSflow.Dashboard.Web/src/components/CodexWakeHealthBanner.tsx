import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  ErrorCircle16Regular,
  QuestionCircle16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type {
  CodexWakeHealthInfo,
  CodexWakeHealthReason,
  CodexWakeHealthStatus,
  CodexWakeWorkspaceHealthInfo,
  WorkspaceScope
} from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';
import { formatWorkspaceDisplayName, normalizeWorkspaceScope } from './shared/projectScope';

export interface ScopedCodexWakeHealth {
  status: CodexWakeHealthStatus;
  reason: CodexWakeHealthReason;
  unhealthyWorkspaces: CodexWakeWorkspaceHealthInfo[];
  workspaces: CodexWakeWorkspaceHealthInfo[];
}

export function resolveScopedCodexWakeHealth(
  health: CodexWakeHealthInfo | null | undefined,
  selectedWorkspace?: WorkspaceScope
): ScopedCodexWakeHealth {
  if (!health) {
    return {
      status: 'unknown',
      reason: 'unknown',
      unhealthyWorkspaces: [],
      workspaces: []
    };
  }

  const activeScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  const isScoped = activeScope !== 'all';

  const scopedWorkspaces = isScoped
    ? health.workspaces.filter((w) => (normalizeWorkspaceScope(w.workspaceId) ?? 'default') === activeScope)
    : health.workspaces;

  if (scopedWorkspaces.length === 0) {
    return {
      status: 'unknown',
      reason: 'unknown',
      unhealthyWorkspaces: [],
      workspaces: []
    };
  }

  const unhealthyWorkspaces = scopedWorkspaces.filter((w) => w.status === 'unhealthy');
  if (unhealthyWorkspaces.length > 0) {
    const reason = unhealthyWorkspaces.some((w) => w.reason === 'missing_or_expired_route')
      ? 'missing_or_expired_route'
      : 'dispatch_failed';
    return {
      status: 'unhealthy',
      reason,
      unhealthyWorkspaces,
      workspaces: scopedWorkspaces
    };
  }

  if (scopedWorkspaces.some((w) => w.status === 'healthy')) {
    return {
      status: 'healthy',
      reason: 'healthy',
      unhealthyWorkspaces: [],
      workspaces: scopedWorkspaces
    };
  }

  return {
    status: 'unknown',
    reason: 'unknown',
    unhealthyWorkspaces: [],
    workspaces: scopedWorkspaces
  };
}

export function formatCodexWakeBadgeLabel(status: CodexWakeHealthStatus, reason: CodexWakeHealthReason): string {
  if (status === 'unhealthy') {
    return reason === 'dispatch_failed'
      ? 'Codex Wake: Dispatch Failed'
      : 'Codex Wake: Route Unreachable';
  }
  if (status === 'healthy') {
    return 'Codex Wake: Healthy';
  }
  return 'Codex Wake: Unknown';
}

export function formatCodexWakeReasonTitle(reason: CodexWakeHealthReason, routeExpired: boolean): string {
  switch (reason) {
    case 'missing_or_expired_route':
      return routeExpired ? 'Expired Codex wake route (>72h)' : 'Missing Codex wake route';
    case 'dispatch_failed':
      return 'Recent Codex wake dispatch failed';
    case 'healthy':
      return 'Codex wake route reachable';
    default:
      return 'Codex wake status unknown';
  }
}

interface CodexWakeHealthBadgeProps {
  scoped: ScopedCodexWakeHealth;
}

export function CodexWakeHealthBadge({ scoped }: CodexWakeHealthBadgeProps) {
  const color =
    scoped.status === 'unhealthy'
      ? 'danger'
      : scoped.status === 'healthy'
        ? 'success'
        : 'subtle';
  const icon =
    scoped.status === 'unhealthy' ? (
      <ErrorCircle16Regular aria-hidden="true" />
    ) : scoped.status === 'healthy' ? (
      <CheckmarkCircle16Regular aria-hidden="true" />
    ) : (
      <QuestionCircle16Regular aria-hidden="true" />
    );

  return (
    <Badge
      appearance="tint"
      color={color}
      icon={icon}
      data-testid="codex-wake-health-badge"
      data-wake-status={scoped.status}
      data-wake-reason={scoped.reason}
      title={`Codex wake reachability: ${scoped.status} (${scoped.reason})`}
    >
      {formatCodexWakeBadgeLabel(scoped.status, scoped.reason)}
    </Badge>
  );
}

const useStyles = makeStyles({
  alertContainer: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorStatusDangerBackground1,
    border: `1px solid ${tokens.colorStatusDangerBorder1}`,
    color: tokens.colorNeutralForeground1
  },
  alertHeader: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    color: tokens.colorStatusDangerForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase300
  },
  workspaceList: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  workspaceRow: {
    display: 'flex',
    flexDirection: 'column',
    gap: '3px',
    padding: '6px 8px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  workspaceMeta: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    fontSize: tokens.fontSizeBase200
  },
  guidance: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  timestamp: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

interface CodexWakeHealthBannerProps {
  scoped: ScopedCodexWakeHealth;
  nowMs: number;
}

export function CodexWakeHealthBanner({ scoped, nowMs }: CodexWakeHealthBannerProps) {
  const styles = useStyles();

  if (scoped.unhealthyWorkspaces.length === 0) {
    return null;
  }

  return (
    <div
      role="alert"
      aria-label="Codex Wake Reachability Alert"
      data-testid="codex-wake-health-alert"
      data-wake-reason={scoped.reason}
      className={styles.alertContainer}
    >
      <div className={styles.alertHeader}>
        <ErrorCircle16Regular aria-hidden="true" />
        <span>
          Codex wake unreachable in {scoped.unhealthyWorkspaces.length}{' '}
          {scoped.unhealthyWorkspaces.length === 1 ? 'workspace' : 'workspaces'}
        </span>
      </div>

      <div className={styles.workspaceList}>
        {scoped.unhealthyWorkspaces.map((ws) => (
          <div
            key={ws.workspaceId}
            className={styles.workspaceRow}
            data-testid={`codex-wake-workspace-${ws.workspaceId}`}
            data-wake-reason={ws.reason}
          >
            <div className={styles.workspaceMeta}>
              <ContextChip appearance="outline" size="small">
                {formatWorkspaceDisplayName(ws.workspaceId)}
              </ContextChip>
              <Badge appearance="tint" color="danger" size="small">
                {ws.reason}
              </Badge>
              <Text weight="semibold" size={200}>
                {formatCodexWakeReasonTitle(ws.reason, ws.routeExpired)}
              </Text>
              {ws.lastDispatchFailureCode ? (
                <ContextChip appearance="outline" size="small">
                  code: {ws.lastDispatchFailureCode}
                </ContextChip>
              ) : null}
              {ws.lastWakeAttemptAtUtc ? (
                <time
                  dateTime={ws.lastWakeAttemptAtUtc}
                  title={`Last wake attempt: ${formatAbsoluteEn(ws.lastWakeAttemptAtUtc)}`}
                  className={`tabular ${styles.timestamp}`}
                >
                  last wake {formatRelativeTimeEn(ws.lastWakeAttemptAtUtc, nowMs)}
                </time>
              ) : null}
              {ws.sessionUpdatedAtUtc ? (
                <time
                  dateTime={ws.sessionUpdatedAtUtc}
                  title={`Last session update: ${formatAbsoluteEn(ws.sessionUpdatedAtUtc)}`}
                  className={`tabular ${styles.timestamp}`}
                >
                  session {formatRelativeTimeEn(ws.sessionUpdatedAtUtc, nowMs)}
                </time>
              ) : null}
            </div>
            {ws.guidance ? <Text className={styles.guidance}>{ws.guidance}</Text> : null}
          </div>
        ))}
      </div>
    </div>
  );
}
