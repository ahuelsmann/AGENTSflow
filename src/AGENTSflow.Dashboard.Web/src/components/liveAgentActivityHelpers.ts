import type {
  ActiveIssueInfo,
  ActiveSubAgentInfo,
  MonitorInfo,
  MultiWorkspaceSummary,
  WorktreeInfo,
  WorkspaceScope
} from '../types/dashboard';
import { normalizeSubAgentModel } from './ActiveAgentsStrip';
import { isSafeHttpUrl } from './kanbanTextHelpers';
import { formatWorkspaceDisplayName, normalizeWorkspaceScope } from './shared/projectScope';

export interface LiveSubAgentEntry {
  key: string;
  conversationId: string;
  shortId: string;
  parentMonitorId: string;
  parentDisplayName: string;
  parentProfile: string;
  parentLastActivityUtc?: string | null;
  model: string;
  profile: string;
  taskLabel: string;
  status: string;
  workspaceId: string | null;
  projectLabel: string | null;
  issueNumber: number | null;
  issueTitle: string | null;
  issueUrl: string | null;
  branchLabel: string | null;
  evidenceSource: string;
  isAggregateFallback: boolean;
}

const CANONICAL_MASTER_ORDER: readonly string[] = [
  'codex-monitor',
  'claude-monitor',
  'antigravity-opus-head',
  'antigravity-monitor'
];

export function sortMasterMonitors(monitors: readonly MonitorInfo[]): MonitorInfo[] {
  const rank = new Map<string, number>();
  CANONICAL_MASTER_ORDER.forEach((id, idx) => rank.set(id, idx));
  return [...monitors].sort((a, b) => {
    const ra = rank.get(a.id) ?? 99;
    const rb = rank.get(b.id) ?? 99;
    if (ra !== rb) return ra - rb;
    return a.displayName.localeCompare(b.displayName);
  });
}

