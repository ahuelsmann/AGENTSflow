import { Text, makeStyles, tokens } from '@fluentui/react-components';
import { ShieldCheckmark16Regular } from '@fluentui/react-icons';
import { getToneStyles } from '../theme/mobaFluentTheme';
import type { MultiModelCatchSummary } from '../types/dashboard';
import { resolveModelVisual } from './RoleAndModelIcons';
import { StatusBadge } from './shared/StatusBadge';

const useStyles = makeStyles({
  strip: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  leftGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px'
  },
  modelsGroup: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  modelCatchChip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '5px',
    padding: '2px 8px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: '18px'
  }
});

export function MultiModelReviewSummaryStrip({
  summary,
  isDark
}: {
  summary?: MultiModelCatchSummary | null;
  isDark: boolean;
}) {
  const styles = useStyles();

  if (!summary || summary.totalFindings === 0) {
    return null;
  }

  return (
    <div
      className={styles.strip}
      role="region"
      aria-label="Multi-Model Review Value"
    >
      <div className={styles.leftGroup}>
        <ShieldCheckmark16Regular
          style={{ width: 16, height: 16, color: tokens.colorNeutralForeground2, flexShrink: 0 }}
          aria-hidden="true"
        />
        <Text size={200} weight="semibold">
          Multi-Model Review Value
        </Text>
        <StatusBadge tone={summary.openCount === 0 ? 'ok' : 'neutral'} size="small" className="tabular">
          {summary.totalFindings} findings across {summary.reviewedIssueCount}{' '}
          {summary.reviewedIssueCount === 1 ? 'issue' : 'issues'} · {summary.fixedCount} fixed
        </StatusBadge>
      </div>

      <div className={styles.modelsGroup}>
        {summary.byModel.map((entry) => {
          const visual = resolveModelVisual(entry.modelFamily);
          const toneStyles = getToneStyles(visual.tone, isDark);
          const sevParts: string[] = [];
          if (entry.highCount > 0) sevParts.push(`${entry.highCount}H`);
          if (entry.mediumCount > 0) sevParts.push(`${entry.mediumCount}M`);
          if (entry.lowCount > 0) sevParts.push(`${entry.lowCount}L`);
          if (entry.nitCount > 0) sevParts.push(`${entry.nitCount}N`);
          const detail = sevParts.length > 0 ? ` (${sevParts.join('/')})` : '';

          return (
            <span
              key={entry.modelFamily}
              className={`${styles.modelCatchChip} tabular`}
              style={{
                backgroundColor: toneStyles.bg,
                border: `1px solid ${toneStyles.border}`,
                color: toneStyles.fg
              }}
              title={`${entry.modelFamily}: ${entry.totalFindings} findings across ${entry.issuesReviewed} issue(s) (${entry.fixedCount} fixed)`}
            >
              {visual.icon}
              <span>
                {entry.modelFamily}: {entry.totalFindings}
                {detail}
              </span>
            </span>
          );
        })}
      </div>
    </div>
  );
}
