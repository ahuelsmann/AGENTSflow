import type { WorkspaceScope } from '../../types/dashboard';

export interface ProjectScopeOption {
  id: WorkspaceScope;
  label: string;
}

export const PROJECT_SCOPE_OPTIONS: readonly ProjectScopeOption[] = [
  { id: 'all', label: 'All Projects' },
  { id: 'mobaflow', label: 'MOBAflow' },
  { id: 'sentix', label: 'SentiX' },
  { id: 'mobadev', label: 'AiSwarmX' }
];

export const WORKSPACE_STORAGE_KEY = 'aiswarmx-workspace';

export function normalizeWorkspaceScope(raw: string | null | undefined): WorkspaceScope | null {
  const value = raw?.trim().toLowerCase();
  if (value === 'aiswarmx') {
    return 'mobadev';
  }
  return value === 'all' || value === 'mobaflow' || value === 'sentix' || value === 'mobadev'
    ? value
    : null;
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
