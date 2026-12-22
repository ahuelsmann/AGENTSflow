import { getIdentityStyles, getStatusStyles, type StatusKey } from '../theme/mobaFluentTheme';
import type { DashboardSnapshot, MonitorInfo } from '../types/dashboard';
import {
  countPipelineSeats,
  deriveActiveAgentsSummary,
  resolveActiveSummaryTone
} from './ActiveAgentsStrip';

export type TopologyNodeId =
  | 'maintainer'
  | 'triad'
  | 'codex-monitor'
  | 'claude-monitor'
  | 'antigravity-opus-head'
  | 'antigravity-monitor'
  | 'subagents'
  | 'delivery';

export type LifecycleStageId = 'planned' | 'ready' | 'in-progress' | 'in-review' | 'done';

export interface ArchitectureSectionStyles {
  card: string;
  cardHeader: string;
  sectionTitle: string;
  svgWrap: string;
  detailBanner: string;
  bottomSplit: string;
}

export interface MonitorTopologyBox {
  id: 'codex-monitor' | 'claude-monitor' | 'antigravity-opus-head' | 'antigravity-monitor';
  x: number;
  cx: number;
  title: string;
  subtitle: string;
  profile: string;
  identityColors: ReturnType<typeof getIdentityStyles>;
  monitor: MonitorInfo | undefined;
}

export interface LifecycleDiagramNode {
  id: LifecycleStageId;
  x: number;
  label: string;
  sublabel: string;
  count: string;
  colors: ReturnType<typeof getStatusStyles>;
}

export interface MultiProjectPodCard {
  name: string;
  body: string;
}

interface ResolvedDiagramWorkspace {
  id: string;
  displayName: string;
  boardSuffix: string;
  codeWipLimit: number;
}

const DEFAULT_DIAGRAM_WORKSPACES: readonly ResolvedDiagramWorkspace[] = [
  { id: 'mobaflow', displayName: 'MOBAflow', boardSuffix: '#1', codeWipLimit: 3 },
  { id: 'moneyflow', displayName: 'MONEYflow', boardSuffix: '#4', codeWipLimit: 3 },
  { id: 'agentsflow', displayName: 'AGENTSflow', boardSuffix: '#5', codeWipLimit: 2 },
  { id: 'civitas', displayName: 'Civitas', boardSuffix: '#6', codeWipLimit: 3 },
  { id: 'nucleora', displayName: 'Nucleora', boardSuffix: '', codeWipLimit: 3 }
];

function extractBoardSuffix(url: string | null | undefined): string {
  if (url) {
    const match = /\/projects\/(\d+)\b/i.exec(url);
    if (match) {
      return `#${match[1]}`;
    }
  }
  return '';
}

function resolveDiagramWorkspaces(snapshot: DashboardSnapshot): ResolvedDiagramWorkspace[] {
  if (snapshot.availableWorkspaces && snapshot.availableWorkspaces.length > 0) {
    return snapshot.availableWorkspaces.map((ws) => ({
      id: ws.id,
      displayName: ws.displayName,
      boardSuffix: extractBoardSuffix(ws.projectBoardUrl),
      codeWipLimit: ws.codeWipLimit > 0 ? ws.codeWipLimit : 3
    }));
  }
  if (snapshot.multiWorkspace?.projects && snapshot.multiWorkspace.projects.length > 0) {
    return snapshot.multiWorkspace.projects.map((p) => {
      const def = DEFAULT_DIAGRAM_WORKSPACES.find((w) => w.id === p.workspaceId.toLowerCase());
      return {
        id: p.workspaceId,
        displayName: p.displayName,
        boardSuffix: def?.boardSuffix ?? '',
        codeWipLimit: def?.codeWipLimit ?? 3
      };
    });
  }
  return [...DEFAULT_DIAGRAM_WORKSPACES];
}

export function sanitizeDiagramModelLabel(raw: string | null | undefined, fallback: string): string {
  const trimmed = raw?.trim() ?? '';
  if (!trimmed || /^<?synthetic>?$/i.test(trimmed)) {
    return fallback;
  }
  return trimmed;
}

