import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import type { SwarmHubSubscriptionHandlers } from '../api/swarmHubClient';
import * as swarmHubClient from '../api/swarmHubClient';
import { mergeIfFresher } from '../hooks/useDashboardSnapshot';
import { createSnapshotFixture, resetAppTestEnvironment } from './fixtures/appTestFixtures';

describe('Slice A Pass 14 polling coalescing & initial-load live SwarmBus buffering', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    resetAppTestEnvironment();
  });

  it('does not allow 15s polling to abort slow initial load or manual forced refresh, and coalesces a post-flight poll', async () => {
    vi.useFakeTimers();

    const signals: AbortSignal[] = [];
    const resolvers: Array<((v: unknown) => void) | null> = [null, null, null];
    const snap = {
      ...createSnapshotFixture(),
      selectedWorkspaceId: 'mobaflow',
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 }
      ]
    };

    const fetchMock = vi.fn().mockImplementation(async (_input: RequestInfo | URL, init?: RequestInit) => {
      const idx = signals.length;
      if (init?.signal) {
        signals.push(init.signal);
      }
      if (idx < 2) {
        return new Promise((r) => {
          resolvers[idx] = r;
        });
      }
      return { ok: true, json: async () => snap };
    });
    vi.stubGlobal('fetch', fetchMock);
    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');

    render(<App />);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(signals[0].aborted).toBe(false);

    // 1. Poll tick at 15s during slow initial load must NOT abort request #0.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000);
    });
    expect(signals[0].aborted).toBe(false);
    expect(fetchMock).toHaveBeenCalledTimes(1);

    // Resolve slow initial load -> coalesced poll fires as request #1.
    await act(async () => {
      resolvers[0]?.({ ok: true, json: async () => snap });
    });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(signals[0].aborted).toBe(false);
    // Drain request #1 cleanly.
    await act(async () => {
      resolvers[1]?.({ ok: true, json: async () => snap });
    });

    // 2. Start a forced manual refresh (request #2 via refresh button click) while timers are running.
    // Re-arm slow promise for the manual forced refresh call:
    let resolveForced: ((v: unknown) => void) | null = null;
    fetchMock.mockImplementationOnce(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.signal) {
        signals.push(init.signal);
      }
      return new Promise((r) => {
        resolveForced = r;
      });
    });

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Refresh dashboard' }));
    });
    const forcedSignal = signals[signals.length - 1];
    expect(forcedSignal.aborted).toBe(false);

    const callsBeforePoll = fetchMock.mock.calls.length;
    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000);
    });
    // Poll tick during forced refresh must NOT cancel forcedSignal or issue overlapping fetch.
    expect(forcedSignal.aborted).toBe(false);
    expect(fetchMock.mock.calls.length).toBe(callsBeforePoll);

    await act(async () => {
      resolveForced?.({ ok: true, json: async () => snap });
    });
    // Coalesced follow-up non-forced poll fires after forced refresh settles.
    expect(fetchMock.mock.calls.length).toBe(callsBeforePoll + 1);
  });

  it('buffers a newer SwarmBusUpdated push arriving before initial REST completes so stale bus data is not shown', async () => {
    const user = userEvent.setup();
    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const t0 = '2026-12-06T12:00:00.000Z';
    const t2 = '2026-12-06T12:05:00.000Z';
    const base = createSnapshotFixture();
    const initialStaleBusSnap = {
      ...base,
      selectedWorkspaceId: 'mobaflow',
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 }
      ],
      swarmBus: {
        generatedAtUtc: t0,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 10, createdAtUtc: t0, sender: 'codex', recipient: 'claude', topic: 'init', body: 'Older REST bus message', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t0, fromCache: false }
      }
    };

    let resolveInitial: ((v: unknown) => void) | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(
        () =>
          new Promise((r) => {
            resolveInitial = r;
          })
      )
    );
    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');

    render(<App />);

    // Live newer SwarmBusUpdated arrives BEFORE initial REST snapshot settles (snapshot === null).
    await act(async () => {
      capturedHandlers?.onSwarmBusUpdated({
        generatedAtUtc: t2,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 20, createdAtUtc: t2, sender: 'codex', recipient: 'claude', topic: 'live', body: 'Live pre-REST bus message', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t2, fromCache: false }
      });
    });

    // Now older initial REST resolves: live pre-REST bus message must win immediately.
    await act(async () => {
      resolveInitial?.({ ok: true, json: async () => initialStaleBusSnap });
    });

    await user.click(await screen.findByRole('tab', { name: /Communication/i }));
    expect(await screen.findByText('Live pre-REST bus message')).toBeInTheDocument();
    expect(screen.queryByText('Older REST bus message')).not.toBeInTheDocument();
  });

  it('ignores stale in-flight ConfigDocs content response that resolves during Header Refresh', async () => {
    const user = userEvent.setup();
    const snap = {
      ...createSnapshotFixture(),
      selectedWorkspaceId: 'mobaflow',
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 }
      ]
    };

    let contentCall = 0;
    const contentResolvers: Array<((v: unknown) => void) | null> = [null, null];
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.startsWith('/api/docs?')) {
          return {
            ok: true,
            json: async () => ({
              generatedAtUtc: new Date().toISOString(),
              scope: 'agentsflow',
              repository: 'ahuelsmann/AGENTSflow',
              source: { status: 'ok', updatedAtUtc: new Date().toISOString(), fromCache: false },
              files: [
                {
                  scope: 'agentsflow',
                  relativePath: 'skills/sample-skill/SKILL.md',
                  fileName: 'sample-skill/SKILL.md',
                  group: 'Skills',
                  repository: 'ahuelsmann/AGENTSflow',
                  sizeBytes: 100,
                  lastModifiedUtc: new Date().toISOString()
                }
              ]
            })
          };
        }
        if (url.startsWith('/api/docs/content')) {
          const idx = contentCall++;
          return new Promise((r) => {
            contentResolvers[idx] = r;
          });
        }
        return { ok: true, json: async () => snap };
      })
    );
    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });
    await user.click(screen.getByRole('tab', { name: 'Configuration' }));
    await user.click(await screen.findByRole('button', { name: 'sample-skill/SKILL.md' }));

    // Doc #1 fetch is still pending -> click Header Refresh before doc #1 settles.
    expect(contentResolvers[0]).not.toBeNull();
    await user.click(screen.getByRole('button', { name: 'Refresh dashboard' }));

    // Even if doc #1 resolves now, it must NOT overwrite the refreshed view or block doc #2.
    await act(async () => {
      contentResolvers[0]?.({
        ok: true,
        json: async () => ({
          scope: 'agentsflow',
          relativePath: 'skills/sample-skill/SKILL.md',
          fileName: 'sample-skill/SKILL.md',
          group: 'Skills',
          repository: 'ahuelsmann/AGENTSflow',
          sizeBytes: 100,
          lineCount: 1,
          lastModifiedUtc: new Date().toISOString(),
          truncated: false,
          content: '# Stale Doc v1'
        })
      });
    });

    await act(async () => {
      contentResolvers[1]?.({
        ok: true,
        json: async () => ({
          scope: 'agentsflow',
          relativePath: 'skills/sample-skill/SKILL.md',
          fileName: 'sample-skill/SKILL.md',
          group: 'Skills',
          repository: 'ahuelsmann/AGENTSflow',
          sizeBytes: 100,
          lineCount: 1,
          lastModifiedUtc: new Date().toISOString(),
          truncated: false,
          content: '# Refreshed Doc v2'
        })
      });
    });

    expect(await screen.findByRole('heading', { name: 'Refreshed Doc v2' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Stale Doc v1' })).not.toBeInTheDocument();
  });

  it('allows T1 scoped availableWorkspaces after T2 unscoped push, applies buffered SwarmBus on first SnapshotUpdated, and accepts backward-clock manual refresh', async () => {
    const user = userEvent.setup();
    const t0 = '2026-12-06T12:00:00.000Z';
    const t1 = '2026-12-06T12:02:00.000Z';
    const t2 = '2026-12-06T12:05:00.000Z';
    const base = createSnapshotFixture();

    const scopedT0 = {
      ...base,
      selectedWorkspaceId: 'mobaflow',
      generatedAtUtc: t0,
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 1 }
      ]
    };
    const unscopedT2 = {
      ...base,
      selectedWorkspaceId: undefined,
      availableWorkspaces: undefined,
      generatedAtUtc: t2
    };
    const scopedT1 = {
      ...base,
      selectedWorkspaceId: 'mobaflow',
      generatedAtUtc: t1,
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 5 },
        { id: 'civitas', displayName: 'Civitas', repository: 'ahuelsmann/Civitas', codeWipLimit: 3 }
      ]
    };
    const afterUnscoped = mergeIfFresher(scopedT0, unscopedT2, false, 'mobaflow');
    const afterScopedT1 = mergeIfFresher(afterUnscoped, scopedT1, true, 'mobaflow');
    expect(afterScopedT1.availableWorkspaces).toHaveLength(2);
    expect(afterScopedT1.availableWorkspaces?.[0].codeWipLimit).toBe(5);

    let capturedHandlers: SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((handlers) => {
      capturedHandlers = handlers;
      handlers.onStateChange?.('live');
      return () => {};
    });

    const initialT2Snap = {
      ...base,
      selectedWorkspaceId: 'mobaflow',
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 }
      ],
      generatedAtUtc: t2,
      monitors: { ...base.monitors, generatedAtUtc: t2 },
      governance: { ...base.governance, generatedAtUtc: t2 },
      pipeline: {
        ...base.pipeline,
        generatedAtUtc: t2,
        pullRequests: [{ ...base.pipeline.pullRequests[0], number: 22, title: 'Old PR 22', workspaceId: 'mobaflow' }]
      },
      hygiene: { ...base.hygiene, generatedAtUtc: t2, repoHygieneGeneratedAtUtc: t2 }
    };
    const rollbackRefreshT0Snap = {
      ...initialT2Snap,
      generatedAtUtc: t0,
      monitors: { ...base.monitors, generatedAtUtc: t0 },
      governance: { ...base.governance, generatedAtUtc: t0 },
      pipeline: {
        ...base.pipeline,
        generatedAtUtc: t0,
        pullRequests: [{ ...base.pipeline.pullRequests[0], number: 220, title: 'Forced Rollback PR 220', workspaceId: 'mobaflow' }]
      },
      hygiene: { ...base.hygiene, generatedAtUtc: t0, repoHygieneGeneratedAtUtc: t0 }
    };

    let snapPhase = 0;
    let resolveInitialRest: ((v: unknown) => void) | null = null;
    let resolveRollbackRest: ((v: unknown) => void) | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async () => {
        if (snapPhase === 0) {
          snapPhase = 1;
          return new Promise((r) => {
            resolveInitialRest = r;
          });
        }
        if (snapPhase === 1) {
          snapPhase = 2;
          return new Promise((r) => {
            resolveRollbackRest = r;
          });
        }
        return { ok: true, json: async () => rollbackRefreshT0Snap };
      })
    );
    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');

    render(<App />);

    await act(async () => {
      capturedHandlers?.onSwarmBusUpdated({
        generatedAtUtc: t2,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 99, createdAtUtc: t2, sender: 'codex', recipient: 'claude', topic: 'startup', body: 'Buffered Startup Bus T2', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t2, fromCache: false }
      });
      capturedHandlers?.onSnapshotUpdated({
        ...initialT2Snap,
        generatedAtUtc: t1,
        swarmBus: {
          generatedAtUtc: t1,
          unreadCount: 1,
          activeLockCount: 0,
          recentMessages: [{ id: 11, createdAtUtc: t1, sender: 'codex', recipient: 'claude', topic: 'stale', body: 'Old SnapshotUpdated Bus T1', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
          activeLocks: [],
          sessions: [],
          source: { status: 'ok', updatedAtUtc: t1, fromCache: false }
        }
      });
    });

    await user.click(await screen.findByRole('tab', { name: /Communication/i }));
    expect(await screen.findByText('Buffered Startup Bus T2')).toBeInTheDocument();
    expect(screen.queryByText('Old SnapshotUpdated Bus T1')).not.toBeInTheDocument();

    await act(async () => {
      resolveInitialRest?.({ ok: true, json: async () => initialT2Snap });
    });
    await user.click(screen.getByRole('tab', { name: /Live Operations/i }));
    await user.click(screen.getByRole('button', { name: /Open PRs/i }));
    expect((await screen.findAllByText('Old PR 22')).length).toBeGreaterThanOrEqual(1);

    await user.click(screen.getByRole('button', { name: 'Refresh dashboard' }));
    await act(async () => {
      capturedHandlers?.onSwarmBusUpdated({
        generatedAtUtc: t1,
        unreadCount: 1,
        activeLockCount: 0,
        recentMessages: [{ id: 12, createdAtUtc: t1, sender: 'codex', recipient: 'claude', topic: 'stale', body: 'Stale Midflight Bus T1', priority: 'normal', status: 'unread', workspaceId: 'mobaflow' }],
        activeLocks: [],
        sessions: [],
        source: { status: 'ok', updatedAtUtc: t1, fromCache: false }
      });
    });
    await act(async () => {
      resolveRollbackRest?.({ ok: true, json: async () => rollbackRefreshT0Snap });
    });
    expect((await screen.findAllByText('Forced Rollback PR 220')).length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByText('Old PR 22')).not.toBeInTheDocument();
  });

  it('clears failed document error when switching to cached doc A and retries when reselecting failed doc B', async () => {
    const user = userEvent.setup();
    const now = new Date().toISOString();
    const snap = {
      ...createSnapshotFixture(),
      selectedWorkspaceId: 'mobaflow',
      availableWorkspaces: [
        { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', codeWipLimit: 3 }
      ]
    };

    let failDocB = true;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.startsWith('/api/docs?')) {
          return {
            ok: true,
            json: async () => ({
              generatedAtUtc: now,
              scope: 'agentsflow',
              repository: 'ahuelsmann/AGENTSflow',
              source: { status: 'ok', updatedAtUtc: now, fromCache: false },
              files: [
                { scope: 'agentsflow', relativePath: 'a.md', fileName: 'a.md', group: 'Rules', repository: 'ahuelsmann/AGENTSflow', sizeBytes: 10, lastModifiedUtc: now },
                { scope: 'agentsflow', relativePath: 'b.md', fileName: 'b.md', group: 'Rules', repository: 'ahuelsmann/AGENTSflow', sizeBytes: 10, lastModifiedUtc: now }
              ]
            })
          };
        }
        if (url.startsWith('/api/docs/content')) {
          if (url.includes('b.md') && failDocB) {
            return { ok: false, status: 503, json: async () => ({}) };
          }
          const isB = url.includes('b.md');
          return {
            ok: true,
            json: async () => ({
              scope: 'agentsflow',
              relativePath: isB ? 'b.md' : 'a.md',
              fileName: isB ? 'b.md' : 'a.md',
              group: 'Rules',
              repository: 'ahuelsmann/AGENTSflow',
              sizeBytes: 10,
              lineCount: 1,
              lastModifiedUtc: now,
              truncated: false,
              content: isB ? '# Doc B Recovered' : '# Doc A Cached'
            })
          };
        }
        return { ok: true, json: async () => snap };
      })
    );
    window.localStorage.setItem('agentsflow-workspace', 'mobaflow');

    render(<App />);
    await user.click(await screen.findByRole('tab', { name: 'Configuration' }));
    expect(await screen.findByRole('heading', { name: 'Doc A Cached' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'b.md' }));
    expect(await screen.findByRole('button', { name: 'Retry' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'a.md' }));
    expect(await screen.findByRole('heading', { name: 'Doc A Cached' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'b.md' }));
    expect(await screen.findByRole('button', { name: 'Retry' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'b.md' }));
    expect(await screen.findByRole('button', { name: 'Retry' })).toBeInTheDocument();

    failDocB = false;
    await user.click(screen.getByRole('button', { name: 'b.md' }));
    expect(await screen.findByRole('heading', { name: 'Doc B Recovered' })).toBeInTheDocument();
  });
});
