import { useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge, Card, MessageBar, MessageBarBody, Spinner, Text, ToggleButton, makeStyles, tokens
} from '@fluentui/react-components';
import { Code16Regular, DocumentText16Regular, Eye16Regular } from '@fluentui/react-icons';
import { fetchConfigDocContent, fetchConfigDocsCatalog, formatAbsoluteEn } from '../api/dashboardClient';
import type {
  ConfigDocContentResponse,
  ConfigDocsCatalogResponse,
  ConfigDocsScope
} from '../types/dashboard';
import { ConfigDocsCatalogSidebar, groupAndFilterConfigDocs } from './ConfigDocsCatalogSidebar';
import { MarkdownReader } from './MarkdownReader';

export { groupAndFilterConfigDocs } from './ConfigDocsCatalogSidebar';

const useStyles = makeStyles({
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(270px, 350px) minmax(0, 1fr)',
    gap: '14px',
    alignItems: 'start',
    '@media (max-width: 959px)': { gridTemplateColumns: 'minmax(0, 1fr)' }
  },
  contentCard: {
    padding: '16px',
    gap: '12px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    minHeight: '420px'
  },
  docHeader: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    paddingBottom: '10px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`
  },
  docTitleGroup: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '8px' },
  viewToggleGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '2px',
    padding: '2px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground3,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  rawPre: {
    margin: 0,
    padding: '12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    overflowX: 'auto',
    whiteSpace: 'pre-wrap'
  },
  pathPill: {
    display: 'inline-block',
    padding: '2px 8px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    fontSize: tokens.fontSizeBase200,
    lineHeight: '17px',
    color: tokens.colorNeutralForeground1,
    whiteSpace: 'normal',
    wordBreak: 'break-word',
    maxWidth: '100%'
  }
});

interface ConfigDocsViewProps {
  scope: ConfigDocsScope;
  isDark: boolean;
  requestedPath?: string | null;
  onConsumeRequestedPath?: () => void;
}

