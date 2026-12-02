import { useCallback, useEffect, useRef, useState } from 'react';
import { fetchSnapshot } from '../api/dashboardClient';
import { subscribeSwarmHub, type LiveConnectionState } from '../api/swarmHubClient';
import {
  LEGACY_WORKSPACE_STORAGE_KEY,
  WORKSPACE_STORAGE_KEY,
  normalizeWorkspaceScope,
  scopeLabel,
  type ProjectScopeInfo
} from '../components/shared/projectScope';
import type {
  DashboardSnapshot,
  ThemePreference,
  WarningBreakdown,
  WorkspaceScope
} from '../types/dashboard';

const POLL_INTERVAL_MS = 15_000;
export const THEME_STORAGE_KEY = 'agentsflow-theme';
/** Pre-#69 theme keys (AiSwarmX, MOBAdev), read once as a fallback and migrated on the next write. */
export const LEGACY_THEME_STORAGE_KEYS = ['aiswarmx-theme', 'mobadev-theme'] as const;

export function readInitialThemePreference(): ThemePreference {
  try {
    const stored =
      window.localStorage.getItem(THEME_STORAGE_KEY) ??
      LEGACY_THEME_STORAGE_KEYS.map((key) => window.localStorage.getItem(key)).find((value) => value !== null) ??
      null;
    if (stored === 'light' || stored === 'dark' || stored === 'system') {
      return stored;
    }
  } catch {
    // Ignore storage access errors in restricted environments.
  }

  return 'system';
}

export function readInitialWorkspace(): WorkspaceScope {
  try {
    return (
      normalizeWorkspaceScope(window.localStorage.getItem(WORKSPACE_STORAGE_KEY)) ??
      normalizeWorkspaceScope(window.localStorage.getItem(LEGACY_WORKSPACE_STORAGE_KEY)) ??
      'all'
    );
  } catch {
    return 'all';
  }
}

export function resolveTheme(pref: ThemePreference): 'light' | 'dark' {
  if (pref === 'light' || pref === 'dark') {
    return pref;
  }

  if (typeof window.matchMedia === 'function') {
    return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  }

  return 'dark';
}

export function mergeIfFresher(
  prev: DashboardSnapshot | null,
  incomingRaw: DashboardSnapshot
): DashboardSnapshot {
  let incoming = incomingRaw;
  // Live hub pushes carry the default (single-project) scope; keep the scoped pipeline/hygiene views.
  if (
    prev?.selectedWorkspaceId &&
    (incoming.selectedWorkspaceId ?? 'mobaflow') !== prev.selectedWorkspaceId
  ) {
    incoming = {
      ...incoming,
      pipeline: prev.pipeline,
      hygiene: {
        ...incoming.hygiene,
        worktrees: prev.hygiene.worktrees,
        staleWorktreeCount: prev.hygiene.staleWorktreeCount,
        branches: prev.hygiene.branches,
        staleLocalBranchCount: prev.hygiene.staleLocalBranchCount,
        staleRemoteBranchCount: prev.hygiene.staleRemoteBranchCount,
        source: prev.hygiene.source
      },
      selectedWorkspaceId: prev.selectedWorkspaceId,
      availableWorkspaces: prev.availableWorkspaces
    };
  }

  const prevBusMs = prev?.swarmBus ? Date.parse(prev.swarmBus.generatedAtUtc) : Number.NaN;
  const incomingBusMs = incoming.swarmBus ? Date.parse(incoming.swarmBus.generatedAtUtc) : Number.NaN;
  if (
    prev?.swarmBus &&
    !Number.isNaN(prevBusMs) &&
    (Number.isNaN(incomingBusMs) || prevBusMs > incomingBusMs)
  ) {
    return { ...incoming, swarmBus: prev.swarmBus };
  }

  return incoming;
}

export function computeWarningBreakdown(snapshot: DashboardSnapshot | null): WarningBreakdown {
  if (!snapshot) {
    return { rulesDrift: 0, staleWorktrees: 0, staleBranches: 0, extraSessions: 0, quotaPauses: 0 };
  }
  return {
    rulesDrift: snapshot.governance.driftCount + snapshot.governance.missingCount,
    staleWorktrees: snapshot.hygiene.staleWorktreeCount,
    staleBranches:
      (snapshot.hygiene.staleLocalBranchCount ?? 0) +
      (snapshot.hygiene.staleRemoteBranchCount ?? 0),
    extraSessions: snapshot.hygiene.sessions.filter((s) => s.status === 'warning').length,
    quotaPauses: snapshot.monitors.monitors.filter((m) => m.state === 'rate_limited').length
  };
}

export function preferredScrollBehavior(): ScrollBehavior {
  const reducedMotion =
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  return reducedMotion ? 'auto' : 'smooth';
}

