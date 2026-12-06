import { useState } from 'react';
import {
  Badge,
  Button,
  Popover,
  PopoverSurface,
  PopoverTrigger,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  CheckmarkCircle16Regular,
  Warning16Regular,
  WifiOff20Regular
} from '@fluentui/react-icons';
import type { WarningBreakdown } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';

export type WarningTarget = 'rules' | 'worktrees' | 'branches' | 'sessions' | 'monitors';

const useStyles = makeStyles({
  popoverContent: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    minWidth: '260px'
  },
  popoverRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '12px',
    padding: '6px 8px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  }
});

interface StatusHeaderWarningBadgeProps {
  overallStatus?: string;
  warningCount: number;
  warningBreakdown: WarningBreakdown;
  activeScopeTag: string | null;
  onJumpToWarning: (target: WarningTarget) => void;
}

export function StatusHeaderWarningBadge({
  overallStatus,
  warningCount,
  warningBreakdown,
  activeScopeTag,
  onJumpToWarning
}: StatusHeaderWarningBadgeProps) {
  const styles = useStyles();
  const [popoverOpen, setPopoverOpen] = useState(false);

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

  const allBreakdownRows: {
    label: string;
    actionLabel: string;
    count: number;
    target: WarningTarget;
    scopeTag: string | null;
  }[] = [
    {
      label:
        warningBreakdown.rulesDrift === 1
          ? '1 Rule Drift / Missing'
          : `${warningBreakdown.rulesDrift} Rules Drift / Missing`,
      actionLabel: 'Review Drift',
      count: warningBreakdown.rulesDrift,
      target: 'rules',
      scopeTag: activeScopeTag ? 'Global' : null
    },
    {
      label:
        warningBreakdown.staleWorktrees === 1
          ? '1 Stale Worktree'
          : `${warningBreakdown.staleWorktrees} Stale Worktrees`,
      actionLabel: 'View Worktrees',
      count: warningBreakdown.staleWorktrees,
      target: 'worktrees',
      scopeTag: activeScopeTag
    },
    {
      label:
        warningBreakdown.staleBranches === 1
          ? '1 Stale Branch'
          : `${warningBreakdown.staleBranches} Stale Branches`,
      actionLabel: 'View Branches',
      count: warningBreakdown.staleBranches,
      target: 'branches',
      scopeTag: activeScopeTag
    },
    {
      label:
        warningBreakdown.extraSessions === 1
          ? '1 Extra Session'
          : `${warningBreakdown.extraSessions} Extra Sessions`,
      actionLabel: 'View Sessions',
      count: warningBreakdown.extraSessions,
      target: 'sessions',
      scopeTag: activeScopeTag ? 'Global' : null
    },
    {
      label:
        warningBreakdown.quotaPauses === 1
          ? '1 Quota Pause'
          : `${warningBreakdown.quotaPauses} Quota Pauses`,
      actionLabel: 'View Monitors',
      count: warningBreakdown.quotaPauses,
      target: 'monitors',
      scopeTag: activeScopeTag ? 'Global' : null
    }
  ];

  const breakdownRows = allBreakdownRows.filter((r) => r.count > 0);
  const isDegraded = overallStatus === 'degraded';
  const badgeLabel = isDegraded
    ? `Partially Offline${warningCount > 0 ? ` · ${warningCount === 1 ? '1 Warning' : `${warningCount} Warnings`}` : ''}`
    : warningCount === 1
      ? '1 Warning'
      : `${warningCount} Warnings`;

  const badgeElement = (
    <Badge
      appearance="tint"
      color="warning"
      shape="rounded"
      icon={isDegraded ? <WifiOff20Regular style={{ width: 14, height: 14 }} /> : <Warning16Regular />}
    >
      {badgeLabel}
    </Badge>
  );

  if (warningCount === 0 && breakdownRows.length === 0) {
    return badgeElement;
  }

  return (
    <Popover
      open={popoverOpen}
      onOpenChange={(_, data) => setPopoverOpen(data.open)}
      withArrow
      positioning="below-start"
    >
      <PopoverTrigger disableButtonEnhancement>
        <Button
          size="small"
          appearance="transparent"
          style={{ padding: 0, minWidth: 0, height: 'auto' }}
          aria-label={`${badgeLabel} — show breakdown`}
        >
          {badgeElement}
        </Button>
      </PopoverTrigger>

      <PopoverSurface>
        <div className={styles.popoverContent} role="region" aria-label="Warning breakdown">
          <Text weight="semibold" size={300}>
            Warning Breakdown
          </Text>

          {breakdownRows.length === 0 ? (
            <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
              One or more data sources are currently degraded or offline.
            </Text>
          ) : (
            breakdownRows.map((row) => (
              <div key={row.target} className={styles.popoverRow}>
                <span style={{ display: 'inline-flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                  <Text size={200} className="tabular">
                    {row.label}
                  </Text>
                  {row.scopeTag && <ContextChip size="small">{row.scopeTag}</ContextChip>}
                </span>
                <Button
                  size="small"
                  appearance="subtle"
                  icon={<ArrowRight16Regular />}
                  iconPosition="after"
                  onClick={() => {
                    setPopoverOpen(false);
                    onJumpToWarning(row.target);
                  }}
                >
                  {row.actionLabel}
                </Button>
              </div>
            ))
          )}
        </div>
      </PopoverSurface>
    </Popover>
  );
}
