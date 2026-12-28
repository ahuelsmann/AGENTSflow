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
  SwarmBusResponse,
  ThemePreference,
  WorkspaceScope
} from '../types/dashboard';
import {
  computeWarningBreakdown,
  isPrevFresher,
  mergeIfFresher,
  mergeSwarmBusIfFresher
} from './snapshotFreshnessHelpers';

export {
  computeOverallStatusFromSnapshot,
  computeWarningBreakdown,
  mergeIfFresher
} from './snapshotFreshnessHelpers';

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
  const hasLoadedSnapshotRef = useRef(false);
  const requestSeqRef = useRef(0);
  const activeRequestAbortRef = useRef<AbortController | null>(null);
  const activeFetchInFlightRef = useRef(false);
  const pendingScopedRefreshRef = useRef(false);
  const latestLiveSwarmBusRef = useRef<SwarmBusResponse | null>(null);
  const snapshotRef = useRef<DashboardSnapshot | null>(null);
  const lastLivePushOrderRef = useRef(0);
  const liveEventOrderCounterRef = useRef(0);
  const isMountedRef = useRef(true);
  const loadSnapshotRef = useRef<((forceRefresh?: boolean, externalSignal?: AbortSignal) => Promise<void>) | null>(null);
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

  const loadSnapshot = useCallback(async (forceRefresh = false, externalSignal?: AbortSignal) => {
    if (!isMountedRef.current || externalSignal?.aborted) {
      return;
    }

    const requestSeq = ++requestSeqRef.current;
    const requestStartOrder = ++liveEventOrderCounterRef.current;
    activeRequestAbortRef.current?.abort();
    const requestController = new AbortController();
    activeRequestAbortRef.current = requestController;
    const onExternalAbort = () => requestController.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    activeFetchInFlightRef.current = true;
    pendingScopedRefreshRef.current = false;
    setRefreshing(true);
    try {
      const requested = selectedWorkspaceRef.current;
      const data = await fetchSnapshot(forceRefresh, requestController.signal, requested);
      if (
        !isMountedRef.current ||
        requestSeq !== requestSeqRef.current ||
        selectedWorkspaceRef.current !== requested ||
        requestController.signal.aborted
      ) {
        return;
      }
      const requestedScope = normalizeWorkspaceScope(requested) ?? requested.toLowerCase();
      if (data.selectedWorkspaceId) {
        const returnedScope = normalizeWorkspaceScope(data.selectedWorkspaceId);
        if (returnedScope !== requestedScope) {
          setApiError(
            `Dashboard backend returned snapshot for '${data.selectedWorkspaceId}' instead of '${requested}'.`
          );
          return;
        }
      }
      const ignoreTimestampRollback =
        forceRefresh && requestStartOrder >= lastLivePushOrderRef.current;
      const bufferedBus = latestLiveSwarmBusRef.current;
      if (
        data.swarmBus &&
        (ignoreTimestampRollback ||
          !bufferedBus ||
          !isPrevFresher(bufferedBus.generatedAtUtc, data.swarmBus.generatedAtUtc))
      ) {
        latestLiveSwarmBusRef.current = data.swarmBus;
      }
      const busToPreserve = ignoreTimestampRollback ? data.swarmBus : latestLiveSwarmBusRef.current;
      hasLoadedSnapshotRef.current = true;
      setSnapshot((prev) => {
        const merged = mergeIfFresher(prev, data, true, requested, ignoreTimestampRollback);
        const result = ignoreTimestampRollback
          ? merged
          : mergeSwarmBusIfFresher(merged, busToPreserve) ?? merged;
        snapshotRef.current = result;
        return result;
      });
      setApiError(null);
      setNowMs(Date.now());
    } catch (error) {
      if (
        !isMountedRef.current ||
        externalSignal?.aborted ||
        requestController.signal.aborted ||
        requestSeq !== requestSeqRef.current
      ) {
        return;
      }

      const message = error instanceof Error ? error.message : 'Unknown error';
      setApiError(`Local dashboard backend unreachable (${message}).`);
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (activeRequestAbortRef.current === requestController) {
        activeRequestAbortRef.current = null;
      }
      const isCurrent = requestSeq === requestSeqRef.current;
      if (isCurrent) {
        activeFetchInFlightRef.current = false;
      }
      if (
        isCurrent &&
        isMountedRef.current &&
        !externalSignal?.aborted &&
        !requestController.signal.aborted
      ) {
        setLoading(false);
        setRefreshing(false);
        if (pendingScopedRefreshRef.current) {
          pendingScopedRefreshRef.current = false;
          void loadSnapshotRef.current?.(false);
        }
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
      void loadSnapshot(false);
    },
    [loadSnapshot]
  );

  useEffect(() => {
    loadSnapshotRef.current = loadSnapshot;
  }, [loadSnapshot]);

  useEffect(() => {
    isMountedRef.current = true;
    latestLiveSwarmBusRef.current = null;
    const controller = new AbortController();
    void loadSnapshot(false, controller.signal);

    const pollTimer = window.setInterval(() => {
      if (activeFetchInFlightRef.current) {
        pendingScopedRefreshRef.current = true;
        return;
      }
      void loadSnapshot(false);
    }, POLL_INTERVAL_MS);

    const clockTimer = window.setInterval(() => {
      setNowMs(Date.now());
    }, 1000);

    const unsubscribeHub = subscribeSwarmHub({
      onSwarmBusUpdated: (swarmBus) => {
        if (!isMountedRef.current) {
          return;
        }
        const currentBusIso = snapshotRef.current?.swarmBus?.generatedAtUtc ?? latestLiveSwarmBusRef.current?.generatedAtUtc;
        if (currentBusIso && isPrevFresher(currentBusIso, swarmBus.generatedAtUtc)) {
          return;
        }
        lastLivePushOrderRef.current = ++liveEventOrderCounterRef.current;
        latestLiveSwarmBusRef.current = swarmBus;
        setSnapshot((prev) => {
          const next = mergeSwarmBusIfFresher(prev, swarmBus);
          snapshotRef.current = next;
          return next;
        });
        setNowMs(Date.now());
      },
      onSnapshotUpdated: (nextSnapshot) => {
        if (!isMountedRef.current) {
          return;
        }
        const activeScope = selectedWorkspaceRef.current;
        const isUnscopedDefaultPush =
          !nextSnapshot.selectedWorkspaceId || !nextSnapshot.availableWorkspaces?.length;
        const incomingScope = !isUnscopedDefaultPush && nextSnapshot.selectedWorkspaceId
          ? normalizeWorkspaceScope(nextSnapshot.selectedWorkspaceId) ?? 'all'
          : null;
        const currentSnap = snapshotRef.current;
        const incomingBusIsFresher = Boolean(
          nextSnapshot.swarmBus &&
            !isPrevFresher(
              currentSnap?.swarmBus?.generatedAtUtc ?? latestLiveSwarmBusRef.current?.generatedAtUtc,
              nextSnapshot.swarmBus.generatedAtUtc
            )
        );
        const sameScopeAsCurrent =
          currentSnap?.selectedWorkspaceId !== undefined &&
          (normalizeWorkspaceScope(currentSnap.selectedWorkspaceId) ?? 'all') === incomingScope;
        const incomingSnapshotHasFresherData =
          !currentSnap ||
          !isPrevFresher(currentSnap.generatedAtUtc, nextSnapshot.generatedAtUtc) ||
          !isPrevFresher(currentSnap.monitors.generatedAtUtc, nextSnapshot.monitors.generatedAtUtc) ||
          !isPrevFresher(currentSnap.governance.generatedAtUtc, nextSnapshot.governance.generatedAtUtc) ||
          incomingBusIsFresher ||
          (sameScopeAsCurrent &&
            (!isPrevFresher(currentSnap.pipeline.generatedAtUtc, nextSnapshot.pipeline.generatedAtUtc) ||
              !isPrevFresher(
                currentSnap.hygiene.repoHygieneGeneratedAtUtc ?? currentSnap.hygiene.generatedAtUtc,
                nextSnapshot.hygiene.repoHygieneGeneratedAtUtc ?? nextSnapshot.hygiene.generatedAtUtc
              )));

        if (incomingSnapshotHasFresherData) {
          lastLivePushOrderRef.current = ++liveEventOrderCounterRef.current;
        }
        if (incomingBusIsFresher && nextSnapshot.swarmBus) {
          latestLiveSwarmBusRef.current = nextSnapshot.swarmBus;
        }
        const busToPreserve = latestLiveSwarmBusRef.current;
        const hasLoaded = hasLoadedSnapshotRef.current;

        if (incomingScope !== null && incomingScope === activeScope) {
          hasLoadedSnapshotRef.current = true;
          setSnapshot((prev) => {
            const merged = mergeIfFresher(prev, nextSnapshot, false, activeScope);
            const next = mergeSwarmBusIfFresher(merged, busToPreserve) ?? merged;
            snapshotRef.current = next;
            return next;
          });
          setApiError(null);
          setNowMs(Date.now());
          return;
        }

        if (hasLoaded) {
          setSnapshot((prev) => {
            const prevScope = prev?.selectedWorkspaceId
              ? normalizeWorkspaceScope(prev.selectedWorkspaceId) ?? 'all'
              : null;
            if (!prev || prevScope !== activeScope) {
              return prev;
            }
            const merged = mergeIfFresher(prev, nextSnapshot, false, activeScope);
            const next = mergeSwarmBusIfFresher(merged, busToPreserve) ?? merged;
            snapshotRef.current = next;
            return next;
          });
          setNowMs(Date.now());
        }

        if (activeFetchInFlightRef.current) {
          pendingScopedRefreshRef.current = true;
        } else {
          void loadSnapshot(false);
        }
      },
      onStateChange: (state) => {
        if (isMountedRef.current) {
          setLiveConnectionState(state);
        }
      }
    });

    return () => {
      isMountedRef.current = false;
      requestSeqRef.current += 1;
      activeRequestAbortRef.current?.abort();
      activeRequestAbortRef.current = null;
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
    warningBreakdown.extraSessions +
    (warningBreakdown.kanbanDrift ?? 0);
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
