import { Badge } from '@fluentui/react-components';
import type { BuildFreshnessInfo } from '../../types/dashboard';

export interface BuildFreshnessBadgeProps {
  buildFreshness?: BuildFreshnessInfo | null;
  size?: 'small' | 'medium';
}

export function BuildFreshnessBadge({ buildFreshness, size = 'medium' }: BuildFreshnessBadgeProps) {
  if (!buildFreshness) {
    return null;
  }

  const sha = buildFreshness.buildCommitShort;
  const prefix = sha ? `${sha} · ` : '';
  let text: string;
  let ariaLabel: string;
  let title: string;
  let color: 'success' | 'warning' | 'informative' | 'subtle';
  let appearance: 'tint' | 'outline';

  if (buildFreshness.status === 'up_to_date') {
    text = `${prefix}matches fetched main`;
    ariaLabel = `Build ${sha ?? 'commit'} matches last fetched AGENTSflow/main`;
    title = `Running build ${sha ?? ''} matches last fetched AGENTSflow/main${buildFreshness.mainCommitShort ? ` (${buildFreshness.mainCommitShort})` : ''} (offline check)`;
    color = 'success';
    appearance = 'tint';
  } else if (buildFreshness.status === 'behind') {
    const count = buildFreshness.commitsBehind ?? 1;
    const unit = count === 1 ? 'commit' : 'commits';
    text = `${prefix}${count} behind main`;
    ariaLabel = `Newer version on AGENTSflow/main (${count} ${unit}) — update checkout, rebuild, and restart dashboard`;
    title = `Newer version on AGENTSflow/main (${count} ${unit}${buildFreshness.mainCommitShort ? `, main ${buildFreshness.mainCommitShort}` : ''}) — update checkout, rebuild, and restart dashboard`;
    color = 'warning';
    appearance = 'tint';
  } else if (buildFreshness.status === 'ahead') {
    text = `${prefix}local build`;
    ariaLabel = `Running local build ${sha ?? ''} ahead of AGENTSflow/main`;
    title = `Running local build ${sha ?? ''}${buildFreshness.mainCommitShort ? ` (AGENTSflow/main at ${buildFreshness.mainCommitShort})` : ''}`;
    color = 'informative';
    appearance = 'outline';
  } else {
    text = `${prefix}build unknown`;
    ariaLabel = `Build freshness against AGENTSflow/main is unknown`;
    title = `Unable to verify running build${sha ? ` (${sha})` : ''} against AGENTSflow/main`;
    color = 'subtle';
    appearance = 'outline';
  }

  return (
    <span title={title}>
      <Badge
        appearance={appearance}
        color={color}
        shape="rounded"
        size={size}
        className="mono"
        aria-hidden="true"
      >
        {text}
      </Badge>
      <span className="sr-only">{ariaLabel}</span>
    </span>
  );
}
