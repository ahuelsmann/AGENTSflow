import type { MonitorInfo } from '../types/dashboard';
import { normalizeSubAgentModel } from './ActiveAgentsStrip';

export const MONITOR_GRID_COOKIE = 'agentsflow_monitor_grid_v1';
/** Pre-#69 monitor grid cookies (AiSwarmX, MOBAdev), read as a fallback and cleared together with the current one. */
export const LEGACY_MONITOR_GRID_COOKIES = ['aiswarmx_monitor_grid_v1', 'mobadev_monitor_grid_v1'] as const;
export const MONITOR_GRID_SLOT_COUNT = 6;
export const MONITOR_GRID_COMPACT_SLOT_COUNT = 4;
export const DEFAULT_MONITOR_SLOTS: (string | null)[] = [
  'codex-monitor',
  'claude-monitor',
  'antigravity-monitor',
  'antigravity-opus-head',
  null,
  null
];
export const DEFAULT_COMPACT_MONITOR_SLOTS: (string | null)[] = [
  'codex-monitor',
  'claude-monitor',
  'antigravity-monitor',
  'antigravity-opus-head'
];

export function resolveMonitorGridSlotCount(monitorsCount: number): number {
  return monitorsCount <= MONITOR_GRID_COMPACT_SLOT_COUNT
    ? MONITOR_GRID_COMPACT_SLOT_COUNT
    : MONITOR_GRID_SLOT_COUNT;
}

const MONITOR_DISPLAY_ORDER = [
  'codex-monitor',
  'claude-monitor',
  'antigravity-monitor',
  'antigravity-opus-head'
];

function readCookieSlots(cookieName: string): (string | null)[] | null {
  try {
    if (typeof document === 'undefined' || !document.cookie) {
      return null;
    }

    const prefix = `${cookieName}=`;
    for (const part of document.cookie.split(';')) {
      const trimmed = part.trim();
      if (!trimmed.startsWith(prefix)) {
        continue;
      }

      const rawValue = trimmed.slice(prefix.length);
      if (!rawValue) {
        return null;
      }

      const parsed: unknown = JSON.parse(decodeURIComponent(rawValue));
      if (
        !Array.isArray(parsed) ||
        (parsed.length !== MONITOR_GRID_COMPACT_SLOT_COUNT &&
          parsed.length !== MONITOR_GRID_SLOT_COUNT)
      ) {
        return null;
      }

      const valid = parsed.every(
        (entry) => entry === null || (typeof entry === 'string' && entry.length > 0)
      );
      return valid ? (parsed as (string | null)[]) : null;
    }
  } catch {
    // Ignore malformed cookies or restricted cookie access.
  }

  return null;
}

export function readMonitorGridCookie(): (string | null)[] | null {
  return (
    readCookieSlots(MONITOR_GRID_COOKIE) ??
    LEGACY_MONITOR_GRID_COOKIES.map((name) => readCookieSlots(name)).find((slots) => slots !== null) ??
    null
  );
}

export function writeMonitorGridCookie(slots: (string | null)[]): void {
  try {
    if (typeof document === 'undefined') {
      return;
    }

    const targetLength =
      slots.length <= MONITOR_GRID_COMPACT_SLOT_COUNT
        ? MONITOR_GRID_COMPACT_SLOT_COUNT
        : MONITOR_GRID_SLOT_COUNT;
    const normalized: (string | null)[] = Array.from(
      { length: targetLength },
      (_, idx) => {
        const value = slots[idx];
        return typeof value === 'string' && value.length > 0 ? value : null;
      }
    );
    document.cookie = `${MONITOR_GRID_COOKIE}=${encodeURIComponent(JSON.stringify(normalized))}; path=/; max-age=31536000; SameSite=Lax`;
  } catch {
    // Ignore restricted cookie write errors.
  }
}

export function clearMonitorGridCookie(): void {
  try {
    if (typeof document === 'undefined') {
      return;
    }

    document.cookie = `${MONITOR_GRID_COOKIE}=; path=/; max-age=0; SameSite=Lax`;
    for (const legacyCookie of LEGACY_MONITOR_GRID_COOKIES) {
      document.cookie = `${legacyCookie}=; path=/; max-age=0; SameSite=Lax`;
    }
  } catch {
    // Ignore restricted cookie write errors.
  }
}

