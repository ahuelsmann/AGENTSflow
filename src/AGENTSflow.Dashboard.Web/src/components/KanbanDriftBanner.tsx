import { useMemo } from 'react';
import { Link, MessageBar, MessageBarBody, Text, tokens } from '@fluentui/react-components';
import { Open16Regular } from '@fluentui/react-icons';
import type { KanbanDriftFinding, WorkspaceScope } from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { ContextChip } from './shared/ContextChip';
import { normalizeWorkspaceScope } from './shared/projectScope';

export function KanbanDriftBanner({
  findings,
  workspaceFilter = 'all',
  pausedWorkspaces
}: {
  findings?: readonly KanbanDriftFinding[] | null;
  workspaceFilter?: WorkspaceScope;
  pausedWorkspaces?: readonly string[] | null;
}) {
  const pausedSet = useMemo(
    () =>
      new Set(
        (pausedWorkspaces ?? [])
          .map((w) => normalizeWorkspaceScope(w))
          .filter((w): w is WorkspaceScope => Boolean(w && w !== 'all'))
      ),
    [pausedWorkspaces]
  );

  const visible = useMemo(() => {
    const items = findings ?? [];
    if (workspaceFilter === 'all') {
      return pausedSet.size === 0
        ? items
        : items.filter((item) => !pausedSet.has(normalizeWorkspaceScope(item.workspaceId) ?? 'default'));
    }
    return items.filter((item) => (normalizeWorkspaceScope(item.workspaceId) ?? 'default') === workspaceFilter);
  }, [findings, workspaceFilter, pausedSet]);

  const boardLinks = useMemo(() => {
    const byUrl = new Map<string, string>();
    for (const item of visible) {
      if (item.boardUrl && isSafeHttpUrl(item.boardUrl) && !byUrl.has(item.boardUrl)) {
        byUrl.set(item.boardUrl, item.projectDisplayName ?? item.workspaceId);
      }
    }
    return [...byUrl.entries()].map(([url, label]) => ({ url, label }));
  }, [visible]);

  if (visible.length === 0) {
    return null;
  }

  return (
    <MessageBar intent="warning" layout="multiline" data-testid="kanban-drift-banner">
      <MessageBarBody>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 6 }}>
          <Text weight="semibold" size={200} className="tabular">
            {visible.length === 1
              ? '1 lokaler Issue-Branch fehlt/driftet im Kanban:'
              : `${visible.length} lokale Issue-Branches fehlen/driften im Kanban:`}
          </Text>
          {visible.map((item) => (
            <ContextChip
              key={`${item.workspaceId}-${item.issueNumber}-${item.branchName}`}
              appearance="outline"
              size="small"
              mono
              title={`${item.branchName} (${item.worktreeName}) — ${item.reason}`}
            >
              #{item.issueNumber} ({item.currentKanbanStatus ?? 'Missing'})
            </ContextChip>
          ))}
          {boardLinks.map((board) => (
            <Link
              key={board.url}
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
              {boardLinks.length === 1 ? 'GitHub Kanban öffnen' : `${board.label} Kanban`}
              <Open16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />
            </Link>
          ))}
        </div>
      </MessageBarBody>
    </MessageBar>
  );
}
