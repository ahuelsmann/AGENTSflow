import type {
  HygieneResponse,
  KanbanDriftFinding,
  MultiWorkspaceSummary,
  OnDemandSpecialistStatus,
  SourceHealth,
  SwarmBusResponse,
  TeamPersonaInfo
} from './swarmBusAndWorkspaceTypes';

export * from './swarmBusAndWorkspaceTypes';

export interface ActiveSubAgentInfo {
  conversationId: string;
  shortId: string;
  model: string;
  profile: string;
  role: string;
  status: string;
  workspaceId?: string | null;
  issueNumber?: number | null;
  evidenceSource: string;
}

export interface MonitorInfo {
  id: string;
  displayName: string;
  role: string;
  profile: string;
  tool: string;
  state: 'busy' | 'idle' | 'standby' | 'rate_limited' | 'offline' | 'unavailable';
  model?: string | null;
  lastActivityUtc?: string | null;
  rateLimitResetLabel?: string | null;
  activeSessionCount: number;
  automationStatus?: string | null;
  source: SourceHealth;
  activeSubAgentCount?: number;
  recentSubAgentCount?: number;
  activeSubAgentsByModel?: Record<string, number> | null;
  activeSubAgents?: ActiveSubAgentInfo[] | null;
}

export interface SubAgentModelCount {
  model: string;
  profile: string;
  count: number;
}

export interface ActiveAgentsSummary {
  standingMonitorsTotal: number;
  standingMonitorsOnline: number;
  standingMonitorsBusy: number;
  activeSubAgentsTotal: number;
  totalActiveAgents: number;
  recentSubAgentsTotal?: number;
  subAgentsByModel?: SubAgentModelCount[] | null;
}

export interface MonitorsResponse {
  generatedAtUtc: string;
  monitors: MonitorInfo[];
  source: SourceHealth;
  summary?: ActiveAgentsSummary | null;
}

export interface CapabilityProfileInfo {
  profile: string;
  name: string;
  models: string;
  strengths: string;
}

export interface RoleDefinitionInfo {
  role: string;
  profiles: string;
  responsibility: string;
  tier?: 'core' | 'on-demand' | string | null;
  eligibleModels?: string[] | null;
}

export interface RiskClassInfo {
  code: string;
  name: string;
  areas: string;
  requiredDiversity: string;
}

export interface AgentSyncItem {
  tool: string;
  kind: 'agent' | 'rule' | string;
  name: string;
  fileName: string;
  description?: string | null;
  profileHint?: string | null;
  syncStatus: 'synced' | 'drift' | 'missing_local' | 'missing_repo' | string;
  repoHash?: string | null;
  localHash?: string | null;
  driftSummary?: string | null;
  tier?: 'core' | 'on-demand' | string | null;
  eligibleModels?: string[] | null;
}

export interface SkillInfo {
  name: string;
  description: string;
  sourceRepo: string;
  relativePath: string;
}

export interface GovernanceResponse {
  generatedAtUtc: string;
  profiles: CapabilityProfileInfo[];
  roles: RoleDefinitionInfo[];
  riskClasses: RiskClassInfo[];
  agents: AgentSyncItem[];
  skills: SkillInfo[];
  syncedCount: number;
  driftCount: number;
  missingCount: number;
  source: SourceHealth;
}

export interface DiffLineInfo {
  kind: 'context' | 'added' | 'removed' | 'hunk' | string;
  targetLineNumber?: number | null;
  actualLineNumber?: number | null;
  text: string;
}

export interface RuleDiffResponse {
  tool: string;
  kind: string;
  fileName: string;
  syncStatus: string;
  targetHash?: string | null;
  actualHash?: string | null;
  addedLines: number;
  removedLines: number;
  truncated: boolean;
  lines: DiffLineInfo[];
}

export type ConfigDocsScope = 'agentsflow';

export interface ConfigDocItem {
  scope: ConfigDocsScope | string;
  relativePath: string;
  fileName: string;
  group: string;
  repository: string;
  sizeBytes: number;
  lastModifiedUtc: string;
}

export interface ConfigDocsCatalogResponse {
  generatedAtUtc: string;
  scope: ConfigDocsScope | string;
  repository: string;
  files: ConfigDocItem[];
  source: SourceHealth;
}

export interface ConfigDocContentResponse {
  scope: ConfigDocsScope | string;
  relativePath: string;
  fileName: string;
  group: string;
  repository: string;
  sizeBytes: number;
  lineCount: number;
  lastModifiedUtc: string;
  truncated: boolean;
  content: string;
}

export interface TaskParticipantInfo {
  agent: string;
  tool: string;
  role: string;
  profile: string;
  model: string;
  status: string;
  evidenceSource: string;
}

