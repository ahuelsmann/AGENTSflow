import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import type { SwarmHubSubscriptionHandlers } from '../api/swarmHubClient';
import * as swarmHubClient from '../api/swarmHubClient';
import { mergeIfFresher } from '../hooks/useDashboardSnapshot';
import { createSnapshotFixture, resetAppTestEnvironment } from './fixtures/appTestFixtures';

function makeScopedSnapshot(id: string, repo: string) {
  const base = createSnapshotFixture();
  return {
    ...base,
    selectedWorkspaceId: id,
    availableWorkspaces: [
      { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 },
      { id: 'moneyflow', displayName: 'MONEYflow', repository: 'ahuelsmann/MONEYflow', codeWipLimit: 3 },
      { id: 'agentsflow', displayName: 'AGENTSflow', repository: 'ahuelsmann/AGENTSflow', codeWipLimit: 2 },
      { id: 'civitas', displayName: 'Civitas', repository: 'ahuelsmann/Civitas', codeWipLimit: 3 }
    ],
    overallStatus: 'healthy',
    warningCount: 0,
    monitors: {
      ...base.monitors,
      monitors: base.monitors.monitors.map((m) => ({ ...m, state: 'standby' as const }))
    },
    governance: { ...base.governance, driftCount: 0, missingCount: 0 },
    pipeline: {
      ...base.pipeline,
      repository: repo,
      pullRequests: [],
      recentlyMerged: [],
      activeIssues: []
    },
    hygiene: {
      ...base.hygiene,
      sessions: [],
      worktrees: [],
      staleWorktreeCount: 0,
      branches: [],
      staleLocalBranchCount: 0,
      staleRemoteBranchCount: 0
    }
  };
}

