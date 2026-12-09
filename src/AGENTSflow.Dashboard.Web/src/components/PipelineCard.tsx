import { useState } from 'react';
import {
  Badge,
  Card,
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  ToggleButton,
  tokens
} from '@fluentui/react-components';
import {
  BranchRequest20Regular,
  CheckmarkCircle16Regular,
  Open16Regular,
  WifiOff20Regular
} from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../api/dashboardClient';
import { getStatusStyles, type StatusKey } from '../theme/mobaFluentTheme';
import type {
  ActiveIssueInfo,
  IssueReviewFindingsSummary,
  MonitorInfo,
  PipelineResponse
} from '../types/dashboard';
import { MultiModelReviewSummaryStrip } from './MultiModelReviewSummaryStrip';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { usePipelineStyles } from './pipelineCardStyles';
import {
  KanbanItemRow,
  WorkflowRunsStrip
} from './PipelineKanbanAndWorkflowSections';
import { PullRequestRow } from './PipelinePullRequestRow';
import { IssueReviewFindingsBlock } from './ReviewFindingsDrawer';
import { ContextChip } from './shared/ContextChip';
import type { ProjectScopeInfo } from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';

interface PipelineCardProps {
  pipeline: PipelineResponse;
  monitors?: readonly MonitorInfo[];
  nowMs: number;
  isDark: boolean;
  scope?: ProjectScopeInfo;
}

type PipelineViewMode = 'open' | 'issues' | 'reviewed';

interface KanbanColumnGroup {
  key: 'active' | 'other';
  label: string;
  tone: StatusKey;
  subtitle: string;
  items: ActiveIssueInfo[];
}

