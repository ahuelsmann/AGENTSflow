import { useCallback, useEffect, useState } from 'react';
import {
  Badge,
  Button,
  Input,
  Select,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import { ArrowClockwise16Regular, WindowConsole20Regular } from '@fluentui/react-icons';
import { formatAbsoluteEn } from '../../api/dashboardClient';
import { fetchFlowDeckLogTail } from '../../api/flowDeckApi';
import type { FlowDeckLogSourceDto, FlowDeckLogTailDto } from '../../types/flowdeckTypes';
import { ContextChip } from '../shared/ContextChip';

function formatLogSizeBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) {
    return '0 B';
  }
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

const useStyles = makeStyles({
  section: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    paddingTop: '10px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  sectionEmbedded: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px'
  },
  emptyBox: {
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground2
  },
  headerRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  headingGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px'
  },
  heading: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  controlsStack: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px'
  },
  filterRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px'
  },
  filterInput: {
    flex: '1 1 auto'
  },
  metaRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap'
  },
  logBox: {
    margin: 0,
    padding: '10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    maxHeight: '240px',
    overflowX: 'auto',
    overflowY: 'auto',
    whiteSpace: 'pre-wrap',
    wordBreak: 'break-word'
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3
  }
});

export interface FlowDeckLogViewerProps {
  sources: FlowDeckLogSourceDto[];
  embedded?: boolean;
}

export function FlowDeckLogViewer({ sources, embedded = false }: FlowDeckLogViewerProps) {
  const styles = useStyles();
  const [selectedSourceId, setSelectedSourceId] = useState<string>('');
  const [lineFilter, setLineFilter] = useState<string>('');
  const [tail, setTail] = useState<FlowDeckLogTailDto | null>(null);
  const [loadingTail, setLoadingTail] = useState(false);
  const [tailError, setTailError] = useState<string | null>(null);

  const loadTail = useCallback(async (sourceId: string, signal?: AbortSignal) => {
    if (!sourceId) {
      setTail(null);
      setTailError(null);
      return;
    }

    setLoadingTail(true);
    setTailError(null);
    try {
      const result = await fetchFlowDeckLogTail(sourceId, 120, signal);
      if (!signal?.aborted) {
        setTail(result);
      }
    } catch (err) {
      if (!signal?.aborted) {
        setTailError(err instanceof Error ? err.message : 'Unable to load session log tail.');
      }
    } finally {
      if (!signal?.aborted) {
        setLoadingTail(false);
      }
    }
  }, []);

  useEffect(() => {
    if (!selectedSourceId) {
      setTail(null);
      return undefined;
    }
    const controller = new AbortController();
    void loadTail(selectedSourceId, controller.signal);
    return () => controller.abort();
  }, [selectedSourceId, loadTail]);

  const selectedSource = sources.find((s) => s.sourceId === selectedSourceId) ?? null;
  const normalizedFilter = lineFilter.trim().toLowerCase();
  const allLines = tail?.lines ?? [];
  const filteredLines = normalizedFilter
    ? allLines.filter((line) => line.toLowerCase().includes(normalizedFilter))
    : allLines;

  return (
    <section
      className={embedded ? styles.sectionEmbedded : styles.section}
      aria-label="Session Log Drill-Down"
    >
      {!embedded && (
        <div className={styles.headerRow}>
          <span className={styles.headingGroup}>
            <WindowConsole20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />
            <h3 className={styles.heading}>Session Log Drill-Down</h3>
          </span>
          <Button
            size="small"
            appearance="subtle"
            aria-label="Refresh session log"
            disabled={!selectedSourceId || loadingTail}
            icon={<ArrowClockwise16Regular className={loadingTail ? 'spin' : undefined} />}
            onClick={() => void loadTail(selectedSourceId)}
          >
            Refresh
          </Button>
        </div>
      )}

      {sources.length === 0 ? (
        <div className={styles.emptyBox} role="status">
          No session log sources matched yet. Logs appear here when Codex, Claude Code, or Antigravity write to whitelisted session directories.
        </div>
      ) : (
        <>
          <div className={styles.controlsStack}>
            <div className={styles.filterRow}>
              <Select
                size="small"
                className={styles.filterInput}
                aria-label="Session log source"
                value={selectedSourceId}
                onChange={(_, data) => setSelectedSourceId(data.value)}
              >
                <option value="">Select log source…</option>
                {sources.map((source) => (
                  <option key={source.sourceId} value={source.sourceId}>
                    {source.tool} · {source.displayName}
                  </option>
                ))}
              </Select>
              {embedded && (
                <Button
                  size="small"
                  appearance="subtle"
                  aria-label="Refresh session log"
                  disabled={!selectedSourceId || loadingTail}
                  icon={<ArrowClockwise16Regular className={loadingTail ? 'spin' : undefined} />}
                  onClick={() => void loadTail(selectedSourceId)}
                >
                  Refresh
                </Button>
              )}
            </div>

            <div className={styles.filterRow}>
              <Input
                size="small"
                className={styles.filterInput}
                aria-label="Filter log lines"
                placeholder="Filter log lines…"
                value={lineFilter}
                onChange={(_, data) => setLineFilter(data.value)}
              />
            </div>
          </div>

          {tailError ? (
            <Text className={styles.empty} role="alert">
              {tailError}
            </Text>
          ) : !selectedSourceId ? (
            <Text className={styles.empty}>
              Select a discovered session log source to inspect the latest 120 lines.
            </Text>
          ) : (
            <>
              <div className={styles.metaRow}>
                <Text size={200} className="tabular" style={{ color: tokens.colorNeutralForeground2 }}>
                  Showing {filteredLines.length} of {allLines.length} line{allLines.length === 1 ? '' : 's'}
                </Text>
                <span className={styles.headingGroup}>
                  {selectedSource ? (
                    <ContextChip
                      appearance="outline"
                      size="small"
                      className="tabular"
                      title={
                        selectedSource.lastModifiedUtc
                          ? `Last modified: ${formatAbsoluteEn(selectedSource.lastModifiedUtc)}`
                          : undefined
                      }
                    >
                      {formatLogSizeBytes(selectedSource.sizeBytes)}
                    </ContextChip>
                  ) : null}
                  {tail?.truncated ? (
                    <Badge appearance="outline" color="warning" size="small">
                      Tail Truncated
                    </Badge>
                  ) : null}
                </span>
              </div>

              <pre className={`${styles.logBox} mono`} aria-label="Session log tail output">
                {filteredLines.length === 0
                  ? normalizedFilter
                    ? 'No log lines match the current filter.'
                    : 'Log file is empty.'
                  : filteredLines.join('\n')}
              </pre>
            </>
          )}
        </>
      )}
    </section>
  );
}
