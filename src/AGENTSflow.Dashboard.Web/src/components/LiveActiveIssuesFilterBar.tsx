import { Button, Link, makeStyles, tokens } from '@fluentui/react-components';
import { Open16Regular } from '@fluentui/react-icons';
import type {
  ActiveIssueInfo,
  PipelineResponse,
  PullRequestInfo,
  WorkspaceBoardLink,
  WorkspaceScope
} from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope, type ProjectScopeInfo } from './shared/projectScope';

const useStyles = makeStyles({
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
  }
});

export interface ProjectFilterOption {
  id: WorkspaceScope;
  label: string;
}

export function LiveActiveIssuesFilterBar({
  scope,
  projectFilterOptions,
  effectiveProjectFilter,
  effectiveViewMode,
  pullRequests,
  currentIssuePool,
  pausedSet,
  pipeline,
  projectBoards,
  boardLinksClassName,
  onSelectProjectFilter
}: {
  scope?: ProjectScopeInfo;
  projectFilterOptions: readonly ProjectFilterOption[];
  effectiveProjectFilter: WorkspaceScope;
  effectiveViewMode: 'active' | 'backlog' | 'prs';
  pullRequests: readonly PullRequestInfo[];
  currentIssuePool: readonly ActiveIssueInfo[];
  pausedSet: ReadonlySet<WorkspaceScope>;
  pipeline: PipelineResponse;
  projectBoards: readonly WorkspaceBoardLink[];
  boardLinksClassName: string;
  onSelectProjectFilter: (next: WorkspaceScope) => void;
}) {
  const styles = useStyles();

  return (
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
                  : currentIssuePool.filter(
                      (i) => (normalizeWorkspaceScope(i.workspaceId) ?? 'default') === opt.id
                    ).length;
            const isSelected = effectiveProjectFilter === opt.id;
            const isPaused = opt.id !== 'all' && pausedSet.has(opt.id);
            return (
              <Button
                key={opt.id}
                size="small"
                appearance={isSelected ? 'primary' : 'subtle'}
                aria-pressed={isSelected}
                data-paused={isPaused ? 'true' : undefined}
                title={
                  isPaused
                    ? `${opt.label} is paused — Kanban drift is suppressed in All Projects`
                    : undefined
                }
                onClick={() => onSelectProjectFilter(opt.id)}
              >
                <span className="tabular" style={{ display: 'inline-flex', alignItems: 'center', gap: 5 }}>
                  <span>
                    {opt.label} ({count})
                  </span>
                  {isPaused && (
                    <span
                      data-testid={`paused-workspace-pill-${opt.id}`}
                      style={{
                        fontSize: tokens.fontSizeBase100,
                        fontWeight: tokens.fontWeightRegular,
                        opacity: isSelected ? 0.9 : 0.72
                      }}
                    >
                      · Paused
                    </span>
                  )}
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
        <div className={boardLinksClassName}>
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
  );
}