export interface LinkedIssueInfo {
  number: number;
  title?: string | null;
  url: string;
  state?: string | null;
}

export interface LinkedPullRequestRef {
  number: number;
  title: string;
  url: string;
  stateLabel: string;
  isMerged: boolean;
}

export interface ReviewFindingInfo {
  id: string;
  repo: string;
  issueNumber: number;
  modelFamily: string;
  role: string;
  severity: 'high' | 'medium' | 'low' | 'nit' | string;
  category: string;
  summary: string;
  status: 'fixed' | 'open' | string;
  round: number;
  timestampUtc: string;
  source: 'swarmbus' | 'git-log' | 'review-ledger' | string;
}

export interface IssueReviewFindingsSummary {
  repo: string;
  issueNumber: number;
  issueTitle?: string | null;
  workspaceId?: string | null;
  totalCount: number;
  highCount: number;
  mediumCount: number;
  lowCount: number;
  nitCount: number;
  fixedCount: number;
  openCount: number;
  modelFamilies: string[];
  findings: ReviewFindingInfo[];
}

export interface ModelCatchSummary {
  modelFamily: string;
  totalFindings: number;
  highCount: number;
  mediumCount: number;
  lowCount: number;
  nitCount: number;
  fixedCount: number;
  openCount: number;
  issuesReviewed: number;
}

export interface MultiModelCatchSummary {
  totalFindings: number;
  fixedCount: number;
  openCount: number;
  reviewedIssueCount: number;
  byModel: ModelCatchSummary[];
}

export interface ActiveIssueInfo {
  number: number;
  itemKind?: 'Issue' | 'PullRequest' | string;
  title: string;
  url: string;
  gitHubState: 'OPEN' | 'CLOSED' | 'MERGED' | string;
  kanbanStatus: string;
  priority?: string | null;
  area?: string | null;
  issueType?: string | null;
  riskClass?: string | null;
  writer?: string | null;
  lockedAreas: string[];
  updatedAtUtc: string;
  linkedPullRequests: LinkedPullRequestRef[];
  linkedIssues?: LinkedIssueInfo[];
  participants: TaskParticipantInfo[];
  boardDriftReason?: string | null;
  workspaceId?: string | null;
  projectDisplayName?: string | null;
  activeSubAgents?: ActiveSubAgentInfo[] | null;
  reviewFindings?: IssueReviewFindingsSummary | null;
}

export interface PullRequestInfo {
  number: number;
  title: string;
  url: string;
  branch: string;
  state: 'OPEN' | 'MERGED' | string;
  stateLabel: 'Draft' | 'Ready' | 'Auto-Merge' | 'Merged' | string;
  isDraft: boolean;
  autoMergeEnabled: boolean;
  mergeState: 'CLEAN' | 'BEHIND' | 'DIRTY' | 'BLOCKED' | 'UNSTABLE' | 'MERGED' | string;
  ciStatus: 'pass' | 'pending' | 'fail' | 'none' | string;
  sonarStatus: 'pass' | 'pending' | 'fail' | 'none' | string;
  riskClass: 'H' | 'M' | 'L' | '?' | string;
  lockedAreas: string[];
  updatedAtUtc: string;
  mergedAtUtc?: string | null;
  projectStatus?: string | null;
  participants: TaskParticipantInfo[];
  linkedIssues: LinkedIssueInfo[];
  mergeBlockReasons?: string[];
  workspaceId?: string | null;
  projectDisplayName?: string | null;
}

export interface WorkflowRunInfo {
  databaseId: number;
  workflowId?: number | null;
  repository: string;
  workflowName: string;
  displayTitle: string;
  headBranch: string;
  status: string;
  conclusion?: string | null;
  url: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  workspaceId?: string | null;
  projectDisplayName?: string | null;
}

export interface WorkspaceBoardLink {
  workspaceId: string;
  displayName: string;
  url: string;
  available: boolean;
}

export interface WorkspaceOptionInfo {
  id: string;
  displayName: string;
  repository: string;
  projectBoardUrl?: string | null;
  codeWipLimit: number;
}

/** Project scope selected in the global header: all projects or any configured workspace id. */
export type WorkspaceScope = 'all' | 'mobaflow' | 'moneyflow' | 'agentsflow' | 'civitas' | 'nucleora' | (string & {});

