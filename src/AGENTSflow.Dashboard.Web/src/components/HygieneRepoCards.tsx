import { useState } from 'react';
import {
  Badge,
  Button,
  Card,
  MessageBar,
  MessageBarBody,
  Text,
  tokens
} from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  BranchFork16Regular,
  CheckmarkCircle16Regular,
  ChevronDown16Regular,
  ChevronUp16Regular,
  Folder16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import type { HygieneResponse, WorkspaceOptionInfo } from '../types/dashboard';
import { GlossaryTooltip } from './GlossaryTooltip';
import { ContextChip } from './shared/ContextChip';
import { PROJECT_SCOPE_OPTIONS, type ProjectScopeInfo } from './shared/projectScope';

export interface HygieneCardStyles {
  card: string;
  header: string;
  titleGroup: string;
  title: string;
  summaryGrid: string;
  statTile: string;
  statValue: string;
  statLabel: string;
  list: string;
  row: string;
  rowMain: string;
  rowTitle: string;
  rowSub: string;
}

interface HygieneRepoCardsProps {
  hygiene: HygieneResponse;
  scope?: ProjectScopeInfo;
  availableWorkspaces?: readonly WorkspaceOptionInfo[] | null;
  styles: HygieneCardStyles;
}

const MAX_COLLAPSED_STALE_WORKTREES = 3;
const MAX_COLLAPSED_STALE_BRANCHES = 4;
const SAFE_PRUNE_COMMAND =
  'pwsh -NoProfile -File ./scripts/Invoke-RepoHygiene.ps1';

function formatWorkspaceNamesList(availableWorkspaces?: readonly WorkspaceOptionInfo[] | null): string {
  const names =
    availableWorkspaces && availableWorkspaces.length > 0
      ? availableWorkspaces.map((w) => w.displayName)
      : PROJECT_SCOPE_OPTIONS.filter((o) => o.id !== 'all').map((o) => o.label);
  if (names.length === 0) return 'all configured projects';
  if (names.length === 1) return names[0];
  if (names.length === 2) return `${names[0]} and ${names[1]}`;
  return `${names.slice(0, -1).join(', ')}, and ${names[names.length - 1]}`;
}

