import {
  Badge,
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  tokens
} from '@fluentui/react-components';
import {
  BranchFork16Regular,
  Checkmark16Regular,
  Clock16Regular,
  Dismiss16Regular,
  LockClosed16Regular,
  Open16Regular,
  TicketDiagonal16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { getStatusStyles, type AccentTone } from '../theme/mobaFluentTheme';
import type {
  ActiveIssueInfo,
  MonitorInfo,
  SourceHealth,
  WorkflowRunInfo
} from '../types/dashboard';
import { AgentRoundTable } from './AgentRoundTable';
import { LiveSubAgentsStrip } from './LiveSubAgentsStrip';
import { IssueReviewFindingsBlock } from './ReviewFindingsDrawer';
import {
  isSafeHttpUrl,
  KanbanStatusBadge,
  LinkedIssuePill,
  LinkedPullRequestPill,
  normalizeIssueParticipants,
  PriorityBadge,
  RiskClassBadge,
  sanitizeKanbanWriterText
} from './PipelineBadgesAndPills';
import type { PipelineCardStyles } from './pipelineCardStyles';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

export function KanbanItemRow({
  issue,
  monitors,
  nowMs,
  isDark,
  styles
}: {
  issue: ActiveIssueInfo;
  monitors?: readonly MonitorInfo[];
  nowMs: number;
  isDark: boolean;
  styles: PipelineCardStyles;
}) {
  const isPr = issue.itemKind?.toLowerCase() === 'pullrequest';
  const isClosed = ['CLOSED', 'MERGED'].includes(issue.gitHubState.toUpperCase());
  const normalizedParticipants = normalizeIssueParticipants(issue.participants);
  const dangerStyles = getStatusStyles('danger', isDark);

  return (
    <div className={styles.prRow}>
      <div className={styles.prTop}>
        <div className={styles.prTitleWrap}>
          <Badge
            appearance={isPr ? 'tint' : 'outline'}
            color="subtle"
            shape="rounded"
            size="small"
          >
            {isPr ? 'PR' : 'Issue'}
          </Badge>
          {issue.projectDisplayName && (
            <ContextChip
              appearance="tint"
              size="small"
              title={`Project: ${issue.projectDisplayName}`}
            >
              {issue.projectDisplayName}
            </ContextChip>
          )}
          <Link
            href={issue.url}
            target="_blank"
            rel="noreferrer"
            className="mono"
            title={`Open ${isPr ? 'PR' : 'Issue'} #${issue.number} on GitHub`}
            style={{
              display: 'inline-flex',
              alignItems: 'center',
              gap: 4,
              fontWeight: tokens.fontWeightSemibold,
              flexShrink: 0
            }}
          >
            #{issue.number} <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
          </Link>
          <Text weight="semibold">{issue.title}</Text>
        </div>

        <div className={styles.prMetaRow}>
          <KanbanStatusBadge status={issue.kanbanStatus} />
          {issue.priority && <PriorityBadge priority={issue.priority} />}
          {issue.riskClass && <RiskClassBadge riskClass={issue.riskClass} />}
        </div>
      </div>

      {issue.boardDriftReason && (
        <MessageBar intent={isClosed ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <strong>Board drift:</strong> {issue.boardDriftReason}
          </MessageBarBody>
        </MessageBar>
      )}

      {issue.linkedIssues && issue.linkedIssues.length > 0 && (
        <div className={styles.issuesRow}>
          <TicketDiagonal16Regular
            style={{ color: tokens.colorNeutralForeground2, flexShrink: 0 }}
            aria-hidden="true"
          />
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            Linked Issues:
          </Text>
          {issue.linkedIssues.map((linked) => (
            <LinkedIssuePill key={linked.number} issue={linked} className={styles.issuePillLink} />
          ))}
        </div>
      )}

      {issue.linkedPullRequests.length > 0 && (
        <div className={styles.issuesRow}>
          <BranchFork16Regular
            style={{ color: tokens.colorNeutralForeground2, flexShrink: 0 }}
            aria-hidden="true"
          />
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            Linked PRs:
          </Text>
          {issue.linkedPullRequests.map((prRef) => (
            <LinkedPullRequestPill
              key={prRef.number}
              prRef={prRef}
              className={styles.issuePillLink}
            />
          ))}
        </div>
      )}

      <div className={styles.prMetaRow} style={{ width: '100%' }}>
        {issue.area && (
          <Badge appearance="tint" color="subtle" shape="rounded">
            {issue.area}
          </Badge>
        )}
        {issue.issueType && (
          <Badge appearance="tint" color="subtle" shape="rounded">
            {issue.issueType}
          </Badge>
        )}
        {normalizedParticipants.length === 0 && issue.writer && (
          <span className={`${styles.monoPill} mono`}>
            Writer: {sanitizeKanbanWriterText(issue.writer)}
          </span>
        )}
        {issue.lockedAreas.length > 0 && (
          <>
            <span
              title="Locked Areas"
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                color: tokens.colorNeutralForeground2
              }}
            >
              <LockClosed16Regular style={{ width: 14, height: 14 }} aria-hidden="true" />
            </span>
            {issue.lockedAreas.map((area) => (
              <span
                key={area}
                className={`${styles.monoPill} mono`}
                style={
                  issue.riskClass === 'H'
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
          </>
        )}
        {isClosed && (
          <Badge appearance="tint" color="danger" shape="rounded">
            Closed
          </Badge>
        )}
        <Text
          size={200}
          className="tabular"
          style={{ color: tokens.colorNeutralForeground2, marginLeft: 'auto' }}
          title={formatAbsoluteEn(issue.updatedAtUtc)}
        >
          Updated {formatRelativeTimeEn(issue.updatedAtUtc, nowMs)}
        </Text>
      </div>

      {!isClosed && issue.activeSubAgents && issue.activeSubAgents.length > 0 && (
        <LiveSubAgentsStrip subAgents={issue.activeSubAgents} isDark={isDark} />
      )}

      {issue.reviewFindings && issue.reviewFindings.totalCount > 0 && (
        <IssueReviewFindingsBlock summary={issue.reviewFindings} isDark={isDark} />
      )}

      <AgentRoundTable
        centerLabel={`${isPr ? 'PR' : 'Issue'} #${issue.number}`}
        centerSub={
          issue.riskClass
            ? `Class ${issue.riskClass}`
            : (issue.area ?? (isPr ? 'Pull Request' : 'GitHub Issue'))
        }
        centerStatus={issue.kanbanStatus}
        centerTone={
          issue.gitHubState.toUpperCase() === 'CLOSED'
            ? ('red' as AccentTone)
            : issue.kanbanStatus.toLowerCase() === 'ready'
              ? ('green' as AccentTone)
              : issue.kanbanStatus.toLowerCase() === 'in progress'
                ? ('gold' as AccentTone)
                : ('neutral' as AccentTone)
        }
        isTerminal={isClosed}
        participants={normalizedParticipants}
        activeSubAgents={issue.activeSubAgents}
        monitors={monitors}
        isDark={isDark}
      />
    </div>
  );
}

function isActiveWorkflowStatus(status: string): boolean {
  const normalized = status.trim().toLowerCase();
  return (
    normalized === 'in_progress' ||
    normalized === 'queued' ||
    normalized === 'waiting' ||
    normalized === 'requested' ||
    normalized === 'pending'
  );
}

function WorkflowRunStatusIndicator({
  status,
  conclusion,
  isDark
}: {
  status: string;
  conclusion?: string | null;
  isDark: boolean;
}) {
  if (isActiveWorkflowStatus(status)) {
    const warnColors = getStatusStyles('warn', isDark);
    return (
      <span
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          gap: '5px',
          fontSize: tokens.fontSizeBase200,
          fontWeight: tokens.fontWeightSemibold,
          color: warnColors.fg
        }}
      >
        <span className="pulse-dot" style={{ backgroundColor: warnColors.solid }} aria-hidden="true" />
        <span>{status.replace(/_/g, ' ')}</span>
      </span>
    );
  }

  const normalizedConclusion = (conclusion ?? '').trim().toLowerCase();
  if (normalizedConclusion === 'success') {
    return (
      <StatusBadge tone="ok" icon={<Checkmark16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />}>
        pass
      </StatusBadge>
    );
  }

  if (normalizedConclusion === 'failure' || normalizedConclusion === 'timed_out') {
    return (
      <StatusBadge tone="danger" icon={<Dismiss16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />}>
        {normalizedConclusion.replace(/_/g, ' ')}
      </StatusBadge>
    );
  }

  return <StatusBadge tone="neutral">{normalizedConclusion || status}</StatusBadge>;
}

export function WorkflowRunsStrip({
  runs,
  runsSource,
  nowMs,
  isDark,
  styles
}: {
  runs: WorkflowRunInfo[];
  runsSource?: SourceHealth | null;
  nowMs: number;
  isDark: boolean;
  styles: PipelineCardStyles;
}) {
  const activeCount = runs.filter((r) => isActiveWorkflowStatus(r.status)).length;
  const visibleRuns = runs.slice(0, 8);
  const hiddenCount = Math.max(0, runs.length - visibleRuns.length);
  const uniqueRepos = new Set(runs.map((r) => r.repository)).size;
  const isStaleRuns = Boolean(runsSource?.fromCache || runsSource?.status === 'degraded');

  return (
    <section className={styles.workflowRunsStrip} aria-label="Running and Recent CI Pipelines">
      <div className={styles.workflowRunsHeader}>
        <div className={styles.titleGroup}>
          <Clock16Regular aria-hidden="true" />
          <Text size={200} weight="semibold">
            CI Pipelines ({uniqueRepos} {uniqueRepos === 1 ? 'Repo' : 'Repos'})
          </Text>
          {activeCount > 0 ? (
            <StatusBadge tone="warn" className="tabular">
              {activeCount} running
            </StatusBadge>
          ) : (
            <StatusBadge tone="ok" className="tabular">
              idle
            </StatusBadge>
          )}
          {isStaleRuns && (
            <StatusBadge tone="warn" className="tabular">
              cached
            </StatusBadge>
          )}
          {hiddenCount > 0 && (
            <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
              +{hiddenCount} more
            </Badge>
          )}
        </div>
        <Text
          size={100}
          style={{ color: tokens.colorNeutralForeground2 }}
          title={runsSource?.notice ?? undefined}
        >
          {isStaleRuns && runsSource?.updatedAtUtc
            ? `Cached GitHub Actions (${formatRelativeTimeEn(runsSource.updatedAtUtc, nowMs)})`
            : 'Live GitHub Actions'}
        </Text>
      </div>

      <div className={styles.workflowRunsList}>
        {visibleRuns.map((run, index) => {
          const shortRepo = run.repository.split('/').pop() ?? run.repository;
          return (
            <div
              key={`${run.workspaceId ?? 'default'}-${run.repository}-${run.databaseId || `idx-${index}`}`}
              className={styles.workflowRunRow}
            >
              <div className={styles.workflowRunLeft}>
                <ContextChip appearance="tint" title={run.repository}>
                  {run.projectDisplayName ?? shortRepo}
                </ContextChip>
                <WorkflowRunStatusIndicator
                  status={run.status}
                  conclusion={run.conclusion}
                  isDark={isDark}
                />
                {isSafeHttpUrl(run.url) ? (
                  <Link
                    href={run.url}
                    target="_blank"
                    rel="noreferrer"
                    className={styles.workflowRunTitle}
                    title={`${run.workflowName}: ${run.displayTitle}`}
                  >
                    <span style={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>
                      <strong>{run.workflowName}</strong> · {run.displayTitle}
                    </span>
                    <Open16Regular style={{ width: 12, height: 12, flexShrink: 0 }} aria-hidden="true" />
                  </Link>
                ) : (
                  <span className={styles.workflowRunTitle} title={`${run.workflowName}: ${run.displayTitle}`}>
                    <strong>{run.workflowName}</strong> · {run.displayTitle}
                  </span>
                )}
              </div>

              <div className={styles.kanbanCountsGroup}>
                <span className={`${styles.monoPill} mono`} title={`Branch: ${run.headBranch}`}>
                  <BranchFork16Regular style={{ flexShrink: 0 }} aria-hidden="true" />
                  <span>{run.headBranch}</span>
                </span>
                <Text
                  size={200}
                  className="tabular"
                  style={{ color: tokens.colorNeutralForeground2 }}
                  title={formatAbsoluteEn(run.updatedAtUtc)}
                >
                  {formatRelativeTimeEn(run.updatedAtUtc, nowMs)}
                </Text>
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}