describe('Slice A B-01/B-02 SignalR scope-bound merge', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    resetAppTestEnvironment();
  });

  it('does not overwrite or associate previous workspace during a delayed or failed scope switch', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const allSnap = makeScopedSnapshot('all', 'all');
    const mobaPush = {
      ...makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow'),
      selectedWorkspaceId: undefined,
      availableWorkspaces: undefined
    };
    const moneySnap = makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow');
    const directMismatch = mergeIfFresher(
      makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow'),
      mobaPush,
      false,
      'moneyflow'
    );
    expect(directMismatch.selectedWorkspaceId).toBe('mobaflow');
    expect(directMismatch.pipeline.repository).toBe('ahuelsmann/MOBAflow');

    let resolvePendingMoney: ((value: unknown) => void) | null = null;
    let moneyAttempt = 0;
    let failMoneyRequests = false;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.includes('workspace=moneyflow')) {
          moneyAttempt += 1;
          if (moneyAttempt === 1) {
            return new Promise((resolve) => {
              resolvePendingMoney = resolve;
            });
          }
          if (failMoneyRequests) {
            return { ok: false, status: 503, json: async () => ({}) };
          }
          return { ok: true, json: async () => moneySnap };
        }
        return { ok: true, json: async () => allSnap };
      })
    );

    render(<App />);
    const initialPipeline = await screen.findByLabelText('Task and CI Pipeline');
    await within(initialPipeline).findByText('Scope: All Projects');

    // Switch all -> moneyflow (delayed), then default MOBAflow push arrives before resolution
    const scopeSelect = screen.getByRole('combobox', { name: 'Project scope' });
    await user.selectOptions(scopeSelect, 'moneyflow');

    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(mobaPush);
    });
    expect(screen.queryByText('Repository: ahuelsmann/MOBAflow')).not.toBeInTheDocument();

    // Delayed response arrives -> clean MONEYflow view
    await act(async () => {
      resolvePendingMoney?.({ ok: true, json: async () => moneySnap });
    });
    expect(await screen.findByText('Repository: ahuelsmann/MONEYflow')).toBeInTheDocument();

    // Switch back all -> moneyflow where moneyflow endpoint fails with 503
    await user.selectOptions(scopeSelect, 'all');
    const restoredPipeline = await screen.findByLabelText('Task and CI Pipeline');
    await within(restoredPipeline).findByText('Scope: All Projects');
    failMoneyRequests = true;
    await user.selectOptions(scopeSelect, 'moneyflow');
    expect(await screen.findByRole('alert')).toHaveTextContent(/503/);

    // Unscoped default MOBAflow push arrives while moneyflow fails: preserve alert and do not switch into MOBAflow
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(mobaPush);
    });
    expect(screen.getByRole('alert')).toHaveTextContent(/503/);
    expect(screen.queryByText('Repository: ahuelsmann/MOBAflow')).not.toBeInTheDocument();
  });

  it('does not allow a delayed SignalR push to roll back newer REST warning state', async () => {
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const base = createSnapshotFixture();
    const newerIso = '2026-12-06T12:05:00.000Z';
    const olderIso = '2026-12-06T12:00:00.000Z';

    const newerRestSnap = {
      ...base,
      selectedWorkspaceId: 'all',
      generatedAtUtc: newerIso,
      overallStatus: 'warnings',
      warningCount: 3,
      monitors: {
        ...base.monitors,
        generatedAtUtc: newerIso,
        monitors: base.monitors.monitors.map((m, idx) => ({
          ...m,
          state: idx === 0 ? ('rate_limited' as const) : ('standby' as const)
        }))
      },
      governance: { ...base.governance, generatedAtUtc: newerIso, driftCount: 1, missingCount: 0 },
      pipeline: { ...base.pipeline, generatedAtUtc: newerIso },
      hygiene: {
        ...base.hygiene,
        generatedAtUtc: newerIso,
        staleWorktreeCount: 0,
        staleLocalBranchCount: 0,
        staleRemoteBranchCount: 0,
        worktrees: [],
        branches: [],
        sessions: [
          {
            tool: 'Claude Code',
            monitorName: 'Claude Opus 5.5',
            targetCount: 1,
            actualCount: 2,
            status: 'warning' as const,
            notice: 'Extra session'
          }
        ]
      }
    };

    const delayedOlderPush = {
      ...base,
      selectedWorkspaceId: 'all',
      generatedAtUtc: olderIso,
      overallStatus: 'healthy',
      warningCount: 0,
      monitors: {
        ...base.monitors,
        generatedAtUtc: olderIso,
        monitors: base.monitors.monitors.map((m) => ({ ...m, state: 'standby' as const }))
      },
      governance: { ...base.governance, generatedAtUtc: olderIso, driftCount: 0, missingCount: 0 },
      pipeline: { ...base.pipeline, generatedAtUtc: olderIso },
      hygiene: {
        ...base.hygiene,
        generatedAtUtc: olderIso,
        staleWorktreeCount: 0,
        staleLocalBranchCount: 0,
        staleRemoteBranchCount: 0,
        worktrees: [],
        branches: [],
        sessions: []
      }
    };

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({ ok: true, json: async () => newerRestSnap })
    );

    render(<App />);
    expect(
      await screen.findByRole('button', { name: /3 Warnings — show breakdown/i })
    ).toBeInTheDocument();

    // Delayed older SignalR push arrives after newer REST response: must not roll back warnings to 0
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(delayedOlderPush);
    });
    expect(
      screen.getByRole('button', { name: /3 Warnings — show breakdown/i })
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /0 Warnings/i })).not.toBeInTheDocument();
  });

  it('does not allow a delayed REST response to roll back newer SignalR warnings', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const base = createSnapshotFixture();
    const t0Iso = '2026-12-06T12:00:00.000Z';
    const t1Iso = '2026-12-06T12:02:00.000Z';
    const t2Iso = '2026-12-06T12:05:00.000Z';

    const makeHealthy = (iso: string) => ({
      ...base,
      selectedWorkspaceId: 'all',
      generatedAtUtc: iso,
      overallStatus: 'healthy',
      warningCount: 0,
      monitors: {
        ...base.monitors,
        generatedAtUtc: iso,
        monitors: base.monitors.monitors.map((m) => ({ ...m, state: 'standby' as const }))
      },
      governance: { ...base.governance, generatedAtUtc: iso, driftCount: 0, missingCount: 0 },
      pipeline: { ...base.pipeline, generatedAtUtc: iso },
      hygiene: {
        ...base.hygiene,
        generatedAtUtc: iso,
        staleWorktreeCount: 0,
        staleLocalBranchCount: 0,
        staleRemoteBranchCount: 0,
        worktrees: [],
        branches: [],
        sessions: []
      }
    });

    const newerPushWith3Warnings = {
      ...makeHealthy(t2Iso),
      overallStatus: 'warnings',
      warningCount: 3,
      monitors: {
        ...base.monitors,
        generatedAtUtc: t2Iso,
        monitors: base.monitors.monitors.map((m, idx) => ({
          ...m,
          state: idx === 0 ? ('rate_limited' as const) : ('standby' as const)
        }))
      },
      governance: { ...base.governance, generatedAtUtc: t2Iso, driftCount: 1, missingCount: 0 },
      hygiene: {
        ...makeHealthy(t2Iso).hygiene,
        sessions: [
          {
            tool: 'Claude Code',
            monitorName: 'Claude Opus 5.5',
            targetCount: 1,
            actualCount: 2,
            status: 'warning' as const,
            notice: 'Extra session'
          }
        ]
      }
    };

    let resolveDelayedRest: ((value: unknown) => void) | null = null;
    let callCount = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => {
        callCount += 1;
        if (callCount === 1) {
          return { ok: true, json: async () => makeHealthy(t0Iso) };
        }
        return new Promise((resolve) => {
          resolveDelayedRest = resolve;
        });
      })
    );

    render(<App />);
    expect(await screen.findByText('System Healthy')).toBeInTheDocument();

    // Start a manual REST refresh (which will resolve later with older t1Iso)
    await user.click(screen.getByRole('button', { name: 'Refresh dashboard' }));

    // Before REST returns, newer SignalR push (t2Iso, 3 Warnings) arrives
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(newerPushWith3Warnings);
    });
    expect(
      screen.getByRole('button', { name: /3 Warnings — show breakdown/i })
    ).toBeInTheDocument();

    // Now the older REST response (t1Iso, 0 Warnings) resolves: warnings must NOT roll back
    await act(async () => {
      resolveDelayedRest?.({ ok: true, json: async () => makeHealthy(t1Iso) });
    });
    expect(
      screen.getByRole('button', { name: /3 Warnings — show breakdown/i })
    ).toBeInTheDocument();
  });

  it('does not retain previous workspace A pipeline or hygiene when B push with older timestamps arrives during A->B switch', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const newerIso = '2026-12-06T12:05:00.000Z';
    const olderIso = '2026-12-06T12:00:00.000Z';
    const mobaNewer = {
      ...makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow'),
      generatedAtUtc: newerIso,
      pipeline: { ...makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow').pipeline, generatedAtUtc: newerIso },
      hygiene: { ...makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow').hygiene, generatedAtUtc: newerIso }
    };
    const moneyOlderPush = {
      ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow'),
      generatedAtUtc: olderIso,
      pipeline: { ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow').pipeline, generatedAtUtc: olderIso },
      hygiene: { ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow').hygiene, generatedAtUtc: olderIso }
    };

    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');
    let resolveMoneyRest: ((value: unknown) => void) | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.includes('workspace=moneyflow')) {
          return new Promise((resolve) => {
            resolveMoneyRest = resolve;
          });
        }
        return { ok: true, json: async () => mobaNewer };
      })
    );

    render(<App />);
    expect(await screen.findByText('Repository: ahuelsmann/MOBAflow')).toBeInTheDocument();

    // Start A->B switch to MONEYflow (REST pending)
    const scopeSelect = screen.getByRole('combobox', { name: 'Project scope' });
    await user.selectOptions(scopeSelect, 'moneyflow');

    // B SignalR push with older timestamps arrives while B REST is pending: must show B's own repo, NOT A's
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(moneyOlderPush);
    });
    expect(screen.getByText('Repository: ahuelsmann/MONEYflow')).toBeInTheDocument();
    expect(screen.queryByText('Repository: ahuelsmann/MOBAflow')).not.toBeInTheDocument();

    // Cleanly resolve pending request
    await act(async () => {
      resolveMoneyRest?.({ ok: true, json: async () => moneyOlderPush });
    });
  });

  it('rejects a REST response explicitly tagged for the wrong workspace during a scope switch', async () => {
    const user = userEvent.setup();
    const mobaSnap = makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow');
    const wrongMobaTaggedResponse = makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow');

    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.includes('workspace=moneyflow')) {
          return { ok: true, json: async () => wrongMobaTaggedResponse };
        }
        return { ok: true, json: async () => mobaSnap };
      })
    );

    render(<App />);
    expect(await screen.findByText('Repository: ahuelsmann/MOBAflow')).toBeInTheDocument();

    const scopeSelect = screen.getByRole('combobox', { name: 'Project scope' });
    await user.selectOptions(scopeSelect, 'moneyflow');

    expect(await screen.findByRole('alert')).toHaveTextContent(/mobaflow.*moneyflow/i);
  });

  it('accepts fresher scoped REST branch data after a newer unscoped SignalR push updated sessions', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const t0Iso = '2026-12-06T12:00:00.000Z';
    const t1Iso = '2026-12-06T12:02:00.000Z';
    const t2Iso = '2026-12-06T12:05:00.000Z';

    const makeMoney = (iso: string, branchStatus: string, branchName: string) => {
      const s = makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow');
      return {
        ...s,
        generatedAtUtc: iso,
        monitors: { ...s.monitors, generatedAtUtc: iso },
        governance: { ...s.governance, generatedAtUtc: iso },
        pipeline: { ...s.pipeline, generatedAtUtc: iso },
        hygiene: {
          ...s.hygiene,
          generatedAtUtc: iso,
          staleLocalBranchCount: branchStatus === 'stale' ? 1 : 0,
          branches: [
            {
              scope: 'local' as const,
              name: branchName,
              repository: 'MONEYflow',
              status: branchStatus,
              upstreamGone: false,
              linkedPrNumber: branchStatus === 'active' ? 77 : null,
              workspaceId: 'moneyflow',
              projectDisplayName: 'MONEYflow'
            }
          ]
        }
      };
    };

    const unscopedPushT2 = {
      ...makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow'),
      selectedWorkspaceId: undefined,
      availableWorkspaces: undefined,
      generatedAtUtc: t2Iso,
      monitors: { ...createSnapshotFixture().monitors, generatedAtUtc: t2Iso },
      governance: { ...createSnapshotFixture().governance, generatedAtUtc: t2Iso, driftCount: 0, missingCount: 0 },
      hygiene: {
        ...createSnapshotFixture().hygiene,
        generatedAtUtc: t2Iso,
        sessions: [
          {
            tool: 'Claude Code',
            monitorName: 'Claude Opus 5.5',
            targetCount: 1,
            actualCount: 2,
            status: 'warning' as const,
            notice: 'Extra session'
          }
        ]
      }
    };

    let moneyCall = 0;
    let resolveDelayedMoneyT1: ((value: unknown) => void) | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => {
        moneyCall += 1;
        if (moneyCall === 1) {
          return { ok: true, json: async () => makeMoney(t0Iso, 'stale', 'feat/old-branch') };
        }
        return new Promise((resolve) => {
          resolveDelayedMoneyT1 = resolve;
        });
      })
    );

    window.localStorage.setItem('agentsflow-workspace', 'moneyflow');
    render(<App />);
    expect(await screen.findByText('Repository: ahuelsmann/MONEYflow')).toBeInTheDocument();

    // Trigger manual refresh for T1 while an unscoped T2 SignalR push lands first
    await user.click(screen.getByRole('button', { name: 'Refresh dashboard' }));
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated(unscopedPushT2);
    });
    // Now resolve the fresher T1 REST payload with updated branch 'feat/fresh-branch'
    await act(async () => {
      resolveDelayedMoneyT1?.({ ok: true, json: async () => makeMoney(t1Iso, 'active', 'feat/fresh-branch') });
    });

    await user.click(screen.getByRole('tab', { name: /^Hygiene/i }));
    expect(await screen.findByText('feat/fresh-branch')).toBeInTheDocument();
    expect(screen.queryByText('feat/old-branch')).not.toBeInTheDocument();
  });

  it('compares repoHygieneGeneratedAtUtc independently of session generatedAtUtc in both merge orders', () => {
    const t0 = '2026-12-06T12:00:00.000Z';
    const t1 = '2026-12-06T12:02:00.000Z';
    const t2 = '2026-12-06T12:05:00.000Z';
    const okSessions = [{ tool: 'Claude Code', monitorName: 'Claude Opus 5.5', targetCount: 1, actualCount: 1, status: 'ok' as const, notice: null }];
    const warnSessions = [{ tool: 'Claude Code', monitorName: 'Claude Opus 5.5', targetCount: 1, actualCount: 2, status: 'warning' as const, notice: 'Extra session' }];
    const branch = (name: string) => [{ scope: 'local' as const, name, repository: 'MONEYflow', status: 'active' as const, upstreamGone: false, linkedPrNumber: 1, workspaceId: 'moneyflow', projectDisplayName: 'MONEYflow' }];

    const restNewerRepoOlderSession = {
      ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow'),
      generatedAtUtc: t1,
      hygiene: { ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow').hygiene, generatedAtUtc: t0, repoHygieneGeneratedAtUtc: t2, sessions: okSessions, branches: branch('feat/fresh-repo') }
    };
    const pushOlderRepoNewerSession = {
      ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow'),
      generatedAtUtc: t2,
      hygiene: { ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow').hygiene, generatedAtUtc: t2, repoHygieneGeneratedAtUtc: t0, sessions: warnSessions, branches: branch('feat/stale-repo') }
    };

    const order1 = mergeIfFresher(pushOlderRepoNewerSession, restNewerRepoOlderSession, true, 'moneyflow');
    expect(order1.hygiene.sessions).toEqual(warnSessions);
    expect(order1.hygiene.branches?.[0].name).toBe('feat/fresh-repo');

    const order2 = mergeIfFresher(restNewerRepoOlderSession, pushOlderRepoNewerSession, false, 'moneyflow');
    expect(order2.hygiene.sessions).toEqual(warnSessions);
    expect(order2.hygiene.branches?.[0].name).toBe('feat/fresh-repo');

    // Untagged REST payload still persists requested selectedWorkspaceId
    const untagged = { ...makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow'), selectedWorkspaceId: undefined };
    const acceptedUntagged = mergeIfFresher(null, untagged, true, 'moneyflow');
    expect(acceptedUntagged.selectedWorkspaceId).toBe('moneyflow');
  });

  it('coalesces skipped SignalR refresh when an in-flight scoped REST fetch settles and aborts fetch on unmount', async () => {
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const signals: AbortSignal[] = [];
    const resolvers: Array<((v: unknown) => void) | null> = [null, null];
    const fetchMock = vi.fn().mockImplementation(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.signal) {
        signals.push(init.signal);
      }
      if (signals.length === 1) {
        return new Promise((r) => { resolvers[0] = r; });
      }
      if (signals.length === 2) {
        return new Promise((r) => { resolvers[1] = r; });
      }
      return { ok: true, json: async () => makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow') };
    });
    vi.stubGlobal('fetch', fetchMock);
    window.localStorage.setItem('agentsflow-workspace', 'moneyflow');

    const { unmount } = render(<App />);
    expect(signals).toHaveLength(1);

    // Unscoped SignalR push while first scoped REST request is still in-flight queues a follow-up fetch
    await act(async () => {
      capturedHandlers?.onSnapshotUpdated({ ...createSnapshotFixture(), selectedWorkspaceId: undefined, availableWorkspaces: undefined });
    });
    expect(fetchMock).toHaveBeenCalledTimes(1);

    await act(async () => {
      resolvers[0]?.({ ok: true, json: async () => makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow') });
    });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(signals[1].aborted).toBe(false);

    unmount();
    expect(signals[1].aborted).toBe(true);
    resolvers[1]?.({ ok: true, json: async () => makeScopedSnapshot('moneyflow', 'ahuelsmann/MONEYflow') });
  });

  it('ignores delayed older SwarmBusUpdated pushes and keeps fresher availableWorkspaces on older same-scope snapshots', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const t0 = '2026-12-06T12:00:00.000Z';
    const t2 = '2026-12-06T12:05:00.000Z';
    const base = makeScopedSnapshot('mobaflow', 'ahuelsmann/MOBAflow');
    const newerSnap = {
      ...base,
      generatedAtUtc: t2,
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 4 }
      ],
      swarmBus: {
        generatedAtUtc: t2,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 20, createdAtUtc: t2, sender: 'codex', recipient: 'claude', topic: 'review', body: 'Fresh bus message', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t2, fromCache: false }
      }
    };
    const olderSameScopeSnap = {
      ...base,
      generatedAtUtc: t0,
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 1 },
        { id: 'removed', displayName: 'Removed', repository: 'ahuelsmann/Removed', codeWipLimit: 2 }
      ]
    };

    const merged = mergeIfFresher(newerSnap, olderSameScopeSnap, true, 'mobaflow');
    expect(merged.availableWorkspaces).toHaveLength(1);
    expect(merged.availableWorkspaces?.[0].codeWipLimit).toBe(4);

    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: true, json: async () => newerSnap }));
    render(<App />);
    await user.click(await screen.findByRole('tab', { name: /Communication/i }));
    expect(await screen.findByText('Fresh bus message')).toBeInTheDocument();

    await act(async () => {
      capturedHandlers?.onSwarmBusUpdated({
        generatedAtUtc: t0,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 10, createdAtUtc: t0, sender: 'codex', recipient: 'claude', topic: 'review', body: 'Stale bus message', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t0, fromCache: false }
      });
    });

    expect(screen.getByText('Fresh bus message')).toBeInTheDocument();
    expect(screen.queryByText('Stale bus message')).not.toBeInTheDocument();
  });
});
