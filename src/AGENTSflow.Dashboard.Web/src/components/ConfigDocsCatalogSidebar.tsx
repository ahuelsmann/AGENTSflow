import {
  Badge, Button, Card, Input, MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens
} from '@fluentui/react-components';
import { DocumentText16Regular, FolderOpen16Regular, Search16Regular } from '@fluentui/react-icons';
import type { ConfigDocItem, ConfigDocsCatalogResponse } from '../types/dashboard';
import { RoleBadge } from './RoleAndModelIcons';

export function groupAndFilterConfigDocs(
  files: readonly ConfigDocItem[],
  filterText: string
): [string, ConfigDocItem[]][] {
  const query = filterText.trim().toLowerCase();
  const filtered = files.filter(
    (f) =>
      !query ||
      f.fileName.toLowerCase().includes(query) ||
      f.relativePath.toLowerCase().includes(query) ||
      f.group.toLowerCase().includes(query)
  );

  const groups = new Map<string, ConfigDocItem[]>();
  for (const file of filtered) {
    const existing = groups.get(file.group);
    if (existing) {
      existing.push(file);
    } else {
      groups.set(file.group, [file]);
    }
  }

  return Array.from(groups.entries());
}

const useStyles = makeStyles({
  sidebarCard: {
    padding: '12px',
    gap: '10px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    maxHeight: '78vh',
    overflowY: 'auto',
    '@media (min-width: 960px)': { position: 'sticky', top: '96px' }
  },
  sidebarHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  groupTitle: {
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginTop: '6px'
  },
  fileList: { display: 'flex', flexDirection: 'column', gap: '4px' },
  fileButton: { justifyContent: 'flex-start', width: '100%', padding: '6px 8px', height: 'auto' },
  fileButtonInner: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    minWidth: 0,
    whiteSpace: 'normal',
    overflowWrap: 'anywhere',
    textAlign: 'left'
  }
});

export interface ConfigDocsCatalogSidebarProps {
  headingLabel: string;
  catalog: ConfigDocsCatalogResponse | null;
  loadingCatalog: boolean;
  catalogError: string | null;
  onRetryCatalog?: () => void;
  filterText: string;
  onFilterTextChange: (value: string) => void;
  groupedFiles: [string, ConfigDocItem[]][];
  selectedPath: string | null;
  onSelectPath: (relativePath: string) => void;
  isDark: boolean;
}

export function ConfigDocsCatalogSidebar({
  headingLabel,
  catalog,
  loadingCatalog,
  catalogError,
  onRetryCatalog,
  filterText,
  onFilterTextChange,
  groupedFiles,
  selectedPath,
  onSelectPath,
  isDark
}: ConfigDocsCatalogSidebarProps) {
  const styles = useStyles();

  return (
    <Card className={styles.sidebarCard} appearance="filled" aria-label={`${headingLabel} catalog`}>
      <div className={styles.sidebarHeader}>
        <div style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <FolderOpen16Regular aria-hidden="true" />
          <Text weight="semibold">{headingLabel}</Text>
        </div>
        {catalog && (
          <Badge appearance="tint" color="subtle" shape="rounded">
            <span className="tabular">{catalog.files.length} Files</span>
          </Badge>
        )}
      </div>

      <Input
        size="small"
        value={filterText}
        onChange={(_, data) => onFilterTextChange(data.value)}
        placeholder="Filter Markdown files…"
        aria-label="Filter Markdown files"
        contentBefore={<Search16Regular aria-hidden="true" />}
      />

      {loadingCatalog && <Spinner size="small" label="Loading catalog…" />}
      {catalogError && (
        <MessageBar intent="error">
          <MessageBarBody>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 8, flexWrap: 'wrap' }}>
              <span>{catalogError}</span>
              {onRetryCatalog && (
                <Button size="small" appearance="subtle" onClick={onRetryCatalog}>
                  Retry
                </Button>
              )}
            </div>
          </MessageBarBody>
        </MessageBar>
      )}
      {catalog && catalog.source.status !== 'ok' && catalog.source.notice && (
        <MessageBar intent="warning">
          <MessageBarBody>{catalog.source.notice}</MessageBarBody>
        </MessageBar>
      )}

      {groupedFiles.map(([group, items]) => (
        <div key={group} style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
          <span className={styles.groupTitle}>{group}</span>
          <div className={styles.fileList}>
            {items.map((item) => {
              const isSelected = item.relativePath === selectedPath;
              const roleSlug = item.fileName.replace(/\.md$/i, '');
              return (
                <Button
                  key={item.relativePath}
                  size="small"
                  appearance={isSelected ? 'primary' : 'subtle'}
                  className={styles.fileButton}
                  onClick={() => onSelectPath(item.relativePath)}
                  title={item.relativePath}
                >
                  <span className={styles.fileButtonInner}>
                    {item.group.includes('Agent') ? (
                      <RoleBadge role={roleSlug} label={item.fileName} isDark={isDark} compact />
                    ) : (
                      <>
                        <DocumentText16Regular aria-hidden="true" />
                        <span>{item.fileName}</span>
                      </>
                    )}
                  </span>
                </Button>
              );
            })}
          </div>
        </div>
      ))}
    </Card>
  );
}
