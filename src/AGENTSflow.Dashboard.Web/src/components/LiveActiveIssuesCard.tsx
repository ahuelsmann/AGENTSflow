import { useMemo, useState } from 'react';
import {
  Button,
  Card,
  Link,
  MessageBar,
  MessageBarBody,
  Text,
  ToggleButton,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  BranchRequest20Regular,
  CheckmarkCircle16Regular,
  Clock16Regular,
  Open16Regular,
  WifiOff20Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type {
  ActiveIssueInfo,
  KanbanSyncStatusInfo,
  MonitorInfo,
  PipelineResponse,
  PullRequestInfo,
  WorkspaceOptionInfo,
  WorkspaceScope
} from '../types/dashboard';
import { KanbanDriftBanner } from './KanbanDriftBanner';
import { LiveActiveIssueRow } from './LiveActiveIssueRow';
import { LiveStoppedRuns } from './LiveStoppedRuns';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { PullRequestRow } from './PipelinePullRequestRow';
import { usePipelineStyles } from './pipelineCardStyles';
import { ContextChip } from './shared/ContextChip';
import {
  PROJECT_SCOPE_OPTIONS,
  buildProjectScopeOptions,
  normalizeWorkspaceScope,
  type ProjectScopeInfo
} from './shared/projectScope';
import { StatusBadge } from './shared/StatusBadge';
import { isRunningWorkflow } from './stoppedRuns';

type IssuesViewMode = 'active' | 'backlog' | 'prs';

const useLocalStyles = makeStyles({
  card: {
    padding: '12px 16px',
    gap: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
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
    gap: '8px'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  controlsRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px'
  },
  filterPills: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '4px'
  },
  list: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  runningCiBar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    padding: '6px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  }
});

function isBacklogStatus(status: string): boolean {
  const lower = status.trim().toLowerCase();
  return lower === 'ready' || lower === 'planned' || lower === 'backlog';
}

function resolveStatusRank(status: string): number {
  const lower = status.trim().toLowerCase();
  if (lower === 'in progress') return 0;
  if (lower === 'in review') return 1;
  return 2;
}

function resolveIssueWorkspace(issue: ActiveIssueInfo): string {
  return normalizeWorkspaceScope(issue.workspaceId) ?? 'default';
}

