import {
  Badge,
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  BranchFork16Regular,
  Open16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import { getStatusStyles, type AccentTone } from '../theme/mobaFluentTheme';
import type { ActiveIssueInfo, MonitorInfo, PullRequestInfo } from '../types/dashboard';
import { AgentRoundTable } from './AgentRoundTable';
import {
  CheckBadge,
  KanbanStatusBadge,
  LinkedPullRequestPill,
  PriorityBadge,
  RiskClassBadge,
  isSafeHttpUrl,
  normalizeIssueParticipants,
  sanitizeKanbanWriterText
} from './PipelineBadgesAndPills';
import { IssueReviewFindingsBlock } from './ReviewFindingsDrawer';
import { ModelBadge } from './RoleAndModelIcons';
import type { PipelineCardStyles } from './pipelineCardStyles';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

const useRowStyles = makeStyles({
  row: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '9px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  mainLine: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  titleGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '7px',
    minWidth: 0,
    flex: '1 1 360px'
  },
  issueTitle: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    wordBreak: 'break-word'
  },
  metaRight: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px',
    flexShrink: 0
  },
  agentLine: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  agentChips: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px',
    minWidth: 0,
    flex: '1 1 320px'
  },
  livePill: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    padding: '2px 8px',
    borderRadius: tokens.borderRadiusMedium,
    border: '1px solid',
    backgroundColor: tokens.colorNeutralBackground1,
    fontSize: tokens.fontSizeBase200
  },
  assignedPill: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
    padding: '2px 8px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px dashed ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  agentName: {
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase200,
    maxWidth: '180px',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  roleLabel: {
    color: tokens.colorNeutralForeground2,
    fontSize: tokens.fontSizeBase200,
    maxWidth: '240px',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap'
  },
  shortId: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase100
  },
  ciRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  }
});

