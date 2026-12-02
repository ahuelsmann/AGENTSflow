import type { DashboardSnapshot, WorkspaceScope } from '../types/dashboard';
import type {
  FlowDeckApprovalDto,
  FlowDeckEventDto,
  FlowDeckLogsCatalogResponse,
  FlowDeckLogSourceDto,
  FlowDeckLogTailDto,
  FlowDeckOverviewDto,
  FlowDeckSessionDto,
  FlowDeckThreadDto,
  FlowDeckThreadEventsResponse,
  FlowDeckTurnDto,
  ResolveApprovalRequest,
  SubmitTurnPromptRequest
} from '../types/flowdeckTypes';
import { synthesizeOverviewFromSnapshot } from '../components/flowdeck/flowDeckSynthesis';

export const FLOWDECK_REQUESTED_WITH = 'FlowDeck';

export class FlowDeckCommandError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = 'FlowDeckCommandError';
    this.status = status;
  }
}

export function createCommandId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return `cmd-${Date.now()}-${Math.random().toString(16).slice(2, 10)}`;
}

function readHeaders(): HeadersInit {
  return {
    Accept: 'application/json',
    'X-Requested-With': FLOWDECK_REQUESTED_WITH
  };
}

function normalizeThread(raw: Partial<FlowDeckThreadDto> & { id?: string }): FlowDeckThreadDto {
  return {
    threadId: raw.threadId ?? raw.id ?? 'thread-unknown',
    workspaceId: raw.workspaceId ?? 'agentsflow',
    title: raw.title ?? 'Conversation Thread',
    issueNumber: raw.issueNumber ?? null,
    prNumber: raw.prNumber ?? null,
    status: raw.status ?? 'active',
    leadAgent: raw.leadAgent ?? null,
    unreadCount: raw.unreadCount ?? 0,
    pendingApprovalCount: raw.pendingApprovalCount ?? 0,
    updatedAtUtc: raw.updatedAtUtc ?? new Date(0).toISOString(),
    synthetic: Boolean(raw.synthetic)
  };
}

function normalizeTurn(
  raw: Partial<FlowDeckTurnDto> & {
    id?: string;
    author?: string;
    agentId?: string;
    promptMarkdown?: string;
    body?: string;
    content?: string;
  }
): FlowDeckTurnDto {
  return {
    turnId: raw.turnId ?? raw.id ?? 'turn-unknown',
    threadId: raw.threadId ?? '',
    workspaceId: raw.workspaceId ?? null,
    sender: raw.sender ?? raw.author ?? raw.agentId ?? 'operator',
    targetAgentId: raw.targetAgentId ?? null,
    role: raw.role ?? 'operator',
    mode: raw.mode ?? null,
    issueNumber: raw.issueNumber ?? null,
    contentMarkdown: raw.contentMarkdown ?? raw.promptMarkdown ?? raw.body ?? raw.content ?? '',
    status: raw.status ?? 'completed',
    createdAtUtc: raw.createdAtUtc ?? new Date(0).toISOString()
  };
}

function normalizeApproval(
  raw: Partial<FlowDeckApprovalDto> & {
    id?: string;
    summary?: string;
    descriptionMarkdown?: string;
    expectedSubjectRef?: string;
  }
): FlowDeckApprovalDto {
  return {
    approvalId: raw.approvalId ?? raw.id ?? 'approval-unknown',
    threadId: raw.threadId ?? null,
    workspaceId: raw.workspaceId ?? 'agentsflow',
    issueNumber: raw.issueNumber ?? null,
    kind: raw.kind ?? 'plan_approval',
    title: raw.title ?? null,
    summaryMarkdown: raw.summaryMarkdown ?? raw.summary ?? raw.descriptionMarkdown ?? '',
    requestedBy: raw.requestedBy ?? 'swarm-agent',
    subjectRef: raw.subjectRef ?? raw.expectedSubjectRef ?? 'HEAD',
    version: typeof raw.version === 'number' ? raw.version : 1,
    status: raw.status ?? 'pending',
    resolvedBy: raw.resolvedBy ?? null,
    decisionNote: raw.decisionNote ?? null,
    createdAtUtc: raw.createdAtUtc ?? new Date(0).toISOString(),
    resolvedAtUtc: raw.resolvedAtUtc ?? null
  };
}

