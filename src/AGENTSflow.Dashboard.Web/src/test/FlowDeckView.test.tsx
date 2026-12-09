import { FluentProvider } from '@fluentui/react-components';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { FlowDeckView } from '../components/flowdeck/FlowDeckView';
import { mobaDarkTheme } from '../theme/mobaFluentTheme';
import type { DashboardSnapshot } from '../types/dashboard';
import type {
  FlowDeckEventDto,
  FlowDeckLogSourceDto,
  FlowDeckLogTailDto,
  FlowDeckOverviewDto,
  FlowDeckSessionDto
} from '../types/flowdeckTypes';
import { createSnapshotFixture, resetAppTestEnvironment } from './fixtures/appTestFixtures';

interface RecordedRequest {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
}

function normalizeHeaders(headers?: HeadersInit): Record<string, string> {
  const out: Record<string, string> = {};
  if (!headers) {
    return out;
  }
  if (headers instanceof Headers) {
    headers.forEach((value, key) => {
      out[key.toLowerCase()] = value;
    });
    return out;
  }
  if (Array.isArray(headers)) {
    for (const [key, value] of headers) {
      out[key.toLowerCase()] = value;
    }
    return out;
  }
  for (const [key, value] of Object.entries(headers)) {
    if (value !== undefined) {
      out[key.toLowerCase()] = String(value);
    }
  }
  return out;
}

function createFlowDeckSnapshot(): DashboardSnapshot {
  const nowIso = new Date().toISOString();
  return createSnapshotFixture({
    swarmBus: {
      generatedAtUtc: nowIso,
      unreadCount: 2,
      activeLockCount: 1,
      source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false },
      recentMessages: [
        { id: 901, createdAtUtc: nowIso, sender: 'claude-opus', recipient: 'codex', topic: 'slice-handoff', body: 'Slice 1 schema ready for FlowDeck Web integration.', issueNumber: 70, prNumber: null, priority: 'high', status: 'unread', workspaceId: 'agentsflow' },
        { id: 902, createdAtUtc: nowIso, sender: 'antigravity-gemini', recipient: 'all', topic: 'ux-review', body: 'Workspace-level UX check passed.', issueNumber: null, prNumber: null, priority: 'normal', status: 'acked', workspaceId: 'agentsflow' }
      ],
      activeLocks: [
        { id: 41, agent: 'antigravity-gemini', pathPattern: 'src/AGENTSflow.Dashboard.Web/src/**', prNumber: 70, claimedAtUtc: nowIso, expiresAtUtc: new Date(Date.now() + 30 * 60_000).toISOString(), workspaceId: 'agentsflow' }
      ],
      sessions: [
        { workspaceId: 'agentsflow', agent: 'codex', sessionId: 'sess-70', tool: 'ChatGPT Codex', model: 'gpt-6.2-sol', state: 'busy', effectiveState: 'busy', activity: 'Implementing FlowDeck API endpoints', issueNumber: 70, branch: 'feat/70-flowdeck', registeredAtUtc: nowIso, updatedAtUtc: nowIso }
      ],
      projects: [
        { workspaceId: 'agentsflow', activeGoal: 'Ship #70 FlowDeck 3-Pane Cockpit', currentSlice: 'Slice 4 Web UI', leadAgent: 'claude-opus', isLeadActive: true, decisions: ['Loopback 127.0.0.1 only'], updatedAtUtc: nowIso, updatedBy: 'claude-opus' }
      ],
      subTasks: [
        { id: 12, workspaceId: 'agentsflow', issueNumber: 70, title: 'Build FlowDeck 3-pane React UI', executionMode: 'parallel', status: 'in_progress', assignedFamily: 'gemini', assignedModel: 'Gemini 4 Carbon', role: 'Frontend Lead', ownerAgent: 'antigravity-gemini', riskClass: 'M', updatedAtUtc: nowIso }
      ]
    }
  });
}

