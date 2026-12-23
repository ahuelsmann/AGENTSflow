import type { StatusKey } from '../theme/mobaFluentTheme';
import type { WorkflowRunInfo } from '../types/dashboard';

export interface StoppedRun {
  run: WorkflowRunInfo;
  /** Plain words that follow the workflow name, e.g. "Quality failed". */
  outcome: string;
  tone: StatusKey;
}

const RUNNING_STATUSES = new Set(['in_progress', 'queued', 'waiting', 'requested', 'pending']);
const FINE_CONCLUSIONS = new Set(['success', 'skipped', 'neutral']);

const OUTCOMES = new Map<string, Pick<StoppedRun, 'outcome' | 'tone'>>([
  ['failure', { outcome: 'failed', tone: 'danger' }],
  ['startup_failure', { outcome: 'could not start', tone: 'danger' }],
  ['timed_out', { outcome: 'hit its time limit', tone: 'danger' }],
  // GitHub also reports a job that hits its time limit as cancelled; the loaded data cannot tell.
  ['cancelled', { outcome: 'was cancelled, see run for the reason', tone: 'warn' }],
  ['action_required', { outcome: 'is waiting for an approval', tone: 'warn' }]
]);
const UNKNOWN_OUTCOME: Pick<StoppedRun, 'outcome' | 'tone'> = {
  outcome: 'ended with an unknown result',
  tone: 'warn'
};
const UNKNOWN_STATE: Pick<StoppedRun, 'outcome' | 'tone'> = {
  outcome: 'is in an unknown state',
  tone: 'warn'
};

function normalize(value: string | null | undefined): string {
  return (value ?? '').trim().toLowerCase();
}

export function isRunningWorkflow(run: WorkflowRunInfo): boolean {
  return RUNNING_STATUSES.has(normalize(run.status));
}

/** Without a known workflow and branch, a run is only ever compared with itself. */
function groupKey(run: WorkflowRunInfo): string {
  // Branch names are case-sensitive, repository names are not.
  const repository = normalize(run.repository);
  return run.workflowId && run.headBranch
    ? JSON.stringify([repository, 'workflow', run.workflowId, run.headBranch])
    : JSON.stringify([repository, 'run', run.databaseId]);
}

function endedWell(run: WorkflowRunInfo): boolean {
  return normalize(run.status) === 'completed' && FINE_CONCLUSIONS.has(normalize(run.conclusion));
}

function describe(run: WorkflowRunInfo): Pick<StoppedRun, 'outcome' | 'tone'> {
  if (normalize(run.status) !== 'completed') {
    return UNKNOWN_STATE;
  }
  return OUTCOMES.get(normalize(run.conclusion)) ?? UNKNOWN_OUTCOME;
}

function isNewer(candidate: WorkflowRunInfo, current: WorkflowRunInfo): boolean {
  if (candidate.databaseId === current.databaseId) {
    // A rerun keeps its run id and creation time; only the update time moves on.
    return (Date.parse(candidate.updatedAtUtc) || 0) > (Date.parse(current.updatedAtUtc) || 0);
  }
  const difference =
    (Date.parse(candidate.createdAtUtc) || 0) - (Date.parse(current.createdAtUtc) || 0);
  return difference === 0 ? candidate.databaseId > current.databaseId : difference > 0;
}

/**
 * Runs that ended without success and have no newer run of the same workflow on the same branch.
 * An unknown result is reported as unknown, never treated as success.
 */
export function findStoppedRuns(runs: readonly WorkflowRunInfo[] | null | undefined): StoppedRun[] {
  const newestByBranch = new Map<string, WorkflowRunInfo>();
  for (const run of runs ?? []) {
    const key = groupKey(run);
    const current = newestByBranch.get(key);
    if (!current || isNewer(run, current)) {
      newestByBranch.set(key, run);
    }
  }

  return [...newestByBranch.values()]
    .filter((run) => !isRunningWorkflow(run) && !endedWell(run))
    .map((run) => ({ run, ...describe(run) }))
    .sort((a, b) => (Date.parse(b.run.updatedAtUtc) || 0) - (Date.parse(a.run.updatedAtUtc) || 0));
}