export function useDashboardSnapshot() {
  const [snapshot, setSnapshot] = useState<DashboardSnapshot | null>(null);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [apiError, setApiError] = useState<string | null>(null);
  const [themePreference, setThemePreference] = useState<ThemePreference>(readInitialThemePreference);
  const [resolvedTheme, setResolvedTheme] = useState<'light' | 'dark'>(() =>
    resolveTheme(readInitialThemePreference())
  );
  const [selectedWorkspace, setSelectedWorkspace] = useState<WorkspaceScope>(readInitialWorkspace);
  const selectedWorkspaceRef = useRef<WorkspaceScope>(selectedWorkspace);
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [liveConnectionState, setLiveConnectionState] = useState<LiveConnectionState>('polling');

  useEffect(() => {
    const apply = () => {
      const next = resolveTheme(themePreference);
      setResolvedTheme(next);
      document.documentElement.dataset.theme = next;
    };

    apply();

    try {
      window.localStorage.setItem(THEME_STORAGE_KEY, themePreference);
    } catch {
      // Ignore storage errors.
    }

    if (themePreference !== 'system' || typeof window.matchMedia !== 'function') {
      return undefined;
    }

    const mediaQuery = window.matchMedia('(prefers-color-scheme: dark)');
    const handleChange = () => apply();
    mediaQuery.addEventListener('change', handleChange);
    return () => mediaQuery.removeEventListener('change', handleChange);
  }, [themePreference]);

  const loadSnapshot = useCallback(async (forceRefresh = false, signal?: AbortSignal) => {
    setRefreshing(true);
    try {
      const requested = selectedWorkspaceRef.current;
      const data = await fetchSnapshot(forceRefresh, signal, requested);
      if (selectedWorkspaceRef.current !== requested) {
        return;
      }
      setSnapshot((prev) => mergeIfFresher(prev, data));
      setApiError(null);
      setNowMs(Date.now());
    } catch (error) {
      if (signal?.aborted) {
        return;
      }

      const message = error instanceof Error ? error.message : 'Unknown error';
      setApiError(`Local dashboard backend unreachable (${message}).`);
    } finally {
      if (!signal?.aborted) {
        setLoading(false);
        setRefreshing(false);
      }
    }
  }, []);

  const handleWorkspaceChange = useCallback(
    (next: WorkspaceScope) => {
      if (next === selectedWorkspaceRef.current) {
        return;
      }
      selectedWorkspaceRef.current = next;
      setSelectedWorkspace(next);
      try {
        window.localStorage.setItem(WORKSPACE_STORAGE_KEY, next);
      } catch {
        // Ignore storage errors.
      }
      void loadSnapshot(true);
    },
    [loadSnapshot]
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadSnapshot(false, controller.signal);

    const pollTimer = window.setInterval(() => {
      void loadSnapshot(false);
    }, POLL_INTERVAL_MS);

    const clockTimer = window.setInterval(() => {
      setNowMs(Date.now());
    }, 1000);

    const unsubscribeHub = subscribeSwarmHub({
      onSwarmBusUpdated: (swarmBus) => {
        setSnapshot((prev) => (prev ? { ...prev, swarmBus } : prev));
        setNowMs(Date.now());
      },
      onSnapshotUpdated: (nextSnapshot) => {
        setSnapshot((prev) => mergeIfFresher(prev, nextSnapshot));
        setApiError(null);
        setNowMs(Date.now());
      },
      onStateChange: setLiveConnectionState
    });

    return () => {
      controller.abort();
      unsubscribeHub();
      window.clearInterval(pollTimer);
      window.clearInterval(clockTimer);
    };
  }, [loadSnapshot]);

  const warningBreakdown = computeWarningBreakdown(snapshot);
  const driftBadgeCount = warningBreakdown.rulesDrift;
  const hygieneWarningCount =
    warningBreakdown.staleWorktrees +
    warningBreakdown.staleBranches +
    warningBreakdown.extraSessions;
  const isDark = resolvedTheme === 'dark';
  const snapshotScopeId = snapshot?.selectedWorkspaceId
    ? normalizeWorkspaceScope(snapshot.selectedWorkspaceId) ?? 'all'
    : null;
  const scope: ProjectScopeInfo | undefined = snapshotScopeId
    ? { id: snapshotScopeId, label: scopeLabel(snapshotScopeId, snapshot?.availableWorkspaces) }
    : undefined;

  return {
    snapshot,
    loading,
    refreshing,
    apiError,
    themePreference,
    setThemePreference,
    isDark,
    selectedWorkspace,
    handleWorkspaceChange,
    nowMs,
    liveConnectionState,
    loadSnapshot,
    warningBreakdown,
    driftBadgeCount,
    hygieneWarningCount,
    scope
  };
}
