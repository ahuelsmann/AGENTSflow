import {
  canonicalWorkspaceId,
  formatWorkspaceDisplayName
} from '../shared/projectScope';
import type {
  DashboardSnapshot,
  SwarmBusMessageInfo,
  SwarmBusProjectStateInfo,
  SwarmBusResponse,
  WorkspaceScope
} from '../../types/dashboard';
import type {
  FlowDeckApprovalDto,
  FlowDeckEventDto,
  FlowDeckOverviewDto,
  FlowDeckStreamItem,
  FlowDeckThreadDto,
  FlowDeckTurnDto
} from '../../types/flowdeckTypes';

type SwarmBusWithAlias = SwarmBusResponse & {
  projectStates?: SwarmBusProjectStateInfo[] | null;
};

function matchesScope(rawWorkspaceId: string | null | undefined, scope: WorkspaceScope): boolean {
  if (!scope || scope === 'all') {
    return true;
  }
  const target = canonicalWorkspaceId(scope);
  const normalized = rawWorkspaceId ? canonicalWorkspaceId(rawWorkspaceId) : 'default';
  return normalized === target;
}

function safeParseMs(iso: string | null | undefined, fallbackMs = 0): number {
  if (!iso) {
    return fallbackMs;
  }
  const parsed = Date.parse(iso);
  return Number.isNaN(parsed) ? fallbackMs : parsed;
}

function resolveProjectStates(swarmBus?: SwarmBusResponse | null): SwarmBusProjectStateInfo[] {
  if (!swarmBus) {
    return [];
  }
  const aliased = swarmBus as SwarmBusWithAlias;
  return aliased.projects ?? aliased.projectStates ?? [];
}