export function LiveActiveIssueRow({
  issue,
  pullRequestsByKey,
  monitors,
  showRoundTable = false,
  nowMs,
  isDark,
  pipelineStyles
}: {
  issue: ActiveIssueInfo;
  pullRequestsByKey: ReadonlyMap<string, PullRequestInfo>;
  monitors?: readonly MonitorInfo[];
  showRoundTable?: boolean;
  nowMs: number;
  isDark: boolean;
  pipelineStyles: PipelineCardStyles;
}) {
  const styles = useRowStyles();
  const isPr = issue.itemKind?.toLowerCase() === 'pullrequest';
  const isClosed = ['CLOSED', 'MERGED'].includes(issue.gitHubState.toUpperCase());
  const normalizedParticipants = normalizeIssueParticipants(issue.participants);
  const liveSubAgents = !isClosed ? (issue.activeSubAgents ?? []) : [];
  const showWriterFallback =
    normalizedParticipants.length === 0 && liveSubAgents.length === 0 && Boolean(issue.writer);
  const showAgentChipsLine = !showRoundTable;
  const okColors = getStatusStyles('ok', isDark);

  const issuePrKey = `${(issue.workspaceId ?? 'default').toLowerCase()}|${issue.number}`;
  const selfPr = isPr ? pullRequestsByKey.get(issuePrKey) : undefined;

  return (
    <li className={styles.row}>
      <div className={styles.mainLine}>
        <div className={styles.titleGroup}>
          {issue.projectDisplayName && (
            <ContextChip appearance="tint" size="small">
              {issue.projectDisplayName}
            </ContextChip>
          )}
          {isSafeHttpUrl(issue.url) ? (
            <Link
              href={issue.url}
              target="_blank"
              rel="noreferrer"
              className="mono"
              title={`Open ${isPr ? 'PR' : 'Issue'} #${issue.number} on GitHub`}
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                gap: 3,
                fontWeight: tokens.fontWeightSemibold,
                flexShrink: 0
              }}
            >
              {isPr ? `PR #${issue.number}` : `#${issue.number}`}
              <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
            </Link>
          ) : (
            <span className="mono" style={{ fontWeight: tokens.fontWeightSemibold }}>
              {isPr ? `PR #${issue.number}` : `#${issue.number}`}
            </span>
          )}
          <Text className={styles.issueTitle}>{issue.title}</Text>
        </div>

        <div className={styles.metaRight}>
          <KanbanStatusBadge status={issue.kanbanStatus} />
          {issue.priority && <PriorityBadge priority={issue.priority} />}
          {issue.riskClass && <RiskClassBadge riskClass={issue.riskClass} />}
          {isClosed && (
            <Badge appearance="tint" color="danger" shape="rounded" size="small">
              Closed
            </Badge>
          )}
          <Text
            size={200}
            className="tabular"
            style={{ color: tokens.colorNeutralForeground2 }}
            title={formatAbsoluteEn(issue.updatedAtUtc)}
          >
            {formatRelativeTimeEn(issue.updatedAtUtc, nowMs)}
          </Text>
        </div>
      </div>

      {issue.boardDriftReason && (
        <MessageBar intent={isClosed ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <strong>Board drift:</strong> {issue.boardDriftReason}
          </MessageBarBody>
        </MessageBar>
      )}

      {(showAgentChipsLine || showWriterFallback || selfPr || issue.linkedPullRequests.length > 0) && (
        <div className={styles.agentLine}>
          {(showAgentChipsLine || showWriterFallback) && (
            <div className={styles.agentChips}>
              {!showRoundTable && liveSubAgents.length > 0 ? (
                liveSubAgents.map((sub) => {
                  const statusLabel = (sub.status || 'Active').trim();
                  const isRecent = statusLabel.toLowerCase() === 'recent';
                  return (
                    <span
                      key={sub.conversationId}
                      className={styles.livePill}
                      style={{
                        borderColor: isRecent ? tokens.colorNeutralStroke1 : okColors.border
                      }}
                      title={`${sub.profile} · ${sub.model} · ${statusLabel} · ${sub.role} (${sub.evidenceSource})`}
                    >
                      {!isRecent && (
                        <span
                          className="pulse-dot"
                          style={{ backgroundColor: okColors.solid }}
                          aria-hidden="true"
                        />
                      )}
                      <StatusBadge tone={isRecent ? 'neutral' : 'ok'} size="small">
                        {statusLabel}
                      </StatusBadge>
                      <ModelBadge model={sub.model} isDark={isDark} />
                      {sub.role && sub.role !== 'Subagent' && (
                        <span className={styles.roleLabel}>{sub.role}</span>
                      )}
                      <span className={`${styles.shortId} mono`}>{sub.shortId}</span>
                    </span>
                  );
                })
              ) : !showRoundTable && normalizedParticipants.length > 0 ? (
                normalizedParticipants.map((p, idx) => {
                  const showAgentName =
                    Boolean(p.agent) && p.agent.trim().toLowerCase() !== p.role.trim().toLowerCase();
                  return (
                    <span
                      key={`${p.agent}-${p.role}-${idx}`}
                      className={styles.assignedPill}
                      title={`Assigned: ${p.agent} · ${p.role} · ${p.model} (${p.evidenceSource})`}
                    >
                      <Badge appearance="outline" color="subtle" shape="rounded" size="small">
                        Assigned
                      </Badge>
                      <ModelBadge model={p.model} isDark={isDark} />
                      {showAgentName && <span className={styles.agentName}>{p.agent}</span>}
                      {p.role && <span className={styles.roleLabel}>{p.role}</span>}
                    </span>
                  );
                })
              ) : issue.writer ? (
                <span className={styles.assignedPill}>
                  <Badge appearance="outline" color="subtle" shape="rounded" size="small">
                    Assigned
                  </Badge>
                  <span>{sanitizeKanbanWriterText(issue.writer)}</span>
                </span>
              ) : !showRoundTable ? (
                <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
                  Unassigned
                </Text>
              ) : null}
            </div>
          )}

          {(selfPr || issue.linkedPullRequests.length > 0) && (
            <div className={styles.ciRow}>
              {selfPr && (
                <>
                  <CheckBadge label="CI" status={selfPr.ciStatus} />
                  {selfPr.sonarStatus !== 'none' && (
                    <CheckBadge label="Sonar" status={selfPr.sonarStatus} />
                  )}
                </>
              )}
              {issue.linkedPullRequests.map((prRef) => {
                const matchedPr = pullRequestsByKey.get(
                  `${(issue.workspaceId ?? 'default').toLowerCase()}|${prRef.number}`
                );
                return (
                  <span key={prRef.number} className={styles.ciRow}>
                    <BranchFork16Regular
                      style={{ width: 13, height: 13, color: tokens.colorNeutralForeground3 }}
                      aria-hidden="true"
                    />
                    <LinkedPullRequestPill prRef={prRef} className={pipelineStyles.issuePillLink} />
                    {matchedPr && <CheckBadge label="CI" status={matchedPr.ciStatus} />}
                  </span>
                );
              })}
            </div>
          )}
        </div>
      )}

      {showRoundTable && (
        <AgentRoundTable
          centerLabel={`${isPr ? 'PR' : 'Issue'} #${issue.number}`}
          centerSub={
            issue.riskClass
              ? `Class ${issue.riskClass}`
              : (issue.area ?? (isPr ? 'Pull Request' : 'GitHub Issue'))
          }
          centerStatus={issue.kanbanStatus}
          centerTone={
            isClosed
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
      )}

      {issue.reviewFindings && issue.reviewFindings.totalCount > 0 && (
        <IssueReviewFindingsBlock summary={issue.reviewFindings} isDark={isDark} />
      )}
    </li>
  );
}
