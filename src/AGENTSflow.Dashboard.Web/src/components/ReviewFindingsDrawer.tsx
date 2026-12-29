import { useEffect, useId, useRef, useState, type RefObject } from 'react';
import { Badge, Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  ChevronDown16Regular,
  ChevronUp16Regular,
  ShieldCheckmark16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import { getStatusStyles, getToneStyles } from '../theme/mobaFluentTheme';
import type { IssueReviewFindingsSummary, ReviewFindingInfo } from '../types/dashboard';
import { ModelBadge, resolveModelVisual } from './RoleAndModelIcons';
import { StatusBadge } from './shared/StatusBadge';
import { ContextChip } from './shared/ContextChip';

const useStyles = makeStyles({
  badgeRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  modelChip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    padding: '2px 7px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: '16px'
  },
  drawer: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    padding: '10px 12px',
    marginTop: '4px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  filterBar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  findingList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  findingRow: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground2
  },
  findingMeta: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px'
  },
  findingSummary: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1,
    lineHeight: '18px',
    wordBreak: 'break-word'
  },
  sourceTag: {
    marginLeft: 'auto',
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3
  }
});

const SOL_TOKEN = /(?:^|[\s\-_/])sol(?:$|[\s\-_/0-9.])/i;

export function formatShortModelName(model: string): string {
  const lower = model.trim().toLowerCase();
  if (lower.includes('gpt-oss') || lower.includes('120b')) return 'OSS 120B';
  if (lower.includes('astra')) return 'GPT-6.3 Astra';
  if (SOL_TOKEN.test(lower)) return 'Sol';
  if (lower.includes('codex')) return 'Codex';
  if (lower.includes('opus')) return 'Opus';
  if (lower.includes('sonnet')) return 'Sonnet';
  if (lower.includes('haiku')) return 'Haiku';
  if (lower.includes('neon') || lower.includes('carbon') || lower.includes('argon')) return 'Neon';
  if (lower.includes('hydrogen')) return 'Hydrogen';
  return model.trim() || 'Model';
}

export function formatSeverityBreakdown(summary: IssueReviewFindingsSummary): string {
  const parts: string[] = [];
  if (summary.highCount > 0) parts.push(`${summary.highCount}H`);
  if (summary.mediumCount > 0) parts.push(`${summary.mediumCount}M`);
  if (summary.lowCount > 0) parts.push(`${summary.lowCount}L`);
  if (summary.nitCount > 0) parts.push(`${summary.nitCount}N`);
  return parts.join(' · ') || `${summary.totalCount}`;
}

function formatSourceLabel(source: string): string {
  switch (source.trim().toLowerCase()) {
    case 'swarmbus':
      return 'SwarmBus';
    case 'git-log':
      return 'Git Log';
    case 'review-ledger':
      return 'Review Ledger';
    default:
      return source;
  }
}

function SeverityPill({ severity, isDark }: { severity: string; isDark: boolean }) {
  const lower = severity.trim().toLowerCase();
  const label =
    lower === 'high' ? 'High' : lower === 'medium' ? 'Medium' : lower === 'low' ? 'Low' : 'Nit';
  const tone = lower === 'high' ? 'danger' : lower === 'medium' ? 'warn' : 'neutral';
  const toneStyles = getStatusStyles(tone, isDark);

  return (
    <span
      className="tabular"
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: 4,
        padding: '1px 7px',
        borderRadius: tokens.borderRadiusCircular,
        backgroundColor: toneStyles.bg,
        border: `1px solid ${toneStyles.border}`,
        color: toneStyles.fg,
        fontSize: tokens.fontSizeBase200,
        fontWeight: tokens.fontWeightSemibold,
        lineHeight: '18px'
      }}
    >
      {lower === 'high' && <Warning16Regular style={{ width: 12, height: 12 }} aria-hidden="true" />}
      {label}
    </span>
  );
}

function FindingStatusPill({ status }: { status: string }) {
  const isFixed = status.trim().toLowerCase() === 'fixed';
  return (
    <StatusBadge
      tone={isFixed ? 'ok' : 'warn'}
      size="small"
      icon={
        isFixed ? (
          <CheckmarkCircle16Regular style={{ width: 12, height: 12 }} />
        ) : (
          <Warning16Regular style={{ width: 12, height: 12 }} />
        )
      }
    >
      {isFixed ? 'Fixed' : 'Open'}
    </StatusBadge>
  );
}

