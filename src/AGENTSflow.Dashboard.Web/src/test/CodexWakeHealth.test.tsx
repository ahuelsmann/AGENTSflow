import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import { SwarmBusCard } from '../components/SwarmBusCard';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { SwarmBusResponse } from '../types/dashboard';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

function createSwarmBusFixture(overrides?: Partial<SwarmBusResponse>): SwarmBusResponse {
  const now = new Date().toISOString();
  return {
    generatedAtUtc: now,
    unreadCount: 0,
    activeLockCount: 0,
    recentMessages: [],
    activeLocks: [],
    source: { status: 'ok', updatedAtUtc: now, fromCache: false },
    sessions: [],
    ...overrides
  };
}

describe('Codex Wake Reachability Health UI (#100)', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it.each([
    ['Light theme', mobaLightTheme],
    ['Dark theme', mobaDarkTheme]
  ])(
    'surfaces actionable red alert for missing_or_expired_route in %s without leaking thread IDs or message content',
    (_themeName, theme) => {
      const nowIso = new Date().toISOString();
      const swarmBus = createSwarmBusFixture({
        codexWakeHealth: {
          status: 'unhealthy',
          reason: 'missing_or_expired_route',
          unhealthyWorkspaceCount: 1,
          workspaces: [
            {
              workspaceId: 'alpha-ws',
              status: 'unhealthy',
              reason: 'missing_or_expired_route',
              routeSource: 'none',
              hasStandingCodexSession: true,
              hasResolvableRoute: false,
              routeExpired: true,
              sessionUpdatedAtUtc: nowIso,
              guidance:
                'The registered Codex session route is older than 72 hours; refresh the Codex session via bus_sessions or configure AGENTSFLOW_CODEX_THREAD_ID.'
            }
          ]
        }
      });

      render(
        <FluentProvider theme={theme}>
          <SwarmBusCard swarmBus={swarmBus} nowMs={Date.now()} selectedWorkspace="alpha-ws" />
        </FluentProvider>
      );

      const badge = screen.getByTestId('codex-wake-health-badge');
      expect(badge).toHaveAttribute('data-wake-status', 'unhealthy');
      expect(badge).toHaveAttribute('data-wake-reason', 'missing_or_expired_route');
      expect(badge).toHaveTextContent('Codex Wake: Route Unreachable');

      const alert = screen.getByTestId('codex-wake-health-alert');
      expect(alert).toHaveAttribute('role', 'alert');
      expect(alert).toHaveAttribute('data-wake-reason', 'missing_or_expired_route');
      expect(within(alert).getByText('missing_or_expired_route')).toBeInTheDocument();
      expect(within(alert).getByText(/Expired Codex wake route/i)).toBeInTheDocument();
      expect(alert.textContent).not.toMatch(/thread-/i);
      expect(alert.textContent).not.toMatch(/secret/i);
    }
  );

  it('surfaces dispatch_failed with safe failure code and isolates healthy/unknown workspaces', () => {
    const nowIso = new Date().toISOString();
    const swarmBus = createSwarmBusFixture({
      codexWakeHealth: {
        status: 'unhealthy',
        reason: 'dispatch_failed',
        unhealthyWorkspaceCount: 1,
        workspaces: [
          {
            workspaceId: 'alpha-ws',
            status: 'unhealthy',
            reason: 'dispatch_failed',
            routeSource: 'workspace_session',
            hasStandingCodexSession: true,
            hasResolvableRoute: true,
            routeExpired: false,
            lastWakeAttemptAtUtc: nowIso,
            lastWakeOk: false,
            lastDispatchFailureCode: 'app_server_error',
            guidance:
              'Recent Codex wake dispatch failed; verify Codex App-Server or CLI availability and send a new wake to confirm recovery.'
          },
          {
            workspaceId: 'beta-ws',
            status: 'healthy',
            reason: 'healthy',
            routeSource: 'workspace_session',
            hasStandingCodexSession: true,
            hasResolvableRoute: true,
            routeExpired: false
          },
          {
            workspaceId: 'gamma-ws',
            status: 'unknown',
            reason: 'unknown',
            routeSource: 'none',
            hasStandingCodexSession: false,
            hasResolvableRoute: false,
            routeExpired: false
          }
        ]
      }
    });

    const { rerender } = render(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmBusCard swarmBus={swarmBus} nowMs={Date.now()} selectedWorkspace="alpha-ws" />
      </FluentProvider>
    );

    expect(screen.getByTestId('codex-wake-health-badge')).toHaveAttribute(
      'data-wake-reason',
      'dispatch_failed'
    );
    const alert = screen.getByTestId('codex-wake-health-alert');
    expect(within(alert).getByText('dispatch_failed')).toBeInTheDocument();
    expect(within(alert).getByText('code: app_server_error')).toBeInTheDocument();

    // Workspace isolation: beta-ws resolves as healthy with no red alert
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmBusCard swarmBus={swarmBus} nowMs={Date.now()} selectedWorkspace="beta-ws" />
      </FluentProvider>
    );
    expect(screen.getByTestId('codex-wake-health-badge')).toHaveAttribute('data-wake-reason', 'healthy');
    expect(screen.queryByTestId('codex-wake-health-alert')).not.toBeInTheDocument();

    // Workspace isolation: gamma-ws resolves as unknown with no red alert
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <SwarmBusCard swarmBus={swarmBus} nowMs={Date.now()} selectedWorkspace="gamma-ws" />
      </FluentProvider>
    );
    expect(screen.getByTestId('codex-wake-health-badge')).toHaveAttribute('data-wake-reason', 'unknown');
    expect(screen.queryByTestId('codex-wake-health-alert')).not.toBeInTheDocument();
  });

  it('shows a global alert on the Live tab when Codex wake is unreachable and jumps to Communication tab', async () => {
    const user = userEvent.setup();
    const fixture = createSnapshotFixture({
      selectedWorkspaceId: 'all',
      swarmBus: createSwarmBusFixture({
        codexWakeHealth: {
          status: 'unhealthy',
          reason: 'missing_or_expired_route',
          unhealthyWorkspaceCount: 1,
          workspaces: [
            {
              workspaceId: 'alpha-ws',
              status: 'unhealthy',
              reason: 'missing_or_expired_route',
              routeSource: 'none',
              hasStandingCodexSession: true,
              hasResolvableRoute: false,
              routeExpired: false,
              guidance: 'Register a fresh Codex session with a thread ID via bus_sessions.'
            }
          ]
        }
      })
    });
    stubDashboardFetch(fixture);

    render(<App />);

    const globalAlert = await screen.findByTestId('codex-wake-global-alert');
    expect(globalAlert).toHaveAttribute('data-wake-reason', 'missing_or_expired_route');
    expect(within(globalAlert).getByText('missing_or_expired_route')).toBeInTheDocument();

    await user.click(within(globalAlert).getByRole('button', { name: /Inspect in Communication/i }));

    const busCard = await screen.findByLabelText('Swarm Bus Cross-Tool MCP Feed');
    expect(within(busCard).getByTestId('codex-wake-health-alert')).toBeInTheDocument();
    expect(screen.queryByTestId('codex-wake-global-alert')).not.toBeInTheDocument();
  });
});