function sortMonitors(monitors: MonitorInfo[]): MonitorInfo[] {
  return [...monitors].sort((a, b) => {
    const idxA = MONITOR_DISPLAY_ORDER.indexOf(a.id);
    const idxB = MONITOR_DISPLAY_ORDER.indexOf(b.id);
    const rankA = idxA === -1 ? Number.MAX_SAFE_INTEGER : idxA;
    const rankB = idxB === -1 ? Number.MAX_SAFE_INTEGER : idxB;
    return rankA - rankB;
  });
}

export function resolveMonitorGridSlots(
  monitors: MonitorInfo[],
  savedSlots: (string | null)[] | null
): { slots: (MonitorInfo | null)[]; slotIds: (string | null)[] } {
  const sorted = sortMonitors(monitors);
  const byId = new Map(sorted.map((monitor) => [monitor.id, monitor]));
  const targetSlotCount = resolveMonitorGridSlotCount(sorted.length);
  const slots: (MonitorInfo | null)[] = Array.from(
    { length: targetSlotCount },
    () => null
  );
  const placed = new Set<string>();
  const defaultOrder =
    targetSlotCount === MONITOR_GRID_COMPACT_SLOT_COUNT
      ? DEFAULT_COMPACT_MONITOR_SLOTS
      : DEFAULT_MONITOR_SLOTS;
  const sourceOrder = savedSlots ?? defaultOrder;

  for (let i = 0; i < targetSlotCount; i += 1) {
    const id = sourceOrder[i];
    if (typeof id === 'string' && !placed.has(id)) {
      const monitor = byId.get(id);
      if (monitor) {
        slots[i] = monitor;
        placed.add(id);
      }
    }
  }

  for (const monitor of sorted) {
    if (placed.has(monitor.id)) {
      continue;
    }

    const freeIdx = slots.indexOf(null);
    if (freeIdx === -1) {
      break;
    }

    slots[freeIdx] = monitor;
    placed.add(monitor.id);
  }

  return {
    slots,
    slotIds: slots.map((monitor) => monitor?.id ?? null)
  };
}

export function slotsEqual(left: readonly (string | null)[], right: readonly (string | null)[]): boolean {
  return left.length === right.length && left.every((value, index) => value === right[index]);
}

export function formatIdleStateLabel(
  lastActivityUtc: string | null | undefined,
  nowMs: number
): string {
  if (!lastActivityUtc) {
    return 'Idle · inactive';
  }

  const parsedMs = Date.parse(lastActivityUtc);
  if (Number.isNaN(parsedMs)) {
    return 'Idle · inactive';
  }

  const diffMinutes = Math.floor((nowMs - parsedMs) / 60_000);
  if (diffMinutes < 1) {
    return 'Idle · inactive';
  }

  return `Idle · no activity for ${diffMinutes} min`;
}

export function resolveMonitorMandate(monitor: MonitorInfo): string {
  if (monitor.id === 'antigravity-opus-head' || /antigravity opus|opus head/i.test(monitor.displayName)) {
    return 'AGENTSflow Antigravity Opus (Architect · Opus 5.6) · Acting COO & Sub-Agent Swarm Spawner';
  }
  if (monitor.id === 'antigravity-monitor' || /antigravity gemini|argon head/i.test(monitor.displayName)) {
    return 'AGENTSflow Antigravity Gemini (Creative) · UI/UX, Accessibility & Sub-Agent Swarm Spawner';
  }
  if (monitor.id === 'claude-monitor' || /claude/i.test(monitor.displayName)) {
    return 'AGENTSflow Claude Opus (Architect COO) · Kanban Single-Writer & Swarm Spawner';
  }
  if (monitor.id === 'codex-monitor' || /chatgpt|gpt head|codex/i.test(monitor.displayName)) {
    return 'AGENTSflow ChatGPT Codex (Systems TD & CPM) · Architecture Veto & Cross-Family Swarm Spawner';
  }
  return monitor.role;
}

export interface SubAgentChipDescriptor {
  key: string;
  label: string;
  profile: string;
  count: number;
}