export function ReviewFindingsBadgeStrip({
  summary,
  expanded,
  onToggle,
  drawerId,
  isDark,
  toggleButtonRef
}: {
  summary: IssueReviewFindingsSummary;
  expanded: boolean;
  onToggle: () => void;
  drawerId: string;
  isDark: boolean;
  toggleButtonRef?: RefObject<HTMLButtonElement | null>;
}) {
  const styles = useStyles();
  const breakdown = formatSeverityBreakdown(summary);
  const allFixed = summary.openCount === 0 && summary.fixedCount > 0;
  const statusLabel = allFixed
    ? 'Fixed'
    : summary.fixedCount > 0
      ? `${summary.openCount} Open · ${summary.fixedCount} Fixed`
      : `${summary.openCount} Open`;

  return (
    <div
      className={styles.badgeRow}
      role="group"
      aria-label={`Cross-family review findings for #${summary.issueNumber}`}
    >
      <ShieldCheckmark16Regular
        style={{ width: 14, height: 14, color: tokens.colorNeutralForeground2, flexShrink: 0 }}
        aria-hidden="true"
      />
      {summary.modelFamilies.map((model) => {
        const visual = resolveModelVisual(model);
        const toneStyles = getToneStyles(visual.tone, isDark);
        return (
          <span
            key={model}
            className={styles.modelChip}
            style={{
              backgroundColor: toneStyles.bg,
              border: `1px solid ${toneStyles.border}`,
              color: toneStyles.fg
            }}
            title={`Reviewed by ${model}`}
          >
            {visual.icon}
            <span>{formatShortModelName(model)}</span>
          </span>
        );
      })}
      <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
        {breakdown}
      </Badge>
      <StatusBadge tone={allFixed ? 'ok' : 'warn'} size="small" className="tabular">
        {statusLabel}
      </StatusBadge>
      <Button
        ref={toggleButtonRef}
        size="small"
        appearance="subtle"
        aria-expanded={expanded}
        aria-controls={expanded ? drawerId : undefined}
        aria-label={
          expanded
            ? `Hide findings (${summary.totalCount}) for ${summary.repo} #${summary.issueNumber}`
            : `Findings (${summary.totalCount}) for ${summary.repo} #${summary.issueNumber}`
        }
        onClick={onToggle}
        icon={expanded ? <ChevronUp16Regular /> : <ChevronDown16Regular />}
        iconPosition="after"
      >
        <span className="tabular">
          {expanded ? 'Hide findings' : `Findings (${summary.totalCount})`}
        </span>
      </Button>
    </div>
  );
}

