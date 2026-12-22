import { STATUS_TONES, type AccentTone, type StatusToneKey } from '../theme/mobaFluentTheme';
import type { MonitorInfo, TaskParticipantInfo } from '../types/dashboard';
import { normalizeRoleProfile, resolveProfileTone, resolveToolTone } from './RoleAndModelIcons';

export function resolveSeatIdentityTone(participant: TaskParticipantInfo): AccentTone {
  const profileTone = resolveProfileTone(participant.profile);
  if (profileTone !== 'neutral') {
    return profileTone;
  }
  return resolveToolTone(participant.tool);
}

export function resolveParticipantStatusTone(
  status: string,
  isLiveWorking = false
): {
  tone: StatusToneKey;
  dashed: boolean;
} {
  const normalized = status.trim().toLowerCase();
  if (/\bnot\s+(?:pass|approved)\b|\bblocked\b|\bfail(?:ed|ing)?\b|\berror\b/.test(normalized)) {
    return { tone: STATUS_TONES.danger, dashed: false };
  }
  if (/\b(?:pass|approved|reviewed)\b/.test(normalized) || (isLiveWorking && /\bactive\b/.test(normalized))) {
    return { tone: STATUS_TONES.ok, dashed: false };
  }
  if (
    /\b(?:active|in\s+progress|working|reviewing|implemented|involved|findings|pending)\b/.test(
      normalized
    ) ||
    /\bquota\b/.test(normalized)
  ) {
    return { tone: STATUS_TONES.warn, dashed: false };
  }
  return { tone: STATUS_TONES.neutral, dashed: true };
}

const STATIC_BOARD_EVIDENCE_REGEX = /\b(?:kanban|project\s*board|board|coo\s*comment)\b/i;
const UNCONFIRMED_ACTIVE_STATUS_REGEX = /^(?:active|in\s+progress|working)$/i;

export function isStaticBoardParticipant(participant: TaskParticipantInfo): boolean {
  return STATIC_BOARD_EVIDENCE_REGEX.test(participant.evidenceSource ?? '');
}

/**
 * Enforces zero-trust separation between static board assignments (`Assigned`) and
 * genuinely live correlated processes (`Active`): a board seat without a live correlated
 * subagent/session on this issue never claims `Active` even if a global monitor is busy.
 */
export function resolveEffectiveParticipants(
  participants: readonly TaskParticipantInfo[],
  liveSubAgentIndices: ReadonlySet<number>,
  monitors?: readonly MonitorInfo[],
  centerStatus?: string,
  isTerminal = false
): { effectiveParticipants: TaskParticipantInfo[]; liveWorkingIndices: Set<number> } {
  const effectiveParticipants: TaskParticipantInfo[] = [];
  const liveWorkingIndices = new Set<number>();

  participants.forEach((participant, index) => {
    const isLiveSubAgent = !isTerminal && liveSubAgentIndices.has(index);
    const isLiveWorking =
      !isTerminal &&
      (isLiveSubAgent ||
        (!isStaticBoardParticipant(participant) &&
          isParticipantActivelyWorking(participant, monitors, centerStatus, isTerminal)));

    if (isLiveWorking) {
      liveWorkingIndices.add(index);
    }

    const trimmedStatus = (participant.status ?? '').trim();
    const shouldPromoteToActive =
      isLiveWorking &&
      (trimmedStatus.length === 0 || /^assigned$/i.test(trimmedStatus));
    const shouldDowngradeToAssigned =
      !isLiveWorking && UNCONFIRMED_ACTIVE_STATUS_REGEX.test(trimmedStatus);

    effectiveParticipants.push(
      shouldPromoteToActive
        ? { ...participant, status: 'Active' }
        : shouldDowngradeToAssigned
          ? { ...participant, status: 'Assigned' }
          : participant
    );
  });

  return { effectiveParticipants, liveWorkingIndices };
}

type ToolFamily = 'codex' | 'claude' | 'antigravity';

function normalizeToolFamily(toolOrModel: string | null | undefined): ToolFamily | null {
  const normalized = (toolOrModel ?? '').trim().toLowerCase();
  if (/codex|chatgpt|\bgpt\b|openai/.test(normalized)) {
    return 'codex';
  }
  if (/antigravity|gemini|google/.test(normalized)) {
    return 'antigravity';
  }
  if (/claude|anthropic/.test(normalized)) {
    return 'claude';
  }
  return null;
}

const MODEL_TOKENS = [
  'gpt-oss',
  'sol',
  'astra',
  'opus',
  'sonnet',
  'haiku',
  'neon',
  'carbon',
  'argon',
  'hydrogen',
  'claude',
  'gemini'
] as const;

function extractModelToken(model: string | null | undefined): string | null {
  const normalized = (model ?? '').trim().toLowerCase();
  for (const token of MODEL_TOKENS) {
    const matched =
      token === 'sol'
        ? /(?:^|[\s\-_/])sol(?:$|[\s\-_/0-9.])/.test(normalized)
        : normalized.includes(token);
    if (matched) {
      return token === 'argon' || token === 'carbon' || token === 'neon' ? 'gemini' : token;
    }
  }
  return null;
}

