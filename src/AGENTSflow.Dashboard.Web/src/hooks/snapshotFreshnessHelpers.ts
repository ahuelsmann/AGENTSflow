import type { LiveConnectionState } from '../api/swarmHubClient';
import { normalizeWorkspaceScope } from '../components/shared/projectScope';
import type {
  BuildFreshnessInfo,
  DashboardSnapshot,
  SwarmBusResponse,
  WarningBreakdown,
  WorkspaceOptionInfo,
  WorkspaceScope
} from '../types/dashboard';

function selectPreferredBuildFreshness(
  prevFreshness: BuildFreshnessInfo | null | undefined,
  incomingFreshness: BuildFreshnessInfo | null | undefined,
  keepFresherMeta: boolean
): BuildFreshnessInfo | null | undefined {
  if (prevFreshness?.checkedAtUtc && incomingFreshness?.checkedAtUtc) {
    return isPrevFresher(prevFreshness.checkedAtUtc, incomingFreshness.checkedAtUtc)
      ? prevFreshness
      : incomingFreshness;
  }

  if (keepFresherMeta) {
    return prevFreshness ?? incomingFreshness;
  }

  return incomingFreshness ?? null;
}

export function mergeSwarmBusIfFresher(
  prev: DashboardSnapshot | null,
  incomingBus: SwarmBusResponse | null | undefined
): DashboardSnapshot | null {
  if (!prev || !incomingBus || isPrevFresher(prev.swarmBus?.generatedAtUtc, incomingBus.generatedAtUtc)) {
    return prev;
  }
  return { ...prev, swarmBus: incomingBus };
}

export function computeWarningBreakdown(snapshot: DashboardSnapshot | null): WarningBreakdown {
  if (!snapshot) {
    return { rulesDrift: 0, staleWorktrees: 0, staleBranches: 0, extraSessions: 0, quotaPauses: 0, kanbanDrift: 0 };
  }
  const pausedSet = new Set(
    (snapshot.pausedWorkspaces ?? [])
      .map((w) => normalizeWorkspaceScope(w))
      .filter((w): w is WorkspaceScope => Boolean(w && w !== 'all'))
  );
  const isAllScope =
    !snapshot.selectedWorkspaceId ||
    (normalizeWorkspaceScope(snapshot.selectedWorkspaceId) ?? 'all') === 'all';
  const kanbanDrift =
    snapshot.hygiene.kanbanDrift && isAllScope && pausedSet.size > 0
      ? snapshot.hygiene.kanbanDrift.filter(
          (f) => !pausedSet.has(normalizeWorkspaceScope(f.workspaceId) ?? 'default')
        ).length
      : snapshot.hygiene.kanbanDriftCount ?? snapshot.hygiene.kanbanDrift?.length ?? 0;

  return {
    rulesDrift: snapshot.governance.driftCount + snapshot.governance.missingCount,
    staleWorktrees: snapshot.hygiene.staleWorktreeCount,
    staleBranches:
      (snapshot.hygiene.staleLocalBranchCount ?? 0) +
      (snapshot.hygiene.staleRemoteBranchCount ?? 0),
    extraSessions: snapshot.hygiene.sessions
      .filter((s) => s.status === 'warning')
      .reduce((sum, s) => sum + Math.max(1, s.actualCount - s.targetCount), 0),
    quotaPauses: snapshot.monitors.monitors.filter((m) => m.state === 'rate_limited').length,
    kanbanDrift
  };
}

export function computeOverallStatusFromSnapshot(snapshot: DashboardSnapshot): {
  overallStatus: string;
  warningCount: number;
} {
  const b = computeWarningBreakdown(snapshot);
  const warningCount =
    b.rulesDrift + b.staleWorktrees + b.staleBranches + b.extraSessions + b.quotaPauses + (b.kanbanDrift ?? 0);
  const anyDegraded = [
    snapshot.monitors.source.status,
    snapshot.governance.source.status,
    snapshot.pipeline.source.status,
    snapshot.hygiene.source.status
  ].some((s) => s === 'degraded' || s === 'unavailable');

  if (anyDegraded) {
    return { overallStatus: 'degraded', warningCount };
  }
  return { overallStatus: warningCount > 0 ? 'warnings' : 'healthy', warningCount };
}

