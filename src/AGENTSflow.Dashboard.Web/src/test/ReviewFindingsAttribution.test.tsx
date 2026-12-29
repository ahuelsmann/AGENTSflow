import { FluentProvider } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { PipelineCard } from '../components/PipelineCard';
import { RecentShippedTimelineCard } from '../components/RecentShippedTimelineCard';
import { formatShortModelName } from '../components/ReviewFindingsDrawer';
import { resolveModelVisual } from '../components/RoleAndModelIcons';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import type { IssueReviewFindingsSummary } from '../types/dashboard';
import { createSnapshotFixture } from './fixtures/appTestFixtures';

function buildSampleSummary(issueNumber = 47): IssueReviewFindingsSummary {
  return {
    repo: 'ahuelsmann/MOBAflow',
    issueNumber,
    issueTitle: 'Quality and refactoring programme: RF-01 through RF-18',
    workspaceId: 'mobaflow',
    totalCount: 3,
    highCount: 1,
    mediumCount: 1,
    lowCount: 1,
    nitCount: 0,
    fixedCount: 2,
    openCount: 1,
    modelFamilies: ['GPT-6.2 Sol', 'Claude Opus 5.6', 'Gemini 4 Carbon'],
    findings: [
      {
        id: 'rf-1',
        repo: 'ahuelsmann/MOBAflow',
        issueNumber,
        modelFamily: 'GPT-6.2 Sol',
        role: 'P2 Architecture Reviewer',
        severity: 'high',
        category: 'Security',
        summary: 'Enforce physical containment before opening JSONL review ledger files.',
        status: 'open',
        round: 1,
        timestampUtc: '2026-12-09T19:00:00Z',
        source: 'review-ledger'
      },
      {
        id: 'rf-2',
        repo: 'ahuelsmann/MOBAflow',
        issueNumber,
        modelFamily: 'Claude Opus 5.6',
        role: 'P1 Final Reviewer',
        severity: 'medium',
        category: 'Concurrency',
        summary: 'Guard snapshot cache refresh against concurrent workspace switches.',
        status: 'fixed',
        round: 2,
        timestampUtc: '2026-12-09T19:10:00Z',
        source: 'swarmbus'
      },
      {
        id: 'rf-3',
        repo: 'ahuelsmann/MOBAflow',
        issueNumber,
        modelFamily: 'Gemini 4 Carbon',
        role: 'P3 UI/UX & Docs Reviewer',
        severity: 'low',
        category: 'UI/UX',
        summary: 'Ensure model filter buttons expose aria-pressed state.',
        status: 'fixed',
        round: 1,
        timestampUtc: '2026-12-09T19:05:00Z',
        source: 'git-log'
      }
    ]
  };
}

