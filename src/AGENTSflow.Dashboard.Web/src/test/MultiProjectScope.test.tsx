import { FluentProvider } from '@fluentui/react-components';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../App';
import { fetchSnapshot } from '../api/dashboardClient';
import { GlossaryTooltip } from '../components/GlossaryTooltip';
import { HygieneAndSyncPanel } from '../components/HygieneAndSyncPanel';
import { MainLandingTickerCard } from '../components/MainLandingTickerCard';
import { PipelineCard } from '../components/PipelineCard';
import { StatusHeader } from '../components/StatusHeader';
import { VirtualProjectMastersBoard } from '../components/VirtualProjectMastersBoard';
import { mobaLightTheme } from '../theme/mobaFluentTheme';
import type {
  ActiveIssueInfo,
  GovernanceResponse,
  HygieneResponse,
  MultiWorkspaceSummary,
  PipelineResponse,
  PullRequestInfo,
  WorkspaceProjectPodInfo,
  WorkspaceScope
} from '../types/dashboard';

const nowIso = new Date().toISOString();
const nowMs = Date.parse(nowIso);
const okSource = { status: 'ok', updatedAtUtc: nowIso, fromCache: false };

function issue(workspaceId: string, projectDisplayName: string, number: number, title: string): ActiveIssueInfo {
  return {
    number,
    itemKind: 'Issue',
    title,
    url: `https://github.com/ahuelsmann/${projectDisplayName}/issues/${number}`,
    gitHubState: 'OPEN',
    kanbanStatus: 'In progress',
    lockedAreas: [],
    updatedAtUtc: nowIso,
    linkedPullRequests: [],
    linkedIssues: [],
    participants: [],
    workspaceId,
    projectDisplayName
  };
}

function pr(workspaceId: string, projectDisplayName: string, number: number): PullRequestInfo {
  return {
    number,
    title: `PR in ${projectDisplayName}`,
    url: `https://github.com/ahuelsmann/${projectDisplayName}/pull/${number}`,
    branch: `feat/${workspaceId}`,
    state: 'OPEN',
    stateLabel: 'Ready',
    isDraft: false,
    autoMergeEnabled: false,
    mergeState: 'CLEAN',
    ciStatus: 'pass',
    sonarStatus: 'pass',
    riskClass: 'L',
    lockedAreas: [],
    updatedAtUtc: nowIso,
    participants: [],
    linkedIssues: [],
    workspaceId,
    projectDisplayName
  };
}

function pipeline(overrides?: Partial<PipelineResponse>): PipelineResponse {
  return {
    generatedAtUtc: nowIso,
    repository: 'all',
    pullRequests: [],
    recentlyMerged: [],
    activeIssues: [],
    projectBoardAvailable: true,
    source: okSource,
    ...overrides
  };
}

function renderThemed(ui: React.ReactElement) {
  return render(<FluentProvider theme={mobaLightTheme}>{ui}</FluentProvider>);
}

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('Project scope selector (StatusHeader)', () => {
  function renderHeader(selected: WorkspaceScope, onChange = vi.fn()) {
    renderThemed(
      <StatusHeader
        overallStatus="healthy"
        warningCount={0}
        warningBreakdown={{ rulesDrift: 0, staleWorktrees: 0, staleBranches: 0, extraSessions: 0, quotaPauses: 0 }}
        onJumpToWarning={() => {}}
        nowMs={nowMs}
        refreshing={false}
        onRefresh={() => {}}
        themePreference="light"
        onThemeChange={() => {}}
        activeTab="live"
        onTabChange={() => {}}
        driftBadgeCount={0}
        isDark={false}
        selectedWorkspace={selected}
        onWorkspaceChange={onChange}
      />
    );
    return onChange;
  }

  it('renders an accessible All Projects | MOBAflow | MONEYflow | AGENTSflow | Civitas group and reports selection', async () => {
    const user = userEvent.setup();
    const onChange = renderHeader('all');

    const group = screen.getByRole('group', { name: 'Project scope' });
    const labels = within(group)
      .getAllByRole('button')
      .map((b) => b.textContent);
    expect(labels).toEqual(['All Projects', 'MOBAflow', 'MONEYflow', 'AGENTSflow', 'Civitas']);
    expect(within(group).getByRole('button', { name: 'All Projects' })).toHaveAttribute('aria-pressed', 'true');

    await user.click(within(group).getByRole('button', { name: 'AGENTSflow' }));
    expect(onChange).toHaveBeenCalledWith('agentsflow');
    await user.click(within(group).getByRole('button', { name: 'MONEYflow' }));
    expect(onChange).toHaveBeenCalledWith('moneyflow');
  });

  it('marks the active project as pressed', () => {
    renderHeader('moneyflow');
    const group = screen.getByRole('group', { name: 'Project scope' });
    expect(within(group).getByRole('button', { name: 'MONEYflow' })).toHaveAttribute('aria-pressed', 'true');
    expect(within(group).getByRole('button', { name: 'All Projects' })).toHaveAttribute('aria-pressed', 'false');
  });
});

