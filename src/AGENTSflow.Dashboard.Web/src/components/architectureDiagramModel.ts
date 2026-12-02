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

export const MULTI_PROJECT_POD_CARDS = [
  {
    name: 'Core Council → Sub-Tasks → Projects',
    body: '4-Agent Sessionless Core Council (GPT-6.2 Sol, Claude Opus 5.5, Claude Opus 5.5 Fallback, Gemini 4 Carbon) decomposes issues into Parallel / Sequential Sub-Tasks across OpenAI, Claude and Gemini (Class H/M: all 3 families; Class L: fast-path).'
  },
  {
    name: 'MOBAflow #1',
    body: 'Virtual Project Master Pod with its own worktrees and private GitHub Project Kanban #1 (Code WIP 3).'
  },
  {
    name: 'MONEYflow #4',
    body: 'Virtual Project Master Pod with its own worktrees and private GitHub Project Kanban #4 (Code WIP 3).'
  },
  {
    name: 'AGENTSflow #5',
    body: 'Virtual Project Master Pod for rules, SwarmBus and this cockpit, with private GitHub Project Kanban #5 (Code WIP 2).'
  },
  {
    name: 'SwarmBus v2.2',
    body: 'Shared SQLite bus with agent_sessions, project_state, project_ideas and project_subtasks per workspace, plus the Cross-Project Bridge for advisory insights between pods.'
  },
  {
    name: 'Multi-repo sources of truth',
    body: 'Worktrees, branches, PRs and Kanban items are read per repository and merged in the All Projects view; every item keeps its project badge.'
  }
];

export function stateToStatusKey(state: string): StatusKey {
  switch (state) {
    case 'standby':
      return 'ok';
    case 'idle':
      return 'neutral';
    case 'busy':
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
    default:
      return 'Unknown';
  }
}

function findMonitor(monitors: MonitorInfo[], id: string): MonitorInfo | undefined {
  return monitors.find((m) => m.id === id);
}