describe('AGENTSflow #85 — Cross-Family Review Findings & AI Model Attribution', () => {
  it('renders model attribution badge strip, expands findings drawer, and filters by model family', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    const issueSummary = buildSampleSummary(47);

    snap.pipeline.activeIssues = snap.pipeline.activeIssues!.map((issue) =>
      issue.number === 47 ? { ...issue, reviewFindings: issueSummary } : issue
    );
    snap.pipeline.reviewedIssues = [issueSummary];
    snap.pipeline.reviewFindingsSummary = {
      totalFindings: 3,
      fixedCount: 2,
      openCount: 1,
      reviewedIssueCount: 1,
      byModel: [
        {
          modelFamily: 'GPT-6.2 Sol',
          totalFindings: 1,
          highCount: 1,
          mediumCount: 0,
          lowCount: 0,
          nitCount: 0,
          fixedCount: 0,
          openCount: 1,
          issuesReviewed: 1
        },
        {
          modelFamily: 'Claude Opus 5.6',
          totalFindings: 1,
          highCount: 0,
          mediumCount: 1,
          lowCount: 0,
          nitCount: 0,
          fixedCount: 1,
          openCount: 0,
          issuesReviewed: 1
        },
        {
          modelFamily: 'Gemini 4 Carbon',
          totalFindings: 1,
          highCount: 0,
          mediumCount: 0,
          lowCount: 1,
          nitCount: 0,
          fixedCount: 1,
          openCount: 0,
          issuesReviewed: 1
        }
      ]
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    // Multi-Model Review Value summary strip is visible immediately
    const valueRegion = screen.getByRole('region', { name: 'Multi-Model Review Value' });
    expect(within(valueRegion).getByText(/3 findings across 1 issue · 2 fixed/i)).toBeInTheDocument();
    expect(within(valueRegion).getByText(/GPT-6\.2 Sol: 1/)).toBeInTheDocument();
    expect(within(valueRegion).getByText(/Claude Opus 5\.6: 1/)).toBeInTheDocument();
    expect(within(valueRegion).getByText(/Gemini 4 Carbon: 1/)).toBeInTheDocument();

    // Issue card shows compact Cross-Family Review Badge + expand toggle
    expect(screen.getByText('1H · 1M · 1L')).toBeInTheDocument();
    expect(screen.getByText('1 Open · 2 Fixed')).toBeInTheDocument();

    const toggleBtn = screen.getByRole('button', {
      name: /Findings \(3\) for ahuelsmann\/MOBAflow #47/i
    });
    expect(toggleBtn).toHaveAttribute('aria-expanded', 'false');
    expect(toggleBtn).not.toHaveAttribute('aria-controls');

    // Expand findings drawer
    await user.click(toggleBtn);
    expect(toggleBtn).toHaveAttribute('aria-expanded', 'true');
    expect(toggleBtn).toHaveAttribute('aria-controls');

    const drawer = screen.getByRole('region', { name: 'Review findings for #47' });
    expect(
      within(drawer).getByText(/Enforce physical containment before opening JSONL/i)
    ).toBeInTheDocument();
    expect(
      within(drawer).getByText(/Guard snapshot cache refresh against concurrent/i)
    ).toBeInTheDocument();
    expect(
      within(drawer).getByText(/Ensure model filter buttons expose aria-pressed/i)
    ).toBeInTheDocument();

    // Filter by Claude Opus 5.6
    await user.click(within(drawer).getByRole('button', { name: /Opus \(1\)/i }));
    expect(
      within(drawer).getByText(/Guard snapshot cache refresh against concurrent/i)
    ).toBeInTheDocument();
    expect(
      within(drawer).queryByText(/Enforce physical containment/i)
    ).not.toBeInTheDocument();

    // Reset filter to All
    await user.click(within(drawer).getByRole('button', { name: /All \(3\)/i }));
    expect(
      within(drawer).getByText(/Enforce physical containment/i)
    ).toBeInTheDocument();

    // Switch to Reviewed (1) tab inside PipelineCard
    await user.click(screen.getByRole('button', { name: /Reviewed \(1\)/i }));
    expect(
      screen.getByLabelText('Reviewed issues with cross-family findings')
    ).toBeInTheDocument();
  });

  it('renders graceful empty state without Multi-Model Review Value strip when no findings exist', () => {
    const snap = createSnapshotFixture();

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(screen.queryByRole('region', { name: 'Multi-Model Review Value' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Findings \(/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Reviewed \(/i })).not.toBeInTheDocument();
  });

  it('attaches expandable cross-family review badges to matching 24h shipped commits', async () => {
    const user = userEvent.setup();
    const nowIso = new Date().toISOString();
    const summary41: IssueReviewFindingsSummary = {
      ...buildSampleSummary(41),
      repo: 'ahuelsmann/Civitas',
      issueNumber: 41,
      openCount: 0,
      fixedCount: 3
    };

    render(
      <FluentProvider theme={mobaLightTheme}>
        <RecentShippedTimelineCard
          multiWorkspace={{
            generatedAtUtc: nowIso,
            projects: [],
            recentShipped24h: [
              {
                workspaceId: 'civitas',
                projectName: 'Civitas',
                gitHubRepository: 'ahuelsmann/Civitas',
                commitSha: '585eb2c000000000000000000000000000000000',
                shortSha: '585eb2c',
                subject: 'feat(i18n): localization architecture (Closes #41)',
                committedAtUtc: nowIso,
                commitUrl: 'https://github.com/ahuelsmann/Civitas/commit/585eb2c'
              }
            ],
            totalCommits24h: 1,
            activeWorkspaces24h: 1,
            crossProjectMessages: [],
            source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false }
          }}
          reviewedIssues={[summary41]}
          nowMs={Date.now()}
          isDark={false}
          selectedWorkspace="all"
        />
      </FluentProvider>
    );

    expect(screen.getByText('Fixed')).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: /Findings \(3\) for ahuelsmann\/Civitas #41/i })
    );
    expect(screen.getByRole('region', { name: 'Review findings for #41' })).toBeInTheDocument();
  });

  it('abbreviates GPT-OSS 120B and OpenAI Codex distinctly from Sol and restores focus across refresh', async () => {
    const user = userEvent.setup();
    const snap = createSnapshotFixture();
    const initialSummary: IssueReviewFindingsSummary = {
      ...buildSampleSummary(47),
      modelFamilies: ['GPT-6.2 Sol', 'OpenAI Codex', 'GPT-OSS 120B'],
      totalCount: 3,
      highCount: 1,
      mediumCount: 1,
      lowCount: 1,
      fixedCount: 1,
      openCount: 2,
      findings: [
        buildSampleSummary(47).findings[0],
        {
          ...buildSampleSummary(47).findings[1],
          id: 'rf-codex',
          modelFamily: 'OpenAI Codex',
          summary: 'Generic Codex finding without Sol attribution.'
        },
        {
          ...buildSampleSummary(47).findings[2],
          id: 'rf-oss',
          modelFamily: 'GPT-OSS 120B',
          summary: 'OSS 120B isolated finding.'
        }
      ]
    };

    snap.pipeline.activeIssues = snap.pipeline.activeIssues!.map((issue) =>
      issue.number === 47 ? { ...issue, reviewFindings: initialSummary } : issue
    );

    const { rerender } = render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard pipeline={snap.pipeline} monitors={snap.monitors.monitors} nowMs={Date.now()} isDark={false} />
      </FluentProvider>
    );

    expect(screen.getByText('OSS 120B')).toBeInTheDocument();
    expect(screen.getByText('Codex')).toBeInTheDocument();
    const toggleBtn = screen.getByRole('button', { name: /Findings \(3\) for ahuelsmann\/MOBAflow #47/i });
    await user.click(toggleBtn);
    await user.click(screen.getByRole('button', { name: /OSS 120B \(1\)/i }));
    expect(screen.getByText('OSS 120B isolated finding.')).toBeInTheDocument();

    // 1) Refresh removes GPT-OSS 120B leaving 2 models -> resets to All and focuses All button
    const twoModelSnap = createSnapshotFixture();
    twoModelSnap.pipeline.activeIssues = twoModelSnap.pipeline.activeIssues!.map((issue) =>
      issue.number === 47
        ? {
            ...issue,
            reviewFindings: {
              ...initialSummary,
              totalCount: 2,
              lowCount: 0,
              fixedCount: 1,
              openCount: 1,
              modelFamilies: ['GPT-6.2 Sol', 'OpenAI Codex'],
              findings: initialSummary.findings.slice(0, 2)
            }
          }
        : issue
    );

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={twoModelSnap.pipeline}
          monitors={twoModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(
      screen.getByText(/Enforce physical containment before opening JSONL/i)
    ).toBeInTheDocument();
    expect(screen.queryByText(/No findings for selected model filter/i)).not.toBeInTheDocument();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: /All \(2\)/i }));

    // 2) Focus OpenAI Codex filter, then refresh leaves only 1 model (filter bar unmounts) -> focuses Hide findings toggle
    await user.click(screen.getByRole('button', { name: /Codex \(1\)/i }));
    const oneModelSnap = createSnapshotFixture();
    oneModelSnap.pipeline.activeIssues = oneModelSnap.pipeline.activeIssues!.map((issue) =>
      issue.number === 47
        ? {
            ...issue,
            reviewFindings: {
              ...initialSummary,
              totalCount: 1,
              mediumCount: 0,
              lowCount: 0,
              fixedCount: 0,
              openCount: 1,
              modelFamilies: ['GPT-6.2 Sol'],
              findings: [buildSampleSummary(47).findings[0]]
            }
          }
        : issue
    );

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={oneModelSnap.pipeline}
          monitors={oneModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(
      screen.getByText(/Enforce physical containment before opening JSONL/i)
    ).toBeInTheDocument();
    expect(document.activeElement).toBe(
      screen.getByRole('button', { name: /Hide findings \(1\) for ahuelsmann\/MOBAflow #47/i })
    );

    // 3) Return to 2 models, focus the surviving Sol filter, then drop back to 1 model -> focus restores to Hide findings
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={twoModelSnap.pipeline}
          monitors={twoModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    await user.click(screen.getByRole('button', { name: /Sol \(1\)/i }));
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={oneModelSnap.pipeline}
          monitors={oneModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    expect(document.activeElement).toBe(
      screen.getByRole('button', { name: /Hide findings \(1\) for ahuelsmann\/MOBAflow #47/i })
    );

    // 4) Return to 2 models, focus All (2), then drop back to 1 model -> focus still restores to Hide findings
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={twoModelSnap.pipeline}
          monitors={twoModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    await user.click(screen.getByRole('button', { name: /All \(2\)/i }));
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={oneModelSnap.pipeline}
          monitors={oneModelSnap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    expect(document.activeElement).toBe(
      screen.getByRole('button', { name: /Hide findings \(1\) for ahuelsmann\/MOBAflow #47/i })
    );

    // 4) When GPT-OSS 120B returns in a later refresh, filter stays on All (not silently reactivated)
    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );
    expect(screen.getByText('OSS 120B isolated finding.')).toBeInTheDocument();
  });

  it('renders GPT-6.3 Astra distinctly from GPT-6.2 Sol with OpenAI/Systems styling', async () => {
    const user = userEvent.setup();
    expect(formatShortModelName('GPT-6.3 Astra')).toBe('GPT-6.3 Astra');
    expect(formatShortModelName('gpt-6.3-astra')).toBe('GPT-6.3 Astra');
    expect(resolveModelVisual('GPT-6.3 Astra').tone).toBe('teal');
    expect(resolveModelVisual('gpt-6.3-astra').tone).toBe('teal');

    const snap = createSnapshotFixture();
    const astraSummary: IssueReviewFindingsSummary = {
      ...buildSampleSummary(47),
      modelFamilies: ['GPT-6.2 Sol', 'GPT-6.3 Astra'],
      totalCount: 2,
      highCount: 1,
      mediumCount: 1,
      lowCount: 0,
      fixedCount: 1,
      openCount: 1,
      findings: [
        buildSampleSummary(47).findings[0],
        {
          ...buildSampleSummary(47).findings[1],
          id: 'rf-astra',
          modelFamily: 'GPT-6.3 Astra',
          role: 'Graphics Performance Engineer',
          category: '3D / Shaders',
          summary: 'Reduce Forward+ fragment branching in procedural hangar shader.'
        }
      ]
    };

    snap.pipeline.activeIssues = snap.pipeline.activeIssues!.map((issue) =>
      issue.number === 47 ? { ...issue, reviewFindings: astraSummary } : issue
    );

    render(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard
          pipeline={snap.pipeline}
          monitors={snap.monitors.monitors}
          nowMs={Date.now()}
          isDark={false}
        />
      </FluentProvider>
    );

    expect(screen.getByText('Sol')).toBeInTheDocument();
    expect(screen.getByText('GPT-6.3 Astra')).toBeInTheDocument();

    const toggleBtn = screen.getByRole('button', {
      name: /Findings \(2\) for ahuelsmann\/MOBAflow #47/i
    });
    await user.click(toggleBtn);
    await user.click(screen.getByRole('button', { name: /GPT-6\.3 Astra \(1\)/i }));
    expect(
      screen.getByText(/Reduce Forward\+ fragment branching in procedural hangar shader\./i)
    ).toBeInTheDocument();
    expect(
      screen.queryByText(/Enforce physical containment before opening JSONL/i)
    ).not.toBeInTheDocument();
  });
});