describe('App workspace scope wiring', () => {
  it('requests /api/snapshot?workspace=all by default and persists scope changes', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn().mockRejectedValue(new Error('offline'));
    vi.stubGlobal('fetch', fetchMock);

    render(<App />);
    await screen.findByRole('alert');
    expect(fetchMock.mock.calls[0][0]).toBe('/api/snapshot?workspace=all');

    await user.click(within(screen.getByRole('group', { name: 'Project scope' })).getByRole('button', { name: 'MONEYflow' }));

    await waitFor(() =>
      expect(fetchMock.mock.calls.some((c) => c[0] === '/api/snapshot?refresh=true&workspace=moneyflow')).toBe(true)
    );
    expect(window.localStorage.getItem('agentsflow-workspace')).toBe('moneyflow');
  });

  it('restores the stored workspace on startup', async () => {
    window.localStorage.setItem('agentsflow-workspace', 'agentsflow');
    const fetchMock = vi.fn().mockRejectedValue(new Error('offline'));
    vi.stubGlobal('fetch', fetchMock);

    render(<App />);
    await screen.findByRole('alert');

    expect(fetchMock.mock.calls[0][0]).toBe('/api/snapshot?workspace=agentsflow');
    expect(
      within(screen.getByRole('group', { name: 'Project scope' })).getByRole('button', { name: 'AGENTSflow' })
    ).toHaveAttribute('aria-pressed', 'true');
  });

  it('fetchSnapshot omits the workspace parameter when none is given (legacy default)', async () => {
    const fetchMock = vi.fn().mockResolvedValue({ ok: true, json: async () => ({}) });
    vi.stubGlobal('fetch', fetchMock);

    await fetchSnapshot(false);
    await fetchSnapshot(true, undefined, 'all');

    expect(fetchMock.mock.calls[0][0]).toBe('/api/snapshot');
    expect(fetchMock.mock.calls[1][0]).toBe('/api/snapshot?refresh=true&workspace=all');
  });
});