export interface PipelineResponse {
  generatedAtUtc: string;
  repository: string;
  pullRequests: PullRequestInfo[];
  recentlyMerged: PullRequestInfo[];
  activeIssues?: ActiveIssueInfo[];
  workflowRuns?: WorkflowRunInfo[] | null;
  workflowRunsSource?: SourceHealth | null;
  projectBoardAvailable: boolean;
  projectBoardNotice?: string | null;
  projectBoardUrl?: string | null;
  source: SourceHealth;
  projectBoards?: WorkspaceBoardLink[] | null;
  reviewFindingsSummary?: MultiModelCatchSummary | null;
  reviewedIssues?: IssueReviewFindingsSummary[] | null;
  kanbanDrift?: KanbanDriftFinding[] | null;
  kanbanDriftCount?: number;
}

export interface KanbanSyncWarningInfo {
  workspaceId: string;
  gitHubRepository: string;
  code: string;
  message: string;
  inProgressCount?: number | null;
  wipThreshold?: number | null;
}

export interface KanbanWorkspaceSyncStatusInfo {
  workspaceId: string;
  displayName: string;
  gitHubRepository: string;
  ok: boolean;
  updatedCount: number;
  inProgressCount: number;
  error?: string | null;
}

export interface KanbanSyncStatusInfo {
  lastSyncAtUtc: string;
  ok: boolean;
  dryRun: boolean;
  updatedCount: number;
  addedCount: number;
  warningCount: number;
  warnings: KanbanSyncWarningInfo[];
  workspaces: KanbanWorkspaceSyncStatusInfo[];
}

export interface BuildFreshnessInfo {
  status: 'up_to_date' | 'behind' | 'ahead' | 'unknown' | string;
  buildCommitShort?: string | null;
  mainCommitShort?: string | null;
  commitsBehind?: number | null;
  checkedAtUtc?: string | null;
  mainFetchedAtUtc?: string | null;
}

export interface DashboardSnapshot {
  generatedAtUtc: string;
  readOnly: boolean;
  bindAddress: string;
  overallStatus: 'healthy' | 'warnings' | 'degraded' | string;
  warningCount: number;
  monitors: MonitorsResponse;
  governance: GovernanceResponse;
  pipeline: PipelineResponse;
  hygiene: HygieneResponse;
  changelogVersion?: string | null;
  swarmBus?: SwarmBusResponse | null;
  multiWorkspace?: MultiWorkspaceSummary | null;
  selectedWorkspaceId?: string;
  availableWorkspaces?: WorkspaceOptionInfo[] | null;
  kanbanSync?: KanbanSyncStatusInfo | null;
  buildFreshness?: BuildFreshnessInfo | null;
  teamPersonas?: TeamPersonaInfo[] | null;
  onDemandSpecialists?: OnDemandSpecialistStatus[] | null;
  pausedWorkspaces?: string[] | null;
}

export interface EvidenceTelemetryInfo {
  p95Ms: number;
  medianMs: number;
  memoryMb: number;
  drawCalls?: number | null;
  hardwareProfile: string;
  runsCount: number;
  disturbedRun: boolean;
}

export interface EvidenceArtifactInfo {
  kind: string;
  path: string;
  label: string;
}

export type EvidenceVerdict = 'PASS' | 'FAIL' | 'PENDING' | string;
export type EvidenceDomain = 'desktop' | 'fintech' | 'backend' | 'gamedev' | 'general' | string;

export interface VerificationEvidenceManifestInfo {
  schemaVersion: string;
  commitSha: string;
  issueNumber?: number | null;
  workspaceId: string;
  domain: EvidenceDomain;
  rubricScores: Record<string, number>;
  telemetry?: EvidenceTelemetryInfo | null;
  artifacts: EvidenceArtifactInfo[];
  verdict: EvidenceVerdict;
  reviewerFamily: string;
  createdAtUtc: string;
  minScore?: number;
  passesRubric?: boolean;
}

export interface EvidenceValidationDiagnosticInfo {
  code: string;
  severity: 'error' | 'warning' | string;
  field: string;
  message: string;
}

export interface EvidenceValidationResultInfo {
  isValid: boolean;
  effectiveVerdict: EvidenceVerdict;
  diagnostics: EvidenceValidationDiagnosticInfo[];
}

export interface EvidenceManifestEntryInfo {
  fileName: string;
  workspaceId: string;
  manifest: VerificationEvidenceManifestInfo | null;
  validation: EvidenceValidationResultInfo;
}

export interface EvidenceResponse {
  generatedAtUtc: string;
  totalCount: number;
  passedCount: number;
  failedCount: number;
  pendingCount: number;
  manifests: EvidenceManifestEntryInfo[];
  source: SourceHealth;
}

export type ThemePreference = 'system' | 'light' | 'dark';
export type DashboardTab =
  | 'live'
  | 'communication'
  | 'hygiene'
  | 'architecture'
  | 'matrix'
  | 'agentsflow-docs';