export function PipelineCard({ pipeline, monitors, nowMs, isDark, scope }: PipelineCardProps) {
  const styles = usePipelineStyles();
  const [viewMode, setViewMode] = useState<PipelineViewMode>('issues');

  const allKanbanItems = pipeline.activeIssues ?? [];
  const inReviewItems = allKanbanItems.filter((i) => i.kanbanStatus.toLowerCase() === 'in review');
  const inProgressItems = allKanbanItems.filter((i) => i.kanbanStatus.toLowerCase() === 'in progress');
  const activeWorkItems = [...inProgressItems, ...inReviewItems];
  const fallbackItems = allKanbanItems.filter(
    (i) => !['in review', 'in progress', 'ready'].includes(i.kanbanStatus.toLowerCase())
  );
  const visibleKanbanItems = [...activeWorkItems, ...fallbackItems];

  const columnGroups: KanbanColumnGroup[] = (
    [
      {
        key: 'active' as const,
        label: 'In progress & In review',
        tone: 'warn' as StatusKey,
        subtitle: 'Active implementation, automated gates & pending reviews',
        items: activeWorkItems
      },
      ...(fallbackItems.length > 0
        ? [
            {
              key: 'other' as const,
              label: 'Via Open PR',
              tone: 'neutral' as StatusKey,
              subtitle: 'Tracked via open pull request',
              items: fallbackItems
            }
          ]
        : [])
    ] satisfies KanbanColumnGroup[]
  ).filter((g) => g.items.length > 0);

  const noOpenPrsText =
    scope && scope.id !== 'all'
      ? `No open PRs in ${scope.label}`
      : 'No open PRs across monitored projects';
  const projectBoards = (pipeline.projectBoards ?? []).filter(
    (b) => b.available && isSafeHttpUrl(b.url)
  );
  const activePrList = pipeline.pullRequests;
  const hasPullRequests = activePrList.length > 0;
  const reviewedIssues = pipeline.reviewedIssues ?? [];
  const hasReviewedIssues = reviewedIssues.length > 0;
  const effectiveViewMode: PipelineViewMode =
    viewMode === 'open' && !hasPullRequests
      ? 'issues'
      : viewMode === 'reviewed' && !hasReviewedIssues
        ? 'issues'
        : viewMode;

  return (
    <Card className={styles.card} appearance="filled" aria-label="Task and CI Pipeline">
      <div className={styles.header}>
        <div className={styles.titleGroup}>
          <BranchRequest20Regular aria-hidden="true" />
          <h2 className={styles.title}>Task &amp; CI Pipeline</h2>
          {scope?.id === 'all' ? (
            <ContextChip>Scope: {scope.label}</ContextChip>
          ) : (
            <ContextChip mono>Repository: {pipeline.repository}</ContextChip>
          )}
        </div>

        {hasPullRequests || hasReviewedIssues ? (
          <div className={styles.filterGroup} role="group" aria-label="Filter pipeline view">
            <ToggleButton
              size="small"
              appearance={effectiveViewMode === 'issues' ? 'primary' : 'subtle'}
              checked={effectiveViewMode === 'issues'}
              onClick={() => setViewMode('issues')}
            >
              <span className="tabular">Open Issues ({visibleKanbanItems.length})</span>
            </ToggleButton>
            {hasReviewedIssues && (
              <ToggleButton
                size="small"
                appearance={effectiveViewMode === 'reviewed' ? 'primary' : 'subtle'}
                checked={effectiveViewMode === 'reviewed'}
                onClick={() => setViewMode('reviewed')}
              >
                <span className="tabular">Reviewed ({reviewedIssues.length})</span>
              </ToggleButton>
            )}
            {hasPullRequests && (
              <ToggleButton
                size="small"
                appearance={effectiveViewMode === 'open' ? 'primary' : 'subtle'}
                checked={effectiveViewMode === 'open'}
                onClick={() => setViewMode('open')}
              >
                <span className="tabular">Open PRs ({activePrList.length})</span>
              </ToggleButton>
            )}
          </div>
        ) : (
          <Badge appearance="tint" color="subtle" shape="rounded" className="tabular">
            Open Issues ({visibleKanbanItems.length})
          </Badge>
        )}
      </div>

      {pipeline.source.status === 'degraded' && (
        <MessageBar intent="warning">
          <MessageBarBody>
            {pipeline.source.notice ?? 'GitHub unreachable — showing last cached snapshot.'}{' '}
            <span className="tabular">({formatRelativeTimeEn(pipeline.source.updatedAtUtc, nowMs)})</span>
          </MessageBarBody>
        </MessageBar>
      )}

      {pipeline.source.status === 'unavailable' && (
        <div className={styles.emptyState}>
          <WifiOff20Regular aria-hidden="true" />
          <Text weight="semibold">GitHub Unreachable</Text>
          <Text size={200}>{pipeline.source.notice ?? 'Unable to load PR data right now.'}</Text>
        </div>
      )}

      {!pipeline.projectBoardAvailable && pipeline.projectBoardNotice && (
        <MessageBar intent="info">
          <MessageBarBody>{pipeline.projectBoardNotice}</MessageBarBody>
        </MessageBar>
      )}

      {(pipeline.workflowRuns?.length ?? 0) > 0 && (
        <WorkflowRunsStrip
          runs={pipeline.workflowRuns!}
          runsSource={pipeline.workflowRunsSource}
          nowMs={nowMs}
          isDark={isDark}
          styles={styles}
        />
      )}

      {pipeline.reviewFindingsSummary && pipeline.reviewFindingsSummary.totalFindings > 0 && (
        <MultiModelReviewSummaryStrip summary={pipeline.reviewFindingsSummary} isDark={isDark} />
      )}

      {pipeline.source.status !== 'unavailable' &&
        effectiveViewMode === 'open' &&
        activePrList.length === 0 && (
          <div className={styles.emptyState}>
            <CheckmarkCircle16Regular style={{ width: 22, height: 22 }} aria-hidden="true" />
            <Text weight="semibold">{noOpenPrsText}</Text>
            <Text size={200}>All changes are currently integrated on main.</Text>
          </div>
        )}

      {effectiveViewMode === 'open' && activePrList.length > 0 && (
        <div className={styles.prList}>
          {activePrList.map((pr) => (
            <PullRequestRow
              key={`${pr.workspaceId ?? 'default'}-${pr.state}-${pr.number}`}
              pr={pr}
              monitors={monitors}
              nowMs={nowMs}
              isDark={isDark}
              styles={styles}
            />
          ))}
        </div>
      )}

      {effectiveViewMode === 'reviewed' && reviewedIssues.length > 0 && (
        <div className={styles.prList} aria-label="Reviewed issues with cross-family findings">
          {reviewedIssues.map((summary) => (
            <ReviewedIssueRow
              key={`${summary.repo}-${summary.issueNumber}`}
              summary={summary}
              isDark={isDark}
              styles={styles}
            />
          ))}
        </div>
      )}

      {pipeline.source.status !== 'unavailable' && effectiveViewMode === 'issues' && (
        <>
          <div className={styles.kanbanSummaryStrip}>
            <div className={styles.kanbanCountsGroup} role="group" aria-label="Active Kanban work">
              <StatusBadge tone={activeWorkItems.length > 0 ? 'warn' : 'neutral'} className="tabular">
                In progress &amp; In review: {activeWorkItems.length}
              </StatusBadge>
            </div>

            {projectBoards.length > 0 ? (
              <div className={styles.boardLinks}>
                {projectBoards.map((board) => (
                  <Link
                    key={board.workspaceId}
                    href={board.url}
                    target="_blank"
                    rel="noreferrer"
                    style={{
                      display: 'inline-flex',
                      alignItems: 'center',
                      gap: 4,
                      fontSize: tokens.fontSizeBase200,
                      fontWeight: tokens.fontWeightSemibold
                    }}
                  >
                    {projectBoards.length === 1 ? 'Project Board' : `${board.displayName} Kanban`}{' '}
                    <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                  </Link>
                ))}
              </div>
            ) : (
              pipeline.projectBoardUrl && (
                <Link
                  href={pipeline.projectBoardUrl}
                  target="_blank"
                  rel="noreferrer"
                  style={{
                    display: 'inline-flex',
                    alignItems: 'center',
                    gap: 4,
                    fontSize: tokens.fontSizeBase200,
                    fontWeight: tokens.fontWeightSemibold
                  }}
                >
                  Open GitHub Kanban{' '}
                  <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                </Link>
              )
            )}
          </div>

          {activeWorkItems.length > 0 && (
            <div
              className={styles.stageBarTrack}
              role="img"
              aria-label={`Active workflow distribution: In progress ${inProgressItems.length}, In review ${inReviewItems.length}`}
            >
              {inProgressItems.length > 0 && (
                <div
                  style={{
                    flexGrow: inProgressItems.length,
                    backgroundColor: getStatusStyles('warn', isDark).solid
                  }}
                />
              )}
              {inReviewItems.length > 0 && (
                <div
                  style={{
                    flexGrow: inReviewItems.length,
                    backgroundColor: getStatusStyles('neutral', isDark).solid
                  }}
                />
              )}
            </div>
          )}

          {visibleKanbanItems.length === 0 ? (
            <div className={styles.emptyState}>
              <CheckmarkCircle16Regular style={{ width: 22, height: 22 }} aria-hidden="true" />
              <Text weight="semibold">No active issues (In progress / In review)</Text>
              <Text size={200}>
                Issues in In progress or In review appear here 1:1 with GitHub Kanban. Ready items stay in GitHub.
              </Text>
            </div>
          ) : (
            columnGroups.map((group) => (
              <div key={group.label}>
                <div
                  className={styles.kanbanGroupHeader}
                  style={{
                    borderLeft: `3px solid ${getStatusStyles(group.tone, isDark).solid}`
                  }}
                >
                  <div className={styles.kanbanGroupLeft}>
                    <span className={styles.kanbanGroupTitle}>
                      {group.label} ({group.items.length})
                    </span>
                    <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                      {group.subtitle}
                    </Text>
                  </div>
                </div>
                <div className={styles.prList}>
                  {group.items.map((item) => (
                    <KanbanItemRow
                      key={`${item.workspaceId ?? 'default'}-${item.itemKind ?? 'Issue'}-${item.number}`}
                      issue={item}
                      monitors={monitors}
                      nowMs={nowMs}
                      isDark={isDark}
                      styles={styles}
                    />
                  ))}
                </div>
              </div>
            ))
          )}
        </>
      )}
    </Card>
  );
}

