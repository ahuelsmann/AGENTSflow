export interface SourceHealth {
  status: 'ok' | 'degraded' | 'unavailable' | string;
  updatedAtUtc: string;
  notice?: string | null;
  fromCache: boolean;
}

export interface ToolSessionHygiene {
  tool: string;
  monitorName: string;
  targetCount: number;
  actualCount: number;
  status: 'ok' | 'inactive' | 'warning' | string;
  notice?: string | null;
}

export interface WorktreeInfo {
  folderName: string;
  branch: string;
  headShort: string;
  isMain: boolean;
  status: 'main' | 'active' | 'stale' | string;
  linkedPrNumber?: number | null;
  isDirty?: boolean;
  isStatusUnknown?: boolean;
  workspaceId?: string | null;
  projectDisplayName?: string | null;
}

export interface BranchHygieneInfo {
  repository: string;
  name: string;
  scope: 'local' | 'remote' | string;
  status: 'active' | 'stale' | string;
  upstreamGone: boolean;
  linkedPrNumber?: number | null;
  workspaceId?: string | null;
  projectDisplayName?: string | null;
}

export interface KanbanDriftFinding {
  workspaceId: string;
  issueNumber: number;
  branchName: string;
  worktreeName: string;
  currentKanbanStatus?: string | null;
  reason: string;
  boardUrl?: string | null;
  projectDisplayName?: string | null;
}

export interface HygieneResponse {
  generatedAtUtc: string;
  repoHygieneGeneratedAtUtc?: string | null;
  sessions: ToolSessionHygiene[];
  worktrees: WorktreeInfo[];
  staleWorktreeCount: number;
  source: SourceHealth;
  branches?: BranchHygieneInfo[];
  staleLocalBranchCount?: number;
  staleRemoteBranchCount?: number;
  kanbanDrift?: KanbanDriftFinding[] | null;
  kanbanDriftCount?: number;
}

export interface WarningBreakdown {
  rulesDrift: number;
  staleWorktrees: number;
  staleBranches: number;
  extraSessions: number;
  quotaPauses: number;
  kanbanDrift?: number;
}

export interface SwarmBusMessageInfo {
  id: number;
  createdAtUtc: string;
  sender: string;
  recipient: string;
  topic: string;
  body: string;
  prNumber?: number | null;
  issueNumber?: number | null;
  priority: string;
  replyToId?: number | null;
  status: 'unread' | 'acked' | string;
  ackedBy?: string | null;
  workspaceId?: string | null;
  ackedAtUtc?: string | null;
}

export interface SwarmBusLockInfo {
  id: number;
  agent: string;
  pathPattern: string;
  prNumber?: number | null;
  claimedAtUtc: string;
  expiresAtUtc: string;
  workspaceId?: string | null;
}

export interface SwarmBusSessionInfo {
  workspaceId: string;
  agent: string;
  sessionId?: string | null;
  hasSessionId?: boolean;
  tool?: string | null;
  model?: string | null;
  state: string;
  effectiveState: string;
  activity?: string | null;
  issueNumber?: number | null;
  branch?: string | null;
  registeredAtUtc: string;
  updatedAtUtc: string;
  activityExpiresUtc?: string | null;
}

export interface SwarmBusProjectStateInfo {
  workspaceId: string;
  activeGoal?: string | null;
  currentSlice?: string | null;
  leadAgent?: string | null;
  leadLeaseExpiresUtc?: string | null;
  isLeadActive: boolean;
  decisions: string[];
  updatedAtUtc: string;
  updatedBy: string;
  roundState?: TriFamilyRoundInfo | null;
  lastAuditSha?: string | null;
  lastAuditAtUtc?: string | null;
}

