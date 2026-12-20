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
  const prefix = sha ? `${sha} · ` : '';
  const fetchedAge = resolved.mainFetchedAtUtc
    ? `fetched ${formatRelativeTimeEn(resolved.mainFetchedAtUtc, effectiveNowMs)}`
    : resolved.checkedAtUtc
      ? `checked ${formatRelativeTimeEn(resolved.checkedAtUtc, effectiveNowMs)}`
      : null;
  const ageSuffix = fetchedAge ? ` · ${fetchedAge}` : '';
  let text: string;
  let ariaLabel: string;
  let title: string;
  let color: 'success' | 'warning' | 'informative' | 'subtle';
  let appearance: 'tint' | 'outline';

  if (resolved.status === 'up_to_date') {
    text = `${prefix}matches fetched main`;
    ariaLabel = `Build ${sha ?? 'commit'} matches last fetched AGENTSflow/main`;
    title = `Running build ${sha ?? ''} matches last fetched AGENTSflow/main${resolved.mainCommitShort ? ` (${resolved.mainCommitShort})` : ''}${ageSuffix} (offline check)`;
    color = 'success';
    appearance = 'tint';
  } else if (resolved.status === 'behind') {
    const hasCount = typeof resolved.commitsBehind === 'number' && resolved.commitsBehind > 0;
    if (hasCount) {
      const count = resolved.commitsBehind!;
      const unit = count === 1 ? 'commit' : 'commits';
      text = `${prefix}${count} behind main`;
      ariaLabel = `Newer version on AGENTSflow/main (${count} ${unit}) — update checkout, rebuild, and restart dashboard`;
      title = `Newer version on AGENTSflow/main (${count} ${unit}${resolved.mainCommitShort ? `, main ${resolved.mainCommitShort}` : ''}${ageSuffix}) — update checkout, rebuild, and restart dashboard`;
    } else {
      text = `${prefix}behind main`;
      ariaLabel = 'Newer version on AGENTSflow/main — update checkout, rebuild, and restart dashboard';
      title = `Newer version on AGENTSflow/main${resolved.mainCommitShort ? ` (main ${resolved.mainCommitShort})` : ''}${ageSuffix} — update checkout, rebuild, and restart dashboard`;
    }
    color = 'warning';
    appearance = 'tint';
  } else if (resolved.status === 'ahead') {
    text = `${prefix}local build`;
    ariaLabel = `Running local build ${sha ?? ''} ahead of AGENTSflow/main`;
    title = `Running local build ${sha ?? ''}${resolved.mainCommitShort ? ` (AGENTSflow/main at ${resolved.mainCommitShort})` : ''}${ageSuffix}`;
    color = 'informative';
    appearance = 'outline';
  } else {
    text = `${prefix}build unknown`;
    ariaLabel = 'Build freshness against AGENTSflow/main is unknown';
    title = `Unable to verify running build${sha ? ` (${sha})` : ''} against AGENTSflow/main${ageSuffix}`;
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