export function synthesizeOverviewFromSnapshot(
  snapshot: DashboardSnapshot | null | undefined,
  selectedWorkspace: WorkspaceScope = 'all'
): FlowDeckOverviewDto {
  const swarmBus = snapshot?.swarmBus;
  const fallbackIso = swarmBus?.generatedAtUtc ?? snapshot?.generatedAtUtc ?? new Date(0).toISOString();
  const threadsByKey = new Map<string, FlowDeckThreadDto>();

  const issueTitles = new Map<string, string>();
  for (const issue of snapshot?.pipeline?.activeIssues ?? []) {
    const ws = canonicalWorkspaceId(issue.workspaceId ?? 'agentsflow');
    issueTitles.set(`${ws}#${issue.number}`, issue.title);
    issueTitles.set(`any#${issue.number}`, issue.title);
  }

  const upsertThread = (candidate: FlowDeckThreadDto) => {
    const existing = threadsByKey.get(candidate.threadId);
    if (!existing) {
      threadsByKey.set(candidate.threadId, candidate);
      return;
    }
    const newerIso =
      safeParseMs(candidate.updatedAtUtc) > safeParseMs(existing.updatedAtUtc)
        ? candidate.updatedAtUtc
        : existing.updatedAtUtc;
    threadsByKey.set(candidate.threadId, {
      ...existing,
      title: existing.title || candidate.title,
      status: existing.status === 'active' || candidate.status === 'active' ? 'active' : existing.status,
      leadAgent: existing.leadAgent ?? candidate.leadAgent,
      unreadCount: (existing.unreadCount ?? 0) + (candidate.unreadCount ?? 0),
      prNumber: existing.prNumber ?? candidate.prNumber,
      updatedAtUtc: newerIso
    });
  };

  for (const project of resolveProjectStates(swarmBus)) {
    if (!matchesScope(project.workspaceId, selectedWorkspace)) {
      continue;
    }
    const ws = canonicalWorkspaceId(project.workspaceId || 'agentsflow');
    const label = formatWorkspaceDisplayName(ws);
    const goalSuffix = project.activeGoal?.trim() ? ` · ${project.activeGoal.trim()}` : ' · Orchestrator Stream';
    upsertThread({
      threadId: `synth:${ws}:workspace`,
      workspaceId: ws,
      title: `${label}${goalSuffix}`,
      issueNumber: null,
      status: project.isLeadActive ? 'active' : 'idle',
      leadAgent: project.leadAgent ?? null,
      unreadCount: 0,
      pendingApprovalCount: 0,
      updatedAtUtc: project.updatedAtUtc || fallbackIso,
      synthetic: true
    });
  }

  for (const subTask of swarmBus?.subTasks ?? []) {
    if (!matchesScope(subTask.workspaceId, selectedWorkspace)) {
      continue;
    }
    const ws = canonicalWorkspaceId(subTask.workspaceId || 'agentsflow');
    if (subTask.issueNumber) {
      const knownTitle =
        issueTitles.get(`${ws}#${subTask.issueNumber}`) ??
        issueTitles.get(`any#${subTask.issueNumber}`) ??
        subTask.title;
      upsertThread({
        threadId: `synth:${ws}:issue:${subTask.issueNumber}`,
        workspaceId: ws,
        title: `#${subTask.issueNumber} · ${knownTitle}`,
        issueNumber: subTask.issueNumber,
        status: subTask.status === 'in_progress' || subTask.status === 'reviewing' ? 'active' : 'idle',
        leadAgent: subTask.ownerAgent ?? null,
        unreadCount: 0,
        pendingApprovalCount: 0,
        updatedAtUtc: subTask.updatedAtUtc || fallbackIso,
        synthetic: true
      });
    }
  }

  for (const session of swarmBus?.sessions ?? []) {
    if (!matchesScope(session.workspaceId, selectedWorkspace)) {
      continue;
    }
    const ws = canonicalWorkspaceId(session.workspaceId || 'agentsflow');
    const isBusy = session.effectiveState !== 'idle' && session.effectiveState !== 'offline';
    if (session.issueNumber) {
      const knownTitle =
        issueTitles.get(`${ws}#${session.issueNumber}`) ??
        issueTitles.get(`any#${session.issueNumber}`) ??
        session.activity ??
        `Issue #${session.issueNumber}`;
      upsertThread({
        threadId: `synth:${ws}:issue:${session.issueNumber}`,
        workspaceId: ws,
        title: `#${session.issueNumber} · ${knownTitle}`,
        issueNumber: session.issueNumber,
        status: isBusy ? 'active' : 'idle',
        leadAgent: session.agent,
        unreadCount: 0,
        pendingApprovalCount: 0,
        updatedAtUtc: session.updatedAtUtc || fallbackIso,
        synthetic: true
      });
    } else {
      upsertThread({
        threadId: `synth:${ws}:workspace`,
        workspaceId: ws,
        title: `${formatWorkspaceDisplayName(ws)} · Orchestrator Stream`,
        issueNumber: null,
        status: isBusy ? 'active' : 'idle',
        leadAgent: session.agent,
        unreadCount: 0,
        pendingApprovalCount: 0,
        updatedAtUtc: session.updatedAtUtc || fallbackIso,
        synthetic: true
      });
    }
  }

  for (const msg of swarmBus?.recentMessages ?? []) {
    if (!matchesScope(msg.workspaceId, selectedWorkspace)) {
      continue;
    }
    const ws = canonicalWorkspaceId(msg.workspaceId || 'agentsflow');
    const unreadInc = msg.status === 'unread' ? 1 : 0;
    if (msg.issueNumber) {
      const knownTitle =
        issueTitles.get(`${ws}#${msg.issueNumber}`) ??
        issueTitles.get(`any#${msg.issueNumber}`) ??
        msg.topic;
      upsertThread({
        threadId: `synth:${ws}:issue:${msg.issueNumber}`,
        workspaceId: ws,
        title: `#${msg.issueNumber} · ${knownTitle}`,
        issueNumber: msg.issueNumber,
        prNumber: msg.prNumber ?? null,
        status: unreadInc > 0 ? 'active' : 'idle',
        leadAgent: msg.sender,
        unreadCount: unreadInc,
        pendingApprovalCount: 0,
        updatedAtUtc: msg.createdAtUtc || fallbackIso,
        synthetic: true
      });
    } else {
      upsertThread({
        threadId: `synth:${ws}:workspace`,
        workspaceId: ws,
        title: `${formatWorkspaceDisplayName(ws)} · ${msg.topic || 'Swarm Bus'}`,
        issueNumber: null,
        prNumber: msg.prNumber ?? null,
        status: unreadInc > 0 ? 'active' : 'idle',
        leadAgent: msg.sender,
        unreadCount: unreadInc,
        pendingApprovalCount: 0,
        updatedAtUtc: msg.createdAtUtc || fallbackIso,
        synthetic: true
      });
    }
  }

  if (threadsByKey.size === 0) {
    const defaultWs =
      selectedWorkspace && selectedWorkspace !== 'all'
        ? canonicalWorkspaceId(selectedWorkspace)
        : canonicalWorkspaceId(snapshot?.selectedWorkspaceId ?? 'agentsflow');
    threadsByKey.set(`synth:${defaultWs}:workspace`, {
      threadId: `synth:${defaultWs}:workspace`,
      workspaceId: defaultWs,
      title: `${formatWorkspaceDisplayName(defaultWs)} · Orchestrator Stream`,
      issueNumber: null,
      status: 'idle',
      unreadCount: 0,
      pendingApprovalCount: 0,
      updatedAtUtc: fallbackIso,
      synthetic: true
    });
  }

  const threads = Array.from(threadsByKey.values()).sort(
    (a, b) => safeParseMs(b.updatedAtUtc) - safeParseMs(a.updatedAtUtc)
  );

  return {
    threads,
    turns: [],
    approvals: [],
    fromSnapshotFallback: true
  };
}

