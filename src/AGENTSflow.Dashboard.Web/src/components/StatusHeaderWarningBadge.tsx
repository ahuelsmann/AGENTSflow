import { Badge, Button } from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  Shield16Regular,
  WifiOff20Regular
} from '@fluentui/react-icons';
import type { WarningBreakdown } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';

export type WarningTarget = 'rules' | 'worktrees' | 'branches' | 'sessions' | 'monitors';

interface StatusHeaderWarningBadgeProps {
  overallStatus?: string;
  warningCount: number;
  warningBreakdown: WarningBreakdown;
  activeScopeTag: string | null;
  onJumpToWarning: (target: WarningTarget) => void;
  onOpenHygiene?: () => void;
}

function buildBreakdownTooltip(
  warningBreakdown: WarningBreakdown,
  activeScopeTag: string | null,
  isDegraded: boolean
): string {
  const parts: string[] = [];
  if (isDegraded) {
    parts.push('One or more data sources degraded/offline');
  }
  if (warningBreakdown.rulesDrift > 0) {
    parts.push(
      `${warningBreakdown.rulesDrift} ${warningBreakdown.rulesDrift === 1 ? 'Rule Drift' : 'Rules Drift'}`
    );
  }
  if (warningBreakdown.staleWorktrees > 0) {
    parts.push(
      `${warningBreakdown.staleWorktrees} ${warningBreakdown.staleWorktrees === 1 ? 'Stale Worktree' : 'Stale Worktrees'}`
    );
  }
  if (warningBreakdown.staleBranches > 0) {
    parts.push(
      `${warningBreakdown.staleBranches} ${warningBreakdown.staleBranches === 1 ? 'Stale Branch' : 'Stale Branches'}`
    );
  }
  if (warningBreakdown.extraSessions > 0) {
    parts.push(
      `${warningBreakdown.extraSessions} ${warningBreakdown.extraSessions === 1 ? 'Extra Session' : 'Extra Sessions'}`
    );
  }
  if ((warningBreakdown.kanbanDrift ?? 0) > 0) {
    const kd = warningBreakdown.kanbanDrift ?? 0;
    parts.push(`${kd} Kanban Drift`);
  }
  if (warningBreakdown.quotaPauses > 0) {
    parts.push(
      `${warningBreakdown.quotaPauses} ${warningBreakdown.quotaPauses === 1 ? 'Quota Pause' : 'Quota Pauses'}`
    );
  }
  const scopePrefix = activeScopeTag ? `[${activeScopeTag}] ` : '';
  return parts.length > 0
    ? `${scopePrefix}${parts.join(' · ')} — click to open Hygiene`
    : 'Open Hygiene tab';
}

export function StatusHeaderWarningBadge({
  overallStatus,
  warningCount,
  warningBreakdown,
  activeScopeTag,
  onJumpToWarning,
  onOpenHygiene
}: StatusHeaderWarningBadgeProps) {
  if (!overallStatus) {
    return (
      <Badge appearance="tint" color="subtle" shape="rounded">
        Connecting…
      </Badge>
    );
  }

  if (overallStatus === 'healthy' && warningCount === 0) {
    return (
      <Badge appearance="tint" color="success" shape="rounded" icon={<CheckmarkCircle16Regular />}>
        System Healthy
      </Badge>
    );
  }

  const isDegraded = overallStatus === 'degraded';
  const hygieneOnlyCount =
    warningBreakdown.staleWorktrees +
    warningBreakdown.staleBranches +
    warningBreakdown.extraSessions +
    (warningBreakdown.kanbanDrift ?? 0);
  const driftCount = warningBreakdown.rulesDrift;
  const quotaPauses = warningBreakdown.quotaPauses;

  const labelParts: string[] = [];
  if (hygieneOnlyCount > 0) {
    labelParts.push(`Hygiene: ${hygieneOnlyCount}`);
  }
  if (driftCount > 0) {
    labelParts.push(`Drift: ${driftCount}`);
  }
  if (quotaPauses > 0) {
    labelParts.push(`Quota: ${quotaPauses}`);
  }
  if (labelParts.length === 0 && warningCount > 0) {
    labelParts.push(`Alerts: ${warningCount}`);
  }

  const summaryText = labelParts.join(' · ');
  const badgeLabel = isDegraded
    ? warningCount > 0
      ? `Offline · ${summaryText}`
      : 'Partially Offline'
    : summaryText;
  const tooltip = buildBreakdownTooltip(warningBreakdown, activeScopeTag, isDegraded);

  const isDriftOnly = hygieneOnlyCount === 0 && driftCount > 0;
  const targetTabLabel = isDriftOnly ? 'Rules' : 'Hygiene';

  const handleOpenHygiene = () => {
    if (isDriftOnly) {
      onJumpToWarning('rules');
      return;
    }
    if (onOpenHygiene) {
      onOpenHygiene();
      return;
    }
    onJumpToWarning('worktrees');
  };

  return (
    <Button
      size="small"
      appearance="subtle"
      style={{ padding: 0, minWidth: 0, height: 'auto' }}
      onClick={handleOpenHygiene}
      title={tooltip}
      aria-label={`${badgeLabel} — open ${targetTabLabel} tab`}
    >
      <ContextChip
        appearance="outline"
        className="tabular"
        icon={
          isDegraded ? (
            <WifiOff20Regular style={{ width: 14, height: 14 }} aria-hidden="true" />
          ) : (
            <Shield16Regular aria-hidden="true" />
          )
        }
      >
        {badgeLabel}
      </ContextChip>
    </Button>
  );
}