export function HygieneRepoCards({ hygiene, scope, availableWorkspaces, styles }: HygieneRepoCardsProps) {
  const scopeText = scope?.label ?? 'MOBAflow';
  const worktreesLabel = `Git Worktrees ${scopeText}`;
  const branchesLabel = scope
    ? `Branch Hygiene ${scope.label}`
    : 'Branch Hygiene MOBAflow and AGENTSflow';
  const onlyMainCopy =
    scope && scope.id !== 'all'
      ? `Only main branches present in ${scope.label}.`
      : `Only main branches present across ${formatWorkspaceNamesList(availableWorkspaces)}.`;

  const [showAllStale, setShowAllStale] = useState(false);
  const [showAllBranches, setShowAllBranches] = useState(false);
  const [copiedPruneCmd, setCopiedPruneCmd] = useState(false);

  const handleCopyPruneCommand = () => {
    if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
      void navigator.clipboard.writeText(SAFE_PRUNE_COMMAND);
    }
    setCopiedPruneCmd(true);
    window.setTimeout(() => setCopiedPruneCmd(false), 2000);
  };

  const staleWorktrees = hygiene.worktrees.filter((w) => w.status === 'stale' && !w.isDirty && !w.isStatusUnknown);
  const dirtyPreservedWorktrees = hygiene.worktrees.filter(
    (w) => w.status === 'stale' && Boolean(w.isDirty)
  );
  const unknownStatusStaleWorktrees = hygiene.worktrees.filter(
    (w) => w.status === 'stale' && !w.isDirty && Boolean(w.isStatusUnknown)
  );
  const otherWorktrees = hygiene.worktrees.filter((w) => w.status !== 'stale');
  const cleanWorktreeCount = otherWorktrees.filter((w) => !w.isDirty && !w.isStatusUnknown).length;
  const canCollapseStale = staleWorktrees.length > MAX_COLLAPSED_STALE_WORKTREES;
  const visibleStaleWorktrees =
    canCollapseStale && !showAllStale
      ? staleWorktrees.slice(0, MAX_COLLAPSED_STALE_WORKTREES)
      : staleWorktrees;
  const visibleWorktrees = [
    ...visibleStaleWorktrees,
    ...dirtyPreservedWorktrees,
    ...unknownStatusStaleWorktrees,
    ...otherWorktrees,
  ];

  const allBranches = hygiene.branches ?? [];
  const staleBranches = allBranches.filter((b) => b.status === 'stale');
  const activeBranches = allBranches.filter((b) => b.status !== 'stale');
  const staleLocalCount =
    hygiene.staleLocalBranchCount ??
    staleBranches.filter((b) => b.scope === 'local').length;
  const staleRemoteCount =
    hygiene.staleRemoteBranchCount ??
    staleBranches.filter((b) => b.scope === 'remote').length;
  const staleBranchTotal = staleLocalCount + staleRemoteCount;
  const canCollapseBranches = staleBranches.length > MAX_COLLAPSED_STALE_BRANCHES;
  const visibleStaleBranches =
    canCollapseBranches && !showAllBranches
      ? staleBranches.slice(0, MAX_COLLAPSED_STALE_BRANCHES)
      : staleBranches;
  const visibleBranches = [...visibleStaleBranches, ...activeBranches];

  return (
    <>
      {/* Git Worktrees (scoped) */}
      <Card
        id="section-worktrees"
        tabIndex={-1}
        className={styles.card}
        appearance="filled"
        aria-label={worktreesLabel}
      >
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <Folder16Regular aria-hidden="true" />
            <h2 className={styles.title}>Git Worktrees · {scopeText}</h2>
            <GlossaryTooltip term="Worktree" iconOnly />
          </div>

          <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
            {hygiene.staleWorktreeCount > 0 ? (
              <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
                <span className="tabular">{hygiene.staleWorktreeCount} Stale</span>
              </Badge>
            ) : (
              <Badge appearance="tint" color="success" shape="rounded">
                <span className="tabular">{cleanWorktreeCount} Clean</span>
              </Badge>
            )}
            {dirtyPreservedWorktrees.length > 0 && (
              <Badge appearance="outline" color="warning" shape="rounded">
                <span className="tabular">{dirtyPreservedWorktrees.length} Dirty · Preserved</span>
              </Badge>
            )}
          </div>
        </div>

        {hygiene.source.status !== 'ok' && hygiene.source.notice && (
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>{hygiene.source.notice}</MessageBarBody>
          </MessageBar>
        )}

        <div className={styles.list}>
          {visibleWorktrees.map((wt) => (
            <div
              key={`${wt.workspaceId ?? 'default'}-${wt.folderName}-${wt.branch}`}
              className={styles.row}
            >
              <div className={styles.rowMain}>
                <Text
                  weight="semibold"
                  size={200}
                  className={`${styles.rowTitle} mono`}
                  title={wt.branch}
                >
                  {wt.projectDisplayName && (
                    <ContextChip appearance="tint" size="small">
                      {wt.projectDisplayName}
                    </ContextChip>
                  )}{' '}
                  {wt.branch}
                </Text>
                <span className={`${styles.rowSub} mono`} title={wt.folderName}>
                  {wt.folderName} · {wt.headShort}
                </span>
              </div>

              {wt.status === 'stale' && wt.isDirty && (
                <Badge appearance="tint" color="warning" shape="rounded">
                  Dirty · Preserved
                </Badge>
              )}
              {wt.status === 'stale' && !wt.isDirty && wt.isStatusUnknown && (
                <Badge appearance="outline" color="subtle" shape="rounded">
                  Status unknown
                </Badge>
              )}
              {wt.status === 'stale' && !wt.isDirty && !wt.isStatusUnknown && (
                <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
                  Stale / Merged
                </Badge>
              )}
              {wt.status === 'new' && (
                <Badge
                  appearance="outline"
                  color="subtle"
                  shape="rounded"
                  title="An agent created this workspace; nothing has been committed yet. Do not clean it up."
                >
                  New, no commits yet
                </Badge>
              )}
              {wt.status === 'active' && (
                <Badge appearance="outline" color="subtle" shape="rounded">
                  <span className="tabular">
                    Active{wt.linkedPrNumber ? ` (#${wt.linkedPrNumber})` : ''}
                    {wt.isStatusUnknown ? ' · Status unknown' : ''}
                  </span>
                </Badge>
              )}
              {wt.status === 'main' && (
                <Badge appearance="tint" color="success" shape="rounded">
                  Main
                </Badge>
              )}
            </div>
          ))}
        </div>

        {(canCollapseStale || hygiene.staleWorktreeCount > 0 || staleBranchTotal > 0) && (
          <div style={{ display: 'flex', flexDirection: 'column', gap: '4px' }}>
            {canCollapseStale && (
              <Button
                size="small"
                appearance="subtle"
                icon={showAllStale ? <ChevronUp16Regular /> : <ChevronDown16Regular />}
                iconPosition="after"
                onClick={() => setShowAllStale((prev) => !prev)}
                style={{ justifyContent: 'space-between' }}
              >
                {showAllStale
                  ? 'Show fewer stale worktrees'
                  : `Show all ${staleWorktrees.length} stale worktrees`}
              </Button>
            )}
            {(hygiene.staleWorktreeCount > 0 || staleBranchTotal > 0) && (
              <Button
                size="small"
                appearance="subtle"
                icon={copiedPruneCmd ? <CheckmarkCircle16Regular /> : <ArrowRight16Regular />}
                iconPosition="after"
                onClick={handleCopyPruneCommand}
                title={SAFE_PRUNE_COMMAND}
                style={{ justifyContent: 'space-between' }}
              >
                {copiedPruneCmd ? 'Copied!' : 'Copy Safe Prune Cmd'}
              </Button>
            )}
          </div>
        )}
      </Card>

      {/* Branch Hygiene (scoped) */}
      <Card
        id="section-branches"
        tabIndex={-1}
        className={styles.card}
        appearance="filled"
        aria-label={branchesLabel}
      >
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <BranchFork16Regular aria-hidden="true" />
            <h2 className={styles.title}>Branch Hygiene · {scope?.label ?? 'All Projects'}</h2>
            <GlossaryTooltip term="Branch Hygiene" iconOnly />
          </div>

          {staleBranchTotal > 0 ? (
            <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
              <span className="tabular">{staleBranchTotal} Stale</span>
            </Badge>
          ) : (
            <Badge appearance="tint" color="success" shape="rounded">
              Clean
            </Badge>
          )}
        </div>

        <div className={styles.summaryGrid}>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{staleLocalCount}</span>
            <span className={styles.statLabel}>Local Stale</span>
          </div>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{staleRemoteCount}</span>
            <span className={styles.statLabel}>Remote Stale</span>
          </div>
          <div className={styles.statTile}>
            <span className={`${styles.statValue} tabular`}>{activeBranches.length}</span>
            <span className={styles.statLabel}>Active</span>
          </div>
        </div>

        {visibleBranches.length === 0 ? (
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            {onlyMainCopy}
          </Text>
        ) : (
          <div className={styles.list}>
            {visibleBranches.map((branch) => (
              <div
                key={`${branch.workspaceId ?? 'default'}-${branch.repository}-${branch.scope}-${branch.name}`}
                className={styles.row}
              >
                <div className={styles.rowMain}>
                  <Text
                    weight="semibold"
                    size={200}
                    className={`${styles.rowTitle} mono`}
                    title={branch.name}
                  >
                    {branch.projectDisplayName && (
                      <ContextChip appearance="tint" size="small">
                        {branch.projectDisplayName}
                      </ContextChip>
                    )}{' '}
                    {branch.name}
                  </Text>
                  <span className={styles.rowSub}>
                    {branch.repository} · {branch.scope}
                    {branch.upstreamGone ? ' · upstream gone' : ''}
                  </span>
                </div>

                {branch.status === 'stale' ? (
                  <Badge
                    appearance="tint"
                    color="warning"
                    shape="rounded"
                    icon={<Warning16Regular />}
                  >
                    Stale
                  </Badge>
                ) : branch.status === 'new' ? (
                  <Badge appearance="outline" color="subtle" shape="rounded">
                    New, no commits yet
                  </Badge>
                ) : (
                  <Badge appearance="outline" color="subtle" shape="rounded">
                    <span className="tabular">
                      Active{branch.linkedPrNumber ? ` (#${branch.linkedPrNumber})` : ''}
                    </span>
                  </Badge>
                )}
              </div>
            ))}
          </div>
        )}

        {canCollapseBranches && (
          <Button
            size="small"
            appearance="subtle"
            icon={showAllBranches ? <ChevronUp16Regular /> : <ChevronDown16Regular />}
            iconPosition="after"
            onClick={() => setShowAllBranches((prev) => !prev)}
            style={{ justifyContent: 'space-between' }}
          >
            {showAllBranches
              ? 'Show fewer stale branches'
              : `Show all ${staleBranches.length} stale branches`}
          </Button>
        )}
      </Card>
    </>
  );
}