export function mergeThreadsWithSwarmBus(
  overview: FlowDeckOverviewDto,
  snapshot: DashboardSnapshot | null | undefined,
  selectedWorkspace: WorkspaceScope = 'all'
): FlowDeckThreadDto[] {
  const synthesized = synthesizeOverviewFromSnapshot(snapshot, selectedWorkspace).threads;
  const result: FlowDeckThreadDto[] = [];
  const seenIds = new Set<string>();
  const seenWorkspaceIssues = new Set<string>();

  const countPendingForThread = (thread: FlowDeckThreadDto): number => {
    const ws = canonicalWorkspaceId(thread.workspaceId || 'agentsflow');
    return overview.approvals.filter((a) => {
      if (a.status !== 'pending') {
        return false;
      }
      if (a.threadId && a.threadId === thread.threadId) {
        return true;
      }
      if (
        !a.threadId &&
        thread.issueNumber &&
        a.issueNumber === thread.issueNumber &&
        canonicalWorkspaceId(a.workspaceId || 'agentsflow') === ws
      ) {
        return true;
      }
      return false;
    }).length;
  };

  for (const explicit of overview.threads) {
    if (!matchesScope(explicit.workspaceId, selectedWorkspace)) {
      continue;
    }
    const ws = canonicalWorkspaceId(explicit.workspaceId || 'agentsflow');
    const pendingCount = Math.max(explicit.pendingApprovalCount ?? 0, countPendingForThread(explicit));
    result.push({ ...explicit, workspaceId: ws, pendingApprovalCount: pendingCount });
    seenIds.add(explicit.threadId);
    if (explicit.issueNumber) {
      seenWorkspaceIssues.add(`${ws}#${explicit.issueNumber}`);
    } else {
      seenWorkspaceIssues.add(`${ws}#workspace`);
    }
  }

  for (const synth of synthesized) {
    const ws = canonicalWorkspaceId(synth.workspaceId || 'agentsflow');
    const issueKey = synth.issueNumber ? `${ws}#${synth.issueNumber}` : `${ws}#workspace`;
    if (seenIds.has(synth.threadId) || seenWorkspaceIssues.has(issueKey)) {
      continue;
    }
    const pendingCount = countPendingForThread(synth);
    result.push({ ...synth, pendingApprovalCount: pendingCount });
    seenIds.add(synth.threadId);
  }

  return result;
}