function ReviewedIssueRow({
  summary,
  isDark,
  styles
}: {
  summary: IssueReviewFindingsSummary;
  isDark: boolean;
  styles: ReturnType<typeof usePipelineStyles>;
}) {
  const repoShort = summary.repo.split('/').pop() ?? summary.repo;
  const safeIssueUrl = `https://github.com/${summary.repo}/issues/${summary.issueNumber}`;
  return (
    <div className={styles.prRow}>
      <div className={styles.prTop}>
        <div className={styles.prTitleWrap}>
          <ContextChip appearance="tint" size="small">
            {repoShort}
          </ContextChip>
          {isSafeHttpUrl(safeIssueUrl) ? (
            <Link
              href={safeIssueUrl}
              target="_blank"
              rel="noreferrer"
              className="mono"
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                gap: 4,
                fontWeight: tokens.fontWeightSemibold,
                flexShrink: 0
              }}
            >
              #{summary.issueNumber} <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
            </Link>
          ) : (
            <span className="mono" style={{ fontWeight: tokens.fontWeightSemibold }}>
              #{summary.issueNumber}
            </span>
          )}
          <Text weight="semibold">{summary.issueTitle ?? `Issue #${summary.issueNumber}`}</Text>
        </div>
      </div>
      <IssueReviewFindingsBlock summary={summary} isDark={isDark} defaultExpanded />
    </div>
  );
}
