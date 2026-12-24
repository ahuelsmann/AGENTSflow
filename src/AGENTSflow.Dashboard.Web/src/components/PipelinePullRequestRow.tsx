import { Fragment } from 'react';
import {
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  tokens
} from '@fluentui/react-components';
import {
  BranchFork16Regular,
  CheckmarkCircle16Regular,
  Circle16Regular,
  Clock16Regular,
  DismissCircle16Regular,
  Open16Regular,
  ShieldCheckmark16Regular,
  TicketDiagonal16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { AccentTone } from '../theme/mobaFluentTheme';
import type { MonitorInfo, PullRequestInfo } from '../types/dashboard';
import { AgentRoundTable } from './AgentRoundTable';
import { GlossaryTooltip } from './GlossaryTooltip';
import {
  CheckBadge,
  LinkedIssuePill,
  LockedAreasRow,
  MergeStateBadge,
  PrStateBadge,
  RiskClassBadge
} from './PipelineBadgesAndPills';
import type { PipelineCardStyles } from './pipelineCardStyles';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

type GateState = 'pass' | 'pending' | 'fail' | 'todo';

interface GateStep {
  label: string;
  state: GateState;
}

function MergeGatesStrip({
  pr,
  isMerged,
  styles
}: {
  pr: PullRequestInfo;
  isMerged: boolean;
  styles: PipelineCardStyles;
}) {
  const hasWriter = pr.participants.some((p) => p.role === 'Writer');
  const companions = pr.participants.filter((p) => p.role.includes('Companion'));
  const finalReviews = pr.participants.filter((p) => p.role === 'Final Reviewer');
  const crossFamily = pr.participants.filter((p) => p.role.includes('Cross-Family'));

  const companionState: GateState = companions.some((p) => p.status === 'Blocked')
    ? 'fail'
    : companions.some((p) => p.status === 'Findings' || p.status === 'Quota Limit')
      ? 'pending'
      : companions.some((p) => p.status === 'PASS' || p.status === 'Reviewed')
        ? 'pass'
        : 'todo';

  const ciSonarState: GateState =
    isMerged || (pr.ciStatus === 'pass' && pr.sonarStatus === 'pass')
      ? 'pass'
      : pr.ciStatus === 'fail' || pr.sonarStatus === 'fail'
        ? 'fail'
        : pr.ciStatus === 'pending' || pr.sonarStatus === 'pending'
          ? 'pending'
          : 'todo';

  const finalState: GateState = finalReviews.some((p) => p.status === 'PASS')
    ? 'pass'
    : finalReviews.some((p) => p.status === 'Blocked')
      ? 'fail'
      : finalReviews.length > 0
        ? 'pending'
        : 'todo';

  const crossState: GateState = crossFamily.some((p) => p.status === 'PASS')
    ? 'pass'
    : crossFamily.some((p) => p.status === 'Blocked')
      ? 'fail'
      : crossFamily.length > 0
        ? 'pending'
        : 'todo';

  const gates: GateStep[] = [
    { label: 'Writer', state: hasWriter ? 'pass' : 'todo' },
    ...(pr.riskClass === 'H' || pr.riskClass === 'M'
      ? [{ label: 'Companion', state: companionState }]
      : []),
    { label: 'CI & Sonar', state: ciSonarState },
    { label: 'Architect Final', state: finalState },
    { label: 'Cross-Family', state: crossState },
    { label: 'Auto-Merge', state: isMerged || pr.autoMergeEnabled ? 'pass' : 'todo' }
  ];

  const passedCount = gates.filter((g) => g.state === 'pass').length;

  return (
    <div className={styles.gatesRow} aria-label={`Merge gates ${passedCount} of ${gates.length}`}>
      <ShieldCheckmark16Regular
        style={{ color: tokens.colorNeutralForeground2, flexShrink: 0 }}
        aria-hidden="true"
      />
      <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
        <span className="tabular">
          Gates {passedCount}/{gates.length}:
        </span>
      </Text>
      <GlossaryTooltip term="Merge Gates" iconOnly />
      {gates.map((gate, idx) => (
        <Fragment key={gate.label}>
          {idx > 0 && (
            <span className={styles.chevronSep} aria-hidden="true">
              ›
            </span>
          )}
          <StatusBadge
            appearance={gate.state === 'todo' ? 'outline' : 'tint'}
            tone={
              gate.state === 'pass'
                ? 'ok'
                : gate.state === 'pending'
                  ? 'warn'
                  : gate.state === 'fail'
                    ? 'danger'
                    : 'neutral'
            }
            size="small"
            icon={
              gate.state === 'pass' ? (
                <CheckmarkCircle16Regular />
              ) : gate.state === 'pending' ? (
                <Clock16Regular />
              ) : gate.state === 'fail' ? (
                <DismissCircle16Regular />
              ) : (
                <Circle16Regular />
              )
            }
          >
            {gate.label}
          </StatusBadge>
        </Fragment>
      ))}
    </div>
  );
}

export function PullRequestRow({
  pr,
  monitors,
  nowMs,
  isDark,
  styles
}: {
  pr: PullRequestInfo;
  monitors?: readonly MonitorInfo[];
  nowMs: number;
  isDark: boolean;
  styles: PipelineCardStyles;
}) {
  const isMerged = pr.state === 'MERGED';
  const timeStamp = isMerged ? (pr.mergedAtUtc ?? pr.updatedAtUtc) : pr.updatedAtUtc;
  const blockReasons = pr.mergeBlockReasons ?? [];
  const normalizedMergeState = pr.mergeState.toUpperCase();
  const showBlockBanner =
    !isMerged &&
    blockReasons.length > 0 &&
    (normalizedMergeState === 'BLOCKED' || normalizedMergeState === 'DIRTY');
  const isHardBlock =
    normalizedMergeState === 'DIRTY' ||
    blockReasons.some(
      (r) =>
        r.includes('conflict') ||
        r.includes('failing') ||
        r.includes('Changes requested') ||
        r.includes('gate marked BLOCKED')
    );

  return (
    <div className={styles.prRow}>
      <div className={styles.prTop}>
        <div className={styles.prTitleWrap}>
          <Link
            href={pr.url}
            target="_blank"
            rel="noreferrer"
            className="mono"
            title={`Open PR #${pr.number} on GitHub`}
            style={{
              display: 'inline-flex',
              alignItems: 'center',
              gap: 4,
              fontWeight: tokens.fontWeightSemibold,
              flexShrink: 0
            }}
          >
            #{pr.number} <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
          </Link>
          <Text weight="semibold">{pr.title}</Text>
        </div>

        <div className={styles.prMetaRow}>
          <PrStateBadge stateLabel={pr.stateLabel} isMerged={isMerged} />
          {!isMerged && (
            <MergeStateBadge
              mergeState={pr.mergeState}
              ciStatus={pr.ciStatus}
              sonarStatus={pr.sonarStatus}
              mergeBlockReasons={blockReasons}
            />
          )}
          <RiskClassBadge riskClass={pr.riskClass} />
        </div>
      </div>

      {showBlockBanner && (
        <MessageBar intent={isHardBlock ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <strong>
              {normalizedMergeState === 'DIRTY' ? 'Merge conflict:' : 'Blocked reason:'}
            </strong>{' '}
            {blockReasons.join(' · ')}
          </MessageBarBody>
        </MessageBar>
      )}

      {pr.linkedIssues && pr.linkedIssues.length > 0 && (
        <div className={styles.issuesRow}>
          <TicketDiagonal16Regular
            style={{ color: tokens.colorNeutralForeground2, flexShrink: 0 }}
            aria-hidden="true"
          />
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            Linked Issues:
          </Text>
          {pr.linkedIssues.map((issue) => (
            <LinkedIssuePill key={issue.number} issue={issue} className={styles.issuePillLink} />
          ))}
        </div>
      )}

      <div className={styles.prMetaRow}>
        <span className={`${styles.monoPill} mono`} title={pr.branch}>
          <BranchFork16Regular style={{ flexShrink: 0 }} aria-hidden="true" />
          <span>{pr.branch}</span>
        </span>

        {!isMerged && (
          <>
            <CheckBadge label="CI" status={pr.ciStatus} />
            <CheckBadge label="Sonar" status={pr.sonarStatus} />
          </>
        )}

        {pr.projectDisplayName && (
          <ContextChip appearance="tint" title={`Project: ${pr.projectDisplayName}`}>
            {pr.projectDisplayName}
          </ContextChip>
        )}

        {pr.projectStatus && <ContextChip appearance="tint">Kanban: {pr.projectStatus}</ContextChip>}

        <Text
          size={200}
          className="tabular"
          style={{ color: tokens.colorNeutralForeground2 }}
          title={formatAbsoluteEn(timeStamp)}
        >
          {isMerged ? 'Merged' : 'Updated'} {formatRelativeTimeEn(timeStamp, nowMs)}
        </Text>
      </div>

      <MergeGatesStrip pr={pr} isMerged={isMerged} styles={styles} />

      <LockedAreasRow
        lockedAreas={pr.lockedAreas}
        riskClass={pr.riskClass}
        isDark={isDark}
        styles={styles}
      />

      <AgentRoundTable
        centerLabel={`#${pr.number}`}
        centerSub={`${pr.linkedIssues?.[0] ? `Issue #${pr.linkedIssues[0].number} · ` : ''}Class ${pr.riskClass}`}
        centerStatus={
          isMerged
            ? 'Merged'
            : pr.autoMergeEnabled
              ? 'Auto-Merge'
              : normalizedMergeState === 'CLEAN'
                ? 'CLEAN'
                : pr.stateLabel
        }
        centerTone={
          isMerged || normalizedMergeState === 'CLEAN'
            ? ('green' as AccentTone)
            : normalizedMergeState === 'DIRTY' || normalizedMergeState === 'BLOCKED'
              ? ('red' as AccentTone)
              : normalizedMergeState === 'BEHIND' ||
                  normalizedMergeState === 'UNSTABLE' ||
                  pr.isDraft
                ? ('gold' as AccentTone)
                : ('neutral' as AccentTone)
        }
        isTerminal={isMerged}
        participants={pr.participants}
        monitors={monitors}
        isDark={isDark}
      />
    </div>
  );
}
