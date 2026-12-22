import { useState } from 'react';
import { Badge } from '@fluentui/react-components';
import { formatRelativeTimeEn } from '../../api/dashboardClient';
import type { BuildFreshnessInfo } from '../../types/dashboard';

export interface BuildFreshnessBadgeProps {
  buildFreshness?: BuildFreshnessInfo | null;
  nowMs?: number;
  size?: 'small' | 'medium';
}

export function BuildFreshnessBadge({ buildFreshness, nowMs, size = 'medium' }: BuildFreshnessBadgeProps) {
  const [fallbackNowMs] = useState(() => Date.now());
  const effectiveNowMs = nowMs ?? fallbackNowMs;
  const resolved: BuildFreshnessInfo = buildFreshness ?? { status: 'unknown' };
  const sha = resolved.buildCommitShort;
  // The comparison is offline: it is only as current as the last fetch of main, so that age is what counts.
  const lastFetch = resolved.mainFetchedAtUtc
    ? `checked ${formatRelativeTimeEn(resolved.mainFetchedAtUtc, effectiveNowMs)}`
    : 'last check unknown';
  const buildDetail = `Running build ${sha ?? 'unknown'}, main ${resolved.mainCommitShort ?? 'unknown'}, ${lastFetch}.`;
  let text: string;
  let ariaLabel: string;
  let title: string;
  let color: 'success' | 'warning' | 'informative' | 'subtle';
  let appearance: 'tint' | 'outline';

  if (resolved.status === 'up_to_date') {
    text = `Up to date (${lastFetch})`;
    ariaLabel = `Dashboard is up to date, ${lastFetch}`;
    title = `This dashboard runs the latest known version. ${buildDetail}`;
    color = 'success';
    appearance = 'tint';
  } else if (resolved.status === 'behind') {
    const count = resolved.commitsBehind ?? 0;
    const changes = count > 0 ? ` (${count} ${count === 1 ? 'change' : 'changes'})` : '';
    text = 'Update available, restart needed';
    ariaLabel = `Update available${changes}. Update, rebuild and restart the dashboard.`;
    title = `A newer dashboard version is available${changes}. Update, rebuild and restart the dashboard. ${buildDetail}`;
    color = 'warning';
    appearance = 'tint';
  } else if (resolved.status === 'ahead') {
    text = 'Local build';
    ariaLabel = 'Local build with changes that are not on main yet';
    title = `This dashboard contains changes that are not on main yet. ${buildDetail}`;
    color = 'informative';
    appearance = 'outline';
  } else {
    text = 'Version check not possible';
    ariaLabel = 'Version check not possible. It is unknown whether an update is available.';
    title = `It is unknown whether an update is available. ${buildDetail}`;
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
        aria-hidden="true"
      >
        {text}
      </Badge>
      <span className="sr-only">{ariaLabel}</span>
    </span>
  );
}