function extractIssueFromText(text: string | null | undefined): number | null {
  if (!text) return null;
  const match = /(?:^|[\s(/\-_])(?:#|issue[-_\s]?#?)(\d{1,6})(?=$|[\s)/\-_,.:;])/i.exec(text);
  if (!match) return null;
  const parsed = Number.parseInt(match[1], 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
}

function inferWorkspaceFromText(text: string | null | undefined): string | null {
  if (!text) return null;
  const match = /\b(AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\b/i.exec(text);
  if (!match) return null;
  return normalizeWorkspaceScope(match[1]);
}

function inferParentMonitor(
  sub: ActiveSubAgentInfo,
  monitors: readonly MonitorInfo[]
): MonitorInfo | undefined {
  const lowerModel = sub.model.toLowerCase();
  if (/opus|sonnet|haiku|claude/.test(lowerModel)) {
    const isAntigravity = /antigravity/i.test(sub.evidenceSource);
    const preferredId = isAntigravity ? 'antigravity-opus-head' : 'claude-monitor';
    return (
      monitors.find((m) => m.id === preferredId) ??
      monitors.find((m) => m.id === 'claude-monitor' || m.id === 'antigravity-opus-head')
    );
  }
  if (/gpt|sol|astra|codex/.test(lowerModel) && !/gpt-oss|120b/.test(lowerModel)) {
    return monitors.find((m) => m.id === 'codex-monitor');
  }
  return monitors.find((m) => m.id === 'antigravity-monitor');
}

function collectNonMainWorktrees(
  worktrees: readonly WorktreeInfo[] | null | undefined,
  multiWorkspace: MultiWorkspaceSummary | null | undefined
): WorktreeInfo[] {
  const seen = new Set<string>();
  const collected: WorktreeInfo[] = [];

  const pushWt = (wt: WorktreeInfo, overrideWs?: string | null) => {
    if (wt.isMain || wt.branch.toLowerCase() === 'main') return;
    const ws = normalizeWorkspaceScope(wt.workspaceId ?? overrideWs ?? undefined);
    const key = `${ws ?? ''}|${wt.branch}|${wt.folderName}`;
    if (seen.has(key)) return;
    seen.add(key);
    collected.push({ ...wt, workspaceId: ws });
  };

  for (const wt of worktrees ?? []) pushWt(wt);
  for (const pod of multiWorkspace?.projects ?? []) {
    for (const wt of pod.activeWorktrees ?? []) pushWt(wt, pod.workspaceId);
  }

  return collected;
}

function isGenericRoleLabel(role: string | null | undefined): boolean {
  const trimmed = (role ?? '').trim();
  return !trimmed || /^(?:subagent|codex subagent)$/i.test(trimmed);
}

export function resolveLiveSubAgentEntries(params: {
  monitors: readonly MonitorInfo[];
  activeIssues?: readonly ActiveIssueInfo[] | null;
  worktrees?: readonly WorktreeInfo[] | null;
  multiWorkspace?: MultiWorkspaceSummary | null;
  selectedWorkspace?: WorkspaceScope;
  snapshotWorkspaceId?: string | null;
}): LiveSubAgentEntry[] {
  const {
    monitors,
    activeIssues,
    worktrees,
    multiWorkspace,
    selectedWorkspace = 'all',
    snapshotWorkspaceId
  } = params;
  const openIssues = (activeIssues ?? []).filter(
    (i) => !['CLOSED', 'MERGED'].includes(i.gitHubState.toUpperCase())
  );
  const nonMainWorktrees = collectNonMainWorktrees(worktrees, multiWorkspace);

  const byConvId = new Map<string, { sub: ActiveSubAgentInfo; parent?: MonitorInfo }>();

  for (const monitor of monitors) {
    for (const sub of monitor.activeSubAgents ?? []) {
      byConvId.set(sub.conversationId, { sub, parent: monitor });
    }
  }

  for (const issue of openIssues) {
    for (const sub of issue.activeSubAgents ?? []) {
      const existing = byConvId.get(sub.conversationId);
      const mergedSub: ActiveSubAgentInfo = existing
        ? {
            ...existing.sub,
            ...sub,
            role: isGenericRoleLabel(sub.role) ? existing.sub.role : sub.role,
            workspaceId: sub.workspaceId ?? existing.sub.workspaceId ?? issue.workspaceId,
            issueNumber: sub.issueNumber ?? existing.sub.issueNumber ?? issue.number
          }
        : {
            ...sub,
            workspaceId: sub.workspaceId ?? issue.workspaceId,
            issueNumber: sub.issueNumber ?? issue.number
          };
      byConvId.set(sub.conversationId, {
        sub: mergedSub,
        parent: existing?.parent ?? inferParentMonitor(mergedSub, monitors)
      });
    }
  }

  const countTrackedForMonitor = (monitor: MonitorInfo): number => {
    let count = 0;
    for (const entry of byConvId.values()) {
      if (entry.parent?.id === monitor.id) count += 1;
    }
    return count;
  };

  const entries: LiveSubAgentEntry[] = [];

  for (const { sub, parent } of byConvId.values()) {
    const resolvedIssueNumber = sub.issueNumber ?? extractIssueFromText(sub.role);
    const rawWs = normalizeWorkspaceScope(sub.workspaceId) ?? inferWorkspaceFromText(sub.role);
    const normalizedSelectedScope = normalizeWorkspaceScope(selectedWorkspace);
    const normalizedSnapshotScope = normalizeWorkspaceScope(snapshotWorkspaceId);
    const isAllScope =
      (!normalizedSelectedScope || normalizedSelectedScope === 'all') &&
      (!normalizedSnapshotScope || normalizedSnapshotScope === 'all');

    // When scoped to a single workspace, activeIssues only contains that workspace's issues,
    // so never treat uniqueness inside a filtered payload as proof of workspace ownership.
    const matchedIssue =
      resolvedIssueNumber !== null
        ? rawWs
          ? openIssues.find(
              (i) =>
                i.number === resolvedIssueNumber &&
                normalizeWorkspaceScope(i.workspaceId) === rawWs
            )
          : isAllScope && openIssues.filter((i) => i.number === resolvedIssueNumber).length === 1
            ? openIssues.find((i) => i.number === resolvedIssueNumber)
            : undefined
        : undefined;

    const resolvedWs = rawWs ?? normalizeWorkspaceScope(matchedIssue?.workspaceId);

    const matchedWorktree =
      resolvedIssueNumber !== null
        ? resolvedWs
          ? nonMainWorktrees.find(
              (wt) =>
                normalizeWorkspaceScope(wt.workspaceId) === resolvedWs &&
                (extractIssueFromText(wt.branch) === resolvedIssueNumber ||
                  extractIssueFromText(wt.folderName) === resolvedIssueNumber)
            )
          : isAllScope
            ? (() => {
                const candidates = nonMainWorktrees.filter(
                  (wt) =>
                    extractIssueFromText(wt.branch) === resolvedIssueNumber ||
                    extractIssueFromText(wt.folderName) === resolvedIssueNumber
                );
                return candidates.length === 1 ? candidates[0] : undefined;
              })()
            : undefined
        : undefined;

    const normModel = normalizeSubAgentModel(sub.model, parent?.model ?? 'Gemini 4 Neon');
    const taskLabel = !isGenericRoleLabel(sub.role)
      ? sub.role.trim()
      : matchedIssue?.title ?? matchedWorktree?.branch ?? 'Running Sub-Agent';

    const projectLabel =
      matchedIssue?.projectDisplayName ??
      matchedWorktree?.projectDisplayName ??
      (resolvedWs ? formatWorkspaceDisplayName(resolvedWs) : null);

    entries.push({
      key: sub.conversationId,
      conversationId: sub.conversationId,
      shortId: sub.shortId,
      parentMonitorId: parent?.id ?? 'unknown',
      parentDisplayName: parent?.displayName ?? 'Swarm Master',
      parentProfile: parent?.profile ?? sub.profile,
      parentLastActivityUtc: parent?.lastActivityUtc ?? null,
      model: normModel.model,
      profile: sub.profile || normModel.profile,
      taskLabel,
      status: sub.status || 'Active',
      workspaceId: resolvedWs,
      projectLabel,
      issueNumber: resolvedIssueNumber,
      issueTitle: matchedIssue?.title ?? null,
      issueUrl: matchedIssue && isSafeHttpUrl(matchedIssue.url) ? matchedIssue.url : null,
      branchLabel: matchedWorktree?.branch ?? null,
      evidenceSource: sub.evidenceSource || 'Runtime',
      isAggregateFallback: false
    });
  }

  for (const monitor of monitors) {
    const totalCount = monitor.activeSubAgentCount ?? 0;
    if (totalCount <= 0 || countTrackedForMonitor(monitor) > 0) {
      continue;
    }

    const byModel = monitor.activeSubAgentsByModel;
    if (byModel && Object.keys(byModel).length > 0) {
      for (const [rawModel, count] of Object.entries(byModel)) {
        if (!count || count <= 0) continue;
        const norm = normalizeSubAgentModel(rawModel, monitor.model ?? 'Gemini 4 Neon');
        entries.push({
          key: `agg:${monitor.id}:${norm.model}`,
          conversationId: `agg:${monitor.id}:${norm.model}`,
          shortId: `${count}×`,
          parentMonitorId: monitor.id,
          parentDisplayName: monitor.displayName,
          parentProfile: monitor.profile,
          parentLastActivityUtc: monitor.lastActivityUtc ?? null,
          model: norm.model,
          profile: norm.profile,
          taskLabel: `${count} active ${count === 1 ? 'session' : 'sessions'}`,
          status: 'Active',
          workspaceId: null,
          projectLabel: null,
          issueNumber: null,
          issueTitle: null,
          issueUrl: null,
          branchLabel: null,
          evidenceSource: monitor.tool,
          isAggregateFallback: true
        });
      }
    }
  }

  const normalizedScope = normalizeWorkspaceScope(selectedWorkspace) ?? 'all';
  const filtered =
    normalizedScope === 'all'
      ? entries
      : entries.filter((e) => !e.workspaceId || e.workspaceId === normalizedScope);

  const shortIdCounts = new Map<string, number>();
  for (const entry of filtered) {
    if (!entry.isAggregateFallback && entry.shortId) {
      shortIdCounts.set(entry.shortId, (shortIdCounts.get(entry.shortId) ?? 0) + 1);
    }
  }

  const usedDisambiguatedIds = new Set<string>();
  const disambiguated = filtered.map((entry) => {
    if (entry.isAggregateFallback || !entry.shortId || (shortIdCounts.get(entry.shortId) ?? 0) <= 1) {
      return entry;
    }

    const tail = entry.conversationId.length > 10 ? entry.conversationId.slice(-4) : entry.conversationId;
    let candidate = tail && tail !== entry.shortId ? `${entry.shortId}…${tail}` : entry.conversationId;
    if (usedDisambiguatedIds.has(candidate)) {
      candidate = entry.conversationId;
    }
    usedDisambiguatedIds.add(candidate);
    return { ...entry, shortId: candidate };
  });

  return disambiguated.sort((a, b) => {
    const aHasIssue = a.issueNumber !== null ? 0 : 1;
    const bHasIssue = b.issueNumber !== null ? 0 : 1;
    if (aHasIssue !== bHasIssue) return aHasIssue - bHasIssue;
    if (a.isAggregateFallback !== b.isAggregateFallback) return a.isAggregateFallback ? 1 : -1;
    const parentCmp = a.parentDisplayName.localeCompare(b.parentDisplayName);
    if (parentCmp !== 0) return parentCmp;
    return a.shortId.localeCompare(b.shortId);
  });
}
