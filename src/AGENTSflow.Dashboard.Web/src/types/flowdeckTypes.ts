import type { SwarmBusMessageInfo } from './dashboard';

export interface FlowDeckSessionDto {
  actionsEnabled: boolean;
  token: string | null;
  canResolveApprovals?: boolean;
  canDispatchTurns?: boolean;
}

export type FlowDeckThreadStatus = 'active' | 'idle' | 'blocked' | 'resolved' | string;

export interface FlowDeckThreadDto {
  threadId: string;
  workspaceId: string;
  title: string;
  issueNumber?: number | null;
  prNumber?: number | null;
  status: FlowDeckThreadStatus;
  leadAgent?: string | null;
  unreadCount?: number;
  pendingApprovalCount?: number;
  updatedAtUtc: string;
  synthetic?: boolean;
}

export type FlowDeckPromptMode = 'review' | 'plan';

export interface FlowDeckTurnDto {
  turnId: string;
  threadId: string;
  workspaceId?: string | null;
  sender: string;
  targetAgentId?: string | null;
  role?: 'operator' | 'agent' | 'system' | string;
  mode?: FlowDeckPromptMode | string | null;
  issueNumber?: number | null;
  contentMarkdown: string;
  status?: 'queued' | 'running' | 'completed' | 'failed' | string;
  createdAtUtc: string;
}

export type FlowDeckApprovalKind =
  | 'plan_approval'
  | 'escalation'
  | 'permission_request'
  | 'round_breaker'
  | string;

export type FlowDeckApprovalDecision = 'approved' | 'rejected';

export type FlowDeckApprovalStatus =
  | 'pending'
  | 'approved'
  | 'rejected'
  | 'expired'
  | 'superseded'
  | string;

export interface FlowDeckApprovalDto {
  approvalId: string;
  threadId?: string | null;
  workspaceId: string;
  issueNumber?: number | null;
  kind: FlowDeckApprovalKind;
  title?: string | null;
  summaryMarkdown: string;
  requestedBy: string;
  subjectRef: string;
  version: number;
  status: FlowDeckApprovalStatus;
  resolvedBy?: string | null;
  decisionNote?: string | null;
  createdAtUtc: string;
  resolvedAtUtc?: string | null;
}

export interface FlowDeckOverviewDto {
  threads: FlowDeckThreadDto[];
  turns: FlowDeckTurnDto[];
  approvals: FlowDeckApprovalDto[];
  fromSnapshotFallback?: boolean;
}

export type FlowDeckEventType = 'tool_call' | 'diff' | 'status' | 'message' | string;

export interface FlowDeckEventDto {
  seq: number;
  threadId: string;
  turnId?: string | null;
  agentId?: string | null;
  eventType: FlowDeckEventType;
  title: string;
  detailMarkdown?: string | null;
  createdAtUtc: string;
}

export interface FlowDeckThreadEventsResponse {
  events: FlowDeckEventDto[];
}

export interface FlowDeckLogSourceDto {
  sourceId: string;
  tool: string;
  displayName: string;
  lastModifiedUtc: string | null;
  sizeBytes: number;
}

export interface FlowDeckLogsCatalogResponse {
  sources: FlowDeckLogSourceDto[];
}

export interface FlowDeckLogTailDto {
  sourceId: string;
  tool: string;
  displayName: string;
  lines: string[];
  truncated: boolean;
}

export interface ResolveApprovalRequest {
  approvalId: string;
  expectedVersion: number;
  expectedSubjectRef: string;
  decision: FlowDeckApprovalDecision;
  note: string;
}

export type FlowDeckTargetAgent = 'claude-opus' | 'codex' | 'antigravity-gemini' | 'all';

export interface SubmitTurnPromptRequest {
  workspaceId: string;
  threadId: string;
  targetAgentId: FlowDeckTargetAgent | string;
  mode: FlowDeckPromptMode;
  issueNumber: number | null;
  promptMarkdown: string;
}

export type FlowDeckStreamItem =
  | {
      itemType: 'turn';
      id: string;
      sortMs: number;
      createdAtUtc: string;
      turn: FlowDeckTurnDto;
    }
  | {
      itemType: 'bus_message';
      id: string;
      sortMs: number;
      createdAtUtc: string;
      message: SwarmBusMessageInfo;
    }
  | {
      itemType: 'approval';
      id: string;
      sortMs: number;
      createdAtUtc: string;
      approval: FlowDeckApprovalDto;
    }
  | {
      itemType: 'event_group';
      id: string;
      sortMs: number;
      createdAtUtc: string;
      events: FlowDeckEventDto[];
    };
