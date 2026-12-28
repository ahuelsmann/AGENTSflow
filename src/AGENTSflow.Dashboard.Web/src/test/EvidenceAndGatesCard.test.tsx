import { FluentProvider } from '@fluentui/react-components';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { EvidenceAndGatesCard } from '../components/EvidenceAndGatesCard';
import { mobaDarkTheme, mobaLightTheme } from '../theme/mobaFluentTheme';
import type { EvidenceResponse } from '../types/dashboard';

function createMultiDomainEvidenceResponse(): EvidenceResponse {
  const nowIso = '2026-04-12T12:00:00Z';
  return {
    generatedAtUtc: nowIso,
    totalCount: 3,
    passedCount: 1,
    failedCount: 1,
    pendingCount: 1,
    source: { status: 'ok', updatedAtUtc: nowIso, fromCache: false, notice: null },
    manifests: [
      {
        fileName: 'gamedev-pass.json',
        workspaceId: 'workspace-game',
        manifest: {
          schemaVersion: '1.0',
          commitSha: 'abcdef1234567890abcdef1234567890abcdef12',
          issueNumber: 114,
          workspaceId: 'workspace-game',
          domain: 'gamedev',
          rubricScores: {
            frame_pacing: 5,
            visual_clarity: 4
          },
          telemetry: {
            p95Ms: 14.2,
            medianMs: 11.4,
            memoryMb: 512,
            drawCalls: 420,
            hardwareProfile: 'igpu-1080p',
            runsCount: 5,
            disturbedRun: false
          },
          artifacts: [
            {
              kind: 'in_engine_render',
              path: 'artifacts/render.png',
              label: 'In-engine capture'
            }
          ],
          verdict: 'PASS',
          reviewerFamily: 'family-alpha',
          createdAtUtc: nowIso,
          minScore: 4,
          passesRubric: true
        },
        validation: {
          isValid: true,
          effectiveVerdict: 'PASS',
          diagnostics: []
        }
      },
      {
        fileName: 'desktop-fail.json',
        workspaceId: 'workspace-desktop',
        manifest: {
          schemaVersion: '1.0',
          commitSha: '9876543210fedcba9876543210fedcba98765432',
          issueNumber: 205,
          workspaceId: 'workspace-desktop',
          domain: 'desktop',
          rubricScores: {
            accessibility: 5,
            layout_stability: 3
          },
          telemetry: {
            p95Ms: 28.5,
            medianMs: 19.0,
            memoryMb: 310,
            drawCalls: null,
            hardwareProfile: 'desktop-ci',
            runsCount: 3,
            disturbedRun: true
          },
          artifacts: [
            {
              kind: 'ai_concept_art',
              path: 'artifacts/mockup.png',
              label: 'Concept mockup'
            }
          ],
          verdict: 'PASS',
          reviewerFamily: 'family-beta',
          createdAtUtc: nowIso,
          minScore: 3,
          passesRubric: false
        },
        validation: {
          isValid: false,
          effectiveVerdict: 'FAIL',
          diagnostics: [
            {
              code: 'FORBIDDEN_ARTIFACT_KIND',
              severity: 'error',
              field: 'artifacts[0].kind',
              message: "Artifact kind 'ai_concept_art' is forbidden; supply live runtime proof."
            },
            {
              code: 'RUBRIC_SCORE_BELOW_THRESHOLD',
              severity: 'error',
              field: 'rubricScores.layout_stability',
              message: 'Rubric axis layout_stability scored 3 (minimum passing score is 4).'
            }
          ]
        }
      },
      {
        fileName: 'fintech-pending.json',
        workspaceId: 'workspace-finance',
        manifest: {
          schemaVersion: '1.0',
          commitSha: '11223344556677889900aabbccddeeff00112233',
          issueNumber: 88,
          workspaceId: 'workspace-finance',
          domain: 'fintech',
          rubricScores: {
            precision_rounding: 5,
            audit_trail: 4
          },
          telemetry: {
            p95Ms: 6.4,
            medianMs: 4.1,
            memoryMb: 128,
            drawCalls: null,
            hardwareProfile: 'server-x64',
            runsCount: 10,
            disturbedRun: false
          },
          artifacts: [
            {
              kind: 'benchmark_report',
              path: 'artifacts/bench.json',
              label: 'Latency benchmark'
            }
          ],
          verdict: 'PENDING',
          reviewerFamily: 'family-gamma',
          createdAtUtc: nowIso,
          minScore: 4,
          passesRubric: true
        },
        validation: {
          isValid: true,
          effectiveVerdict: 'PENDING',
          diagnostics: []
        }
      }
    ]
  };
}