describe('PipelineCard multi-project presentation', () => {
  const multi = pipeline({
    pullRequests: [pr('mobaflow', 'MOBAflow', 1), pr('agentsflow', 'AGENTSflow', 1)],
    activeIssues: [
      issue('mobaflow', 'MOBAflow', 1, 'Flow issue one'),
      issue('agentsflow', 'AGENTSflow', 1, 'Swarm issue one')
    ],
    projectBoards: [
      { workspaceId: 'mobaflow', displayName: 'MOBAflow', url: 'https://github.com/users/ahuelsmann/projects/1', available: true },
      { workspaceId: 'moneyflow', displayName: 'MONEYflow', url: 'https://github.com/users/ahuelsmann/projects/4', available: true },
      { workspaceId: 'agentsflow', displayName: 'AGENTSflow', url: 'https://github.com/users/ahuelsmann/projects/5', available: true }
    ]
  });

  it('shows project badges and keeps same-numbered issues from different projects distinct', () => {
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    renderThemed(
      <PipelineCard pipeline={multi} nowMs={nowMs} isDark={false} scope={{ id: 'all', label: 'All Projects' }} />
    );

    expect(screen.getByText('Flow issue one')).toBeInTheDocument();
    expect(screen.getByText('Swarm issue one')).toBeInTheDocument();
    const flowRow = screen.getByText('Flow issue one').closest('div[class]')!.parentElement!.parentElement!;
    expect(within(flowRow).getByText('MOBAflow')).toBeInTheDocument();
    expect(screen.getAllByText('AGENTSflow').length).toBeGreaterThan(0);
    expect(errorSpy.mock.calls.filter((c) => String(c[0]).includes('same key'))).toHaveLength(0);
  });

  it('renders per-project Kanban header links', () => {
    renderThemed(
      <PipelineCard pipeline={multi} nowMs={nowMs} isDark={false} scope={{ id: 'all', label: 'All Projects' }} />
    );

    expect(screen.getByRole('link', { name: /MOBAflow Kanban/ })).toHaveAttribute(
      'href',
      'https://github.com/users/ahuelsmann/projects/1'
    );
    expect(screen.getByRole('link', { name: /MONEYflow Kanban/ })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /AGENTSflow Kanban/ })).toBeInTheDocument();
  });

  it('shows a single Project Board link for a one-project scope', () => {
    renderThemed(
      <PipelineCard
        pipeline={pipeline({
          repository: 'ahuelsmann/MONEYflow',
          projectBoards: [
            { workspaceId: 'moneyflow', displayName: 'MONEYflow', url: 'https://github.com/users/ahuelsmann/projects/4', available: true }
          ]
        })}
        nowMs={nowMs}
        isDark={false}
        scope={{ id: 'moneyflow', label: 'MONEYflow' }}
      />
    );
    expect(screen.getByRole('link', { name: /Project Board/ })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Kanban/ })).not.toBeInTheDocument();
  });

  it('lists scoped pull requests in the Open PRs view without MOBAflow-only copy', async () => {
    const user = userEvent.setup();
    const empty = pipeline({ pullRequests: [pr('moneyflow', 'MONEYflow', 7)] });
    const { rerender } = renderThemed(
      <PipelineCard pipeline={empty} nowMs={nowMs} isDark={false} scope={{ id: 'moneyflow', label: 'MONEYflow' }} />
    );
    await user.click(screen.getByRole('button', { name: /Open PRs/ }));
    expect(screen.getByText('PR in MONEYflow')).toBeInTheDocument();

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <PipelineCard pipeline={pipeline()} nowMs={nowMs} isDark={false} scope={{ id: 'moneyflow', label: 'MONEYflow' }} />
      </FluentProvider>
    );
    // No PRs -> view falls back to issues; the PR empty state only renders in the PR view.
    expect(screen.queryByText('No open PRs in MOBAflow')).not.toBeInTheDocument();
  });
});

describe('MainLandingTickerCard multi-project presentation', () => {
  it('renders a project badge per queue item and merged landing item', () => {
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    renderThemed(
      <MainLandingTickerCard
        nowMs={nowMs}
        scope={{ id: 'all', label: 'All Projects' }}
        pipeline={pipeline({
          pullRequests: [pr('mobaflow', 'MOBAflow', 5), pr('moneyflow', 'MONEYflow', 5)],
          recentlyMerged: [
            { ...pr('agentsflow', 'AGENTSflow', 5), state: 'MERGED', mergedAtUtc: nowIso },
            { ...pr('mobaflow', 'MOBAflow', 5), state: 'MERGED', mergedAtUtc: nowIso }
          ]
        })}
      />
    );

    const queue = screen.getByRole('list', { name: 'Features approaching main' });
    expect(within(queue).getByText('MOBAflow')).toBeInTheDocument();
    expect(within(queue).getByText('MONEYflow')).toBeInTheDocument();
    const landed = screen.getByLabelText('Just landed on main');
    expect(within(landed).getByText('AGENTSflow')).toBeInTheDocument();
    expect(errorSpy.mock.calls.filter((c) => String(c[0]).includes('same key'))).toHaveLength(0);
  });
});