export function isPrevFresher(prevIso: string | undefined, incomingIso: string | undefined): boolean {
  if (!prevIso) {
    return false;
  }
  const prevMs = Date.parse(prevIso);
  if (Number.isNaN(prevMs)) {
    return false;
  }
  const incomingMs = incomingIso ? Date.parse(incomingIso) : Number.NaN;
  return Number.isNaN(incomingMs) || prevMs > incomingMs;
}

const repoHygieneTimestamps = new WeakMap<DashboardSnapshot['hygiene'], string>();
const workspaceOptionsTimestamps = new WeakMap<readonly WorkspaceOptionInfo[], string>();

function getRepoHygieneTimestamp(hygiene: DashboardSnapshot['hygiene']): string {
  return hygiene.repoHygieneGeneratedAtUtc ?? repoHygieneTimestamps.get(hygiene) ?? hygiene.generatedAtUtc;
}

function getWorkspacesTimestamp(snap: DashboardSnapshot): string {
  if (snap.availableWorkspaces) {
    return workspaceOptionsTimestamps.get(snap.availableWorkspaces) ?? snap.generatedAtUtc;
  }
  return snap.generatedAtUtc;
}

export function mergeIfFresher(
  prev: DashboardSnapshot | null,
  incomingRaw: DashboardSnapshot,
  fromDirectFetch = false,
  expectedScope?: WorkspaceScope,
  ignoreTimestampRollback = false
): DashboardSnapshot {
  let incoming = incomingRaw;
  const isUnscopedDefaultPush =
    !fromDirectFetch && (!incoming.selectedWorkspaceId || !incoming.availableWorkspaces?.length);
  const incomingScope = !isUnscopedDefaultPush && incoming.selectedWorkspaceId
    ? normalizeWorkspaceScope(incoming.selectedWorkspaceId) ?? 'all'
    : fromDirectFetch
      ? expectedScope ?? null
      : null;
  const prevScope = prev?.selectedWorkspaceId
    ? normalizeWorkspaceScope(prev.selectedWorkspaceId) ?? 'all'
    : null;

  if (!fromDirectFetch) {
    const targetScope = expectedScope ?? prevScope;
    if (targetScope && incomingScope !== targetScope && (!prev || prevScope !== targetScope)) {
      return prev ?? incoming;
    }
  }

  if (prev && !ignoreTimestampRollback) {
    const targetScope = expectedScope ?? prevScope;
    const keepScopedFromPrev =
      !fromDirectFetch && Boolean(targetScope && incomingScope !== targetScope);
    const sameScope =
      !keepScopedFromPrev &&
      prevScope !== null &&
      incomingScope !== null &&
      prevScope === incomingScope;

    const keepFresherMonitors = isPrevFresher(
      prev.monitors.generatedAtUtc,
      incoming.monitors.generatedAtUtc
    );
    const keepFresherGovernance = isPrevFresher(
      prev.governance.generatedAtUtc,
      incoming.governance.generatedAtUtc
    );
    const keepFresherSessions = isPrevFresher(
      prev.hygiene.generatedAtUtc,
      incoming.hygiene.generatedAtUtc
    );
    const prevRepoTs = getRepoHygieneTimestamp(prev.hygiene);
    const incomingRepoTs = getRepoHygieneTimestamp(incoming.hygiene);
    const keepFresherRepoHygiene =
      keepScopedFromPrev || (sameScope && isPrevFresher(prevRepoTs, incomingRepoTs));
    const keepFresherPipeline =
      keepScopedFromPrev ||
      (sameScope && isPrevFresher(prev.pipeline.generatedAtUtc, incoming.pipeline.generatedAtUtc));
    const keepFresherMeta = isPrevFresher(prev.generatedAtUtc, incoming.generatedAtUtc);
    const prevWsTs = getWorkspacesTimestamp(prev);
    const incomingWsTs = getWorkspacesTimestamp(incoming);
    const keepFresherWorkspaces =
      keepScopedFromPrev || (sameScope && isPrevFresher(prevWsTs, incomingWsTs));

    const nextRepoTs = keepFresherRepoHygiene ? prevRepoTs : incomingRepoTs;
    const nextHygiene = keepFresherRepoHygiene
      ? {
          ...incoming.hygiene,
          generatedAtUtc: keepFresherSessions
            ? prev.hygiene.generatedAtUtc
            : incoming.hygiene.generatedAtUtc,
          repoHygieneGeneratedAtUtc: prev.hygiene.repoHygieneGeneratedAtUtc ?? prevRepoTs,
          sessions: keepFresherSessions ? prev.hygiene.sessions : incoming.hygiene.sessions,
          worktrees: prev.hygiene.worktrees,
          staleWorktreeCount: prev.hygiene.staleWorktreeCount,
          branches: prev.hygiene.branches,
          staleLocalBranchCount: prev.hygiene.staleLocalBranchCount,
          staleRemoteBranchCount: prev.hygiene.staleRemoteBranchCount,
          source: prev.hygiene.source
        }
      : keepFresherSessions
        ? {
            ...incoming.hygiene,
            generatedAtUtc: prev.hygiene.generatedAtUtc,
            repoHygieneGeneratedAtUtc: incoming.hygiene.repoHygieneGeneratedAtUtc ?? incomingRepoTs,
            sessions: prev.hygiene.sessions
          }
        : incoming.hygiene;
    repoHygieneTimestamps.set(nextHygiene, nextRepoTs);

    const canInferExpectedScope =
      fromDirectFetch &&
      Boolean(expectedScope) &&
      (expectedScope !== 'all' || Boolean(incoming.availableWorkspaces?.length));
    const effectiveScopeId = keepScopedFromPrev
      ? prev.selectedWorkspaceId
      : incoming.selectedWorkspaceId ?? (canInferExpectedScope ? expectedScope : undefined);

    const nextAvailableWorkspaces = keepFresherWorkspaces
      ? prev.availableWorkspaces ?? incoming.availableWorkspaces
      : incoming.availableWorkspaces;
    if (nextAvailableWorkspaces) {
      workspaceOptionsTimestamps.set(
        nextAvailableWorkspaces,
        keepFresherWorkspaces ? prevWsTs : incomingWsTs
      );
    }

    const mergedSnapshot: DashboardSnapshot = {
      ...incoming,
      generatedAtUtc: keepFresherMeta ? prev.generatedAtUtc : incoming.generatedAtUtc,
      changelogVersion: keepFresherMeta ? prev.changelogVersion : incoming.changelogVersion,
      buildFreshness: selectPreferredBuildFreshness(
        prev.buildFreshness,
        incoming.buildFreshness,
        keepFresherMeta
      ),
      multiWorkspace: keepFresherMeta ? prev.multiWorkspace : incoming.multiWorkspace,
      pausedWorkspaces: keepFresherMeta ? prev.pausedWorkspaces : incoming.pausedWorkspaces,
      monitors: keepFresherMonitors ? prev.monitors : incoming.monitors,
      governance: keepFresherGovernance ? prev.governance : incoming.governance,
      pipeline: keepFresherPipeline ? prev.pipeline : incoming.pipeline,
      hygiene: nextHygiene,
      selectedWorkspaceId: effectiveScopeId,
      availableWorkspaces: nextAvailableWorkspaces
    };
    const { overallStatus, warningCount } = computeOverallStatusFromSnapshot(mergedSnapshot);
    incoming = {
      ...mergedSnapshot,
      overallStatus,
      warningCount
    };
  } else if (
    fromDirectFetch &&
    !incoming.selectedWorkspaceId &&
    expectedScope &&
    (expectedScope !== 'all' || Boolean(incoming.availableWorkspaces?.length))
  ) {
    incoming = {
      ...incoming,
      selectedWorkspaceId: expectedScope
    };
  }

  if (ignoreTimestampRollback) {
    if (incoming.availableWorkspaces) {
      workspaceOptionsTimestamps.set(incoming.availableWorkspaces, incoming.generatedAtUtc);
    }
    return incoming;
  }

  const busToUse =
    prev?.swarmBus && isPrevFresher(prev.swarmBus.generatedAtUtc, incoming.swarmBus?.generatedAtUtc)
      ? prev.swarmBus
      : incoming.swarmBus;
  return busToUse === incoming.swarmBus ? incoming : { ...incoming, swarmBus: busToUse };
}

/**
 * Screen-reader text for the polite live region. It depends only on the push connection state,
 * so assistive technology hears connection transitions, not every poll. Errors are announced
 * once by the error MessageBar (role=alert), not here.
 */
export function describeLiveConnectionState(state: LiveConnectionState): string {
  switch (state) {
    case 'live':
      return 'Live push connected.';
    case 'reconnecting':
      return 'Live push reconnecting.';
    default:
      return 'Polling fallback active.';
  }
}
