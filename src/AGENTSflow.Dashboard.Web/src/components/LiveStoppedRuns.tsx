import { useId } from 'react';
import { Link, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { Open16Regular, Warning16Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../api/dashboardClient';
import type { SourceHealth, WorkflowRunInfo } from '../types/dashboard';
import { isSafeHttpUrl } from './PipelineBadgesAndPills';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';
import { findStoppedRuns } from './stoppedRuns';

const useStyles = makeStyles({
  panel: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2
  },
  standalone: {
    padding: '12px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  heading: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  list: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    margin: 0,
    padding: 0,
    listStyleType: 'none'
  },
  row: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: '6px',
    rowGap: '2px',
    fontSize: tokens.fontSizeBase200
  },
  branch: {
    color: tokens.colorNeutralForeground2,
    overflowWrap: 'anywhere'
  },
  workflow: {
    overflowWrap: 'anywhere'
  },
  link: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px'
  },
  note: {
    color: tokens.colorNeutralForeground2
  }
});

/** Keeps CI runs visible that ended without success, until a newer run on the same branch replaces them. */
export function LiveStoppedRuns({
  runs,
  source,
  nowMs,
  standalone = false
}: {
  runs?: readonly WorkflowRunInfo[] | null;
  source?: SourceHealth | null;
  nowMs: number;
  /** Draws its own frame where no card surrounds the section. */
  standalone?: boolean;
}) {
  const styles = useStyles();
  const headingId = useId();
  const Heading = standalone ? 'h2' : 'h3';
  const stopped = findStoppedRuns(runs);
  const unavailable = !source || source.status === 'unavailable';
  const outdated = !unavailable && (source.status === 'degraded' || Boolean(source.fromCache));

  if (stopped.length === 0 && !unavailable && !outdated) {
    return null;
  }

  return (
    <section
      className={mergeClasses(styles.panel, standalone && styles.standalone)}
      aria-labelledby={headingId}
    >
      <Heading id={headingId} className={styles.heading}>
        Stopped automated checks
      </Heading>
      {stopped.length > 0 && (
        <ul className={styles.list}>
          {stopped.map(({ run, outcome, tone }) => {
            const project = run.projectDisplayName ?? run.repository.split('/').pop() ?? run.repository;
            const branch = run.headBranch ? `branch ${run.headBranch}` : 'unknown branch';
            return (
              <li key={`${run.repository}-${run.databaseId}`} className={styles.row}>
                <Warning16Regular aria-hidden="true" />
                <ContextChip size="small" appearance="tint">
                  {project}
                </ContextChip>
                <span className={styles.workflow}>{run.workflowName}</span>{' '}
                <StatusBadge tone={tone} size="small">
                  {outcome}
                </StatusBadge>
                <span className={styles.branch}>{branch}</span>
                <span className="tabular" title={formatAbsoluteEn(run.updatedAtUtc)}>
                  {formatRelativeTimeEn(run.updatedAtUtc, nowMs)}
                </span>
                {isSafeHttpUrl(run.url) && (
                  <Link
                    href={run.url}
                    target="_blank"
                    rel="noreferrer"
                    className={styles.link}
                    aria-label={`View details: ${project}, ${run.workflowName} ${outcome}, ${branch} (opens in a new tab)`}
                  >
                    View details
                    <Open16Regular aria-hidden="true" />
                  </Link>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {stopped.length > 0 && (
        <Text size={200} className={styles.note}>
          Covers only the 5 newest check runs per project.
        </Text>
      )}
      {(unavailable || outdated) && (
        <Text size={200} className={styles.note}>
          {unavailable
            ? 'Check results could not be loaded, so stopped checks may be missing here.'
            : 'Some check results may be missing or out of date.'}
        </Text>
      )}
    </section>
  );
}