describe('HygieneAndSyncPanel multi-project presentation', () => {
  const governance = {
    generatedAtUtc: nowIso,
    profiles: [],
    roles: [],
    riskClasses: [],
    agents: [],
    skills: [],
    syncedCount: 0,
    driftCount: 0,
    missingCount: 0,
    source: okSource
  } as unknown as GovernanceResponse;

  function hygiene(overrides?: Partial<HygieneResponse>): HygieneResponse {
    return {
      generatedAtUtc: nowIso,
      sessions: [],
      worktrees: [
        { folderName: 'artifacts/worktrees/a', branch: 'feat/a', headShort: 'aaaa', isMain: false, status: 'active', workspaceId: 'mobaflow', projectDisplayName: 'MOBAflow' },
        { folderName: 'artifacts/worktrees/a', branch: 'feat/a', headShort: 'bbbb', isMain: false, status: 'active', workspaceId: 'moneyflow', projectDisplayName: 'MONEYflow' }
      ],
      staleWorktreeCount: 0,
      source: okSource,
      branches: [
        { repository: 'AGENTSflow', name: 'feat/old', scope: 'local', status: 'stale', upstreamGone: true, workspaceId: 'agentsflow', projectDisplayName: 'AGENTSflow' }
      ],
      staleLocalBranchCount: 1,
      staleRemoteBranchCount: 0,
      ...overrides
    };
  }

  it('shows All Projects headings and per-row project badges', () => {
    renderThemed(
      <HygieneAndSyncPanel
        governance={governance}
        hygiene={hygiene()}
        onOpenMatrixSync={() => {}}
        scope={{ id: 'all', label: 'All Projects' }}
      />
    );

    expect(screen.getByRole('heading', { name: 'Git Worktrees · All Projects' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Branch Hygiene · All Projects' })).toBeInTheDocument();
    const worktrees = screen.getByLabelText('Git Worktrees All Projects');
    expect(within(worktrees).getByText('MOBAflow')).toBeInTheDocument();
    expect(within(worktrees).getByText('MONEYflow')).toBeInTheDocument();
    const branches = screen.getByLabelText('Branch Hygiene All Projects');
    expect(within(branches).getByText('AGENTSflow')).toBeInTheDocument();
  });

  it('uses the scope label for single-project headings and empty-branch copy', () => {
    const { rerender } = renderThemed(
      <HygieneAndSyncPanel
        governance={governance}
        hygiene={hygiene({ branches: [], staleLocalBranchCount: 0 })}
        onOpenMatrixSync={() => {}}
        scope={{ id: 'moneyflow', label: 'MONEYflow' }}
      />
    );
    expect(screen.getByRole('heading', { name: 'Git Worktrees · MONEYflow' })).toBeInTheDocument();
    expect(screen.getByText('Only main branches present in MONEYflow.')).toBeInTheDocument();

    rerender(
      <FluentProvider theme={mobaLightTheme}>
        <HygieneAndSyncPanel
          governance={governance}
          hygiene={hygiene({ branches: [], staleLocalBranchCount: 0 })}
          onOpenMatrixSync={() => {}}
          scope={{ id: 'all', label: 'All Projects' }}
        />
      </FluentProvider>
    );
    expect(
      screen.getByText('Only main branches present across MOBAflow, MONEYflow, and AGENTSflow.')
    ).toBeInTheDocument();
  });
});

describe('Pod focus and glossary copy', () => {
  const pod = (workspaceId: string, displayName: string): WorkspaceProjectPodInfo => ({
    workspaceId,
    displayName,
    githubRepository: `ahuelsmann/${displayName}`,
    repoAvailable: true,
    headShort: 'abc1234',
    headSubject: 'subject',
    headCommittedAtUtc: nowIso,
    activeGoal: null,
    currentSlice: null,
    leadAgent: null,
    isLeadActive: false,
    decisions: [],
    seats: [],
    activeWorktrees: [],
    activeLockCount: 0,
    queuedIdeaCount: 0,
    queuedIdeas: []
  });
  const summary: MultiWorkspaceSummary = {
    generatedAtUtc: nowIso,
    projects: [pod('mobaflow', 'MOBAflow'), pod('moneyflow', 'MONEYflow'), pod('agentsflow', 'AGENTSflow')],
    recentShipped24h: [],
    totalCommits24h: 0,
    activeWorkspaces24h: 0,
    crossProjectMessages: [],
    source: okSource
  };

  it('highlights the focused pod, keeps all pods visible and toggles back to all', async () => {
    const user = userEvent.setup();
    const onSelect = vi.fn();
    renderThemed(
      <VirtualProjectMastersBoard
        multiWorkspace={summary}
        nowMs={nowMs}
        isDark={false}
        selectedWorkspace="moneyflow"
        onSelectWorkspace={onSelect}
      />
    );

    expect(screen.getAllByRole('article')).toHaveLength(3);
    expect(screen.getByRole('article', { name: 'Virtual Project Master MONEYflow' })).toHaveAttribute('data-selected', 'true');
    expect(screen.getByRole('article', { name: 'Virtual Project Master MOBAflow' })).not.toHaveAttribute('data-selected');

    await user.click(screen.getByRole('button', { name: 'Focused on MONEYflow — show all projects' }));
    expect(onSelect).toHaveBeenCalledWith('all');
    await user.click(screen.getByRole('button', { name: 'Focus project AGENTSflow' }));
    expect(onSelect).toHaveBeenCalledWith('agentsflow');
  });

  it('keeps focus working with free-placement slots and shows empty sub-task hint on every card', async () => {
    const user = userEvent.setup();
    const onSelect = vi.fn();
    renderThemed(
      <VirtualProjectMastersBoard
        multiWorkspace={summary}
        nowMs={nowMs}
        isDark={false}
        selectedWorkspace="all"
        onSelectWorkspace={onSelect}
      />
    );

    expect(screen.getAllByText('No active sub-tasks')).toHaveLength(3);
    expect(screen.getAllByRole('group', { name: 'Tri-Family Iterative Round' })).toHaveLength(3);
    await user.click(screen.getByRole('button', { name: 'Focus project MOBAflow' }));
    expect(onSelect).toHaveBeenCalledWith('mobaflow');
  });

  it('documents per-project WIP limits in the glossary', () => {
    renderThemed(
      <GlossaryTooltip term="WIP">
        <span>WIP</span>
      </GlossaryTooltip>
    );
    const label = screen.getByText('WIP').parentElement!.getAttribute('aria-label')!;
    expect(label).toContain('MOBAflow: 3');
    expect(label).toContain('MONEYflow: 3');
    expect(label).toContain('AGENTSflow: 2');
  });
});

describe('legacy workspace aliases and dynamic custom scopes (AGENTSflow #69, #57)', () => {
  it('maps pre-rename workspace ids, accepts custom workspace ids, and rejects invalid scope strings', async () => {
    const { normalizeWorkspaceScope, canonicalWorkspaceId, scopeLabel, formatWorkspaceDisplayName } =
      await import('../components/shared/projectScope');
    expect(normalizeWorkspaceScope('mobadev')).toBe('agentsflow');
    expect(normalizeWorkspaceScope(' AiSwarmX ')).toBe('agentsflow');
    expect(normalizeWorkspaceScope('SentiX')).toBe('moneyflow');
    expect(normalizeWorkspaceScope('my-project')).toBe('my-project');
    expect(normalizeWorkspaceScope(' My-Project ')).toBe('my-project');
    expect(normalizeWorkspaceScope('analytics_hub_2')).toBe('analytics_hub_2');
    expect(normalizeWorkspaceScope('../etc')).toBeNull();
    expect(normalizeWorkspaceScope('-leading-dash')).toBeNull();
    expect(normalizeWorkspaceScope('bad/scope')).toBeNull();
    expect(normalizeWorkspaceScope('')).toBeNull();
    expect(canonicalWorkspaceId('sentix')).toBe('moneyflow');
    expect(canonicalWorkspaceId('custom-repo')).toBe('custom-repo');

    expect(scopeLabel('all')).toBe('All Projects');
    expect(scopeLabel('mobaflow')).toBe('MOBAflow');
    expect(scopeLabel('my-project')).toBe('my-project');
    expect(
      scopeLabel('my-project', [{ id: 'my-project', displayName: 'MyProject' }])
    ).toBe('MyProject');
    expect(formatWorkspaceDisplayName('sentix')).toBe('MONEYflow');
    expect(formatWorkspaceDisplayName('my-project')).toBe('my-project');
    expect(formatWorkspaceDisplayName('MyProject')).toBe('MyProject');
    expect(formatWorkspaceDisplayName('')).toBe('default');
  });

  it('restores a custom starter workspace id from localStorage on startup', async () => {
    window.localStorage.setItem('agentsflow-workspace', 'my-project');
    const fetchMock = vi.fn().mockRejectedValue(new Error('offline'));
    vi.stubGlobal('fetch', fetchMock);

    render(<App />);
    await screen.findByRole('alert');

    expect(fetchMock.mock.calls[0][0]).toBe('/api/snapshot?workspace=my-project');
  });

  it('restores a workspace stored under the legacy aiswarmx-workspace key', async () => {
    window.localStorage.removeItem('agentsflow-workspace');
    window.localStorage.setItem('aiswarmx-workspace', 'sentix');
    const fetchMock = vi.fn().mockRejectedValue(new Error('offline'));
    vi.stubGlobal('fetch', fetchMock);

    render(<App />);
    await screen.findByRole('alert');

    expect(fetchMock.mock.calls[0][0]).toBe('/api/snapshot?workspace=moneyflow');
  });
});
