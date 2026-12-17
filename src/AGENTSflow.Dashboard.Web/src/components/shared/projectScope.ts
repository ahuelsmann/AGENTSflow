import type { WorkspaceOptionInfo, WorkspaceScope } from '../../types/dashboard';

export interface ProjectScopeOption {
  id: WorkspaceScope;
  label: string;
}

export const PROJECT_SCOPE_OPTIONS: readonly ProjectScopeOption[] = [
  { id: 'all', label: 'All Projects' },
  { id: 'mobaflow', label: 'MOBAflow' },
  { id: 'moneyflow', label: 'MONEYflow' },
  { id: 'agentsflow', label: 'AGENTSflow' },
  { id: 'civitas', label: 'Civitas' },
  { id: 'nucleora', label: 'Nucleora' }
];

export function buildProjectScopeOptions(
  availableWorkspaces?: readonly WorkspaceOptionInfo[] | null,
  allLabel = 'All Projects'
): ProjectScopeOption[] {
  const options: ProjectScopeOption[] = [{ id: 'all', label: allLabel }];
  const seen = new Set<string>(['all']);

  if (availableWorkspaces && availableWorkspaces.length > 0) {
    for (const ws of availableWorkspaces) {
      const normalized = normalizeWorkspaceScope(ws.id) ?? ws.id.trim().toLowerCase();
      if (!normalized || normalized === 'all' || seen.has(normalized)) {
        continue;
      }
      seen.add(normalized);
      options.push({
        id: normalized,
        label: ws.displayName?.trim() || formatWorkspaceDisplayName(normalized)
      });
    }
    return options;
  }

  for (const fallback of PROJECT_SCOPE_OPTIONS) {
    if (!seen.has(fallback.id)) {
      seen.add(fallback.id);
      options.push(fallback);
    }
  }
  return options;
}

const PRIVATE_IPV4_BIND_PATTERN =
  /(?:^|\/\/|\[?)(?:10\.\d{1,3}\.\d{1,3}\.\d{1,3}|172\.(?:1[6-9]|2\d|3[0-1])\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3})(?::|\/|$)/i;

export function isLanBindOrOrigin(bindAddress?: string | null): boolean {
  if (typeof window !== 'undefined' && window.location?.hostname) {
    const host = window.location.hostname.toLowerCase();
    if (host && host !== '127.0.0.1' && host !== 'localhost' && host !== '::1' && host !== '[::1]') {
      return true;
    }
  }
  if (!bindAddress) {
    return false;
  }
  return bindAddress
    .split(/[;,]/)
    .map((entry) => entry.trim().toLowerCase())
    .filter(Boolean)
    .some(
      (entry) =>
        entry.includes('0.0.0.0') ||
        entry.includes('[::]') ||
        entry.includes('//*') ||
        entry.includes('//+') ||
        PRIVATE_IPV4_BIND_PATTERN.test(entry)
    );
}

export const WORKSPACE_STORAGE_KEY = 'agentsflow-workspace';
/** Pre-#69 storage key, read as a fallback until the next write. */
export const LEGACY_WORKSPACE_STORAGE_KEY = 'aiswarmx-workspace';

/** Pre-#69 workspace ids still present in existing bus rows, cookies and browser storage. */
const LEGACY_WORKSPACE_ALIASES: Readonly<Record<string, WorkspaceScope>> = {
  aiswarmx: 'agentsflow',
  mobadev: 'agentsflow',
  sentix: 'moneyflow'
};

/** Schema-aligned identifier pattern (`schemas/swarm.config.schema.json`) for configured workspace ids. */
const WORKSPACE_ID_PATTERN = /^[a-z0-9][a-z0-9_-]{0,63}$/;

export function normalizeWorkspaceScope(raw: string | null | undefined): WorkspaceScope | null {
  const value = raw?.trim().toLowerCase();
  if (!value) {
    return null;
  }
  const aliased = LEGACY_WORKSPACE_ALIASES[value];
  if (aliased) {
    return aliased;
  }
  return value === 'all' || WORKSPACE_ID_PATTERN.test(value) ? value : null;
}

/** Maps a legacy workspace id to its canonical id; unknown ids are returned trimmed and lower-cased. */
export function canonicalWorkspaceId(raw: string): string {
  const value = raw.trim().toLowerCase();
  return LEGACY_WORKSPACE_ALIASES[value] ?? value;
}

export function scopeLabel(
  scope: WorkspaceScope,
  availableWorkspaces?: readonly { id: string; displayName: string }[] | null
): string {
  if (!scope || scope === 'all') {
    return 'All Projects';
  }
  const normalized = normalizeWorkspaceScope(scope) ?? scope.trim().toLowerCase();
  if (normalized === 'all') {
    return 'All Projects';
  }
  const dynamicMatch = availableWorkspaces?.find(
    (ws) => (normalizeWorkspaceScope(ws.id) ?? ws.id.trim().toLowerCase()) === normalized
  );
  if (dynamicMatch?.displayName?.trim()) {
    return dynamicMatch.displayName.trim();
  }
  const known = PROJECT_SCOPE_OPTIONS.find((o) => o.id === normalized);
  if (known) {
    return known.label;
  }
  return scope.trim();
}

export function formatWorkspaceDisplayName(raw: string | null | undefined): string {
  const trimmed = raw?.trim();
  if (!trimmed) {
    return 'default';
  }
  const normalized = normalizeWorkspaceScope(trimmed);
  if (!normalized || normalized === 'all') {
    return trimmed;
  }
  const known = PROJECT_SCOPE_OPTIONS.find((o) => o.id === normalized);
  if (known) {
    return known.label;
  }
  return trimmed;
}

/**
 * Describes the active project scope for presentation components. `undefined` means the backend
 * returned a legacy single-project payload, so components keep their MOBAflow-era copy.
 */
export interface ProjectScopeInfo {
  id: WorkspaceScope;
  label: string;
}
