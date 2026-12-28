import { useEffect, useMemo, useState } from 'react';
import { Button, Card, Text, tokens } from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  Clock16Regular,
  DismissCircle16Regular,
  ShieldTask16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import { fetchEvidence } from '../api/dashboardClient';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import type { EvidenceResponse } from '../types/dashboard';
import {
  KNOWN_EVIDENCE_DOMAINS,
  PASSING_RUBRIC_THRESHOLD,
  formatEvidenceDomain,
  formatEvidenceMetric,
  formatShortCommitSha,
  isValidEvidenceResponse,
  resolveDiagnosticTone,
  resolveEvidenceVerdict,
  resolveVerdictTone,
  useEvidenceAndGatesStyles
} from './evidenceAndGatesStyles';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

export interface EvidenceAndGatesCardProps {
  workspace?: string | null;
  isDark: boolean;
  refreshSignal?: number;
  initialData?: EvidenceResponse | null;
  skipFetch?: boolean;
}

function resolveVerdictIcon(verdict: 'PASS' | 'FAIL' | 'PENDING') {
  if (verdict === 'PASS') return <CheckmarkCircle16Regular aria-hidden="true" />;
  if (verdict === 'PENDING') return <Clock16Regular aria-hidden="true" />;
  return <DismissCircle16Regular aria-hidden="true" />;
}

