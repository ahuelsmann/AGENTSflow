import type { WorkspaceProjectPodInfo } from '../types/dashboard';
import { canonicalWorkspaceId, normalizeWorkspaceScope } from './shared/projectScope';

export const PROJECT_GRID_COOKIE = 'agentsflow_project_grid_v1';
/** Pre-#69 project grid cookie / storage key, read as a fallback. */
export const LEGACY_PROJECT_GRID_COOKIE = 'aiswarmx_project_grid_v1';
export const PROJECT_GRID_SLOT_COUNT = 6;
/** Upper bound for persisted slots so a tampered cookie cannot grow the layout without limit. */
export const PROJECT_GRID_MAX_SLOT_COUNT = 32;
export const DEFAULT_PROJECT_SLOTS: (string | null)[] = ['mobaflow', 'moneyflow', 'agentsflow', 'civitas', 'nucleora', null];

function isValidSlotArray(parsed: unknown): parsed is (string | null)[] {
  return (
    Array.isArray(parsed) &&
    parsed.length >= PROJECT_GRID_SLOT_COUNT &&
    parsed.length <= PROJECT_GRID_MAX_SLOT_COUNT &&
    parsed.every((entry) => entry === null || (typeof entry === 'string' && entry.length > 0))
  );
}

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
      return isValidSlotArray(parsed) ? parsed : null;
    }
  } catch {
    // Ignore malformed cookies or restricted cookie access.
  }
  return null;
}

function readStoredSlots(storageKey: string): (string | null)[] | null {
  try {
    const raw = globalThis.localStorage?.getItem(storageKey);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (isValidSlotArray(parsed)) {
        return parsed;
      }
    }
  } catch {
    // Ignore restricted storage access.
  }
  return null;
}

export function readProjectGridCookie(): (string | null)[] | null {
  const slots =
    readCookieSlots(PROJECT_GRID_COOKIE) ??
    readStoredSlots(PROJECT_GRID_COOKIE) ??
    readCookieSlots(LEGACY_PROJECT_GRID_COOKIE) ??
    readStoredSlots(LEGACY_PROJECT_GRID_COOKIE);
  // Pre-#69 slots may still hold legacy workspace ids (mobadev / aiswarmx / sentix).
  return slots ? slots.map((id) => (id === null ? null : canonicalWorkspaceId(id))) : null;
}

export function writeProjectGridCookie(slots: (string | null)[]): void {
  // Persist every slot (projects beyond the default six append extra slots) so reorders of slot >= 7 survive reload.
  const length = Math.min(PROJECT_GRID_MAX_SLOT_COUNT, Math.max(PROJECT_GRID_SLOT_COUNT, slots.length));
  const normalized = Array.from({ length }, (_, idx) => {
    const value = slots[idx];
    return typeof value === 'string' && value.length > 0 ? value : null;
  });
  const json = JSON.stringify(normalized);
  try {
    if (typeof document !== 'undefined') {
      document.cookie = `${PROJECT_GRID_COOKIE}=${encodeURIComponent(json)}; path=/; max-age=31536000; SameSite=Lax`;
    }
  } catch {
    // Ignore restricted cookie write errors.
  }
  try {
    globalThis.localStorage?.setItem(PROJECT_GRID_COOKIE, json);
  } catch {
    // Ignore restricted storage write errors.
  }
}

export function clearProjectGridCookie(): void {
  // Clear the legacy key too, otherwise the pre-#69 fallback would resurrect an old layout on reload.
  for (const key of [PROJECT_GRID_COOKIE, LEGACY_PROJECT_GRID_COOKIE]) {
    try {
      if (typeof document !== 'undefined') {
        document.cookie = `${key}=; path=/; max-age=0; SameSite=Lax`;
      }
    } catch {
      // Ignore restricted cookie write errors.
    }
    try {
      globalThis.localStorage?.removeItem(key);
    } catch {
      // Ignore restricted storage errors.
    }
  }
}

export function podKey(pod: WorkspaceProjectPodInfo): string {
  return normalizeWorkspaceScope(pod.workspaceId) ?? pod.workspaceId;
}

/**
 * Hydrates persisted slot ids with workspaces the backend reports but the saved layout does not know yet
 * (for example a newly onboarded project such as Civitas). Missing ids, in backend order, fill the first
 * `null` slot or the first slot holding a stale id that no longer maps to a project; when no slot is free they
 * are appended after the persisted slots so no project is ever hidden behind an old cookie.
 */
export function hydrateSavedProjectSlots(
  savedSlots: readonly (string | null)[],
  projectIds: readonly string[]
): (string | null)[] {
  const known = new Set(projectIds);
  const seen = new Set<string>();
  const hydrated = savedSlots.map((id) => {
    if (id === null || !known.has(id) || seen.has(id)) {
      return null;
    }
    seen.add(id);
    return id;
  });

  for (const id of projectIds) {
    if (seen.has(id)) {
      continue;
    }
    const freeIdx = hydrated.indexOf(null);
    if (freeIdx === -1) {
      hydrated.push(id);
    } else {
      hydrated[freeIdx] = id;
    }
    seen.add(id);
  }

  return hydrated;
}

export function resolveProjectGridSlots(
  projects: WorkspaceProjectPodInfo[],
  savedSlots: (string | null)[] | null
): { slots: (WorkspaceProjectPodInfo | null)[]; slotIds: (string | null)[] } {
  const byId = new Map<string, WorkspaceProjectPodInfo>();
  for (const pod of projects) {
    const id = podKey(pod);
    if (!byId.has(id)) {
      byId.set(id, pod);
    }
  }

  const slotIds = hydrateSavedProjectSlots(savedSlots ?? DEFAULT_PROJECT_SLOTS, [...byId.keys()]);
  const slots = slotIds.map((id) => (id === null ? null : (byId.get(id) ?? null)));
  return { slots, slotIds };
}

export function slotsEqual(left: readonly (string | null)[], right: readonly (string | null)[]): boolean {
  return left.length === right.length && left.every((value, index) => value === right[index]);
}