describe('EvidenceAndGatesCard (AGENTSflow #114)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('renders PASS, FAIL, and PENDING manifests across gamedev, desktop, and fintech domains with rubric scores and telemetry', async () => {
    const user = userEvent.setup();
    const fixture = createMultiDomainEvidenceResponse();

    const fetchMock = vi.fn().mockResolvedValue({
      ok: true,
      json: async () => fixture
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <FluentProvider theme={mobaLightTheme}>
        <EvidenceAndGatesCard isDark={false} />
      </FluentProvider>
    );

    const card = await screen.findByLabelText('Evidence and Gates');
    expect(within(card).getByRole('heading', { name: 'Evidence & Gates' })).toBeInTheDocument();
    expect(within(card).getByText('1 PASS')).toBeInTheDocument();
    expect(within(card).getByText('1 FAIL')).toBeInTheDocument();
    expect(within(card).getByText('1 PENDING')).toBeInTheDocument();

    // Verify strictly read-only GET /api/evidence call
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(fetchMock.mock.calls[0][0]).toBe('/api/evidence');
    expect((fetchMock.mock.calls[0][1] as RequestInit).method).toBe('GET');

    // Gamedev PASS entry
    const gamedevEntry = within(card).getByTestId('evidence-entry-gamedev-pass.json');
    expect(within(gamedevEntry).getByText('PASS')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('gamedev')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('abcdef1')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('#114')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('workspace-game')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('Reviewer: family-alpha')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('11.4 ms')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('14.2 ms')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('512 MB')).toBeInTheDocument();
    expect(within(gamedevEntry).getByText('420')).toBeInTheDocument();
    expect(within(gamedevEntry).queryByText('Disturbed Run')).not.toBeInTheDocument();

    // Desktop FAIL entry with blocking rubric score < 4, disturbedRun warning, and validation findings
    const desktopEntry = within(card).getByTestId('evidence-entry-desktop-fail.json');
    expect(within(desktopEntry).getByText('FAIL')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('desktop')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('9876543')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('#205')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('workspace-desktop')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('Reviewer: family-beta')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('Disturbed Run')).toBeInTheDocument();
    expect(within(desktopEntry).queryByText('Draw Calls')).not.toBeInTheDocument();

    const rubricItems = within(desktopEntry).getAllByRole('listitem');
    const blockingItem = rubricItems.find((el) => el.getAttribute('data-blocking') === 'true');
    expect(blockingItem).toBeDefined();
    expect(blockingItem).toHaveTextContent('layout_stability');
    expect(blockingItem).toHaveTextContent('3/5');
    expect(blockingItem).toHaveTextContent('Blocking');

    // Validation findings (ai_concept_art rejection + rubric threshold)
    expect(within(desktopEntry).getByText('FORBIDDEN_ARTIFACT_KIND')).toBeInTheDocument();
    expect(
      within(desktopEntry).getByText(/Artifact kind 'ai_concept_art' is forbidden/i)
    ).toBeInTheDocument();

    // Fintech PENDING entry
    const fintechEntry = within(card).getByTestId('evidence-entry-fintech-pending.json');
    expect(within(fintechEntry).getByText('PENDING')).toBeInTheDocument();
    expect(within(fintechEntry).getByText('fintech')).toBeInTheDocument();
    expect(within(fintechEntry).getByText('1122334')).toBeInTheDocument();
    expect(within(fintechEntry).getByText('#88')).toBeInTheDocument();
    expect(within(fintechEntry).getByText('Reviewer: family-gamma')).toBeInTheDocument();

    // Domain filtering
    await user.click(within(card).getByRole('button', { name: 'gamedev (1)' }));
    expect(within(card).getByTestId('evidence-entry-gamedev-pass.json')).toBeInTheDocument();
    expect(within(card).queryByTestId('evidence-entry-desktop-fail.json')).not.toBeInTheDocument();
    expect(within(card).queryByTestId('evidence-entry-fintech-pending.json')).not.toBeInTheDocument();
  });

  it('displays disturbedRun warning badge and validation errors in Dark theme', async () => {
    const fixture = createMultiDomainEvidenceResponse();
    fixture.manifests = [fixture.manifests[1]];
    fixture.totalCount = 1;
    fixture.passedCount = 0;
    fixture.failedCount = 1;
    fixture.pendingCount = 0;

    render(
      <FluentProvider theme={mobaDarkTheme}>
        <EvidenceAndGatesCard isDark={true} initialData={fixture} skipFetch={true} />
      </FluentProvider>
    );

    const desktopEntry = screen.getByTestId('evidence-entry-desktop-fail.json');
    expect(within(desktopEntry).getByText('Disturbed Run')).toBeInTheDocument();
    expect(within(desktopEntry).getByText('FORBIDDEN_ARTIFACT_KIND')).toBeInTheDocument();
    expect(within(desktopEntry).getByText(/ai_concept_art/i)).toBeInTheDocument();
  });

  it('renders a clean empty state when zero evidence manifests are present', async () => {
    const emptyResponse: EvidenceResponse = {
      generatedAtUtc: '2026-04-12T12:00:00Z',
      totalCount: 0,
      passedCount: 0,
      failedCount: 0,
      pendingCount: 0,
      manifests: [],
      source: {
        status: 'ok',
        updatedAtUtc: '2026-04-12T12:00:00Z',
        fromCache: false,
        notice: 'No .agentsflow/evidence manifests found.'
      }
    };

    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue({
        ok: true,
        json: async () => emptyResponse
      })
    );

    render(
      <FluentProvider theme={mobaLightTheme}>
        <EvidenceAndGatesCard isDark={false} />
      </FluentProvider>
    );

    expect(
      await screen.findByText('No verification evidence manifests found')
    ).toBeInTheDocument();
    expect(screen.getByText('0 PASS')).toBeInTheDocument();
    expect(screen.getByText('0 FAIL')).toBeInTheDocument();
    expect(screen.getByText('0 PENDING')).toBeInTheDocument();
  });

  it('degrades gracefully without crashing when GET /api/evidence fails', async () => {
    const fetchMock = vi.fn().mockResolvedValue({
      ok: false,
      status: 500,
      json: async () => ({ error: 'internal' })
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <FluentProvider theme={mobaLightTheme}>
        <EvidenceAndGatesCard workspace="workspace-app" isDark={false} />
      </FluentProvider>
    );

    expect(
      await screen.findByText('Verification evidence is currently unavailable')
    ).toBeInTheDocument();
    expect(fetchMock.mock.calls[0][0]).toBe('/api/evidence?workspace=workspace-app');
  });
});