function isCompatibleStandingMonitor(
  monitor: MonitorInfo,
  participantProfile: string,
  participantModelToken: string | null
): boolean {
  const monitorProfile = normalizeRoleProfile(monitor.profile).toLowerCase();
  const normalizedParticipantProfile = normalizeRoleProfile(participantProfile).toLowerCase();
  const monitorModelToken = extractModelToken(monitor.model);

  if (normalizedParticipantProfile && monitorProfile && normalizedParticipantProfile !== monitorProfile) {
    return false;
  }
  if (participantModelToken && monitorModelToken && participantModelToken !== monitorModelToken) {
    return false;
  }
  if (!normalizedParticipantProfile && !participantModelToken) {
    return true;
  }
  return (
    (normalizedParticipantProfile !== '' && monitorProfile === normalizedParticipantProfile) ||
    (participantModelToken !== null && monitorModelToken === participantModelToken)
  );
}

/**
 * Returns true only when a Round Table seat is actively executing (e.g. `Active`/`In progress`,
 * not `Assigned`/`PASS`/`Merged`) AND either a compatible standing monitor reports `busy`
 * or an in-family monitor reports active sub-agents for that seat's model.
 */
export function isParticipantActivelyWorking(
  participant: TaskParticipantInfo,
  monitors?: readonly MonitorInfo[],
  centerStatus?: string,
  isTerminal?: boolean
): boolean {
  if (!monitors || monitors.length === 0 || isTerminal) {
    return false;
  }

  if (centerStatus && /\b(?:merged|closed|done)\b/i.test(centerStatus)) {
    return false;
  }

  const normalizedStatus = (participant.status ?? '').trim().toLowerCase();
  if (
    /\b(?:pass|approved|reviewed|assigned|blocked|fail(?:ed|ing)?|error|quota)\b/.test(
      normalizedStatus
    ) ||
    !/\b(?:active|in\s+progress|working|reviewing)\b/.test(normalizedStatus)
  ) {
    return false;
  }

  const participantFamily =
    normalizeToolFamily(participant.tool) ?? normalizeToolFamily(participant.model);
  if (!participantFamily) {
    return false;
  }

  const toolMatches = monitors.filter(
    (m) => normalizeToolFamily(m.tool) === participantFamily
  );
  if (toolMatches.length === 0) {
    return false;
  }

  const participantProfile = (participant.profile ?? '').trim().toLowerCase();
  const participantModelToken = extractModelToken(participant.model);

  const compatibleBusy = toolMatches.some(
    (m) =>
      m.state === 'busy' &&
      isCompatibleStandingMonitor(m, participantProfile, participantModelToken)
  );
  if (compatibleBusy) {
    return true;
  }

  if (!participantModelToken) {
    return false;
  }

  return toolMatches.some((m) => {
    const subAgents = m.activeSubAgentsByModel;
    if (!subAgents) {
      return false;
    }
    return Object.entries(subAgents).some(
      ([subModel, count]) =>
        count > 0 && extractModelToken(subModel) === participantModelToken
    );
  });
}

export function shortRoleLabel(role: string): string {
  const trimmed = role.trim();
  const lower = trimmed.toLowerCase();
  const hasGeneratedCodexTag = lower.startsWith('codex · ') || /·\s*#[0-9a-f]{4,}$/i.test(trimmed);
  const hasQualifier = /\([^)]+\)/.test(trimmed);
  if (!hasQualifier && !hasGeneratedCodexTag) {
    if (lower.startsWith('coo') || lower.startsWith('chief operating')) return 'COO (Steering)';
    if (lower.includes('companion')) return 'Companion Review';
    if (lower.includes('cross-family') || lower.includes('verifier')) return 'Cross-Family';
    if (lower.includes('ui/ux') || lower.includes('product experience')) return 'Head of UI/UX';
  } else if (lower === 'chief operating officer (coo)') {
    return 'COO (Steering)';
  }
  if (trimmed.length > 36) return `${trimmed.slice(0, 35).trimEnd()}…`;
  return trimmed;
}

export function shortToolLabel(tool: string): string {
  const lower = tool.toLowerCase();
  if (lower.includes('codex')) return 'Codex';
  if (lower.includes('claude')) return 'Claude';
  return tool;
}

export function shortModelLabel(model?: string | null): string {
  if (!model) return '';
  const cleaned = model
    .replace(/^Orchestrator\s*·\s*/i, '')
    .replace(/\s*\(Codex\)\s*/gi, '')
    .trim();
  if (cleaned.length > 32) return `${cleaned.slice(0, 31).trimEnd()}…`;
  return cleaned;
}

export function shortStatusLabel(status: string): string {
  if (status === 'Consulted · PASS') return 'PASS';
  return status;
}

export function shortCenterSub(sub: string): string {
  if (sub.length > 24) return `${sub.slice(0, 23).trimEnd()}…`;
  return sub;
}
