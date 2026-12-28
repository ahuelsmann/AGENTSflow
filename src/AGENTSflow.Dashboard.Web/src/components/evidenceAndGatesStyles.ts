import { makeStyles, tokens } from '@fluentui/react-components';
import type { StatusKey } from '../theme/mobaFluentTheme';
import type {
  EvidenceManifestEntryInfo,
  EvidenceResponse,
  EvidenceValidationDiagnosticInfo
} from '../types/dashboard';

export const PASSING_RUBRIC_THRESHOLD = 4;

export const KNOWN_EVIDENCE_DOMAINS = [
  'desktop',
  'fintech',
  'backend',
  'gamedev',
  'general'
] as const;

export const useEvidenceAndGatesStyles = makeStyles({
  card: {
    gridColumn: '1 / -1',
    padding: '14px 16px',
    gap: '12px',
    scrollMarginTop: '96px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  titleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  summaryPills: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  filterRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    flexWrap: 'wrap'
  },
  list: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '10px'
  },
  entryCard: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    padding: '12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  entryHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  metaGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  sectionLabel: {
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    color: tokens.colorNeutralForeground3
  },
  rubricSection: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  rubricGrid: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: '6px'
  },
  rubricPill: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    padding: '3px 8px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase200,
    border: '1px solid transparent'
  },
  telemetryStrip: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    '@media (max-width: 767px)': {
      gap: '6px',
      padding: '8px'
    }
  },
  metricItem: {
    display: 'inline-flex',
    alignItems: 'baseline',
    gap: '4px',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  metricValue: {
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  findingsList: {
    listStyle: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  findingItem: {
    display: 'flex',
    alignItems: 'flex-start',
    gap: '8px',
    flexWrap: 'wrap',
    padding: '6px 10px',
    borderRadius: tokens.borderRadiusMedium,
    border: '1px solid transparent',
    fontSize: tokens.fontSizeBase200
  },
  findingMessage: {
    flex: '1 1 200px',
    minWidth: 0,
    overflowWrap: 'anywhere'
  },
  emptyState: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    gap: '6px',
    padding: '20px 12px',
    textAlign: 'center',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground2
  }
});

export function isValidEvidenceResponse(value: unknown): value is EvidenceResponse {
  return (
    typeof value === 'object' &&
    value !== null &&
    Array.isArray((value as EvidenceResponse).manifests)
  );
}

export function resolveEvidenceVerdict(
  entry: EvidenceManifestEntryInfo
): 'PASS' | 'FAIL' | 'PENDING' {
  const raw = (entry.validation?.effectiveVerdict || entry.manifest?.verdict || 'FAIL')
    .trim()
    .toUpperCase();
  if (raw === 'PASS') return 'PASS';
  if (raw === 'PENDING') return 'PENDING';
  return 'FAIL';
}

export function resolveVerdictTone(verdict: 'PASS' | 'FAIL' | 'PENDING'): StatusKey {
  if (verdict === 'PASS') return 'ok';
  if (verdict === 'PENDING') return 'warn';
  return 'danger';
}

export function formatShortCommitSha(sha: string | null | undefined): string {
  if (!sha || !sha.trim()) return 'unknown';
  return sha.trim().slice(0, 7);
}

export function formatEvidenceMetric(value: number): string {
  if (!Number.isFinite(value)) return '0';
  return Number.isInteger(value) ? String(value) : value.toFixed(1);
}

export function formatEvidenceDomain(domain: string | null | undefined): string {
  if (!domain || !domain.trim()) return 'unknown';
  return domain.trim().toLowerCase();
}

export function resolveDiagnosticTone(diag: EvidenceValidationDiagnosticInfo): StatusKey {
  return diag.severity.trim().toLowerCase() === 'warning' ? 'warn' : 'danger';
}
