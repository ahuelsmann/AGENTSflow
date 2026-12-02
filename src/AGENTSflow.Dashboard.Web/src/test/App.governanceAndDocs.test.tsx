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
    'opens Warning Breakdown popover, jumps to Matrix & Rules Diff viewer, displays Git Strategy card and links to instructions',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);
      const warnBtn = await screen.findByRole('button', { name: /10 Warnings — show breakdown/i });
      await user.click(warnBtn);

      expect(screen.getByText('Warning Breakdown')).toBeInTheDocument();
      expect(screen.getByText('1 Rule Drift / Missing')).toBeInTheDocument();
      expect(screen.getByText('4 Stale Worktrees')).toBeInTheDocument();
      expect(screen.getByText('3 Stale Branches')).toBeInTheDocument();
      expect(screen.getByText('1 Extra Session')).toBeInTheDocument();
      expect(screen.getByText('1 Quota Pause')).toBeInTheDocument();

      const popoverRegion = screen.getByRole('region', { name: 'Warning breakdown' });
      await user.click(within(popoverRegion).getByRole('button', { name: 'Review Drift' }));

      const matrixHeadings = screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent);
      expect(matrixHeadings[0]).toBe('Git & Delivery Strategy');
      expect(matrixHeadings[1]).toMatch(/Rules State · Actual vs\. Target/i);

      expect(
        screen.getByRole('heading', { name: /Rules State · Actual vs\. Target/i })
      ).toBeInTheDocument();
      expect(screen.getByText('1 Entry')).toBeInTheDocument();
      expect(screen.getByText('Actual: 4c75aab1d12b')).toBeInTheDocument();
      expect(screen.getByText('Target: 5df3fc1eba23')).toBeInTheDocument();
      expect(screen.getByText('head-of-ai-strategy.md')).toBeInTheDocument();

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

      await user.click(screen.getByRole('button', { name: 'Light' }));
      expect(document.documentElement.dataset.theme).toBe('light');

      await user.click(screen.getByRole('button', { name: 'Dark' }));
      expect(document.documentElement.dataset.theme).toBe('dark');
    },
    15_000
  );

  it(
    'renders read-only Configuration Markdown tab without tab icon and supports Formatted and Raw views',
    async () => {
      const user = userEvent.setup();
      stubDashboardFetch();

      render(<App />);
      await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });

      const configTab = screen.getByRole('tab', { name: 'Configuration' });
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
      expect(screen.getByText(/GPT-6.2 Sol · P2/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select Claude Opus 5.5 (Fallback)' }));
      expect(screen.getByText(/Claude Opus 5\.5 \(Fallback\) · P1/)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Select Gemini 4 Carbon' }));
      expect(screen.getByText(/Gemini 4 Carbon · P3/)).toBeInTheDocument();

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
        folderName: 'MOBAflow (main)',
        branch: 'main',
        headShort: '72a78bd0',
        isMain: true,
        status: 'main',
        linkedPrNumber: null,
        isDirty: false
      }
    ];
    stubDashboardFetch(customPayload);

    render(<App />);
    const hygieneTab = await screen.findByRole('tab', { name: /^Hygiene/i });
    await user.click(hygieneTab);
    const worktreesCard = await screen.findByLabelText('Git Worktrees MOBAflow');
    expect(within(worktreesCard).getByText('1 Stale')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('Stale / Merged')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('Dirty · Preserved')).toBeInTheDocument();
    expect(within(worktreesCard).getByText('codex/issue-398-fluent-design-accents')).toBeInTheDocument();

    const copyBtn = within(worktreesCard).getByRole('button', { name: 'Copy Safe Prune Cmd' });
    expect(copyBtn).toHaveAttribute('title', 'pwsh -NoProfile -File ./scripts/Invoke-RepoHygiene.ps1');
    await user.click(copyBtn);
    expect(within(worktreesCard).getByRole('button', { name: 'Copied!' })).toBeInTheDocument();
  });

  it('switches from Live Operations to dedicated Hygiene tab when clicking View Worktrees in Warning Breakdown popover', async () => {
    const user = userEvent.setup();
    stubDashboardFetch();

    render(<App />);
    await screen.findByRole('heading', { name: 'AGENTSflow — Autonomous Dev Engine' });
    expect(screen.queryByLabelText('Git Worktrees MOBAflow')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /10 Warnings — show breakdown/i }));
    const popoverRegion = screen.getByRole('region', { name: 'Warning breakdown' });
    await user.click(within(popoverRegion).getByRole('button', { name: 'View Worktrees' }));

    const hygieneTab = screen.getByRole('tab', { name: /^Hygiene/i });
    expect(hygieneTab).toHaveAttribute('aria-selected', 'true');
    expect(await screen.findByLabelText('Git Worktrees MOBAflow')).toBeInTheDocument();
    expect(screen.getByLabelText('Branch Hygiene MOBAflow and AGENTSflow')).toBeInTheDocument();
  });
});
