import { act, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import * as swarmHubClient from '../api/swarmHubClient';
import { App } from '../App';
import { describeLiveConnectionState } from '../hooks/snapshotFreshnessHelpers';
import { createSnapshotFixture, resetAppTestEnvironment, stubDashboardFetch } from './fixtures/appTestFixtures';

function liveRegion(container: HTMLElement): HTMLElement {
  const region = container.querySelector<HTMLElement>('main .sr-only[role="status"][aria-live="polite"]');
  if (!region) {
    throw new Error('Connection live region not found');
  }
  return region;
}

describe('AGENTSflow — screen-reader connection announcements (#98 Medium 1)', () => {
  afterEach(() => {
    vi.useRealTimers();
    resetAppTestEnvironment();
  });

  it('describes each connection state without mentioning polls or errors', () => {
    expect(describeLiveConnectionState('live')).toBe('Live push connected.');
    expect(describeLiveConnectionState('reconnecting')).toBe('Live push reconnecting.');
    expect(describeLiveConnectionState('polling')).toBe('Polling fallback active.');
  });

  it('announces only connection transitions, not refreshes or API errors', async () => {
    let handlers: swarmHubClient.SwarmHubSubscriptionHandlers | null = null;
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((h) => {
      handlers = h;
      h.onStateChange?.('live');
      return () => {};
    });
    stubDashboardFetch(createSnapshotFixture());

    const { container } = render(<App />);
    await screen.findByRole('tab', { name: /Communication/i });

    const region = liveRegion(container);
    expect(region).toHaveTextContent(/^Live push connected\.$/);

    act(() => {
      handlers?.onSnapshotUpdated(createSnapshotFixture({ generatedAtUtc: new Date().toISOString() }));
    });
    expect(region).toHaveTextContent(/^Live push connected\.$/);
    expect(region.textContent).not.toMatch(/Refreshing/i);

    act(() => {
      handlers?.onStateChange?.('reconnecting');
    });
    expect(region).toHaveTextContent(/^Live push reconnecting\.$/);
  });

  it('leaves API errors to the alert and keeps them out of the polite region', async () => {
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((h) => {
      h.onStateChange?.('polling');
      return () => {};
    });
    vi.stubGlobal('fetch', vi.fn(async () => new Response('boom', { status: 503 })));

    const { container } = render(<App />);
    await screen.findByRole('alert');

    const region = liveRegion(container);
    expect(region).toHaveTextContent(/^Polling fallback active\.$/);
    expect(region.textContent).not.toMatch(/connection issue/i);
  });

  it('keeps the connected text stable while a real 15-second poll is still pending', async () => {
    vi.useFakeTimers();
    vi.spyOn(swarmHubClient, 'subscribeSwarmHub').mockImplementation((h) => {
      h.onStateChange?.('live');
      return () => {};
    });
    const snapshot = createSnapshotFixture();
    let resolvePoll: ((value: unknown) => void) | null = null;
    const fetchMock = vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/api/snapshot') && fetchMock.mock.calls.filter(([u]) => String(u).includes('/api/snapshot')).length > 1) {
        return new Promise((resolve) => {
          resolvePoll = resolve;
        });
      }
      if (url.includes('/api/snapshot')) {
        return { ok: true, json: async () => snapshot };
      }
      return { ok: true, json: async () => ({}) };
    });
    vi.stubGlobal('fetch', fetchMock);

    const { container } = render(<App />);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    const region = liveRegion(container);
    expect(region).toHaveTextContent(/^Live push connected\.$/);
    const snapshotCallsBefore = fetchMock.mock.calls.filter(([u]) => String(u).includes('/api/snapshot')).length;

    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000);
    });

    // The poll request is in flight and deferred; the polite region must not change.
    expect(fetchMock.mock.calls.filter(([u]) => String(u).includes('/api/snapshot')).length).toBe(snapshotCallsBefore + 1);
    expect(resolvePoll).not.toBeNull();
    expect(region).toHaveTextContent(/^Live push connected\.$/);

    await act(async () => {
      resolvePoll?.({ ok: true, json: async () => snapshot });
    });
    expect(region).toHaveTextContent(/^Live push connected\.$/);
  });
});