export function ConfigDocsView({ scope, isDark, requestedPath, onConsumeRequestedPath }: ConfigDocsViewProps) {
  const styles = useStyles();
  const [catalog, setCatalog] = useState<ConfigDocsCatalogResponse | null>(null);
  const [catalogError, setCatalogError] = useState<string | null>(null);
  const [loadingCatalog, setLoadingCatalog] = useState(true);
  const [filterText, setFilterText] = useState('');
  const [selectedPath, setSelectedPath] = useState<string | null>(requestedPath ?? null);
  const requestedPathRef = useRef(requestedPath);
  const [contentCache, setContentCache] = useState<Record<string, ConfigDocContentResponse>>({});
  const [loadingPath, setLoadingPath] = useState<string | null>(null);
  const [contentError, setContentError] = useState<string | null>(null);
  const [viewMode, setViewMode] = useState<'formatted' | 'raw'>('formatted');

  useEffect(() => {
    requestedPathRef.current = requestedPath;
  }, [requestedPath]);

  useEffect(() => {
    const controller = new AbortController();
    setLoadingCatalog(true);
    setCatalogError(null);

    fetchConfigDocsCatalog(scope, controller.signal)
      .then((res) => {
        setCatalog(res);
        setLoadingCatalog(false);
        if (res.files.length > 0) {
          const req = requestedPathRef.current;
          const initial = req && res.files.some((f) => f.relativePath === req) ? req : res.files[0].relativePath;
          setSelectedPath((prev) => prev ?? initial);
        }
      })
      .catch((err) => {
        if (!controller.signal.aborted) {
          setCatalogError(err instanceof Error ? err.message : 'Unable to load catalog.');
          setLoadingCatalog(false);
        }
      });

    return () => controller.abort();
  }, [scope]);

  useEffect(() => {
    if (!requestedPath || !catalog) return;
    const found = catalog.files.find((f) => f.relativePath === requestedPath);
    if (found) setSelectedPath(found.relativePath);
    onConsumeRequestedPath?.();
  }, [requestedPath, catalog, onConsumeRequestedPath]);

  useEffect(() => {
    if (!selectedPath || contentCache[selectedPath]) return;
    const controller = new AbortController();
    setLoadingPath(selectedPath);
    setContentError(null);

    fetchConfigDocContent(scope, selectedPath, controller.signal)
      .then((doc) => {
        setContentCache((prev) => ({ ...prev, [selectedPath]: doc }));
        setLoadingPath(null);
      })
      .catch((err) => {
        if (!controller.signal.aborted) {
          setContentError(err instanceof Error ? err.message : 'Unable to load document.');
          setLoadingPath(null);
        }
      });

    return () => controller.abort();
  }, [scope, selectedPath, contentCache]);

  const groupedFiles = useMemo(
    () => groupAndFilterConfigDocs(catalog?.files ?? [], filterText),
    [catalog, filterText]
  );
  const activeDoc = selectedPath ? contentCache[selectedPath] : undefined;

  return (
    <div className={styles.layout}>
      <ConfigDocsCatalogSidebar
        headingLabel="AGENTSflow Config Files"
        catalog={catalog}
        loadingCatalog={loadingCatalog}
        catalogError={catalogError}
        filterText={filterText}
        onFilterTextChange={setFilterText}
        groupedFiles={groupedFiles}
        selectedPath={selectedPath}
        onSelectPath={setSelectedPath}
        isDark={isDark}
      />

      <Card className={styles.contentCard} appearance="filled" aria-label="Read-only Markdown viewer">
        {!selectedPath && !loadingCatalog && (
          <Text style={{ color: tokens.colorNeutralForeground2 }}>
            Select a Markdown configuration file on the left to inspect it read-only.
          </Text>
        )}
        {loadingPath === selectedPath && <Spinner size="small" label="Loading document…" />}
        {contentError && (
          <MessageBar intent="error">
            <MessageBarBody>{contentError}</MessageBarBody>
          </MessageBar>
        )}

        {activeDoc && (
          <>
            <div className={styles.docHeader}>
              <div className={styles.docTitleGroup}>
                <Text size={400} weight="semibold">{activeDoc.fileName}</Text>
                <Badge appearance="tint" color="subtle" shape="rounded" icon={<Eye16Regular />}>Read-Only</Badge>
                <Badge appearance="tint" color="subtle" shape="rounded" className="mono">{activeDoc.repository}</Badge>
                <span className={`${styles.pathPill} mono`}>{activeDoc.relativePath}</span>
              </div>

              <div style={{ display: 'inline-flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                <Text
                  size={200}
                  className="tabular"
                  style={{ color: tokens.colorNeutralForeground2 }}
                  title={formatAbsoluteEn(activeDoc.lastModifiedUtc)}
                >
                  {activeDoc.lineCount} lines
                </Text>
                <div className={styles.viewToggleGroup} role="group" aria-label="Document view mode">
                  <ToggleButton
                    size="small"
                    appearance={viewMode === 'formatted' ? 'primary' : 'subtle'}
                    checked={viewMode === 'formatted'}
                    onClick={() => setViewMode('formatted')}
                    icon={<DocumentText16Regular />}
                  >
                    Formatted
                  </ToggleButton>
                  <ToggleButton
                    size="small"
                    appearance={viewMode === 'raw' ? 'primary' : 'subtle'}
                    checked={viewMode === 'raw'}
                    onClick={() => setViewMode('raw')}
                    icon={<Code16Regular />}
                  >
                    Raw
                  </ToggleButton>
                </div>
              </div>
            </div>

            {activeDoc.truncated && (
              <MessageBar intent="info">
                <MessageBarBody>Document truncated for browser preview limit.</MessageBarBody>
              </MessageBar>
            )}

            {viewMode === 'formatted' ? (
              <MarkdownReader content={activeDoc.content} />
            ) : (
              <pre className={`${styles.rawPre} mono`}>{activeDoc.content}</pre>
            )}
          </>
        )}
      </Card>
    </div>
  );
}