const CARD_SUBAGENT_LABELS: Record<string, string> = {
  'Claude Opus 5.6': 'Opus 5.6',
  'Claude Sonnet 5.6': 'Sonnet 5.6',
  'Claude Haiku 4.5': 'Haiku 4.5',
  'GPT-6.2-sol': 'GPT-6.2 Sol',
  'GPT-6.3-astra': 'GPT-6.3 Astra',
  'Gemini 4 Neon': 'Neon',
  'Gemini 4 Carbon': 'Neon',
  'Gemini 4 Hydrogen': 'Hydrogen',
  'GPT-OSS 120B': 'GPT-OSS 120B'
};

export function resolveCardSubAgentChips(monitor: MonitorInfo): SubAgentChipDescriptor[] {
  let basePool: ReadonlyArray<{ key: string; label: string; profile: string }>;
  switch (monitor.id) {
    case 'codex-monitor':
      basePool = [
        { key: 'GPT-6.2-sol', label: 'GPT-6.2 Sol', profile: 'Systems' },
        { key: 'GPT-6.3-astra', label: 'GPT-6.3 Astra', profile: 'Builder' }
      ];
      break;
    case 'claude-monitor':
      basePool = [
        { key: 'Claude Opus 5.6', label: 'Opus 5.6', profile: 'Architect' },
        { key: 'Claude Sonnet 5.6', label: 'Sonnet 5.6', profile: 'Builder' },
        { key: 'Claude Haiku 4.5', label: 'Haiku 4.5', profile: 'Builder' }
      ];
      break;
    case 'antigravity-opus-head':
      basePool = [
        { key: 'Claude Opus 5.6', label: 'Opus 5.6', profile: 'Architect' },
        { key: 'Claude Sonnet 5.6', label: 'Sonnet 5.6', profile: 'Builder' }
      ];
      break;
    default:
      basePool = [
        { key: 'Gemini 4 Neon', label: 'Neon', profile: 'Creative' },
        { key: 'Gemini 4 Hydrogen', label: 'Hydrogen', profile: 'Builder' },
        { key: 'GPT-OSS 120B', label: 'GPT-OSS 120B', profile: 'Systems' }
      ];
      break;
  }

  const counts = new Map<string, number>();
  const profiles = new Map<string, string>();
  for (const entry of basePool) {
    counts.set(entry.key, 0);
    profiles.set(entry.key, entry.profile);
  }

  let hasMappedEntries = false;
  if (monitor.activeSubAgents && monitor.activeSubAgents.length > 0) {
    hasMappedEntries = true;
    for (const sub of monitor.activeSubAgents) {
      if (sub.status.trim().toLowerCase() === 'recent') {
        continue;
      }
      const norm = normalizeSubAgentModel(sub.model, basePool[0].key);
      if (monitor.id === 'antigravity-opus-head' && !/claude|opus|sonnet|haiku/i.test(norm.model)) {
        continue;
      }
      counts.set(norm.model, (counts.get(norm.model) ?? 0) + 1);
      if (!profiles.has(norm.model)) {
        profiles.set(norm.model, norm.profile);
      }
    }
  } else if (monitor.activeSubAgentsByModel) {
    for (const [rawKey, rawCount] of Object.entries(monitor.activeSubAgentsByModel)) {
      if (!rawCount || rawCount <= 0) {
        continue;
      }
      hasMappedEntries = true;
      const norm = normalizeSubAgentModel(rawKey, basePool[0].key);
      if (monitor.id === 'antigravity-opus-head' && !/claude|opus|sonnet|haiku/i.test(norm.model)) {
        continue;
      }
      counts.set(norm.model, (counts.get(norm.model) ?? 0) + rawCount);
      if (!profiles.has(norm.model)) {
        profiles.set(norm.model, norm.profile);
      }
    }
  }

  if (!hasMappedEntries && (monitor.activeSubAgentCount ?? 0) > 0) {
    counts.set(basePool[0].key, monitor.activeSubAgentCount ?? 0);
  }

  const chips: SubAgentChipDescriptor[] = basePool.map((entry) => ({
    key: entry.key,
    label: entry.label,
    profile: entry.profile,
    count: counts.get(entry.key) ?? 0
  }));

  for (const [modelKey, count] of counts.entries()) {
    if (count <= 0 || basePool.some((entry) => entry.key === modelKey)) {
      continue;
    }
    chips.push({
      key: modelKey,
      label: CARD_SUBAGENT_LABELS[modelKey] ?? modelKey,
      profile: profiles.get(modelKey) ?? 'Creative',
      count
    });
  }

  return chips;
}