export function ReviewFindingsDrawer({
  summary,
  drawerId,
  isDark,
  fallbackFocusRef
}: {
  summary: IssueReviewFindingsSummary;
  drawerId: string;
  isDark: boolean;
  fallbackFocusRef?: RefObject<HTMLButtonElement | null>;
}) {
  const styles = useStyles();
  const [selectedModel, setSelectedModel] = useState<string>('all');
  const filterBarRef = useRef<HTMLDivElement | null>(null);
  const allButtonRef = useRef<HTMLButtonElement | null>(null);
  const hadFilterFocusRef = useRef(false);
  const hasFilterBar = summary.modelFamilies.length > 1;
  const prevHasFilterBarRef = useRef(hasFilterBar);

  const hasSelectedModelFindings =
    selectedModel === 'all' ||
    summary.findings.some((f) => f.modelFamily.toLowerCase() === selectedModel.toLowerCase());
  const effectiveSelectedModel = hasSelectedModelFindings ? selectedModel : 'all';

  useEffect(() => {
    const handleOutsideFocus = (event: FocusEvent | PointerEvent) => {
      const target = event.target as Node | null;
      if (target && !filterBarRef.current?.contains(target)) {
        hadFilterFocusRef.current = false;
      }
    };
    document.addEventListener('focusin', handleOutsideFocus);
    document.addEventListener('pointerdown', handleOutsideFocus);
    return () => {
      document.removeEventListener('focusin', handleOutsideFocus);
      document.removeEventListener('pointerdown', handleOutsideFocus);
    };
  }, []);

  useEffect(() => {
    const filterBarDisappeared = prevHasFilterBarRef.current && !hasFilterBar;
    const filterLostSelection = selectedModel !== 'all' && !hasSelectedModelFindings;
    prevHasFilterBarRef.current = hasFilterBar;

    if (!filterBarDisappeared && !filterLostSelection) {
      return;
    }

    const shouldRestoreFocus =
      hadFilterFocusRef.current || Boolean(filterBarRef.current?.contains(document.activeElement));

    if (filterLostSelection || filterBarDisappeared) {
      setSelectedModel('all');
    }

    if (shouldRestoreFocus) {
      if (hasFilterBar && allButtonRef.current) {
        allButtonRef.current.focus();
      } else {
        hadFilterFocusRef.current = false;
        fallbackFocusRef?.current?.focus();
      }
    }
  }, [selectedModel, hasSelectedModelFindings, hasFilterBar, fallbackFocusRef]);

  const visibleFindings: ReviewFindingInfo[] =
    effectiveSelectedModel === 'all'
      ? summary.findings
      : summary.findings.filter(
          (f) => f.modelFamily.toLowerCase() === effectiveSelectedModel.toLowerCase()
        );

  return (
    <div id={drawerId} className={styles.drawer} role="region" aria-label={`Review findings for #${summary.issueNumber}`}>
      {summary.modelFamilies.length > 1 && (
        <div
          ref={filterBarRef}
          className={styles.filterBar}
          role="group"
          aria-label="Filter findings by AI model family"
          onFocusCapture={() => {
            hadFilterFocusRef.current = true;
          }}
        >
          <Button
            ref={allButtonRef}
            size="small"
            appearance={effectiveSelectedModel === 'all' ? 'primary' : 'subtle'}
            aria-pressed={effectiveSelectedModel === 'all'}
            onClick={() => setSelectedModel('all')}
          >
            <span className="tabular">All ({summary.totalCount})</span>
          </Button>
          {summary.modelFamilies.map((model) => {
            const count = summary.findings.filter(
              (f) => f.modelFamily.toLowerCase() === model.toLowerCase()
            ).length;
            const active = effectiveSelectedModel.toLowerCase() === model.toLowerCase();
            return (
              <Button
                key={model}
                size="small"
                appearance={active ? 'primary' : 'subtle'}
                aria-pressed={active}
                onClick={() => setSelectedModel(model)}
              >
                <span className="tabular">
                  {formatShortModelName(model)} ({count})
                </span>
              </Button>
            );
          })}
        </div>
      )}

      {visibleFindings.length === 0 ? (
        <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
          No findings for selected model filter.
        </Text>
      ) : (
        <ul className={styles.findingList}>
          {visibleFindings.map((finding) => (
            <li key={finding.id} className={styles.findingRow}>
              <div className={styles.findingMeta}>
                <ModelBadge model={finding.modelFamily} isDark={isDark} mono={false} />
                <SeverityPill severity={finding.severity} isDark={isDark} />
                <FindingStatusPill status={finding.status} />
                <ContextChip appearance="outline" size="small" className="tabular">
                  R{finding.round}
                </ContextChip>
                <Badge appearance="tint" color="subtle" shape="rounded" size="small">
                  {finding.category}
                </Badge>
                <span className={styles.sourceTag}>{formatSourceLabel(finding.source)}</span>
              </div>
              <Text className={styles.findingSummary}>{finding.summary}</Text>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function IssueReviewFindingsBlock({
  summary,
  isDark,
  defaultExpanded = false
}: {
  summary?: IssueReviewFindingsSummary | null;
  isDark: boolean;
  defaultExpanded?: boolean;
}) {
  const [expanded, setExpanded] = useState(defaultExpanded);
  const drawerId = useId();
  const toggleButtonRef = useRef<HTMLButtonElement | null>(null);

  if (!summary || summary.totalCount === 0) {
    return null;
  }

  return (
    <div>
      <ReviewFindingsBadgeStrip
        summary={summary}
        expanded={expanded}
        onToggle={() => setExpanded((prev) => !prev)}
        drawerId={drawerId}
        isDark={isDark}
        toggleButtonRef={toggleButtonRef}
      />
      {expanded && (
        <ReviewFindingsDrawer
          summary={summary}
          drawerId={drawerId}
          isDark={isDark}
          fallbackFocusRef={toggleButtonRef}
        />
      )}
    </div>
  );
}
