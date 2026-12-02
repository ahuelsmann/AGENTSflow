import { Badge, Link, Text, Tooltip, tokens } from '@fluentui/react-components';
import {
  ArrowUp16Regular,
  Checkmark16Regular,
  Clock16Regular,
  Dismiss16Regular,
  LockClosed16Regular,
  Merge16Regular,
  Open16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type {
  LinkedIssueInfo,
  LinkedPullRequestRef,
  TaskParticipantInfo
} from '../types/dashboard';
import { GlossaryTooltip } from './GlossaryTooltip';
import type { PipelineCardStyles } from './pipelineCardStyles';
import { StatusBadge } from './shared/StatusBadge';

export function isSafeHttpUrl(url?: string | null): boolean {
  if (!url) {
    return false;
  }

  return /^https?:\/\//i.test(url.trim());
}

export function sanitizeKanbanWriterText(raw: string): string {
  return raw
    .replace(/Gemini 4 Argon/gi, 'Gemini 4 Carbon')
    .replace(/Orchestrator\s*\(Neon\)/gi, 'Gemini 4 Carbon')
    .replace(/Claude Fable 5\.2/gi, 'Claude Sonnet 5.5');
}

export function normalizeIssueParticipants(
  participants: TaskParticipantInfo[]
): TaskParticipantInfo[] {
  return participants.map((participant) => {
    if (
      participant.evidenceSource?.startsWith('Kanban') &&
      /^gemini 4 argon$/i.test(participant.model ?? '')
    ) {
      return { ...participant, model: 'Gemini 4 Carbon' };
    }
    return participant;
  });
}

export function LockedAreasRow({
  lockedAreas,
  riskClass,
  isDark,
  styles
}: {
  lockedAreas: string[];
  riskClass?: string | null;
  isDark: boolean;
  styles: PipelineCardStyles;
}) {
  if (lockedAreas.length === 0) {
    return null;
  }

  const dangerStyles = getStatusStyles('danger', isDark);

  return (
    <div className={styles.prMetaRow}>
      <LockClosed16Regular
        style={{ width: 14, height: 14, color: tokens.colorNeutralForeground2 }}
        aria-hidden="true"
      />
      <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
        Locked Areas:
      </Text>
      {lockedAreas.map((area) => (
        <span
          key={area}
          className={`${styles.monoPill} mono`}
          style={
            riskClass === 'H'
              ? {
                  borderColor: dangerStyles.border,
                  color: dangerStyles.fg
                }
              : undefined
          }
        >
          {area}
        </span>
      ))}
    </div>
  );
}

export function LinkedIssuePill({
  issue,
  className
}: {
  issue: LinkedIssueInfo;
  className: string;
}) {
  return (
    <Link
      href={issue.url}
      target="_blank"
      rel="noreferrer"
      className={className}
      title={`Open Issue #${issue.number} on GitHub`}
    >
      <span className="mono" style={{ fontWeight: tokens.fontWeightSemibold }}>
        Issue #{issue.number}
      </span>
      {issue.title && (
        <span
          style={{
            color: tokens.colorNeutralForeground1,
            maxWidth: 'min(780px, 72vw)',
            overflow: 'hidden',
            textOverflow: 'ellipsis',
            whiteSpace: 'nowrap'
          }}
        >
          · {issue.title}
        </span>
      )}
      {issue.state === 'CLOSED' && (
        <Badge appearance="tint" color="subtle" shape="rounded" size="small">
          Closed
        </Badge>
      )}
      <Open16Regular style={{ width: 12, height: 12, flexShrink: 0 }} aria-hidden="true" />
    </Link>
  );
}

export function LinkedPullRequestPill({
  prRef,
  className
}: {
  prRef: LinkedPullRequestRef;
  className: string;
}) {
  return (
    <Link
      href={prRef.url}
      target="_blank"
      rel="noreferrer"
      className={className}
      title={`Open PR #${prRef.number} on GitHub`}
    >
      <span className="mono" style={{ fontWeight: tokens.fontWeightSemibold }}>
        PR #{prRef.number}
      </span>
      {prRef.title && (
        <span
          style={{
            color: tokens.colorNeutralForeground1,
            maxWidth: 'min(720px, 68vw)',
            overflow: 'hidden',
            textOverflow: 'ellipsis',
            whiteSpace: 'nowrap'
          }}
        >
          · {prRef.title}
        </span>
      )}
      <Badge
        appearance="tint"
        color={prRef.isMerged ? 'success' : 'subtle'}
        shape="rounded"
        size="small"
      >
        {prRef.stateLabel}
      </Badge>
      <Open16Regular style={{ width: 12, height: 12, flexShrink: 0 }} aria-hidden="true" />
    </Link>
  );
}

export function PrStateBadge({
  stateLabel,
  isMerged
}: {
  stateLabel: string;
  isMerged: boolean;
}) {
  if (isMerged || stateLabel === 'Merged') {
    return (
      <StatusBadge tone="ok" icon={<Merge16Regular />}>
        Merged
      </StatusBadge>
    );
  }
  if (stateLabel === 'Auto-Merge') {
    return (
      <GlossaryTooltip term="Auto-Merge">
        <StatusBadge tone="ok">Auto-Merge</StatusBadge>
      </GlossaryTooltip>
    );
  }
  if (stateLabel === 'Draft') {
    return (
      <Badge appearance="outline" color="subtle" shape="rounded">
        Draft
      </Badge>
    );
  }
  return (
    <Badge appearance="tint" color="success" shape="rounded">
      Ready
    </Badge>
  );
}

export function MergeStateBadge({
  mergeState,
  ciStatus,
  sonarStatus,
  mergeBlockReasons
}: {
  mergeState: string;
  ciStatus: string;
  sonarStatus: string;
  mergeBlockReasons?: string[];
}) {
  switch (mergeState.toUpperCase()) {
    case 'CLEAN':
      return (
        <GlossaryTooltip term="CLEAN">
          <Badge appearance="tint" color="success" shape="rounded" icon={<Checkmark16Regular />}>
            CLEAN
          </Badge>
        </GlossaryTooltip>
      );
    case 'BEHIND':
      return (
        <GlossaryTooltip term="BEHIND">
          <Badge appearance="tint" color="warning" shape="rounded" icon={<ArrowUp16Regular />}>
            BEHIND
          </Badge>
        </GlossaryTooltip>
      );
    case 'UNSTABLE': {
      const hasFailure = ciStatus === 'fail' || sonarStatus === 'fail';
      return (
        <GlossaryTooltip term="UNSTABLE">
          <Badge
            appearance="tint"
            color={hasFailure ? 'danger' : 'warning'}
            shape="rounded"
            icon={hasFailure ? <Warning16Regular /> : <Clock16Regular />}
          >
            {hasFailure ? 'Checks Failing' : 'Checks Pending'}
          </Badge>
        </GlossaryTooltip>
      );
    }
    case 'DIRTY':
    case 'BLOCKED': {
      const normalized = mergeState.toUpperCase();
      const badge = (
        <Badge appearance="tint" color="danger" shape="rounded" icon={<Warning16Regular />}>
          {normalized}
        </Badge>
      );

      if (mergeBlockReasons && mergeBlockReasons.length > 0) {
        return (
          <Tooltip
            content={mergeBlockReasons.join(' · ')}
            relationship="description"
            withArrow
            positioning="above"
          >
            <span tabIndex={0} style={{ display: 'inline-flex', borderRadius: tokens.borderRadiusSmall }}>
              {badge}
            </span>
          </Tooltip>
        );
      }

      return <GlossaryTooltip term={normalized}>{badge}</GlossaryTooltip>;
    }
    default:
      return (
        <Badge appearance="tint" color="subtle" shape="rounded">
          {mergeState}
        </Badge>
      );
  }
}

export function CheckBadge({ label, status }: { label: string; status: string }) {
  switch (status) {
    case 'pass':
      return (
        <Badge appearance="tint" color="success" shape="rounded" icon={<Checkmark16Regular />}>
          {label}
        </Badge>
      );
    case 'pending':
      return (
        <Badge appearance="tint" color="warning" shape="rounded" icon={<Clock16Regular />}>
          {label}
        </Badge>
      );
    case 'fail':
      return (
        <Badge appearance="tint" color="danger" shape="rounded" icon={<Dismiss16Regular />}>
          {label}
        </Badge>
      );
    default:
      return (
        <Badge appearance="tint" color="subtle" shape="rounded">
          {label}: –
        </Badge>
      );
  }
}

export function RiskClassBadge({ riskClass }: { riskClass: string }) {
  if (riskClass === 'H') {
    return (
      <GlossaryTooltip term="H" showIcon>
        <Badge appearance="outline" color="danger" shape="rounded">
          Class H
        </Badge>
      </GlossaryTooltip>
    );
  }
  if (riskClass === 'M') {
    return (
      <GlossaryTooltip term="M" showIcon>
        <Badge appearance="outline" color="warning" shape="rounded">
          Class M
        </Badge>
      </GlossaryTooltip>
    );
  }
  if (riskClass === 'L') {
    return (
      <GlossaryTooltip term="L" showIcon>
        <Badge appearance="outline" color="success" shape="rounded">
          Class L
        </Badge>
      </GlossaryTooltip>
    );
  }
  return (
    <Badge appearance="outline" color="subtle" shape="rounded">
      Class ?
    </Badge>
  );
}

export function KanbanStatusBadge({ status }: { status: string }) {
  switch (status.toLowerCase()) {
    case 'in review':
      return <StatusBadge tone="warn">{status}</StatusBadge>;
    case 'in progress':
      return (
        <Badge appearance="tint" color="warning" shape="rounded">
          {status}
        </Badge>
      );
    case 'ready':
      return (
        <Badge appearance="tint" color="success" shape="rounded">
          {status}
        </Badge>
      );
    default:
      return (
        <Badge appearance="tint" color="subtle" shape="rounded">
          {status}
        </Badge>
      );
  }
}

export function PriorityBadge({ priority }: { priority: string }) {
  const normalized = priority.toUpperCase();
  if (normalized === 'P0') {
    return (
      <Badge appearance="tint" color="danger" shape="rounded">
        {normalized}
      </Badge>
    );
  }
  return (
    <Badge appearance="outline" color="subtle" shape="rounded">
      {normalized}
    </Badge>
  );
}