export function buildArchitectureDiagramModel(snapshot: DashboardSnapshot, isDark: boolean) {
  const okColors = getStatusStyles('ok', isDark);
  const warnColors = getStatusStyles('warn', isDark);
  const dangerColors = getStatusStyles('danger', isDark);
  const neutralColors = getStatusStyles('neutral', isDark);

  const p2Colors = getIdentityStyles('p2', isDark);
  const p1Colors = getIdentityStyles('p1', isDark);
  const p3Colors = getIdentityStyles('p3', isDark);
  const p4Colors = getIdentityStyles('p4', isDark);
  const triadColors = getIdentityStyles('triad', isDark);

  const summary = deriveActiveAgentsSummary(snapshot.monitors);
  const summaryTone = resolveActiveSummaryTone(summary);
  const codexMon = findMonitor(snapshot.monitors.monitors, 'codex-monitor');
  const claudeMon = findMonitor(snapshot.monitors.monitors, 'claude-monitor');
  const opusMon = findMonitor(snapshot.monitors.monitors, 'antigravity-opus-head');
  const agMon = findMonitor(snapshot.monitors.monitors, 'antigravity-monitor');

  const activeIssues = snapshot.pipeline.activeIssues ?? [];
  const plannedCount = activeIssues.filter((i) => /planned|inbox|backlog/i.test(i.kanbanStatus)).length;
  const readyCount = activeIssues.filter((i) => /^ready$/i.test(i.kanbanStatus)).length;
  const inProgressCount = activeIssues.filter((i) => /in progress/i.test(i.kanbanStatus)).length;
  const inReviewCount = activeIssues.filter((i) => /in review/i.test(i.kanbanStatus)).length;
  const openPrCount = snapshot.pipeline.pullRequests.length;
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
      badge: `4/4 Council Agents · Code WIP ${openPrCount}/3`,
      tone: openPrCount > 3 ? 'danger' : 'ok',
      body: 'Sessionless on-demand coordination layer: GPT-6.2 Sol (P2 Technical Director & Architecture), Claude Opus 5.5 via Claude Code (P1 COO & Synthesis), Claude Opus 5.5 via Antigravity (P1 Fallback COO · Quota Reserve), and Gemini 4 Carbon (P3 System Context, UI/UX & Orchestration). No open tool session is required; Omni-Entry from any tool lands in the Council via SwarmBus. Class H/M issues are decomposed into parallel and sequential sub-tasks covering OpenAI, Claude and Gemini.'
    },
    'codex-monitor': {
      title: `GPT-6.2 Sol · P2 (${codexMon?.model ?? 'gpt-6.2-sol'})`,
      badge: `${stateLabelShort(codexMon?.state ?? 'offline')} · Sub-agents: ${codexMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(codexMon?.state ?? 'offline'),
      body: 'Sessionless ChatGPT Codex agent (codex exec) acting as Technical Director & Architecture. Tracks Kanban slices, dispatches Codex Writer / Reviewer sub-agents in isolated worktrees, and runs read-only P2 cross-family reviews.'
    },
    'claude-monitor': {
      title: `Claude Opus 5.5 · P1 (${claudeMon?.model ?? 'Claude Opus 5.5'})`,
      badge: `${stateLabelShort(claudeMon?.state ?? 'offline')} · Sub-agents: ${claudeMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(claudeMon?.state ?? 'offline'),
      body: 'Sessionless Claude Code agent (claude -p --model opus) acting as Chief Operating Officer & Synthesis and Kanban single-writer. Spawns fresh P1 sub-agents for deep architectural implementation and clean-context Final Reviews.'
    },
    'antigravity-opus-head': {
      title: `Claude Opus 5.5 (Fallback) · P1 (${opusMon?.model ?? 'Claude Opus 5.5'})`,
      badge: `${stateLabelShort(opusMon?.state ?? 'offline')} · Sub-agents: ${opusMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(opusMon?.state ?? 'offline'),
      body: 'Antigravity-hosted Claude Opus acting as Fallback COO and quota reserve when Claude Code is paused, plus Fresh P1 Final Reviewer.'
    },
    'antigravity-monitor': {
      title: `Gemini 4 Carbon · P3 (${agMon?.model ?? 'Gemini 4 Carbon'})`,
      badge: `${stateLabelShort(agMon?.state ?? 'offline')} · Sub-agents: ${agMon?.activeSubAgentCount ?? 0}`,
      tone: stateToStatusKey(agMon?.state ?? 'offline'),
      body: 'Antigravity agent running Gemini 4 Carbon. Owns system context, UI/UX architecture (WinUI 3, MAUI, AGENTSflow cockpit) and orchestration of Gemini sub-agents.'
    },
    subagents: {
      title: 'Ephemeral Runtime Sub-Agents (Spawned per Task / PR)',
      badge: `${summary.activeSubAgentsTotal} Active Runtime · ${participantSeatCount} Pipeline Seats`,
      tone: summary.activeSubAgentsTotal > 0 ? 'warn' : 'ok',
      body: 'Short-lived specialists created inside tool sessions for a specific slice (Writer, Solution Architect, Companion Reviewer, Fresh P1 Final Reviewer, Cross-Family Verifier, UI/UX, MOBAnews, or P4 Fast Delivery). They work strictly inside isolated git worktrees and terminate when their slice closes.'
    },
    delivery: {
      title: 'Repositories & GitHub Project Source of Truth',
      badge: `${openPrCount} Open PRs · ${activeIssues.length} Active Issues`,
      tone: snapshot.warningCount > 0 ? 'warn' : 'ok',
      body: 'All decisions, locks, checks, and evidence converge back into the three project repositories (MOBAflow, MONEYflow, AGENTSflow) and their private GitHub Project Kanban boards (#1 · #4 · #5) so no work exists only in private chat history.'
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
      countLabel: `${inProgressCount} issue(s) · Code WIP ${openPrCount}/3`,
      tone: openPrCount > 3 ? 'danger' : inProgressCount > 0 ? 'warn' : 'neutral',
      body: 'Standing Monitors spawn ephemeral Writer & Companion Sub-Agents per task. Maximum 3 parallel code branches at once; shared or high-risk areas require non-overlapping area locks.'
    },
    'in-review': {
      title: 'Stage 4 · In review (CI, Sonar & Cross-Family Gates)',
      countLabel: `${inReviewCount} issue(s) · ${openPrCount} Open PR(s)`,
      tone: openPrCount > 0 ? 'warn' : 'neutral',
      body: 'Automated GitHub CI & SonarCloud run alongside a Fresh P1 Final Reviewer and Cross-Family Verifier (distinct AI vendor family). PRs stay Draft/Blocked until every required gate turns green.'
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
      subtitle: 'Technical Director & Architecture',
      profile: 'P2 · ChatGPT Codex',
      identityColors: p2Colors,
      monitor: codexMon
    },
    {
      id: 'claude-monitor',
      x: 308,
      cx: 438,
      title: 'Claude Opus 5.5',
      subtitle: 'COO & Synthesis',
      profile: 'P1 · Claude Code',
      identityColors: p1Colors,
      monitor: claudeMon
    },
    {
      id: 'antigravity-opus-head',
      x: 592,
      cx: 722,
      title: 'Claude Opus 5.5 (Fallback)',
      subtitle: 'Fallback COO · Quota Reserve',
      profile: 'P1 · Antigravity Opus',
      identityColors: p1Colors,
      monitor: opusMon
    },
    {
      id: 'antigravity-monitor',
      x: 876,
      cx: 1006,
      title: 'Gemini 4 Carbon',
      subtitle: 'Context, UI/UX & Orchestration',
      profile: 'P3 · Antigravity Gemini',
      identityColors: p3Colors,
      monitor: agMon
    }
  ];

  const lifecycleNodes: LifecycleDiagramNode[] = [
    { id: 'planned', x: 20, label: '1. Planned / Inbox', sublabel: 'Triage & Spec', count: `${plannedCount} item(s)`, colors: neutralColors },
    { id: 'ready', x: 249, label: '2. Ready', sublabel: 'Maintainer Trigger', count: `${readyCount} ready`, colors: okColors },
    { id: 'in-progress', x: 478, label: '3. In progress', sublabel: 'Worktree + Sub-Agents', count: `${inProgressCount} active`, colors: warnColors },
    { id: 'in-review', x: 707, label: '4. In review', sublabel: 'CI + Sonar + P1 + X-Fam', count: `${openPrCount} open PR(s)`, colors: warnColors },
    { id: 'done', x: 936, label: '5. Done', sublabel: 'Auto-Merge + Hygiene', count: `${mergedCount} merged`, colors: okColors }
  ];

  return {
    summary,
    summaryTone,
    openPrCount,
    participantSeatCount,
    worktreeCount: snapshot.hygiene.worktrees.length,
    monitorBoxes,
    topologyDetails,
    lifecycleNodes,
    stageDetails,
    colors: { okColors, warnColors, dangerColors, neutralColors, p1Colors, p2Colors, p3Colors, p4Colors, triadColors }
  };
}
