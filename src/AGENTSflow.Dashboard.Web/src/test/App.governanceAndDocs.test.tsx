import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { App } from '../App';
import {
  createSnapshotFixture,
  resetAppTestEnvironment,
  stubDashboardFetch
} from './fixtures/appTestFixtures';

describe('AGENTSflow — Governance, Hygiene, Architecture & Configuration Docs', () => {
  afterEach(() => {
    resetAppTestEnvironment();
  });

  it(
    'navigates to Hygiene from calm header pill, opens Rules & Diff viewer, displays Git Strategy card and links to instructions',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);
      const hygieneBtn = await screen.findByRole('button', {
        name: /Hygiene: 8 · Drift: 1 · Quota: 1 — open Hygiene tab/i
      });
      expect(hygieneBtn).toHaveAttribute(
        'title',
        expect.stringContaining('1 Rule Drift · 4 Stale Worktrees · 3 Stale Branches · 1 Extra Session · 1 Quota Pause')
      );
      await user.click(hygieneBtn);
      expect(screen.getByRole('tab', { name: /^Hygiene/i })).toHaveAttribute('aria-selected', 'true');

      await user.click(screen.getByRole('tab', { name: /^Rules/i }));
      await screen.findByRole('heading', { level: 2, name: 'Git & Delivery Strategy' });

      const matrixHeadings = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
      expect(matrixHeadings[0]).toBe('Git & Delivery Strategy');
      expect(matrixHeadings[1]).toMatch(/Rules State · Actual vs\. Target/i);

      expect(
        screen.getByRole('heading', { name: /Rules State · Actual vs\. Target/i })
      ).toBeInTheDocument();
      expect(screen.getByText('2 Entries')).toBeInTheDocument();
      expect(screen.getByText('Actual: 4c75aab1d12b')).toBeInTheDocument();
      expect(screen.getByText('Target: 5df3fc1eba23')).toBeInTheDocument();
      expect(screen.getByText('orchestrator.md')).toBeInTheDocument();
      expect(screen.getByText('Smart 4+4 Multi-Model')).toBeInTheDocument();
      expect(screen.getByText('1 Core')).toBeInTheDocument();
      expect(screen.getByText('1 On-Demand')).toBeInTheDocument();
      expect(screen.getByText('Core Roles (Daily) (1)')).toBeInTheDocument();
      expect(screen.getByText('On-Demand Gate Specialists (1)')).toBeInTheDocument();
      expect(screen.getByText('Eligible Models (>= 2)')).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Show Diff' }));
      expect(await screen.findByText('Target (AGENTSflow) vs. Actual (Local)')).toBeInTheDocument();
      expect(screen.getByText('+1 added')).toBeInTheDocument();
      expect(screen.getByText('-1 removed')).toBeInTheDocument();
      expect(screen.getByText('Line Old')).toBeInTheDocument();
      expect(screen.getByText('Line New')).toBeInTheDocument();

      expect(screen.queryByRole('tab', { name: /MOBAflow Instructions/i })).not.toBeInTheDocument();
      expect(screen.getByRole('heading', { name: /Git & Delivery Strategy/i })).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'Delivery Workflow' }));

      expect(
        await screen.findByRole('heading', { name: 'Delivery Workflow' })
      ).toBeInTheDocument();
      expect(screen.getByText('Small batches on main with merge, never rebase.')).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: /Color theme:/i }));
      await user.click(screen.getByRole('menuitemradio', { name: 'Light' }));
      expect(document.documentElement.dataset.theme).toBe('light');

      await user.click(screen.getByRole('button', { name: /Color theme:/i }));
      await user.click(screen.getByRole('menuitemradio', { name: 'Dark' }));
      expect(document.documentElement.dataset.theme).toBe('dark');
    },
    25_000
  );

  it(
    'renders read-only Configuration Markdown tab without tab icon and supports Formatted and Raw views',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);
      await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

      const configTab = screen.getByRole('tab', { name: 'Manifest' });
      expect(configTab.querySelector('svg')).toBeNull();
      await user.click(configTab);
      expect(await screen.findByRole('heading', { name: 'AGENTSflow Manifest' })).toBeInTheDocument();
      expect(screen.getByText(/Central configuration baseline for/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Raw' }));
      expect(screen.getByText(/# AGENTSflow Manifest/)).toBeInTheDocument();
    },
    10_000
  );

  it(
    'switches to Architecture tab and renders interactive Swarm Topology, Lifecycle and Boundary diagrams',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);
      await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

      await user.click(screen.getByRole('tab', { name: 'Architecture' }));

      expect(
        await screen.findByText('System Architecture, Agent Hierarchy & Live Workflow Diagrams')
      ).toBeInTheDocument();
      expect(
        screen.getByRole('group', {
          name: /Interactive Swarm Topology Diagram/i
        })
      ).toBeInTheDocument();
      expect(
        screen.getByRole('group', {
          name: /Task Lifecycle Diagram/i
        })
      ).toBeInTheDocument();
      expect(
        screen.getByRole('img', {
          name: /2-Axis Color Architecture/i
        })
      ).toBeInTheDocument();
      expect(
        screen.getByRole('img', {
          name: /Read-Only Dashboard Security and Privacy Boundary Diagram/i
        })
      ).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select GPT-6.2 Sol' }));
      expect(screen.getByText(/GPT-6.2 Sol · Systems/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select Claude Opus 5.6 (Fallback)' }));
      expect(screen.getByText(/Claude Opus 5\.6 \(Fallback\) · Architect/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select Gemini 4 Neon' }));
      expect(screen.getByText(/Gemini 4 Neon · Creative/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select lifecycle stage 2. Ready' }));
      expect(screen.getByText('Stage 2 · Ready (Human Maintainer Trigger)')).toBeInTheDocument();
    },
    20_000
  );

  it('renders Dirty · Preserved badge and Copy Safe Prune Cmd action in Hygiene panel', async () => {
    const user = userEvent.setup();
    const customPayload = createSnapshotFixture();
    customPayload.hygiene.staleWorktreeCount = 1;
    customPayload.hygiene.worktrees = [
      {
        folderName: 'artifacts/worktrees/clean-merged',
        branch: 'codex/clean-merged',
        headShort: 'a12e6061',
        isMain: false,
        status: 'stale',
        linkedPrNumber: null,
        isDirty: false
      },
      {
        folderName: 'artifacts/worktrees/issue-398-fluent-design-accents',
        branch: 'codex/issue-398-fluent-design-accents',
        headShort: 'b45e9012',
        isMain: false,
        status: 'stale',
        linkedPrNumber: null,
        isDirty: true
      },
      {
        folderName: 'artifacts/worktrees/timed-out-check',
        branch: 'codex/timed-out-check',
        headShort: 'c99f1234',
        isMain: false,
        status: 'stale',
        linkedPrNumber: null,
        isDirty: false,
        isStatusUnknown: true
      },
      {
        folderName: 'MOBAflow (main)',
        branch: 'main',
        headShort: '72a78bd0',
        isMain: true,
        status: 'main',
        linkedPrNumber: null,
        isDirty: false
      },
      {
        folderName: 'fresh-workspace',
        branch: 'fix/just-created',
        headShort: '72a78bd0',
        isMain: false,
        status: 'new',
        linkedPrNumber: null,
        isDirty: false
      }
    ];
    stubDashboardFetch(customPayload);

    render(<App />);
    const hygieneTab = await screen.findByRole('tab', { name: /^Hygiene/i });
    await user.click(hygieneTab);
    const worktreesCard = await screen.findByLabelText('Git Worktrees MOBAflow');
    expect(within(worktreesCard).getByText('New, no commits yet')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('1 Stale')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('Stale / Merged')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('Dirty · Preserved')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('Status unknown')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('codex/issue-398-fluent-design-accents')).toBeInTheDocument();

    const copyBtn = within(worktreesCard).getByRole('button', { name: 'Copy Safe Prune Cmd' });
    expect(copyBtn).toHaveAttribute('title', 'pwsh -NoProfile -File ./scripts/Invoke-RepoHygiene.ps1');
    await user.click(copyBtn);
    expect(within(worktreesCard).getByRole('button', { name: 'Copied!' })).toBeInTheDocument();
  });

  it('switches from Live tab to dedicated Hygiene tab when clicking the calm Hygiene indicator in StatusHeader', async () => {
    const user = userEvent.setup();
    stubDashboardFetch();

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });
    expect(screen.queryByLabelText('Git Worktrees MOBAflow')).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: /Hygiene: 8 · Drift: 1 · Quota: 1 — open Hygiene tab/i })
    );

    const hygieneTab = screen.getByRole('tab', { name: /^Hygiene/i });
    expect(hygieneTab).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByLabelText('Git Worktrees MOBAflow')).toBeInTheDocument();
    expect(screen.getByLabelText('Branch Hygiene MOBAflow and AGENTSflow')).toBeInTheDocument();
  });

  it('covers B-03..B-09: prohibition sanitizer, <synthetic> guard, sessionless hygiene, wrapped bullets, retry+refresh docs, 4-workspace WIP breach, and empty footer removal', async () => {
    const { vi } = await import('vitest');
    const { MarkdownReader } = await import('../components/MarkdownReader');
    const { sanitizeKanbanWriterText } = await import('../components/PipelineBadgesAndPills');
    const { buildArchitectureDiagramModel } = await import('../components/architectureDiagramModel');
    const user = userEvent.setup();

    // B-03: Prohibited Claude Fable 5.2 phrasings stay intact (including backticks) while active references normalize to Claude Sonnet 5.6
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is strictly prohibited')).toBe('Claude Fable 5.2 is strictly prohibited');
    expect(sanitizeKanbanWriterText('`Claude Fable 5.2` is strictly prohibited')).toBe('`Claude Fable 5.2` is strictly prohibited');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 (prohibited)')).toBe('Claude Fable 5.2 (prohibited)');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 (legacy) is prohibited.')).toBe('Claude Fable 5.2 (legacy) is prohibited.');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 must not be used')).toBe('Claude Fable 5.2 must not be used');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 should not be used')).toBe('Claude Fable 5.2 should not be used');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is not permitted')).toBe('Claude Fable 5.2 is not permitted');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is no longer allowed')).toBe('Claude Fable 5.2 is no longer allowed');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2, despite prior approval, is prohibited.')).toBe('Claude Fable 5.2, despite prior approval, is prohibited.');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2, although deprecated, is prohibited.')).toBe('Claude Fable 5.2, although deprecated, is prohibited.');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2, which is prohibited')).toBe('Claude Fable 5.2, which is prohibited');
    expect(sanitizeKanbanWriterText('(Claude Fable 5.2) is strictly prohibited')).toBe('(Claude Fable 5.2) is strictly prohibited');
    expect(sanitizeKanbanWriterText('[Claude Fable 5.2] must not be used')).toBe('[Claude Fable 5.2] must not be used');
    expect(sanitizeKanbanWriterText('Prohibited: Claude Fable 5.2')).toBe('Prohibited: Claude Fable 5.2');
    expect(sanitizeKanbanWriterText('Do not use Claude Fable 5.2')).toBe('Do not use Claude Fable 5.2');
    expect(sanitizeKanbanWriterText('Do not use (Claude Fable 5.2, Gemini 4 Hydrogen)')).toBe('Do not use (Claude Fable 5.2, Gemini 4 Hydrogen)');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 is not prohibited')).toBe('Claude Sonnet 5.6 is not prohibited');
    expect(sanitizeKanbanWriterText('Not prohibited: Claude Fable 5.2')).toBe('Not prohibited: Claude Sonnet 5.6');
    expect(sanitizeKanbanWriterText('Writer: Claude Fable 5.2. Gemini 4 Hydrogen is prohibited.')).toBe('Writer: Claude Sonnet 5.6. Gemini 4 Hydrogen is prohibited.');
    expect(sanitizeKanbanWriterText('Active: Claude Fable 5.2, Gemini 4 Hydrogen is prohibited.')).toBe('Active: Claude Sonnet 5.6, Gemini 4 Hydrogen is prohibited.');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2, Gemini 4 Hydrogen, and GPT-OSS 120B are prohibited')).toBe('Claude Fable 5.2, Gemini 4 Hydrogen, and GPT-OSS 120B are prohibited');
    expect(sanitizeKanbanWriterText('Prohibited models: Claude Fable 5.2')).toBe('Prohibited models: Claude Fable 5.2');
    expect(sanitizeKanbanWriterText('Claude Fable 5.2 (do not use)')).toBe('Claude Fable 5.2 (do not use)');
    expect(sanitizeKanbanWriterText('Keep Claude Fable 5.20')).toBe('Keep Claude Fable 5.20');
    expect(sanitizeKanbanWriterText('Writer: Claude Fable 5.2')).toBe('Writer: Claude Sonnet 5.6');

    // B-06 Markdown wrapped bullet lines join into the same <li> instead of becoming separate <p> elements
    const { container: mdContainer } = render(
      <MarkdownReader content={'- First wrapped bullet\n  continuation line\n- Second bullet'} />
    );
    expect(mdContainer.querySelectorAll('li')).toHaveLength(2);
    expect(mdContainer.querySelectorAll('p')).toHaveLength(0);
    expect(screen.getByText(/First wrapped bullet continuation line/)).toBeInTheDocument();

    const custom = createSnapshotFixture();
    custom.selectedWorkspaceId = 'all';
    custom.availableWorkspaces = [
      { id: 'mobaflow', displayName: 'MOBAflow', repository: 'ahuelsmann/MOBAflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/1', codeWipLimit: 3 },
      { id: 'moneyflow', displayName: 'MONEYflow', repository: 'ahuelsmann/MONEYflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/4', codeWipLimit: 3 },
      { id: 'agentsflow', displayName: 'AGENTSflow', repository: 'ahuelsmann/AGENTSflow', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/5', codeWipLimit: 2 },
      { id: 'civitas', displayName: 'Civitas', repository: 'ahuelsmann/Civitas', projectBoardUrl: 'https://github.com/users/ahuelsmann/projects/6', codeWipLimit: 3 }
    ];
    custom.monitors.monitors[0].model = '<synthetic>';
    custom.monitors.monitors[2].lastActivityUtc = null;
    custom.hygiene.sessions = [
      { tool: 'Claude Code', monitorName: 'Claude Opus 5.6', targetCount: 1, actualCount: 0, status: 'ok', notice: 'Paused (Quota)' },
      { tool: 'ChatGPT Codex', monitorName: 'GPT-6.2 Sol', targetCount: 1, actualCount: 0, status: 'ok', notice: 'Sessionless on-demand' }
    ];
    // B-08: Individual workspace WIP breach (4 MOBAflow Class M PRs > limit 3) flags danger, while Class L docs PRs do not
    const mobaBreachSnap = createSnapshotFixture();
    mobaBreachSnap.selectedWorkspaceId = 'all';
    mobaBreachSnap.availableWorkspaces = custom.availableWorkspaces;
    mobaBreachSnap.pipeline.pullRequests = [1, 2, 3, 4].map((n) => ({
      ...custom.pipeline.pullRequests[0],
      number: n,
      riskClass: 'M',
      workspaceId: 'mobaflow',
      projectDisplayName: 'MOBAflow'
    }));
    const breachModel = buildArchitectureDiagramModel(mobaBreachSnap, false);
    expect(breachModel.codeWipCount).toBe(4);
    expect(breachModel.isCodeWipExceeded).toBe(true);
    expect(breachModel.topologyDetails.triad.tone).toBe('danger');
    expect(breachModel.stageDetails['in-progress'].tone).toBe('danger');

    const docsOnlySnap = {
      ...mobaBreachSnap,
      pipeline: {
        ...mobaBreachSnap.pipeline,
        pullRequests: mobaBreachSnap.pipeline.pullRequests.map((p) => ({ ...p, riskClass: 'L' }))
      }
    };
    const docsOnlyModel = buildArchitectureDiagramModel(docsOnlySnap, false);
    expect(docsOnlyModel.codeWipCount).toBe(0);
    expect(docsOnlyModel.isCodeWipExceeded).toBe(false);

    // B-08: Issue linked to PR #42 in another repository is NOT suppressed by unrelated MOBAflow PR #42
    const crossRepoPrSnap = createSnapshotFixture();
    crossRepoPrSnap.selectedWorkspaceId = 'all';
    crossRepoPrSnap.availableWorkspaces = custom.availableWorkspaces;
    crossRepoPrSnap.pipeline.pullRequests = [
      {
        ...custom.pipeline.pullRequests[0],
        number: 42,
        url: 'https://github.com/ahuelsmann/MOBAflow/pull/42',
        riskClass: 'M',
        workspaceId: 'mobaflow',
        projectDisplayName: 'MOBAflow'
      }
    ];
    crossRepoPrSnap.pipeline.activeIssues = [
      {
        number: 99,
        itemKind: 'Issue',
        title: 'Issue 99',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/99',
        gitHubState: 'OPEN',
        kanbanStatus: 'In progress',
        riskClass: 'H',
        lockedAreas: [],
        updatedAtUtc: new Date().toISOString(),
        workspaceId: 'mobaflow',
        participants: [],
        linkedPullRequests: [
          {
            number: 42,
            title: 'Other repo PR 42',
            url: 'https://github.com/ahuelsmann/AGENTSflow/pull/42',
            stateLabel: 'Open',
            isMerged: false
          }
        ]
      }
    ];
    expect(buildArchitectureDiagramModel(crossRepoPrSnap, false).codeWipCount).toBe(2);

    // B-08: Closed Class H issue in In progress must NOT count toward or breach WIP limit
    const closedAtLimitSnap = createSnapshotFixture();
    closedAtLimitSnap.selectedWorkspaceId = 'mobaflow';
    closedAtLimitSnap.availableWorkspaces = custom.availableWorkspaces;
    closedAtLimitSnap.pipeline.pullRequests = [1, 2, 3].map((n) => ({
      ...custom.pipeline.pullRequests[0],
      number: n,
      url: `https://github.com/ahuelsmann/MOBAflow/pull/${n}`,
      riskClass: 'M',
      workspaceId: 'mobaflow',
      projectDisplayName: 'MOBAflow'
    }));
    closedAtLimitSnap.pipeline.activeIssues = [
      {
        number: 301,
        itemKind: 'Issue',
        title: 'Closed leftover item',
        url: 'https://github.com/ahuelsmann/MOBAflow/issues/301',
        gitHubState: 'CLOSED',
        kanbanStatus: 'In progress',
        riskClass: 'H',
        lockedAreas: [],
        updatedAtUtc: new Date().toISOString(),
        workspaceId: 'mobaflow',
        participants: [],
        linkedPullRequests: []
      }
    ];
    const closedAtLimitModel = buildArchitectureDiagramModel(closedAtLimitSnap, false);
    expect(closedAtLimitModel.codeWipCount).toBe(3);
    expect(closedAtLimitModel.isCodeWipExceeded).toBe(false);

    let failDocsOnce = true;
    let docContentCalls = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation(async (input: RequestInfo | URL) => {
        const url = typeof input === 'string' ? input : input.toString();
        if (url.startsWith('/api/docs?')) {
          if (failDocsOnce) {
            failDocsOnce = false;
            return { ok: false, status: 503, json: async () => ({}) };
          }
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
          docContentCalls += 1;
          return {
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
              content: docContentCalls === 1 ? '# Sample Skill v1' : '# Refreshed Skill v2'
            })
          };
        }
        return { ok: true, json: async () => custom };
      })
    );

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

    // B-09: Master card with lastActivityUtc === null omits timestamp element cleanly
    const mastersList = within(screen.getByRole('region', { name: 'Live Agent Activity' })).getByRole('list', {
      name: 'Master Agents'
    });
    const masterTiles = within(mastersList).getAllByRole('listitem');
    expect(masterTiles[0]).toHaveTextContent(/ago|just now/);
    expect(masterTiles[3]).not.toHaveTextContent(/ago|just now/);

    // B-05: Hygiene shows 0 / 1 Quota Pause & 0 / 1 On-Demand as ok
    await user.click(screen.getByRole('tab', { name: /^Hygiene/i }));
    expect(await screen.findByText('0 / 1 Quota Pause')).toBeInTheDocument();
    expect(screen.getByText('0 / 1 On-Demand')).toBeInTheDocument();

    // B-04 & B-08: Architecture dynamically shows 4 Workspaces in compact SVG + wrap-capable HTML chips & strips <synthetic>
    await user.click(screen.getByRole('tab', { name: 'Architecture' }));
    expect(await screen.findByText('4 Draggable Project Workspaces')).toBeInTheDocument();
    expect(screen.getByText(/Live Source of Truth: 4 Project Workspaces/)).toBeInTheDocument();
    expect(screen.getAllByText('Civitas #6').length).toBeGreaterThanOrEqual(2);
    await user.click(screen.getByRole('button', { name: 'Select Claude Opus 5.6' }));
    expect(screen.queryByText(/<synthetic>/)).not.toBeInTheDocument();

    // B-06: Manifest error -> single Retry in sidebar recovers, opens skill doc, and Header Refresh invalidates stale doc cache
    await user.click(screen.getByRole('tab', { name: 'Manifest' }));
    const retryBtn = await screen.findByRole('button', { name: 'Retry' });
    expect(screen.queryByText('Loading document…')).not.toBeInTheDocument();
    await user.click(retryBtn);
    const skillBtn = await screen.findByRole('button', { name: 'sample-skill/SKILL.md' });
    await user.click(skillBtn);
    expect(await screen.findByRole('heading', { name: 'Sample Skill v1' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Refresh dashboard' }));
    expect(await screen.findByRole('heading', { name: 'Refreshed Skill v2' })).toBeInTheDocument();
  });
});