export function LiveActiveIssuesCard({
  pipeline,
  monitors,
  kanbanSync,
  nowMs,
  isDark,
  scope,
  availableWorkspaces
}: {
  pipeline: PipelineResponse;
  monitors?: readonly MonitorInfo[];
  kanbanSync?: KanbanSyncStatusInfo | null;
  nowMs: number;
  isDark: boolean;
  scope?: ProjectScopeInfo;
  availableWorkspaces?: readonly WorkspaceOptionInfo[] | null;
}) {
  const styles = useLocalStyles();
  const pipelineStyles = usePipelineStyles();
  const [viewMode, setViewMode] = useState<IssuesViewMode>('active');
  const [projectFilter, setProjectFilter] = useState<WorkspaceScope>('all');

  const allIssues = useMemo(() => pipeline.activeIssues ?? [], [pipeline.activeIssues]);
  const activeIssues = useMemo(
    () =>
      allIssues
        .filter((i) => !isBacklogStatus(i.kanbanStatus))
        .sort((a, b) => {
          const rankDiff = resolveStatusRank(a.kanbanStatus) - resolveStatusRank(b.kanbanStatus);
          if (rankDiff !== 0) return rankDiff;
          const aLive = (a.activeSubAgents?.length ?? 0) > 0 ? 0 : 1;
          const bLive = (b.activeSubAgents?.length ?? 0) > 0 ? 0 : 1;
          if (aLive !== bLive) return aLive - bLive;
          return (Date.parse(b.updatedAtUtc) || 0) - (Date.parse(a.updatedAtUtc) || 0);
        }),
    [allIssues]
  );

  const backlogIssues = useMemo(
    () => allIssues.filter((i) => isBacklogStatus(i.kanbanStatus)),
    [allIssues]
  );

  const pullRequests = useMemo(() => pipeline.pullRequests ?? [], [pipeline.pullRequests]);
  const effectiveViewMode: IssuesViewMode =
    viewMode === 'prs' && pullRequests.length === 0 ? 'active' : viewMode;

  const currentIssuePool = effectiveViewMode === 'backlog' ? backlogIssues : activeIssues;

  const projectFilterOptions = useMemo(() => {
    const knownOrder = buildProjectScopeOptions(availableWorkspaces, 'All');
    const seen = new Set(knownOrder.map((o) => o.id));
    for (const issue of allIssues) {
      const ws = normalizeWorkspaceScope(issue.workspaceId);
      if (ws && ws !== 'all' && !seen.has(ws)) {
        seen.add(ws);
        const opt = PROJECT_SCOPE_OPTIONS.find((p) => p.id === ws);
        knownOrder.push({ id: ws, label: issue.projectDisplayName ?? opt?.label ?? ws });
      }
    }
    return knownOrder;
  }, [allIssues, availableWorkspaces]);

  const effectiveProjectFilter: WorkspaceScope =
    scope && scope.id !== 'all' ? scope.id : projectFilter;

  const filteredIssues = useMemo(() => {
    if (effectiveProjectFilter === 'all') return currentIssuePool;
    return currentIssuePool.filter((i) => resolveIssueWorkspace(i) === effectiveProjectFilter);
  }, [currentIssuePool, effectiveProjectFilter]);

  const filteredPrs = useMemo(() => {
    if (effectiveProjectFilter === 'all') return pullRequests;
    return pullRequests.filter(
      (pr) => (normalizeWorkspaceScope(pr.workspaceId) ?? 'default') === effectiveProjectFilter
    );
  }, [pullRequests, effectiveProjectFilter]);

  const pullRequestsByKey = useMemo(() => {
    const map = new Map<string, PullRequestInfo>();
    for (const pr of pullRequests) {
      map.set(`${(pr.workspaceId ?? 'default').toLowerCase()}|${pr.number}`, pr);
    }
    return map;
  }, [pullRequests]);

  const inProgressCount = activeIssues.filter(
    (i) => i.kanbanStatus.trim().toLowerCase() === 'in progress'
  ).length;
  const inReviewCount = activeIssues.filter(
    (i) => i.kanbanStatus.trim().toLowerCase() === 'in review'
  ).length;

  const visibleRuns = (pipeline.workflowRuns ?? []).filter(
    (run) =>
      effectiveProjectFilter === 'all' ||
      (normalizeWorkspaceScope(run.workspaceId) ?? 'default') === effectiveProjectFilter
  );
  const runningWorkflows = visibleRuns.filter(isRunningWorkflow);
  const projectBoards = (pipeline.projectBoards ?? []).filter(
    (b) => b.available && isSafeHttpUrl(b.url)
  );
  const isUnconfiguredSync = Boolean(
    kanbanSync && kanbanSync.ok && kanbanSync.workspaces.length === 0
  );
  const wipWarningCount =
    kanbanSync?.warnings.filter((w) => w.code === 'WIP_LIMIT_EXCEEDED').length ?? 0;
  const syncHasError = Boolean(kanbanSync && !kanbanSync.ok);
  const syncTitle = kanbanSync
    ? isUnconfiguredSync
      ? 'No workspaces with GitHubProjectNumber > 0 configured for Kanban sync'
      : [
          `Last board sync: ${formatAbsoluteEn(kanbanSync.lastSyncAtUtc)}`,
          `Updated: ${kanbanSync.updatedCount}`,
          kanbanSync.addedCount > 0 ? `Added: ${kanbanSync.addedCount}` : null,
          ...kanbanSync.warnings.map((w) => w.message)
        ]
          .filter(Boolean)
          .join(' · ')
    : undefined;

  return (
    <section aria-label="Active Issues">
      <Card className={styles.card} appearance="filled">
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <BranchRequest20Regular aria-hidden="true" />
            <h2 className={styles.title}>Active Issues</h2>
            <StatusBadge tone={inProgressCount > 0 ? 'warn' : 'neutral'} size="small">
              <span className="tabular">{inProgressCount} In Progress</span>
            </StatusBadge>
            <ContextChip appearance="outline" size="small" className="tabular">
              {inReviewCount} In Review
            </ContextChip>
            {kanbanSync && (
              <Text
                size={200}
                className="tabular"
                title={syncTitle}
                style={{
                  color: syncHasError
                    ? tokens.colorPaletteRedForeground1
                    : wipWarningCount > 0
                      ? tokens.colorPaletteDarkOrangeForeground1
                      : tokens.colorNeutralForeground3
                }}
              >
                {isUnconfiguredSync
                  ? 'Board sync: unconfigured'
                  : `Board sync: ${formatRelativeTimeEn(kanbanSync.lastSyncAtUtc, nowMs)}${
                      syncHasError ? ' · Sync error' : wipWarningCount > 0 ? ` · ${wipWarningCount} WIP` : ''
                    }`}
              </Text>
            )}
          </div>

          <div className={pipelineStyles.filterGroup} role="group" aria-label="Filter issues view">
            <ToggleButton
              size="small"
              appearance={effectiveViewMode === 'active' ? 'primary' : 'subtle'}
              checked={effectiveViewMode === 'active'}
              onClick={() => setViewMode('active')}
            >
              <span className="tabular">Active ({activeIssues.length})</span>
            </ToggleButton>
            <ToggleButton
              size="small"
              appearance={effectiveViewMode === 'backlog' ? 'primary' : 'subtle'}
              checked={effectiveViewMode === 'backlog'}
              onClick={() => setViewMode('backlog')}
            >
              <span className="tabular">Planned / Backlog ({backlogIssues.length})</span>
            </ToggleButton>
            {pullRequests.length > 0 && (
              <ToggleButton
                size="small"
                appearance={effectiveViewMode === 'prs' ? 'primary' : 'subtle'}
                checked={effectiveViewMode === 'prs'}
                onClick={() => setViewMode('prs')}
              >
                <span className="tabular">Open PRs ({pullRequests.length})</span>
              </ToggleButton>
            )}
          </div>
        </div>

        <div className={styles.controlsRow}>
          {!scope || scope.id === 'all' ? (
            <div
              className={styles.filterPills}
              role="group"
              aria-label="Filter active issues by project"
            >
              {projectFilterOptions.map((opt) => {
                const count =
                  opt.id === 'all'
                    ? effectiveViewMode === 'prs'
                      ? pullRequests.length
                      : currentIssuePool.length
                    : effectiveViewMode === 'prs'
                      ? pullRequests.filter(
                          (pr) => (normalizeWorkspaceScope(pr.workspaceId) ?? 'default') === opt.id
                        ).length
                      : currentIssuePool.filter((i) => resolveIssueWorkspace(i) === opt.id).length;
                const isSelected = effectiveProjectFilter === opt.id;
                return (
                  <Button
                    key={opt.id}
                    size="small"
                    appearance={isSelected ? 'primary' : 'subtle'}
                    aria-pressed={isSelected}
                    onClick={() => setProjectFilter(opt.id)}
                  >
                    <span className="tabular">
                      {opt.label} ({count})
                    </span>
                  </Button>
                );
              })}
            </div>
          ) : (
            <ContextChip mono size="small">
              Repository: {pipeline.repository}
            </ContextChip>
          )}

          {projectBoards.length > 0 ? (
            <div className={pipelineStyles.boardLinks}>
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
                  {projectBoards.length === 1 ? 'Project Board' : `${board.displayName} Kanban`}
                  <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
                </Link>
              ))}
            </div>
          ) : (
            pipeline.projectBoardUrl &&
            isSafeHttpUrl(pipeline.projectBoardUrl) && (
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
                Open GitHub Kanban
                <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
              </Link>
            )
          )}
        </div>

        <KanbanDriftBanner findings={pipeline.kanbanDrift} workspaceFilter={effectiveProjectFilter} />

        {pipeline.source.status === 'degraded' && (
          <MessageBar intent="warning">
            <MessageBarBody>
              {pipeline.source.notice ?? 'GitHub unreachable — showing last cached snapshot.'}{' '}
              <span className="tabular">
                ({formatRelativeTimeEn(pipeline.source.updatedAtUtc, nowMs)})
              </span>
            </MessageBarBody>
          </MessageBar>
        )}

        {pipeline.source.status === 'unavailable' && (
          <div className={pipelineStyles.emptyState}>
            <WifiOff20Regular aria-hidden="true" />
            <Text weight="semibold">GitHub Unreachable</Text>
            <Text size={200}>{pipeline.source.notice ?? 'Unable to load pipeline data right now.'}</Text>
          </div>
        )}

        <LiveStoppedRuns
          runs={visibleRuns}
          source={pipeline.workflowRunsSource}
          nowMs={nowMs}
        />

        {runningWorkflows.length > 0 && (
          <div className={styles.runningCiBar} role="region" aria-label="Running CI Pipelines">
            <Clock16Regular aria-hidden="true" />
            <StatusBadge tone="warn" size="small" className="tabular">
              {runningWorkflows.length} CI Running
            </StatusBadge>
            {runningWorkflows.slice(0, 4).map((run) => (
              <span
                key={`${run.repository}-${run.databaseId}`}
                style={{ display: 'inline-flex', alignItems: 'center', gap: 5, fontSize: tokens.fontSizeBase200 }}
              >
                <ContextChip size="small" appearance="tint">
                  {run.projectDisplayName ?? run.repository.split('/').pop() ?? run.repository}
                </ContextChip>
                {isSafeHttpUrl(run.url) ? (
                  <Link href={run.url} target="_blank" rel="noreferrer">
                    {run.workflowName}
                  </Link>
                ) : (
                  <span>{run.workflowName}</span>
                )}
              </span>
            ))}
          </div>
        )}

        {pipeline.source.status !== 'unavailable' &&
          effectiveViewMode !== 'prs' &&
          (filteredIssues.length === 0 ? (
            <div className={pipelineStyles.emptyState}>
              <CheckmarkCircle16Regular style={{ width: 20, height: 20 }} aria-hidden="true" />
              <Text weight="semibold">
                {effectiveViewMode === 'backlog'
                  ? 'No Planned / Backlog issues in this filter'
                  : 'No active issues (In Progress / In Review)'}
              </Text>
            </div>
          ) : (
            <ul className={styles.list} aria-label="Active issues list">
              {filteredIssues.map((issue) => (
                <LiveActiveIssueRow
                  key={`${issue.workspaceId ?? 'default'}-${issue.itemKind ?? 'Issue'}-${issue.number}`}
                  issue={issue}
                  pullRequestsByKey={pullRequestsByKey}
                  monitors={monitors}
                  showRoundTable={effectiveViewMode === 'active'}
                  nowMs={nowMs}
                  isDark={isDark}
                  pipelineStyles={pipelineStyles}
                />
              ))}
            </ul>
          ))}

        {pipeline.source.status !== 'unavailable' &&
          effectiveViewMode === 'prs' &&
          (filteredPrs.length === 0 ? (
            <div className={pipelineStyles.emptyState}>
              <CheckmarkCircle16Regular style={{ width: 20, height: 20 }} aria-hidden="true" />
              <Text weight="semibold">No open PRs in this filter</Text>
            </div>
          ) : (
            <div className={pipelineStyles.prList}>
              {filteredPrs.map((pr) => (
                <PullRequestRow
                  key={`${pr.workspaceId ?? 'default'}-${pr.state}-${pr.number}`}
                  pr={pr}
                  monitors={monitors}
                  nowMs={nowMs}
                  isDark={isDark}
                  styles={pipelineStyles}
                />
              ))}
            </div>
          ))}
      </Card>
    </section>
  );
}