export function buildMultiProjectPodCards(
  workspaces: readonly ResolvedDiagramWorkspace[]
): MultiProjectPodCard[] {
  return [
    {
      name: 'Core Council → Sub-Tasks → Projects',
      body: '4-Agent Sessionless Core Council (GPT-6.2 Sol, Claude Opus 5.6, Claude Opus 5.6 Fallback, Gemini 4 Neon) decomposes issues into Parallel / Sequential Sub-Tasks across OpenAI, Claude and Gemini (Class H/M: all 3 families; Class L: fast-path).'
    },
    ...workspaces.map((ws) => ({
      name: ws.boardSuffix ? `${ws.displayName} ${ws.boardSuffix}` : ws.displayName,
      body: ws.boardSuffix
        ? `Virtual Project Master Pod with its own worktrees and private GitHub Project Kanban ${ws.boardSuffix} (Code WIP ${ws.codeWipLimit}).`
        : `Virtual Project Master Pod with its own worktrees and GitHub Project Kanban (Code WIP ${ws.codeWipLimit}).`
    })),
    {
      name: 'SwarmBus v2.2',
      body: 'Shared SQLite bus with agent_sessions, project_state, project_ideas and project_subtasks per workspace, plus the Cross-Project Bridge for advisory insights between pods.'
    },
    {
      name: 'Multi-repo sources of truth',
      body: 'Worktrees, branches, PRs and Kanban items are read per repository and merged in the All Projects view; every item keeps its project badge.'
    }
  ];
}

export const MULTI_PROJECT_POD_CARDS: MultiProjectPodCard[] = buildMultiProjectPodCards(
  DEFAULT_DIAGRAM_WORKSPACES
);

export function stateToStatusKey(state: string): StatusKey {
  switch (state) {
    case 'busy':
    case 'standby':
      return 'ok';
    case 'idle':
      return 'neutral';
    case 'rate_limited':
      return 'warn';
    case 'offline':
      return 'danger';
    default:
      return 'neutral';
  }
}

export function stateLabelShort(state: string): string {
  switch (state) {
    case 'busy':
      return 'Busy';
    case 'idle':
      return 'Idle';
    case 'standby':
      return 'Standby';
    case 'rate_limited':
      return 'Quota Pause';
    case 'offline':
      return 'Offline';
    case 'unavailable':
      return 'Unavailable';
    default:
      return 'Unknown';
  }
}

function findMonitor(monitors: MonitorInfo[], id: string): MonitorInfo | undefined {
  return monitors.find((m) => m.id === id);
}

