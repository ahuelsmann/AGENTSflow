import { Link, Text, makeStyles, tokens } from '@fluentui/react-components';
import { Warning16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { SourceHealth, WorkflowRunInfo } from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';
import { findStoppedRuns } from './stoppedRuns';

const MAX_VISIBLE_RUNS = 5;

const useStyles = makeStyles({
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    margin: 0,
    padding: 0,
    listStyleType: 'none'
  },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px',
    fontSize: tokens.fontSizeBase200
  },
  branch: {
    color: tokens.colorNeutralForeground2,
    overflowWrap: 'anywhere'
  },
  note: {
    color: tokens.colorNeutralForeground2
  }
});

/** Keeps CI runs visible that ended without success, until a newer run on the same branch replaces them. */
export function LiveStoppedRuns({
  runs,
  source,
  nowMs
}: {
  runs?: readonly WorkflowRunInfo[] | null;
  source?: SourceHealth | null;
  nowMs: number;
}) {
  const styles = useStyles();
  const stopped = findStoppedRuns(runs);
  const unavailable = !source || source.status === 'unavailable';
  const outdated = !unavailable && (source.status === 'degraded' || Boolean(source.fromCache));

  if (stopped.length === 0 && !unavailable && !outdated) {
    return null;
  }

  const hiddenCount = stopped.length - MAX_VISIBLE_RUNS;
  return (
    <section className={styles.panel} aria-label="Stopped CI runs">
      {stopped.length > 0 && (
        <ul className={styles.list}>
          {stopped.slice(0, MAX_VISIBLE_RUNS).map(({ run, outcome, tone }) => {
            const label = `${run.workflowName} ${outcome}`;
            return (
              <li key={`${run.repository}-${run.databaseId}`} className={styles.row}>
                <Warning16Regular aria-hidden="true" />
                <ContextChip size="small" appearance="tint">
                  {run.projectDisplayName ?? run.repository.split('/').pop() ?? run.repository}
                </ContextChip>
                <StatusBadge tone={tone} size="small">
                  {label}
                </StatusBadge>
                <span className={styles.branch}>{run.headBranch || 'unknown branch'}</span>
                <span className="tabular" title={formatAbsoluteEn(run.updatedAtUtc)}>
                  {formatRelativeTimeEn(run.updatedAtUtc, nowMs)}
                </span>
                {isSafeHttpUrl(run.url) && (
                  <Link
                    href={run.url}
                    target="_blank"
                    rel="noreferrer"
                    aria-label={`Open run: ${label}, ${run.headBranch || 'unknown branch'}`}
                  >
                    Open run
                  </Link>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {stopped.length > 0 && (
        <Text size={200} className={styles.note}>
          {hiddenCount > 0 && `and ${hiddenCount} more. `}
          Based on the 5 newest runs per project.
        </Text>
      )}
      {(unavailable || outdated) && (
        <Text size={200} className={styles.note}>
          {unavailable
            ? 'CI results could not be loaded, so stopped runs may be missing here.'
            : 'CI results may be out of date.'}
        </Text>
      )}
    </section>
  );
}