describe('AGENTSflow — FlowDeck 3-Pane Orchestrator Cockpit (#70)', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it('renders 3-pane cockpit, synthesizes threads from snapshot.swarmBus on 404, supports keyboard thread nav, and shows Read-Only Telemetry banner', async () => {
    const snapshot = createFlowDeckSnapshot();

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.startsWith('/api/flowdeck/')) {
          return { ok: false, status: 404, json: async () => ({}) };
        }
        return { ok: true, status: 200, json: async () => snapshot };
      })
    );

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <FlowDeckView snapshot={snapshot} selectedWorkspace="all" nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    // 3-pane regions
    const navigatorPane = await screen.findByRole('complementary', {
      name: 'FlowDeck Thread Navigator'
    });
    const streamPane = screen.getByRole('region', {
      name: 'Orchestrator Conversation Stream'
    });
    const inspectorPane = screen.getByRole('complementary', {
      name: 'Live Swarm Inspector'
    });
    expect(navigatorPane).toBeInTheDocument();
    expect(streamPane).toBeInTheDocument();
    expect(inspectorPane).toBeInTheDocument();

    // Calm Read-Only Telemetry banner when actionsEnabled == false / 404
    expect(
      within(streamPane).getByText(
        /Read-Only Telemetry Mode · Set Dashboard:FlowDeck:EnableActions=true to unlock prompts & approvals/i
      )
    ).toBeInTheDocument();

    // Composer Send button is disabled in Read-Only mode
    expect(within(streamPane).getByRole('button', { name: 'Send Prompt' })).toBeDisabled();

    // Synthesized threads from snapshot.swarmBus (Issue #70 + AGENTSflow workspace stream)
    const threadOptions = within(navigatorPane).getAllByRole('option');
    expect(threadOptions.length).toBeGreaterThanOrEqual(2);
    expect(within(navigatorPane).getByText(/#70 · Build FlowDeck 3-pane React UI/i)).toBeInTheDocument();
    expect(
      within(navigatorPane).getByText(/AGENTSflow · Ship #70 FlowDeck 3-Pane Cockpit/i)
    ).toBeInTheDocument();

    // Keyboard navigation + roving tabIndex moves selection between threads cleanly
    const firstOption = threadOptions[0];
    expect(firstOption).toHaveAttribute('tabindex', '0');
    expect(threadOptions[1]).toHaveAttribute('tabindex', '-1');
    firstOption.focus();
    expect(firstOption).toHaveAttribute('aria-selected', 'true');
    fireEvent.keyDown(firstOption, { key: 'ArrowDown' });
    await waitFor(() => {
      expect(threadOptions[1]).toHaveAttribute('aria-selected', 'true');
      expect(threadOptions[1]).toHaveAttribute('tabindex', '0');
      expect(firstOption).toHaveAttribute('tabindex', '-1');
    });

    // Inspector shows live monitors, sub-tasks, and path locks
    expect(within(inspectorPane).getByText('Build FlowDeck 3-pane React UI')).toBeInTheDocument();
    expect(within(inspectorPane).getByText('src/AGENTSflow.Dashboard.Web/src/**')).toBeInTheDocument();
  });

  it('renders XSS payloads inertly, resolves approvals with X-FlowDeck-Token & surfaces 409 conflicts, submits prompts, and tails/filters logs', async () => {
    const user = userEvent.setup();
    const nowIso = new Date().toISOString();
    const snapshot = createFlowDeckSnapshot();
    const recorded: RecordedRequest[] = [];

    const sessionPayload: FlowDeckSessionDto = {
      actionsEnabled: true,
      token: 'tok-123',
      canResolveApprovals: true,
      canDispatchTurns: true
    };

    const xssPayload =
      'Summary with <img src=x onerror=alert(1)> and <script>alert(1)</script> plus [bad](javascript:alert(1))';

    const overviewPayload: FlowDeckOverviewDto = {
      threads: [
        {
          threadId: 'thr-70',
          workspaceId: 'agentsflow',
          title: 'Issue #70 · FlowDeck Orchestrator Cockpit',
          issueNumber: 70,
          status: 'active',
          leadAgent: 'claude-opus',
          unreadCount: 1,
          pendingApprovalCount: 2,
          updatedAtUtc: nowIso
        }
      ],
      turns: [
        {
          turnId: 'turn-1',
          threadId: 'thr-70',
          workspaceId: 'agentsflow',
          sender: 'claude-opus',
          targetAgentId: 'codex',
          role: 'agent',
          mode: 'plan',
          issueNumber: 70,
          contentMarkdown: `Turn check: ${xssPayload}`,
          status: 'completed',
          createdAtUtc: nowIso
        }
      ],
      approvals: [
        {
          approvalId: 'apr-ok',
          threadId: 'thr-70',
          workspaceId: 'agentsflow',
          issueNumber: 70,
          kind: 'plan_approval',
          title: 'Approve Slice 4 Architecture Plan',
          summaryMarkdown: xssPayload,
          requestedBy: 'claude-opus',
          subjectRef: 'a1b2c3d',
          version: 3,
          status: 'pending',
          createdAtUtc: nowIso
        },
        {
          approvalId: 'apr-conflict',
          threadId: 'thr-70',
          workspaceId: 'agentsflow',
          issueNumber: 70,
          kind: 'escalation',
          title: 'Stale Escalation Gate',
          summaryMarkdown: 'Verify optimistic concurrency check on stale version.',
          requestedBy: 'codex',
          subjectRef: 'deadbeef',
          version: 1,
          status: 'pending',
          createdAtUtc: nowIso
        }
      ]
    };

    const eventsPayload: { events: FlowDeckEventDto[] } = {
      events: [
        {
          seq: 1,
          threadId: 'thr-70',
          turnId: 'turn-1',
          agentId: 'codex',
          eventType: 'tool_call',
          title: 'bus_locks claim',
          detailMarkdown: 'Claimed lock on `src/AGENTSflow.Dashboard.Web/src/**`',
          createdAtUtc: nowIso
        },
        {
          seq: 2,
          threadId: 'thr-70',
          turnId: 'turn-1',
          agentId: 'codex',
          eventType: 'diff',
          title: 'Updated FlowDeckApi',
          detailMarkdown: '```diff\n+export async function fetchFlowDeckSession()\n```',
          createdAtUtc: nowIso
        }
      ]
    };

    const logSources: { sources: FlowDeckLogSourceDto[] } = {
      sources: [
        {
          sourceId: 'codex-session-70',
          tool: 'Codex',
          displayName: 'logs/codex-70.log',
          lastModifiedUtc: nowIso,
          sizeBytes: 2048
        }
      ]
    };

    const logTail: FlowDeckLogTailDto = {
      sourceId: 'codex-session-70',
      tool: 'Codex',
      displayName: 'logs/codex-70.log',
      lines: [
        '[19:20:01] INFO Starting FlowDeck orchestrator worker',
        '[19:20:04] WARN Rate limit check at 72% quota',
        '[19:20:09] INFO Completed turn-1 verification cleanly'
      ],
      truncated: true
    };

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = typeof input === 'string' ? input : input.toString();
        const method = (init?.method ?? 'GET').toUpperCase();
        const headers = normalizeHeaders(init?.headers);
        const rawBody = typeof init?.body === 'string' ? JSON.parse(init.body) : null;
        recorded.push({ url, method, headers, body: rawBody });

        if (url === '/api/flowdeck/session') {
          return { ok: true, status: 200, json: async () => sessionPayload };
        }
        if (url.startsWith('/api/flowdeck/overview')) {
          return { ok: true, status: 200, json: async () => overviewPayload };
        }
        if (url.startsWith('/api/flowdeck/threads/thr-70/events')) {
          return { ok: true, status: 200, json: async () => eventsPayload };
        }
        if (url === '/api/flowdeck/logs') {
          return { ok: true, status: 200, json: async () => logSources };
        }
        if (url.startsWith('/api/flowdeck/logs/tail')) {
          return { ok: true, status: 200, json: async () => logTail };
        }
        if (url === '/api/flowdeck/commands/approvals/apr-ok/resolve' && method === 'POST') {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              ...overviewPayload.approvals[0],
              status: 'approved',
              version: 4,
              decisionNote: (rawBody as { note?: string })?.note ?? null
            })
          };
        }
        if (url === '/api/flowdeck/commands/approvals/apr-conflict/resolve' && method === 'POST') {
          return {
            ok: false,
            status: 409,
            json: async () => ({
              detail: 'Expected version 1 does not match current version 2.'
            })
          };
        }
        if (url === '/api/flowdeck/commands/turns' && method === 'POST') {
          return {
            ok: true,
            status: 202,
            json: async () => ({
              turnId: 'turn-created-99',
              threadId: (rawBody as { threadId: string }).threadId,
              workspaceId: (rawBody as { workspaceId: string }).workspaceId,
              sender: 'operator',
              targetAgentId: (rawBody as { targetAgentId: string }).targetAgentId,
              mode: (rawBody as { mode: string }).mode,
              issueNumber: (rawBody as { issueNumber: number | null }).issueNumber,
              contentMarkdown: (rawBody as { promptMarkdown: string }).promptMarkdown,
              status: 'queued',
              createdAtUtc: nowIso
            })
          };
        }
        return { ok: true, status: 200, json: async () => snapshot };
      })
    );

    const { container } = render(
      <FluentProvider theme={mobaDarkTheme}>
        <FlowDeckView snapshot={snapshot} selectedWorkspace="all" nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    const streamPane = await screen.findByRole('region', {
      name: 'Orchestrator Conversation Stream'
    });
    expect(await within(streamPane).findByText('Live Command Mode')).toBeInTheDocument();

    // Pending approvals count badge in Left Navigator
    const navigatorPane = screen.getByRole('complementary', { name: 'FlowDeck Thread Navigator' });
    expect(within(navigatorPane).getByLabelText('Pending Approvals: 2')).toBeInTheDocument();

    // Coalesced agent events accordion rendered
    expect(await within(streamPane).findByText('2 Agent Events')).toBeInTheDocument();
    expect(within(streamPane).getByText('bus_locks claim')).toBeInTheDocument();

    // XSS verification: literal text is visible, zero <script>, zero [onerror], zero javascript: hrefs in DOM!
    expect(within(streamPane).getAllByText(/<script>alert\(1\)<\/script>/).length).toBeGreaterThanOrEqual(2);
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('[onerror]')).toBeNull();
    expect(container.querySelector('a[href^="javascript:"]')).toBeNull();

    // 1. Resolve 'apr-ok' -> sends POST with X-FlowDeck-Token: tok-123 and transitions card to approved
    const okCard = within(streamPane).getByRole('article', { name: 'Plan Approval card apr-ok' });
    await user.type(
      within(okCard).getByLabelText('Decision note for apr-ok'),
      'Architecture verified'
    );
    await user.click(within(okCard).getByRole('button', { name: 'Approve' }));

    await waitFor(() => {
      expect(within(okCard).getByText('approved')).toBeInTheDocument();
    });

    const approveReq = recorded.find(
      (r) => r.url === '/api/flowdeck/commands/approvals/apr-ok/resolve' && r.method === 'POST'
    );
    expect(approveReq).toBeDefined();
    expect(approveReq?.headers['x-flowdeck-token']).toBe('tok-123');
    expect(approveReq?.headers['x-requested-with']).toBe('FlowDeck');
    expect(approveReq?.headers['content-type']).toBe('application/json');
    expect(approveReq?.body).toMatchObject({
      expectedVersion: 3,
      expectedSubjectRef: 'a1b2c3d',
      decision: 'approved',
      note: 'Architecture verified'
    });
    expect((approveReq?.body as { commandId?: string }).commandId).toBeTruthy();

    // 2. Resolve 'apr-conflict' -> surfaces HTTP 409 stale-version conflict alert cleanly
    const conflictCard = within(streamPane).getByRole('article', {
      name: 'Escalation card apr-conflict'
    });
    await user.click(within(conflictCard).getByRole('button', { name: 'Approve' }));
    const conflictAlert = await within(conflictCard).findByRole('alert');
    expect(conflictAlert).toHaveTextContent(
      /HTTP 409: Expected version 1 does not match current version 2\./i
    );

    // 3. Submit prompt in FlowDeckComposerBar -> sends POST /api/flowdeck/commands/turns with X-FlowDeck-Token
    const composer = within(streamPane).getByRole('form', { name: 'FlowDeck Prompt Composer' });
    await user.selectOptions(within(composer).getByLabelText('Target Agent'), 'codex');
    await user.selectOptions(within(composer).getByLabelText('Prompt Mode'), 'plan');
    const promptBox = within(composer).getByLabelText('Prompt Markdown');
    await user.type(promptBox, 'Verify concurrency edge cases for #70');
    await user.click(within(composer).getByRole('button', { name: 'Send Prompt' }));

    await waitFor(() => {
      expect(
        within(streamPane).getByText('Verify concurrency edge cases for #70')
      ).toBeInTheDocument();
    });

    const turnReq = recorded.find(
      (r) => r.url === '/api/flowdeck/commands/turns' && r.method === 'POST'
    );
    expect(turnReq).toBeDefined();
    expect(turnReq?.headers['x-flowdeck-token']).toBe('tok-123');
    expect(turnReq?.headers['content-type']).toBe('application/json');
    expect(turnReq?.body).toMatchObject({
      workspaceId: 'agentsflow',
      threadId: 'thr-70',
      targetAgentId: 'codex',
      mode: 'plan',
      issueNumber: 70,
      promptMarkdown: 'Verify concurrency edge cases for #70'
    });

    // 4. Select log source in FlowDeckLogViewer -> fetches /api/flowdeck/logs/tail and filters lines
    const inspectorPane = screen.getByRole('complementary', { name: 'Live Swarm Inspector' });
    const logSelect = within(inspectorPane).getByLabelText('Session log source');
    await user.selectOptions(logSelect, 'codex-session-70');

    const logOutput = await within(inspectorPane).findByLabelText('Session log tail output');
    expect(logOutput).toHaveTextContent('Starting FlowDeck orchestrator worker');
    expect(logOutput).toHaveTextContent('Rate limit check at 72% quota');
    expect(within(inspectorPane).getByText('2.0 KB')).toBeInTheDocument();
    expect(within(inspectorPane).getByText('Tail Truncated')).toBeInTheDocument();

    const tailReq = recorded.find((r) =>
      r.url.startsWith('/api/flowdeck/logs/tail?sourceId=codex-session-70&maxLines=120')
    );
    expect(tailReq).toBeDefined();

    const filterInput = within(inspectorPane).getByLabelText('Filter log lines');
    await user.type(filterInput, 'WARN');
    expect(within(inspectorPane).getByText('Showing 1 of 3 lines')).toBeInTheDocument();
    expect(logOutput).toHaveTextContent('WARN Rate limit check at 72% quota');
    expect(logOutput).not.toHaveTextContent('Starting FlowDeck orchestrator worker');
  });

  it('supports Ctrl+Enter prompt send, Reject approval with 410 Gone banner, and log Refresh action', async () => {
    const user = userEvent.setup();
    const nowIso = new Date().toISOString();
    const snapshot = createFlowDeckSnapshot();
    let tailFetches = 0;
    const turnBodies: unknown[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = typeof input === 'string' ? input : input.toString();
        const method = (init?.method ?? 'GET').toUpperCase();
        if (url === '/api/flowdeck/session') {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              actionsEnabled: true,
              token: 'tok-ctrl',
              canResolveApprovals: true,
              canDispatchTurns: true
            })
          };
        }
        if (url.startsWith('/api/flowdeck/overview')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              threads: [{ threadId: 'thr-ctrl', workspaceId: 'agentsflow', title: 'Ctrl+Enter Thread', issueNumber: null, status: 'active', updatedAtUtc: nowIso }],
              turns: [],
              approvals: [{ approvalId: 'apr-gone', threadId: 'thr-ctrl', workspaceId: 'agentsflow', kind: 'round_breaker', summaryMarkdown: 'Round breaker check.', requestedBy: 'antigravity-gemini', subjectRef: '998877a', version: 2, status: 'pending', createdAtUtc: nowIso }]
            })
          };
        }
        if (url === '/api/flowdeck/logs') {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              sources: [{ sourceId: 'ag-log', tool: 'Antigravity', displayName: 'logs/ag.log', lastModifiedUtc: nowIso, sizeBytes: 512 }]
            })
          };
        }
        if (url.startsWith('/api/flowdeck/logs/tail')) {
          tailFetches++;
          return {
            ok: true,
            status: 200,
            json: async () => ({
              sourceId: 'ag-log',
              tool: 'Antigravity',
              displayName: 'logs/ag.log',
              lines: [`Fetch #${tailFetches} line`],
              truncated: false
            })
          };
        }
        if (url === '/api/flowdeck/commands/approvals/apr-gone/resolve' && method === 'POST') {
          return {
            ok: false,
            status: 410,
            json: async () => ({ detail: 'Approval superseded by newer commit.' })
          };
        }
        if (url === '/api/flowdeck/commands/turns' && method === 'POST') {
          turnBodies.push(typeof init?.body === 'string' ? JSON.parse(init.body) : null);
          return { ok: true, status: 202, json: async () => ({}) };
        }
        return { ok: true, status: 200, json: async () => snapshot };
      })
    );

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <FlowDeckView snapshot={snapshot} selectedWorkspace="all" nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    const streamPane = await screen.findByRole('region', { name: 'Orchestrator Conversation Stream' });
    await within(streamPane).findByText('Live Command Mode');

    // Reject triggers 410 Gone alert cleanly
    const goneCard = within(streamPane).getByRole('article', { name: 'Round Breaker card apr-gone' });
    await user.click(within(goneCard).getByRole('button', { name: 'Reject' }));
    expect(await within(goneCard).findByRole('alert')).toHaveTextContent(
      /HTTP 410: Approval superseded by newer commit\./i
    );

    // Ctrl+Enter submits prompt
    const promptArea = within(streamPane).getByLabelText('Prompt Markdown');
    await user.type(promptArea, 'Quick review via shortcut');
    fireEvent.keyDown(promptArea, { key: 'Enter', ctrlKey: true });
    await waitFor(() => {
      expect(turnBodies.length).toBe(1);
    });
    expect(turnBodies[0]).toMatchObject({
      targetAgentId: 'claude-opus',
      mode: 'review',
      promptMarkdown: 'Quick review via shortcut'
    });

    // Log refresh increments fetch count
    const inspector = screen.getByRole('complementary', { name: 'Live Swarm Inspector' });
    await user.selectOptions(within(inspector).getByLabelText('Session log source'), 'ag-log');
    expect(await within(inspector).findByLabelText('Session log tail output')).toHaveTextContent(
      'Fetch #1 line'
    );
    await user.click(within(inspector).getByRole('button', { name: 'Refresh session log' }));
    await waitFor(() => {
      expect(within(inspector).getByLabelText('Session log tail output')).toHaveTextContent(
        'Fetch #2 line'
      );
    });
  });

  it('keeps Approve/Reject and composer safely disabled when actionsEnabled is true without Slice 4/5 capabilities', async () => {
    const nowIso = new Date().toISOString();
    const snapshot = createFlowDeckSnapshot();

    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url === '/api/flowdeck/session') {
          // Slice 2 backend returns { actionsEnabled: true, token } before Slice 4/5 command capabilities mount
          return { ok: true, status: 200, json: async () => ({ actionsEnabled: true, token: 'tok-slice2' }) };
        }
        if (url.startsWith('/api/flowdeck/overview')) {
          return {
            ok: true,
            status: 200,
            json: async () => ({
              threads: [{ threadId: 'thr-s2', workspaceId: 'agentsflow', title: 'Slice 2 Thread', status: 'active', updatedAtUtc: nowIso }],
              turns: [],
              approvals: [{ approvalId: 'apr-s2', threadId: 'thr-s2', workspaceId: 'agentsflow', kind: 'plan_approval', summaryMarkdown: 'Pending gate.', requestedBy: 'claude-opus', subjectRef: '1122334', version: 1, status: 'pending', createdAtUtc: nowIso }]
            })
          };
        }
        if (url.startsWith('/api/flowdeck/')) {
          return { ok: false, status: 404, json: async () => ({}) };
        }
        return { ok: true, status: 200, json: async () => snapshot };
      })
    );

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <FlowDeckView snapshot={snapshot} selectedWorkspace="all" nowMs={Date.now()} isDark />
      </FluentProvider>
    );

    const streamPane = await screen.findByRole('region', { name: 'Orchestrator Conversation Stream' });
    expect(await within(streamPane).findByText('Live Command Mode')).toBeInTheDocument();

    const card = within(streamPane).getByRole('article', { name: 'Plan Approval card apr-s2' });
    expect(within(card).getByRole('button', { name: 'Approve' })).toBeDisabled();
    expect(within(card).getByRole('button', { name: 'Reject' })).toBeDisabled();
    expect(within(streamPane).getByLabelText('Prompt Markdown')).toBeDisabled();
    expect(within(streamPane).getByRole('button', { name: 'Send Prompt' })).toBeDisabled();
  });
});