function buildPrDedupKey(
  url: string | null | undefined,
  workspaceId: string | null | undefined,
  number: number
): string {
  const match = url?.trim().match(/^https?:\/\/[^/]+\/([^/]+\/[^/]+)\/pulls?\/(\d+)(?:[/?#]|$)/i);
  if (match) {
    return `repo:${match[1].toLowerCase()}#${match[2]}`;
  }

  const normalizedUrl = url?.trim().replace(/[?#].*$/, '').replace(/\/+$/, '').toLowerCase();
  if (normalizedUrl) {
    return `url:${normalizedUrl}`;
  }

  return `ws:${(workspaceId ?? '').toLowerCase()}#${number}`;
}

export function buildArchitectureDiagramModel(snapshot: DashboardSnapshot, isDark: boolean) {
  const okColors = getStatusStyles('ok', isDark);
  const warnColors = getStatusStyles('warn', isDark);
  const dangerColors = getStatusStyles('danger', isDark);
  const neutralColors = getStatusStyles('neutral', isDark);

  const p2Colors = getIdentityStyles('systems', isDark);
  const p1Colors = getIdentityStyles('architect', isDark);
  const p3Colors = getIdentityStyles('creative', isDark);
  const p4Colors = getIdentityStyles('builder', isDark);
  const triadColors = getIdentityStyles('triad', isDark);

  const summary = deriveActiveAgentsSummary(snapshot.monitors);
  const summaryTone = resolveActiveSummaryTone(summary);
  const codexMon = findMonitor(snapshot.monitors.monitors, 'codex-monitor');
  const claudeMon = findMonitor(snapshot.monitors.monitors, 'claude-monitor');
  const opusMon = findMonitor(snapshot.monitors.monitors, 'antigravity-opus-head');
  const agMon = findMonitor(snapshot.monitors.monitors, 'antigravity-monitor');

  const workspaces = resolveDiagramWorkspaces(snapshot);
  const workspaceCount = workspaces.length;
  const multiProjectPodCards = buildMultiProjectPodCards(workspaces);
  const workspaceNamesList = workspaces.map((w) => w.displayName).join(', ');
  const boardSuffixes = workspaces
    .map((w) => w.boardSuffix)
    .filter(Boolean)
    .join(' · ');
  const selectedId = snapshot.selectedWorkspaceId?.toLowerCase();
  const scopedWorkspace =
    selectedId && selectedId !== 'all'
      ? workspaces.find((w) => w.id.toLowerCase() === selectedId)
      : undefined;
  const isCodeRiskClass = (rc: string | null | undefined) => rc === 'H' || rc === 'M';
  const activeIssues = snapshot.pipeline.activeIssues ?? [];
  const codePrs = snapshot.pipeline.pullRequests.filter((pr) => isCodeRiskClass(pr.riskClass));
  const codePrKeys = new Set(
    codePrs.map((pr) => buildPrDedupKey(pr.url, pr.workspaceId, pr.number))
  );
  const prFreeCodeIssues = activeIssues.filter(
    (i) =>
      i.itemKind !== 'PullRequest' &&
      /^open$/i.test(i.gitHubState ?? '') &&
      /in progress|in review/i.test(i.kanbanStatus) &&
      isCodeRiskClass(i.riskClass) &&
      !i.linkedPullRequests.some((lpr) =>
        codePrKeys.has(buildPrDedupKey(lpr.url, i.workspaceId, lpr.number))
      )
  );
  const codeWipLimit = scopedWorkspace
    ? scopedWorkspace.codeWipLimit
    : workspaces.reduce((sum, w) => sum + w.codeWipLimit, 0) || 3;
  const hasWorkspaceWipBreach =
    !scopedWorkspace &&
    workspaces.some((ws) => {
      const wsId = ws.id.toLowerCase();
      const wsCodePrCount = codePrs.filter(
        (pr) => (pr.workspaceId ?? '').toLowerCase() === wsId
      ).length;
      const wsPrFreeIssueCount = prFreeCodeIssues.filter(
        (i) => (i.workspaceId ?? '').toLowerCase() === wsId
      ).length;
      return wsCodePrCount + wsPrFreeIssueCount > ws.codeWipLimit;
    });

  const wipRuleSummary = scopedWorkspace
    ? `Maximum ${scopedWorkspace.codeWipLimit} parallel code slices (Class H/M) in ${scopedWorkspace.displayName}`
    : `Per-project Code WIP limits (${workspaces.map((w) => `${w.displayName}: ${w.codeWipLimit}`).join(', ')})`;

  const plannedCount = activeIssues.filter((i) => /planned|inbox|backlog/i.test(i.kanbanStatus)).length;
  const readyCount = activeIssues.filter((i) => /^ready$/i.test(i.kanbanStatus)).length;
  const inProgressCount = activeIssues.filter((i) => /in progress/i.test(i.kanbanStatus)).length;
  const inReviewCount = activeIssues.filter((i) => /in review/i.test(i.kanbanStatus)).length;
  const openPrCount = snapshot.pipeline.pullRequests.length;
  const codeWipCount = codePrs.length + prFreeCodeIssues.length;
  const isCodeWipExceeded = codeWipCount > codeWipLimit || hasWorkspaceWipBreach;
  const mergedCount = snapshot.pipeline.recentlyMerged.length;
  const participantSeatCount = countPipelineSeats(snapshot.pipeline);

  const topologyDetails: Record<
    TopologyNodeId,
    { title: string; badge: string; tone: StatusKey; body: string }
  > = {
    maintainer: {
      title: 'Human Maintainer (Andreas)',
      badge: 'Goal & Approval Authority',
      tone: 'neutral',
      body: 'Defines product goals, moves issues to Ready (the mandatory start signal), resolves ambiguous trade-offs, and performs manual merges whenever required.'
    },
    triad: {
      title: 'Core Council (4 Sessionless Lead Agents)',
      badge: `4/4 Council Agents · Code WIP ${codeWipCount}/${codeWipLimit}`,
      tone: isCodeWipExceeded ? 'danger' : 'ok',
      body: 'Sessionless on-demand coordination layer: GPT-6.2 Sol (Systems affinity), Claude Opus 5.6 via Claude Code (Architect affinity), Claude Opus 5.6 via Antigravity (Architect reserve), and Gemini 4 Neon (Creative affinity). Any of the 3 families may staff any role based on affinity and quota posture while preserving writer-independent final reviews.'
    },
    'codex-monitor': {
      title: `GPT-6.2 Sol · Systems (${sanitizeDiagramModelLabel(codexMon?.model, 'gpt-6.2-sol')})`,
      badge: `${stateLabelShort(codexMon?.state ?? 'offline')} · Sub-agents: ${codexMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(codexMon?.state ?? 'offline'),
      body: 'Sessionless ChatGPT Codex agent (codex exec) with Systems affinity (build-graph, protocols, specs, integration). Tracks Kanban slices, dispatches sub-agents in isolated worktrees, and runs read-only cross-family reviews.'
    },
    'claude-monitor': {
      title: `Claude Opus 5.6 · Architect (${sanitizeDiagramModelLabel(claudeMon?.model, 'Claude Opus 5.6')})`,
      badge: `${stateLabelShort(claudeMon?.state ?? 'offline')} · Sub-agents: ${claudeMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(claudeMon?.state ?? 'offline'),
      body: 'Sessionless Claude Code agent (claude -p --model opus) with Architect affinity (architecture, security, concurrency, invariants) and Kanban coordination. Spawns fresh sub-agents for implementation and clean-context Final Reviews.'
    },
    'antigravity-opus-head': {
      title: `Claude Opus 5.6 (Fallback) · Architect (${sanitizeDiagramModelLabel(opusMon?.model, 'Claude Opus 5.6')})`,
      badge: `${stateLabelShort(opusMon?.state ?? 'offline')} · Sub-agents: ${opusMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(opusMon?.state ?? 'offline'),
      body: 'Antigravity-hosted Claude Opus acting as Architect quota reserve when Claude Code is paused, plus fresh Final Reviewer when Anthropic did not write the change.'
    },
    'antigravity-monitor': {
      title: `Gemini 4 Neon · Creative (${sanitizeDiagramModelLabel(agMon?.model, 'Gemini 4 Neon')})`,
      badge: `${stateLabelShort(agMon?.state ?? 'offline')} · Sub-agents: ${agMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(agMon?.state ?? 'offline'),
      body: 'Antigravity agent running Gemini 4 Neon with Creative affinity (UI/UX, Accessibility gate, 3D/visuals, holistic product audit) and multi-model orchestration.'
    },
    subagents: {
      title: 'Ephemeral Runtime Sub-Agents (Spawned per Task / PR)',
      badge: `${summary.activeSubAgentsTotal} Active Runtime · ${participantSeatCount} Pipeline Seats`,
      tone: 'ok',
      body: 'Short-lived specialists created inside tool sessions for a specific slice (Architect, Systems, Creative, Builder). They work strictly inside isolated git worktrees and terminate when their slice closes.'
    },
    delivery: {
      title: 'Repositories & GitHub Project Source of Truth',
      badge: `${openPrCount} Open PRs · ${activeIssues.length} Active Issues`,
      tone: snapshot.warningCount > 0 ? 'warn' : 'ok',
      body: `All decisions, locks, checks, and evidence converge back into the ${workspaceCount} project repositories (${workspaceNamesList}) and their private GitHub Project Kanban boards${boardSuffixes ? ` (${boardSuffixes})` : ''} so no work exists only in private chat history.`
    }
  };

  const stageDetails: Record<
    LifecycleStageId,
    { title: string; countLabel: string; tone: StatusKey; body: string }
  > = {
    planned: {
      title: 'Stage 1 · Inbox & Planned',
      countLabel: `${plannedCount} issue(s)`,
      tone: 'neutral',
      body: 'Ideas, OneNote capture notes, and refined specs reside here before implementation starts. Agents may analyze or plan, but MUST NOT start coding while an item is Inbox or Planned.'
    },
    ready: {
      title: 'Stage 2 · Ready (Human Maintainer Trigger)',
      countLabel: `${readyCount} issue(s)`,
      tone: readyCount > 0 ? 'ok' : 'neutral',
      body: 'Explicit authorization from the maintainer to execute. Once Ready, the Triad classifies Risk (L/M/H), reserves LockedAreas, and creates an isolated git worktree.'
    },
    'in-progress': {
      title: 'Stage 3 · In progress (Worktrees + Active Sub-Agents)',
      countLabel: `${inProgressCount} active · Code WIP ${codeWipCount}/${codeWipLimit}`,
      tone: isCodeWipExceeded ? 'danger' : inProgressCount > 0 || codeWipCount > 0 ? 'warn' : 'neutral',
      body: `Standing Monitors spawn ephemeral Writer & Companion Sub-Agents per task. ${wipRuleSummary}; shared or high-risk areas require non-overlapping area locks.`
    },
    'in-review': {
      title: 'Stage 4 · In review (CI, Sonar & Cross-Family Gates)',
      countLabel: `${inReviewCount} issue(s) · ${openPrCount} Open PR(s)`,
      tone: openPrCount > 0 ? 'warn' : 'neutral',
      body: 'Automated GitHub CI & SonarCloud run alongside fresh Frontier reviewers (where the model family that wrote any part of the change never gives its final verdict). PRs stay Draft/Blocked until every required gate turns green.'
    },
    done: {
      title: 'Stage 5 · Done (Head-Bound Auto-Merge & Branch Hygiene)',
      countLabel: `${mergedCount} recently merged`,
      tone:
        snapshot.hygiene.staleWorktreeCount +
          (snapshot.hygiene.staleLocalBranchCount ?? 0) +
          (snapshot.hygiene.staleRemoteBranchCount ?? 0) >
        0
          ? 'warn'
          : 'ok',
      body: 'Once all Merge Gates are CLEAN, Head-Bound Squash Auto-Merge lands the commit on main and Branch Hygiene removes stale worktrees, local branches, and extra tool sessions.'
    }
  };

  const monitorBoxes: MonitorTopologyBox[] = [
    {
      id: 'codex-monitor',
      x: 24,
      cx: 154,
      title: 'GPT-6.2 Sol',
      subtitle: 'Build-Graph, Specs & Integration',
      profile: 'Systems · ChatGPT Codex',
      identityColors: p2Colors,
      monitor: codexMon
    },
    {
      id: 'claude-monitor',
      x: 308,
      cx: 438,
      title: 'Claude Opus 5.6',
      subtitle: 'Architecture, Security & Invariants',
      profile: 'Architect · Claude Code',
      identityColors: p1Colors,
      monitor: claudeMon
    },
    {
      id: 'antigravity-opus-head',
      x: 592,
      cx: 722,
      title: 'Claude Opus 5.6 (Fallback)',
      subtitle: 'Architect Reserve · Quota Failover',
      profile: 'Architect · Antigravity Opus',
      identityColors: p1Colors,
      monitor: opusMon
    },
    {
      id: 'antigravity-monitor',
      x: 876,
      cx: 1006,
      title: 'Gemini 4 Neon',
      subtitle: 'UI/UX, Accessibility & Audit',
      profile: 'Creative · Antigravity Gemini',
      identityColors: p3Colors,
      monitor: agMon
    }
  ];

  const inProgressNodeColors =
    isCodeWipExceeded ? dangerColors : inProgressCount > 0 || codeWipCount > 0 ? warnColors : neutralColors;
  const lifecycleNodes: LifecycleDiagramNode[] = [
    { id: 'planned', x: 20, label: '1. Planned / Inbox', sublabel: 'Triage & Spec', count: `${plannedCount} item(s)`, colors: neutralColors },
    { id: 'ready', x: 249, label: '2. Ready', sublabel: 'Maintainer Trigger', count: `${readyCount} ready`, colors: okColors },
    { id: 'in-progress', x: 478, label: '3. In progress', sublabel: 'Worktree + Sub-Agents', count: `${inProgressCount} active · WIP ${codeWipCount}/${codeWipLimit}`, colors: inProgressNodeColors },
    { id: 'in-review', x: 707, label: '4. In review', sublabel: 'CI + Sonar + X-Family', count: `${openPrCount} open PR(s)`, colors: warnColors },
    { id: 'done', x: 936, label: '5. Done', sublabel: 'Auto-Merge + Hygiene', count: `${mergedCount} merged`, colors: okColors }
  ];

  return {
    summary,
    summaryTone,
    openPrCount,
    codeWipCount,
    codeWipLimit,
    isCodeWipExceeded,
    workspaces,
    workspaceCount,
    multiProjectPodCards,
    participantSeatCount,
    worktreeCount: snapshot.hygiene.worktrees.length,
    monitorBoxes,
    topologyDetails,
    lifecycleNodes,
    stageDetails,
    colors: { okColors, warnColors, dangerColors, neutralColors, p1Colors, p2Colors, p3Colors, p4Colors, triadColors }
  };
}