export interface SwarmBusIdeaInfo {
  id: number;
  workspaceId: string;
  title: string;
  details?: string | null;
  priority: number;
  status: string;
  issueNumber?: number | null;
  createdBy: string;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface ProjectSubTaskInfo {
  id: number;
  workspaceId: string;
  issueNumber?: number | null;
  title: string;
  executionMode: 'parallel' | 'sequential' | string;
  status: 'pending' | 'in_progress' | 'reviewing' | 'done' | string;
  assignedFamily: 'openai' | 'claude' | 'gemini' | string;
  assignedModel?: string | null;
  role?: string | null;
  ownerAgent?: string | null;
  riskClass: 'H' | 'M' | 'L' | string;
  updatedAtUtc: string;
}

export type LifecyclePhase = 'plan' | 'implement' | 'review' | 'auditing' | 'done' | string;
export type FamilyRoundStatus = 'pending' | 'active' | 'pass' | 'findings' | string;

export interface TriFamilyRoundInfo {
  lifecyclePhase: LifecyclePhase;
  roundNumber: number;
  solStatus: FamilyRoundStatus;
  opusStatus: FamilyRoundStatus;
  geminiStatus: FamilyRoundStatus;
}

export interface TriFamilyCoverageInfo {
  openAi: boolean;
  claude: boolean;
  gemini: boolean;
  riskClass: 'H' | 'M' | 'L' | string;
}

export interface StuckHandoffAlert {
  messageId: number;
  workspaceId: string;
  sender: string;
  recipient: string;
  topic: string;
  issueNumber?: number | null;
  ageMinutes: number;
  requiresManualWake: boolean;
  deduplicationKey: string;
}

export type CodexWakeHealthStatus = 'healthy' | 'unhealthy' | 'unknown' | string;

export type CodexWakeHealthReason =
  | 'healthy'
  | 'missing_or_expired_route'
  | 'dispatch_failed'
  | 'unknown'
  | string;

export type CodexWakeRouteSource = 'workspace_session' | 'fallback_env' | 'none' | string;

export interface CodexWakeWorkspaceHealthInfo {
  workspaceId: string;
  status: CodexWakeHealthStatus;
  reason: CodexWakeHealthReason;
  routeSource: CodexWakeRouteSource;
  hasStandingCodexSession: boolean;
  hasResolvableRoute: boolean;
  routeExpired: boolean;
  sessionUpdatedAtUtc?: string | null;
  lastWakeAttemptAtUtc?: string | null;
  lastWakeOk?: boolean | null;
  lastDispatchFailureCode?: string | null;
  guidance?: string | null;
}

export interface CodexWakeHealthInfo {
  status: CodexWakeHealthStatus;
  reason: CodexWakeHealthReason;
  unhealthyWorkspaceCount: number;
  workspaces: CodexWakeWorkspaceHealthInfo[];
}

export interface SwarmBusResponse {
  generatedAtUtc: string;
  unreadCount: number;
  activeLockCount: number;
  recentMessages: SwarmBusMessageInfo[];
  activeLocks: SwarmBusLockInfo[];
  source: SourceHealth;
  sessions?: SwarmBusSessionInfo[] | null;
  projects?: SwarmBusProjectStateInfo[] | null;
  queuedIdeas?: SwarmBusIdeaInfo[] | null;
  subTasks?: ProjectSubTaskInfo[] | null;
  unreadCountByWorkspace?: Record<string, number> | null;
  stuckHandoffs?: StuckHandoffAlert[] | null;
  codexWakeHealth?: CodexWakeHealthInfo | null;
}

export interface VirtualMasterSeatInfo {
  seatId: string;
  tool: string;
  profile: string;
  displayName: string;
  model: string;
  effectiveState: string;
  isLead: boolean;
  activity?: string | null;
  issueNumber?: number | null;
  branch?: string | null;
  activeLockCount: number;
  lastUpdatedUtc?: string | null;
}

export interface WorkspaceProjectPodInfo {
  workspaceId: string;
  displayName: string;
  gitHubRepository?: string;
  githubRepository?: string;
  repoAvailable: boolean;
  headShort?: string | null;
  headSubject?: string | null;
  headCommittedAtUtc?: string | null;
  activeGoal?: string | null;
  currentSlice?: string | null;
  leadAgent?: string | null;
  isLeadActive: boolean;
  decisions: string[];
  seats: VirtualMasterSeatInfo[];
  activeWorktrees: WorktreeInfo[];
  activeLockCount: number;
  queuedIdeaCount: number;
  queuedIdeas: SwarmBusIdeaInfo[];
  commits24hCount?: number;
  statusNotice?: string | null;
  activeSubTasks?: ProjectSubTaskInfo[] | null;
  familyCoverage?: TriFamilyCoverageInfo | null;
  roundState?: TriFamilyRoundInfo | null;
  lastAuditSha?: string | null;
  lastAuditAtUtc?: string | null;
  commitsSinceLastAudit?: number | null;
  auditDue?: boolean;
  kanbanDrift?: KanbanDriftFinding[] | null;
  kanbanDriftCount?: number;
}

export interface ShippedCommitInfo {
  workspaceId: string;
  projectName: string;
  gitHubRepository?: string;
  githubRepository?: string;
  commitSha: string;
  shortSha: string;
  subject: string;
  committedAtUtc: string;
  commitUrl: string;
}

export interface MultiWorkspaceSummary {
  generatedAtUtc: string;
  projects: WorkspaceProjectPodInfo[];
  recentShipped24h: ShippedCommitInfo[];
  totalCommits24h: number;
  activeWorkspaces24h: number;
  crossProjectMessages: SwarmBusMessageInfo[];
  source: SourceHealth;
}

export interface TeamPersonaInfo {
  seatKey: string;
  displayName: string;
  subtitle?: string | null;
  kind: 'master' | 'advisory' | 'specialist' | string;
  readOnly: boolean;
  channelLabel?: string | null;
  channelUrl?: string | null;
  accentColor?: string | null;
}

export interface OnDemandSpecialistStatus {
  id: string;
  displayName: string;
  category: 'Governance' | 'Game Design' | 'Engineering' | string;
  activeCount: number;
  status: 'Active' | 'Standby' | string;
  personaName?: string | null;
  accentColor?: string | null;
}
