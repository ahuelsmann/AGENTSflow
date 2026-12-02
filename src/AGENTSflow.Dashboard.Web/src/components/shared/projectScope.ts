import type { WorkspaceScope } from '../../types/dashboard';

export interface ProjectScopeOption {
  id: WorkspaceScope;
  label: string;
}

export const PROJECT_SCOPE_OPTIONS: readonly ProjectScopeOption[] = [
  { id: 'all', label: 'All Projects' },
  { id: 'mobaflow', label: 'MOBAflow' },
  { id: 'moneyflow', label: 'MONEYflow' },
  { id: 'agentsflow', label: 'AGENTSflow' },
  { id: 'civitas', label: 'Civitas' }
];

export const WORKSPACE_STORAGE_KEY = 'agentsflow-workspace';
/** Pre-#69 storage key, read as a fallback until the next write. */
export const LEGACY_WORKSPACE_STORAGE_KEY = 'aiswarmx-workspace';

/** Pre-#69 workspace ids still present in existing bus rows, cookies and browser storage. */
const LEGACY_WORKSPACE_ALIASES: Readonly<Record<string, WorkspaceScope>> = {
  aiswarmx: 'agentsflow',
  mobadev: 'agentsflow',
  sentix: 'moneyflow'
};

export function normalizeWorkspaceScope(raw: string | null | undefined): WorkspaceScope | null {
  const value = raw?.trim().toLowerCase();
  if (!value) {
    return null;
  }
  const aliased = LEGACY_WORKSPACE_ALIASES[value];
  if (aliased) {
    return aliased;
  }
  return value === 'all' ||
    value === 'mobaflow' ||
    value === 'moneyflow' ||
    value === 'agentsflow' ||
    value === 'civitas'
    ? value
    : null;
}

/** Maps a legacy workspace id to its canonical id; unknown ids are returned trimmed and lower-cased. */
export function canonicalWorkspaceId(raw: string): string {
  const value = raw.trim().toLowerCase();
  return LEGACY_WORKSPACE_ALIASES[value] ?? value;
}

export function scopeLabel(scope: WorkspaceScope): string {
  return PROJECT_SCOPE_OPTIONS.find((o) => o.id === scope)?.label ?? 'All Projects';
}

export function formatWorkspaceDisplayName(raw: string | null | undefined): string {
  const normalized = normalizeWorkspaceScope(raw);
  if (normalized && normalized !== 'all') {
    return scopeLabel(normalized);
  }
  return raw?.trim() || 'default';
}

/**
 * Describes the active project scope for presentation components. `undefined` means the backend
 * returned a legacy single-project payload, so components keep their MOBAflow-era copy.
 */
export interface ProjectScopeInfo {
  id: WorkspaceScope;
  label: string;
}