export function EvidenceAndGatesCard({
  workspace,
  isDark,
  refreshSignal = 0,
  initialData = null,
  skipFetch = false
}: EvidenceAndGatesCardProps) {
  const styles = useEvidenceAndGatesStyles();
  const [data, setData] = useState<EvidenceResponse | null>(initialData);
  const [loading, setLoading] = useState<boolean>(!skipFetch && initialData === null);
  const [loadFailed, setLoadFailed] = useState<boolean>(false);
  const [domainFilter, setDomainFilter] = useState<string>('all');

  useEffect(() => {
    if (initialData !== null) {
      setData(initialData);
      setLoading(false);
      setLoadFailed(false);
    }
  }, [initialData]);

  useEffect(() => {
    if (skipFetch) return undefined;

    const controller = new AbortController();
    setLoading(true);
    setLoadFailed(false);

    fetchEvidence(workspace, null, controller.signal)
      .then((response) => {
        if (controller.signal.aborted) return;
        setData(isValidEvidenceResponse(response) ? response : null);
        setLoading(false);
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted) return;
        if (error instanceof DOMException && error.name === 'AbortError') return;
        setData(null);
        setLoadFailed(true);
        setLoading(false);
      });

    return () => controller.abort();
  }, [workspace, refreshSignal, skipFetch]);

  const manifests = useMemo(() => data?.manifests ?? [], [data]);

  const availableDomains = useMemo(() => {
    const present = new Set<string>();
    for (const entry of manifests) {
      const domain = entry.manifest?.domain?.trim().toLowerCase();
      if (domain) present.add(domain);
    }
    const ordered: string[] = KNOWN_EVIDENCE_DOMAINS.filter((d) => present.has(d));
    for (const d of present) {
      if (!ordered.includes(d)) ordered.push(d);
    }
    return ordered;
  }, [manifests]);

  const effectiveDomainFilter =
    domainFilter !== 'all' && !availableDomains.includes(domainFilter) ? 'all' : domainFilter;

  const filteredManifests = useMemo(() => {
    if (effectiveDomainFilter === 'all') return manifests;
    return manifests.filter(
      (entry) => entry.manifest?.domain?.trim().toLowerCase() === effectiveDomainFilter
    );
  }, [manifests, effectiveDomainFilter]);

  const passedCount = data?.passedCount ?? 0;
  const failedCount = data?.failedCount ?? 0;
  const pendingCount = data?.pendingCount ?? 0;

  const okStyles = getStatusStyles('ok', isDark);
  const dangerStyles = getStatusStyles('danger', isDark);
  const warnStyles = getStatusStyles('warn', isDark);

  return (
    <Card
      id="section-evidence"
      tabIndex={-1}
      className={styles.card}
      appearance="filled"
      aria-label="Evidence and Gates"
    >
      <div className={styles.header}>
        <div className={styles.titleGroup}>
          <ShieldTask16Regular aria-hidden="true" />
          <h2 className={styles.title}>Evidence &amp; Gates</h2>
          <ContextChip size="small" appearance="outline">
            Read-Only
          </ContextChip>
        </div>

        <div className={styles.summaryPills}>
          <StatusBadge tone="ok" size="small">
            <span className="tabular">{passedCount} PASS</span>
          </StatusBadge>
          <StatusBadge tone={failedCount > 0 ? 'danger' : 'neutral'} size="small">
            <span className="tabular">{failedCount} FAIL</span>
          </StatusBadge>
          <StatusBadge tone={pendingCount > 0 ? 'warn' : 'neutral'} size="small">
            <span className="tabular">{pendingCount} PENDING</span>
          </StatusBadge>
        </div>
      </div>

      {availableDomains.length > 1 && (
        <div className={styles.filterRow} role="group" aria-label="Filter evidence by domain">
          <Button
            size="small"
            appearance={effectiveDomainFilter === 'all' ? 'primary' : 'subtle'}
            aria-pressed={effectiveDomainFilter === 'all'}
            onClick={() => setDomainFilter('all')}
          >
            <span className="tabular">All ({manifests.length})</span>
          </Button>
          {availableDomains.map((domain) => {
            const count = manifests.filter(
              (entry) => entry.manifest?.domain?.trim().toLowerCase() === domain
            ).length;
            const selected = effectiveDomainFilter === domain;
            return (
              <Button
                key={domain}
                size="small"
                appearance={selected ? 'primary' : 'subtle'}
                aria-pressed={selected}
                onClick={() => setDomainFilter(domain)}
              >
                <span className="tabular">
                  {domain} ({count})
                </span>
              </Button>
            );
          })}
        </div>
      )}

      {loading && manifests.length === 0 ? (
        <div className={styles.emptyState} role="status" aria-live="polite">
          <Text size={200}>Loading verification evidence manifests...</Text>
        </div>
      ) : filteredManifests.length === 0 ? (
        <div className={styles.emptyState}>
          <CheckmarkCircle16Regular style={{ width: 20, height: 20 }} aria-hidden="true" />
          <Text weight="semibold">
            {loadFailed
              ? 'Verification evidence is currently unavailable'
              : 'No verification evidence manifests found'}
          </Text>
          <Text size={200}>
            Commit-linked evidence manifests under .agentsflow/evidence/*.json will appear here
            automatically.
          </Text>
        </div>
      ) : (
        <ul className={styles.list} aria-label="Verification evidence manifests">
          {filteredManifests.map((entry) => {
            const verdict = resolveEvidenceVerdict(entry);
            const verdictTone = resolveVerdictTone(verdict);
            const manifest = entry.manifest;
            const rubricEntries = manifest?.rubricScores
              ? Object.entries(manifest.rubricScores).sort(([a], [b]) => a.localeCompare(b))
              : [];
            const telemetry = manifest?.telemetry ?? null;
            const diagnostics = entry.validation?.diagnostics ?? [];
            const displayWorkspace = manifest?.workspaceId || entry.workspaceId;
            const shortSha = formatShortCommitSha(manifest?.commitSha);

            return (
              <li
                key={`${entry.workspaceId}::${entry.fileName}`}
                className={styles.entryCard}
                data-testid={`evidence-entry-${entry.fileName}`}
              >
                <div className={styles.entryHeader}>
                  <div className={styles.metaGroup}>
                    <StatusBadge
                      tone={verdictTone}
                      size="small"
                      icon={resolveVerdictIcon(verdict)}
                    >
                      {verdict}
                    </StatusBadge>
                    <ContextChip size="small" appearance="tint">
                      {formatEvidenceDomain(manifest?.domain)}
                    </ContextChip>
                    {manifest?.commitSha && (
                      <ContextChip
                        size="small"
                        appearance="outline"
                        mono
                        title={`Commit ${manifest.commitSha}`}
                      >
                        {shortSha}
                      </ContextChip>
                    )}
                    {manifest?.issueNumber != null && (
                      <ContextChip size="small" appearance="outline" mono>
                        #{manifest.issueNumber}
                      </ContextChip>
                    )}
                    <ContextChip size="small" appearance="outline">
                      {displayWorkspace}
                    </ContextChip>
                    {manifest?.reviewerFamily && (
                      <ContextChip size="small" appearance="outline">
                        Reviewer: {manifest.reviewerFamily}
                      </ContextChip>
                    )}
                  </div>

                  <Text
                    size={200}
                    className="mono"
                    style={{ color: tokens.colorNeutralForeground3 }}
                  >
                    {entry.fileName}
                  </Text>
                </div>

                {rubricEntries.length > 0 && (
                  <div className={styles.rubricSection}>
                    <span className={styles.sectionLabel}>Rubric Scores (1–5)</span>
                    <div className={styles.rubricGrid} role="list" aria-label="Rubric scores">
                      {rubricEntries.map(([axis, score]) => {
                        const isBlocking = score < PASSING_RUBRIC_THRESHOLD;
                        const toneStyle = isBlocking ? dangerStyles : okStyles;
                        return (
                          <span
                            key={axis}
                            role="listitem"
                            className={`${styles.rubricPill} tabular`}
                            data-blocking={isBlocking ? 'true' : 'false'}
                            style={{
                              color: toneStyle.fg,
                              backgroundColor: toneStyle.bg,
                              borderColor: toneStyle.border
                            }}
                          >
                            <span>{axis}</span>
                            <strong>{score}/5</strong>
                            {isBlocking && <span>Blocking</span>}
                          </span>
                        );
                      })}
                    </div>
                  </div>
                )}

                {telemetry && (
                  <div
                    className={styles.telemetryStrip}
                    role="group"
                    aria-label="Performance telemetry"
                  >
                    <span className={styles.metricItem}>
                      <span>Median</span>
                      <span className={`${styles.metricValue} tabular`}>
                        {formatEvidenceMetric(telemetry.medianMs)} ms
                      </span>
                    </span>
                    <span className={styles.metricItem}>
                      <span>P95</span>
                      <span className={`${styles.metricValue} tabular`}>
                        {formatEvidenceMetric(telemetry.p95Ms)} ms
                      </span>
                    </span>
                    <span className={styles.metricItem}>
                      <span>Memory</span>
                      <span className={`${styles.metricValue} tabular`}>
                        {formatEvidenceMetric(telemetry.memoryMb)} MB
                      </span>
                    </span>
                    {telemetry.drawCalls != null && (
                      <span className={styles.metricItem}>
                        <span>Draw Calls</span>
                        <span className={`${styles.metricValue} tabular`}>
                          {telemetry.drawCalls}
                        </span>
                      </span>
                    )}
                    <span className={styles.metricItem}>
                      <span>Runs</span>
                      <span className={`${styles.metricValue} tabular`}>
                        {telemetry.runsCount}
                      </span>
                    </span>
                    {telemetry.hardwareProfile && (
                      <ContextChip size="small" appearance="outline">
                        {telemetry.hardwareProfile}
                      </ContextChip>
                    )}
                    {telemetry.disturbedRun && (
                      <StatusBadge
                        tone="warn"
                        size="small"
                        icon={<Warning16Regular aria-hidden="true" />}
                      >
                        Disturbed Run
                      </StatusBadge>
                    )}
                  </div>
                )}

                {diagnostics.length > 0 && (
                  <ul className={styles.findingsList} aria-label="Validation findings">
                    {diagnostics.map((diag, idx) => {
                      const diagTone = resolveDiagnosticTone(diag);
                      const diagStyle = diagTone === 'warn' ? warnStyles : dangerStyles;
                      return (
                        <li
                          key={`${diag.code}-${diag.field}-${idx}`}
                          className={styles.findingItem}
                          style={{
                            color: diagStyle.fg,
                            backgroundColor: diagStyle.bg,
                            borderColor: diagStyle.border
                          }}
                        >
                          <StatusBadge
                            tone={diagTone}
                            size="small"
                            icon={
                              diagTone === 'warn' ? (
                                <Warning16Regular aria-hidden="true" />
                              ) : (
                                <DismissCircle16Regular aria-hidden="true" />
                              )
                            }
                          >
                            <span className="mono">{diag.code}</span>
                          </StatusBadge>
                          <span className={styles.findingMessage}>
                            {diag.field && diag.field !== '$' ? (
                              <strong className="mono">{diag.field}: </strong>
                            ) : null}
                            {diag.message}
                          </span>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </Card>
  );
}