function normalizeEvent(
  raw: Partial<FlowDeckEventDto> & {
    sequence?: number;
    id?: number;
    kind?: string;
    type?: string;
    summary?: string;
    payload?: string;
    content?: string;
  },
  index: number
): FlowDeckEventDto {
  const eventType = raw.eventType ?? raw.kind ?? raw.type ?? 'status';
  return {
    seq: typeof raw.seq === 'number' ? raw.seq : (raw.sequence ?? raw.id ?? index + 1),
    threadId: raw.threadId ?? '',
    turnId: raw.turnId ?? null,
    agentId: raw.agentId ?? null,
    eventType,
    title: raw.title ?? raw.summary ?? eventType,
    detailMarkdown: raw.detailMarkdown ?? raw.payload ?? raw.content ?? null,
    createdAtUtc: raw.createdAtUtc ?? new Date(0).toISOString()
  };
}

export async function fetchFlowDeckSession(signal?: AbortSignal): Promise<FlowDeckSessionDto> {
  const response = await fetch('/api/flowdeck/session', {
    method: 'GET',
    headers: readHeaders(),
    signal
  });

  if (response.status === 404) {
    return {
      actionsEnabled: false,
      token: null,
      canResolveApprovals: false,
      canDispatchTurns: false
    };
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} loading /api/flowdeck/session`);
  }

  const data = (await response.json()) as Partial<FlowDeckSessionDto>;
  const actionsEnabled = Boolean(data.actionsEnabled);
  return {
    actionsEnabled,
    token: data.token ?? null,
    canResolveApprovals: Boolean(actionsEnabled && (data.canResolveApprovals ?? false)),
    canDispatchTurns: Boolean(actionsEnabled && (data.canDispatchTurns ?? false))
  };
}

export async function fetchFlowDeckOverview(
  workspace: WorkspaceScope,
  snapshotFallback?: DashboardSnapshot | null,
  signal?: AbortSignal
): Promise<FlowDeckOverviewDto> {
  const params = new URLSearchParams();
  if (workspace) {
    params.set('workspace', workspace);
  }
  const query = params.toString();
  const endpoint = query ? `/api/flowdeck/overview?${query}` : '/api/flowdeck/overview';
  const response = await fetch(endpoint, {
    method: 'GET',
    headers: readHeaders(),
    signal
  });

  if (response.status === 404) {
    return synthesizeOverviewFromSnapshot(snapshotFallback, workspace);
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} loading ${endpoint}`);
  }

  const raw = (await response.json()) as {
    threads?: Partial<FlowDeckThreadDto>[];
    turns?: Partial<FlowDeckTurnDto>[];
    approvals?: Partial<FlowDeckApprovalDto>[];
  };

  return {
    threads: (raw.threads ?? []).map(normalizeThread),
    turns: (raw.turns ?? []).map(normalizeTurn),
    approvals: (raw.approvals ?? []).map(normalizeApproval),
    fromSnapshotFallback: false
  };
}

export async function fetchFlowDeckThreadEvents(
  threadId: string,
  afterSeq = 0,
  signal?: AbortSignal
): Promise<FlowDeckThreadEventsResponse> {
  if (!threadId || threadId.startsWith('synth:')) {
    return { events: [] };
  }

  const endpoint = `/api/flowdeck/threads/${encodeURIComponent(threadId)}/events?afterSeq=${afterSeq}`;
  const response = await fetch(endpoint, {
    method: 'GET',
    headers: readHeaders(),
    signal
  });

  if (response.status === 404) {
    return { events: [] };
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} loading ${endpoint}`);
  }

  const raw = (await response.json()) as { events?: Partial<FlowDeckEventDto>[] };
  return {
    events: (raw.events ?? []).map((ev, idx) => normalizeEvent(ev, idx))
  };
}

export async function fetchFlowDeckLogSources(
  signal?: AbortSignal
): Promise<FlowDeckLogsCatalogResponse> {
  const response = await fetch('/api/flowdeck/logs', {
    method: 'GET',
    headers: readHeaders(),
    signal
  });

  if (response.status === 404) {
    return { sources: [] };
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} loading /api/flowdeck/logs`);
  }

  const raw = (await response.json()) as {
    sources?: (Partial<FlowDeckLogSourceDto> & { id?: string })[];
  };
  return {
    sources: (raw.sources ?? []).map((src) => ({
      sourceId: src.sourceId ?? src.id ?? 'log-unknown',
      tool: src.tool ?? 'Agent',
      displayName: src.displayName ?? src.sourceId ?? 'Session Log',
      lastModifiedUtc: src.lastModifiedUtc ?? null,
      sizeBytes: typeof src.sizeBytes === 'number' ? src.sizeBytes : 0
    }))
  };
}