function messageMatchesThread(msg: SwarmBusMessageInfo, thread: FlowDeckThreadDto): boolean {
  const threadWs = canonicalWorkspaceId(thread.workspaceId || 'agentsflow');
  const msgWs = canonicalWorkspaceId(msg.workspaceId || 'agentsflow');
  if (msg.workspaceId && msg.workspaceId !== 'default' && msgWs !== threadWs) {
    return false;
  }
  if (thread.issueNumber) {
    return msg.issueNumber === thread.issueNumber;
  }
  return !msg.issueNumber;
}

export function buildThreadStreamItems(
  thread: FlowDeckThreadDto | null,
  turns: FlowDeckTurnDto[],
  approvals: FlowDeckApprovalDto[],
  events: FlowDeckEventDto[],
  busMessages: SwarmBusMessageInfo[]
): FlowDeckStreamItem[] {
  if (!thread) {
    return [];
  }

  const threadWs = canonicalWorkspaceId(thread.workspaceId || 'agentsflow');
  const items: FlowDeckStreamItem[] = [];

  for (const turn of turns) {
    const matchesDirect = turn.threadId === thread.threadId;
    const matchesIssue =
      !turn.threadId &&
      Boolean(thread.issueNumber) &&
      turn.issueNumber === thread.issueNumber &&
      canonicalWorkspaceId(turn.workspaceId ?? threadWs) === threadWs;
    if (matchesDirect || matchesIssue) {
      items.push({
        itemType: 'turn',
        id: `turn:${turn.turnId}`,
        sortMs: safeParseMs(turn.createdAtUtc),
        createdAtUtc: turn.createdAtUtc,
        turn
      });
    }
  }

  for (const approval of approvals) {
    const approvalWs = canonicalWorkspaceId(approval.workspaceId || threadWs);
    const matchesDirect = approval.threadId === thread.threadId;
    const matchesIssue =
      !approval.threadId &&
      Boolean(thread.issueNumber) &&
      approval.issueNumber === thread.issueNumber &&
      approvalWs === threadWs;
    const matchesWorkspaceFallback =
      !approval.threadId && !approval.issueNumber && !thread.issueNumber && approvalWs === threadWs;
    if (matchesDirect || matchesIssue || matchesWorkspaceFallback) {
      items.push({
        itemType: 'approval',
        id: `approval:${approval.approvalId}`,
        sortMs: safeParseMs(approval.createdAtUtc),
        createdAtUtc: approval.createdAtUtc,
        approval
      });
    }
  }

  for (const msg of busMessages) {
    if (messageMatchesThread(msg, thread)) {
      items.push({
        itemType: 'bus_message',
        id: `bus:${msg.id}`,
        sortMs: safeParseMs(msg.createdAtUtc),
        createdAtUtc: msg.createdAtUtc,
        message: msg
      });
    }
  }

  const threadEvents = events
    .filter((ev) => !ev.threadId || ev.threadId === thread.threadId)
    .slice()
    .sort((a, b) => a.seq - b.seq);

  if (threadEvents.length > 0) {
    let bucket: FlowDeckEventDto[] = [];
    const flushBucket = () => {
      if (bucket.length === 0) {
        return;
      }
      const first = bucket[0];
      items.push({
        itemType: 'event_group',
        id: `events:${first.seq}-${bucket[bucket.length - 1].seq}`,
        sortMs: safeParseMs(first.createdAtUtc),
        createdAtUtc: first.createdAtUtc,
        events: bucket
      });
      bucket = [];
    };

    for (const ev of threadEvents) {
      const prev = bucket[bucket.length - 1];
      if (
        prev &&
        prev.turnId &&
        ev.turnId &&
        prev.turnId !== ev.turnId
      ) {
        flushBucket();
      }
      bucket.push(ev);
    }
    flushBucket();
  }

  return items.sort((a, b) => {
    if (a.sortMs !== b.sortMs) {
      return a.sortMs - b.sortMs;
    }
    return a.id.localeCompare(b.id);
  });
}