export async function fetchFlowDeckLogTail(
  sourceId: string,
  maxLines = 120,
  signal?: AbortSignal
): Promise<FlowDeckLogTailDto> {
  const endpoint = `/api/flowdeck/logs/tail?sourceId=${encodeURIComponent(sourceId)}&maxLines=${maxLines}`;
  const response = await fetch(endpoint, {
    method: 'GET',
    headers: readHeaders(),
    signal
  });

  if (response.status === 404) {
    return {
      sourceId,
      tool: 'Agent',
      displayName: sourceId,
      lines: [],
      truncated: false
    };
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} loading ${endpoint}`);
  }

  const raw = (await response.json()) as Partial<FlowDeckLogTailDto>;
  return {
    sourceId: raw.sourceId ?? sourceId,
    tool: raw.tool ?? 'Agent',
    displayName: raw.displayName ?? sourceId,
    lines: Array.isArray(raw.lines) ? raw.lines : [],
    truncated: Boolean(raw.truncated)
  };
}

async function readCommandErrorMessage(response: Response, fallback: string): Promise<string> {
  try {
    const payload = (await response.json()) as {
      detail?: string;
      message?: string;
      error?: string;
      title?: string;
    };
    return payload.detail ?? payload.message ?? payload.error ?? payload.title ?? fallback;
  } catch {
    return fallback;
  }
}

export async function resolveFlowDeckApproval(
  session: FlowDeckSessionDto,
  request: ResolveApprovalRequest
): Promise<FlowDeckApprovalDto | null> {
  if (!session.actionsEnabled || !session.token || !session.canResolveApprovals) {
    throw new FlowDeckCommandError(403, 'Approval resolution is not enabled on this session.');
  }

  const endpoint = `/api/flowdeck/commands/approvals/${encodeURIComponent(request.approvalId)}/resolve`;
  const response = await fetch(endpoint, {
    method: 'POST',
    headers: {
      Accept: 'application/json',
      'Content-Type': 'application/json',
      'X-FlowDeck-Token': session.token,
      'X-Requested-With': FLOWDECK_REQUESTED_WITH
    },
    body: JSON.stringify({
      commandId: createCommandId(),
      expectedVersion: request.expectedVersion,
      expectedSubjectRef: request.expectedSubjectRef,
      decision: request.decision,
      note: request.note
    })
  });

  if (!response.ok) {
    const defaultMsg =
      response.status === 409
        ? 'Approval state changed on another session (HTTP 409 Conflict). Refresh to review the latest version.'
        : response.status === 410
          ? 'This approval request has expired or been superseded (HTTP 410 Gone).'
          : `Failed to resolve approval (HTTP ${response.status}).`;
    const detail = await readCommandErrorMessage(response, defaultMsg);
    throw new FlowDeckCommandError(response.status, detail);
  }

  try {
    const json = (await response.json()) as { approval?: Partial<FlowDeckApprovalDto> } & Partial<FlowDeckApprovalDto>;
    const candidate = json.approval ?? json;
    if (candidate && (candidate.approvalId || candidate.status)) {
      return normalizeApproval({ ...candidate, approvalId: candidate.approvalId ?? request.approvalId });
    }
  } catch {
    // Allow 200/202/204 empty or command-ack responses.
  }

  return null;
}

export async function submitFlowDeckTurnPrompt(
  session: FlowDeckSessionDto,
  request: SubmitTurnPromptRequest
): Promise<FlowDeckTurnDto | null> {
  if (!session.actionsEnabled || !session.token || !session.canDispatchTurns) {
    throw new FlowDeckCommandError(403, 'Turn prompt dispatch is not enabled on this session.');
  }

  const response = await fetch('/api/flowdeck/commands/turns', {
    method: 'POST',
    headers: {
      Accept: 'application/json',
      'Content-Type': 'application/json',
      'X-FlowDeck-Token': session.token,
      'X-Requested-With': FLOWDECK_REQUESTED_WITH
    },
    body: JSON.stringify({
      commandId: createCommandId(),
      workspaceId: request.workspaceId,
      threadId: request.threadId,
      targetAgentId: request.targetAgentId,
      mode: request.mode,
      issueNumber: request.issueNumber,
      promptMarkdown: request.promptMarkdown
    })
  });

  if (!response.ok) {
    const detail = await readCommandErrorMessage(
      response,
      `Failed to enqueue orchestrator prompt (HTTP ${response.status}).`
    );
    throw new FlowDeckCommandError(response.status, detail);
  }

  try {
    const json = (await response.json()) as {
      turn?: Partial<FlowDeckTurnDto> & { promptMarkdown?: string };
    } & Partial<FlowDeckTurnDto> & { promptMarkdown?: string };
    const candidate = json.turn ?? json;
    if (candidate && (candidate.turnId || candidate.contentMarkdown || candidate.promptMarkdown)) {
      return normalizeTurn(candidate);
    }
  } catch {
    // Allow 202 empty or command-ack responses.
  }

  return null;
}
